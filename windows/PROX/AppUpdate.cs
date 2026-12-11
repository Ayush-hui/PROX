using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using Microsoft.Win32;
using Shortcut = Prox.Windows.Shortcut;
using UpdateFiles = Prox.Windows.UpdateFiles;

namespace Prox;

internal sealed record ProxUpdateStatus(string Current, bool CanInstall, string Phase, string? Error);
internal sealed record DesktopUpdates(ReleaseCheck Prox, ReleaseCheck Backend, ProxUpdateStatus Application);

internal sealed record AppUpdatePlan(int ParentId, long ParentStart, string? Version, bool WasRunning, bool Recovery, int? Port);
internal sealed record AppUpdateLaunch(string Stage, AppUpdatePlan Plan, bool Trial);

internal sealed class AppUpdate(string? installed, Machine machine, ReleaseSource source)
{
    private const string ApplyArgument = "--prox-update-apply";
    private const string TrialArgument = "--prox-update-trial";
    private const string RestartArgument = "--prox-update-restarted";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal static readonly Version Current = typeof(AppUpdate).Assembly.GetName().Version is { } version
        ? new Version(version.Major, version.Minor, version.Build) : new Version(0, 0, 0);

    private string phase = "idle";
    private string? error;
    public bool IsBusy => phase is "downloading" or "restarting";
    public ProxUpdateStatus Status => new($"v{Current}", installed is not null, phase, error);

    public async Task InstallAsync(string? requested, bool running, Func<Task<bool>> stop, Func<Task> resume, Action close, int? port = null)
    {
        if (IsBusy || installed is null || ReleaseSource.ParseVersion(requested) is not { } version || version <= Current) return;
        var root = Path.GetDirectoryName(installed)!;
        string? stage = null;
        FileStream? stageOwner = null;
        Process? helper = null;
        bool stopped = false;
        error = null;
        phase = "downloading";
        try
        {
            using (UpdateFiles.TakeLock(root))
            {
                if (File.Exists(Path.Combine(root, UpdateFiles.PendingName)))
                    throw new IOException("Restart PROX to complete the earlier update recovery.");
                (stage, stageOwner) = MakeStage(root);
            }
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(6));
            var release = await source.LatestProxAsync(machine, deadline.Token);
            if (release.Version != version) throw new IOException("The release changed. Check for updates again.");
            var installer = Path.Combine(stage, "setup.exe");
            await source.DownloadInstallerAsync(release, installer, deadline.Token);
            if (ReleaseSource.ReadMachine(installer) != machine) throw new IOException("The PROX installer has the wrong architecture.");
            var candidate = Path.Combine(stage, "candidate.exe");
            using (var setup = Start(installer, "--extract-launcher", candidate))
            {
                try { await setup.WaitForExitAsync(deadline.Token); }
                catch (OperationCanceledException)
                {
                    Stop(setup);
                    throw;
                }
                if (setup.ExitCode != 0 || !File.Exists(candidate) || ReleaseSource.ReadMachine(candidate) != machine ||
                    ReadFileVersion(candidate) != release.Version)
                    throw new IOException("The verified installer did not contain the expected PROX launcher.");
            }

            phase = "restarting";
            helper = StartHelper(installed, stage, release.Tag, running, recovery: false, port);
            await WaitForFileAsync(helper, Path.Combine(stage, "helper.ready"), TimeSpan.FromSeconds(30));
            if (!await stop()) throw new IOException("CLIProxyAPI could not stop safely. Try the PROX update again after it stops.");
            stopped = true;
            if (helper.HasExited) throw new IOException("The Windows update helper closed before PROX could restart.");
            File.WriteAllText(Path.Combine(stage, "apply"), "");
            close();
        }
        catch (Exception failure)
        {
            error = failure is OperationCanceledException ? "The download timed out." : failure.Message;
            if (running && stopped) await resume();
            phase = "failed";
        }
        finally
        {
            stageOwner?.Dispose();
            if (stage is not null && phase == "failed")
            {
                if (helper is not null) await CancelHelperAsync(helper, stage);
                UpdateFiles.CleanStage(stage);
            }
            helper?.Dispose();
        }
    }

    internal static string? InstalledExecutable(string executable)
    {
        using var registry = Registry.CurrentUser.OpenSubKey(@"Software\PROX\Setup");
        return registry?.GetValue("InstallDirectory") is string directory && Path.IsPathFullyQualified(directory) &&
            Path.Combine(directory, "PROX.exe").Equals(executable, StringComparison.OrdinalIgnoreCase) ? executable : null;
    }

    internal static string? LoadLaunchArguments(string[] args, string? installed, out AppUpdateLaunch? launch)
    {
        launch = null;
        if (args.Length == 0 || args[0] is not (TrialArgument or RestartArgument)) return null;
        if (args.Length != 2 || installed is null || !UpdateFiles.IsStageName(args[1])) throw new IOException("Invalid PROX update restart.");
        var stage = Path.Combine(Path.GetDirectoryName(installed)!, args[1]);
        if (!UpdateFiles.IsRegularStage(stage)) throw new IOException("Invalid PROX update folder.");
        var plan = ReadPlan(stage);
        if (args[0] == TrialArgument && ReleaseSource.ParseVersion(plan.Version) != Current)
            throw new IOException("The new PROX launcher has a different version than expected.");
        launch = new AppUpdateLaunch(stage, plan, args[0] == TrialArgument);
        return "--show";
    }

    internal void LoadOutcome(AppUpdateLaunch launch)
    {
        var file = Path.Combine(launch.Stage, "result.error");
        if (File.Exists(file))
        {
            error = File.ReadAllText(file);
            phase = "recovered";
        }
    }

    internal static AppUpdatePlan? ReadInterrupted(string installed)
    {
        var root = Path.GetDirectoryName(installed)!;
        var previous = Path.Combine(root, UpdateFiles.PendingName);
        if (!File.Exists(previous))
        {
            UpdateFiles.CleanStages(root);
            return null;
        }
        var interrupted = Directory.EnumerateDirectories(root, UpdateFiles.StagePrefix + "*")
            .Where(stage => UpdateFiles.IsRegularStage(stage) && File.Exists(Path.Combine(stage, "apply")) &&
                !File.Exists(Path.Combine(stage, "result.done")))
            .OrderByDescending(Directory.GetLastWriteTimeUtc)
            .Select(stage => ReadPlan(stage)).FirstOrDefault();
        return interrupted ?? new AppUpdatePlan(0, 0, null, true, true, null);
    }

    internal static void RecoverInterrupted(string installed, AppUpdatePlan interrupted)
    {
        var root = Path.GetDirectoryName(installed)!;
        string stage;
        FileStream owner;
        using (UpdateFiles.TakeLock(root)) (stage, owner) = MakeStage(root);
        using (owner)
        using (var helper = StartHelper(Path.Combine(root, UpdateFiles.PendingName), stage, null,
            interrupted.WasRunning, recovery: true, interrupted.Port))
        {
            WaitForFileAsync(helper, Path.Combine(stage, "helper.ready"), TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
            File.WriteAllText(Path.Combine(stage, "apply"), "");
        }
    }

    internal static bool IsHelper(string[] args) => args is [ApplyArgument];

    internal static int RunHelper(string executable)
    {
        var stage = Path.GetDirectoryName(executable)!;
        var root = Path.GetDirectoryName(stage)!;
        var installed = Path.Combine(root, "PROX.exe");
        if (InstalledExecutable(installed) is null || !UpdateFiles.IsRegularStage(stage)) return 1;

        var plan = ReadPlan(stage);
        var pending = Path.Combine(root, UpdateFiles.PendingName);
        var previous = Path.Combine(root, UpdateFiles.PreviousName);
        using var parent = Process.GetProcessById(plan.ParentId);
        if (parent.StartTime.ToUniversalTime().Ticks != plan.ParentStart ||
            !string.Equals(parent.MainModule?.FileName, installed, StringComparison.OrdinalIgnoreCase)) return 1;
        _ = parent.Handle; // Open the actual process before the running launcher can exit.
        using var transaction = UpdateFiles.TakeLock(root);
        File.WriteAllText(Path.Combine(stage, "helper.ready"), "");
        // CLIProxyAPI controls how long active requests may drain. Keep this lock until
        // the parent exits or cancels so the helper cannot expire as the parent closes.
        while (!parent.WaitForExit(200) && !File.Exists(Path.Combine(stage, "cancel"))) { }
        if (!parent.HasExited || !File.Exists(Path.Combine(stage, "apply")) || File.Exists(Path.Combine(stage, "cancel"))) return 1;

        Process? trial = null;
        try
        {
            if (plan.Recovery) throw new IOException("A previous PROX update was interrupted.");
            File.Replace(Path.Combine(stage, "candidate.exe"), installed, pending);
            trial = Start(installed, TrialArgument, Path.GetFileName(stage));
            WaitForFileAsync(trial, Path.Combine(stage, "trial.ready"), TimeSpan.FromSeconds(100),
                Path.Combine(stage, "trial.failed")).GetAwaiter().GetResult();
            if (trial.WaitForExit(1500)) throw new IOException("The new PROX dashboard exited during startup.");
            File.Move(pending, previous, overwrite: true);
            TryWrite(Path.Combine(stage, "result.done"), "");
            return 0;
        }
        catch (Exception failure)
        {
            if (trial is not null) Stop(trial);
            if (File.Exists(pending)) File.Move(pending, installed, overwrite: true);
            File.WriteAllText(Path.Combine(stage, "result.error"), failure.Message);
            using var restarted = Start(installed, RestartArgument, Path.GetFileName(stage));
            WaitForFileAsync(restarted, Path.Combine(stage, "restart.ready"), TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
            TryWrite(Path.Combine(stage, "result.done"), "");
            return 1;
        }
        finally { trial?.Dispose(); }
    }

    internal static string? RefreshShellIcon(string installed)
    {
        try
        {
            using var icon = typeof(AppUpdate).Assembly.GetManifestResourceStream("PROX.ShellIcon")!;
            var path = Shortcut.PublishIcon(installed, icon);
            Shortcut.RefreshOwnedLinks(installed, path);
            return path;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        { return null; }
    }

    internal static void ScheduleCleanup(AppUpdateLaunch launch)
    {
        _ = Task.Run(async () =>
        {
            var result = Path.Combine(launch.Stage, "result.done");
            for (int attempt = 0; attempt < 105 && !File.Exists(result); attempt++) await Task.Delay(1000);
            if (!File.Exists(result)) return;
            // result.done is written while the helper still holds the lock and its executable.
            var root = Path.GetDirectoryName(launch.Stage)!;
            for (int attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    using var transaction = UpdateFiles.TakeLock(root);
                    UpdateFiles.CleanStages(root);
                    return;
                }
                catch (IOException) { await Task.Delay(500); }
                catch (UnauthorizedAccessException) { return; }
            }
        });
    }

    private static async Task WaitForFileAsync(Process process, string path, TimeSpan timeout, string? fail = null)
    {
        using var deadline = new CancellationTokenSource(timeout);
        try
        {
            while (!process.HasExited && !File.Exists(path) && !File.Exists(fail)) await Task.Delay(100, deadline.Token);
            if (!process.HasExited && File.Exists(path)) return;
        }
        catch (OperationCanceledException) { }
        throw new IOException("PROX did not confirm startup before the update deadline.");
    }

    private static async Task CancelHelperAsync(Process helper, string stage)
    {
        TryWrite(Path.Combine(stage, "cancel"), "");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try { await helper.WaitForExitAsync(deadline.Token); }
        catch (OperationCanceledException)
        {
            // The running launcher has not authorized a swap. This helper can be terminated alone.
            try { await Task.Run(() => Stop(helper)); }
            catch (Exception failure) when (failure is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
    }

    private static Process StartHelper(string file, string stage, string? version, bool running, bool recovery, int? port)
    {
        using var current = Process.GetCurrentProcess();
        var plan = new AppUpdatePlan(current.Id, current.StartTime.ToUniversalTime().Ticks, version, running, recovery, port);
        File.WriteAllText(Path.Combine(stage, "plan.json"), JsonSerializer.Serialize(plan, Json));
        var helper = Path.Combine(stage, "helper.exe");
        File.Copy(file, helper);
        return Start(helper, ApplyArgument);
    }

    private static Process Start(string executable, params string[] args)
    {
        var info = new ProcessStartInfo(executable) { WorkingDirectory = Path.GetDirectoryName(executable)!, UseShellExecute = false };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        return Process.Start(info) ?? throw new IOException("Windows could not start the PROX update process.");
    }

    private static void Stop(Process process)
    {
        if (!process.HasExited)
        {
            try { process.Kill(); }
            catch (InvalidOperationException) when (process.HasExited) { }
            if (!process.WaitForExit(15000)) throw new IOException("Windows could not stop the PROX update process.");
        }
    }

    private static AppUpdatePlan ReadPlan(string stage) =>
        JsonSerializer.Deserialize<AppUpdatePlan>(File.ReadAllText(Path.Combine(stage, "plan.json")), Json)
        ?? throw new IOException("The PROX update record is missing.");

    private static Version ReadFileVersion(string path)
    {
        var version = FileVersionInfo.GetVersionInfo(path);
        return new Version(version.FileMajorPart, version.FileMinorPart, version.FileBuildPart);
    }

    private static (string Directory, FileStream Owner) MakeStage(string root)
    {
        var directory = Directory.CreateDirectory(Path.Combine(root, $"{UpdateFiles.StagePrefix}{Guid.NewGuid():N}")).FullName;
        var owner = File.Open(Path.Combine(directory, UpdateFiles.OwnerName), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        return (directory, owner);
    }

    private static void TryWrite(string file, string text)
    {
        try { File.WriteAllText(file, text); }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException) { }
    }

}

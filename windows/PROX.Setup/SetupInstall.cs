using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
using Prox.Windows;

namespace PROX.Setup;

internal sealed record BackendLocation(string BackendDirectory, int Port);

internal sealed record InstallPlan(string AppDirectory, string BackendDirectory, int Port, BackendLocation? NewBackend)
{
    public string Executable => Path.Combine(AppDirectory, "PROX.exe");
}

internal sealed class InstallPaths
{
    private sealed record SavedBackend(string? BackendDirectory, int? Port);

    private const string RegistryPath = @"Software\PROX\Setup";
    public const int DefaultPort = 8317;
    public string LocalData { get; } = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public string UserData => Path.Combine(LocalData, "PROX");
    public string DefaultApp => Path.Combine(LocalData, "Programs", "PROX");
    public string DefaultBackend => Path.Combine(UserData, "backend");
    public string LauncherSettings => Path.Combine(UserData, "launcher.json");
    public string StartLink => LinkIn(Environment.SpecialFolder.Programs);
    public string DesktopLink => LinkIn(Environment.SpecialFolder.DesktopDirectory);
    public static JsonSerializerOptions SettingsJson { get; } = new(JsonSerializerDefaults.Web);

    private static string LinkIn(Environment.SpecialFolder folder)
    {
        string path = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
        if (path.Length == 0) throw new IOException($"Windows could not locate the {folder} folder.");
        return Path.Combine(path, "PROX.lnk");
    }

    public string? ReadInstallDirectory()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RegistryPath);
        return key?.GetValue("InstallDirectory") as string;
    }

    public void RecordInstall(string folder)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RegistryPath);
        key.SetValue("InstallDirectory", folder);
    }

    public BackendLocation? ReadBackend()
    {
        if (!File.Exists(LauncherSettings)) return null;
        var backend = JsonSerializer.Deserialize<SavedBackend>(File.ReadAllText(LauncherSettings), SettingsJson);
        if (backend is null || backend.Port is < 1 or > 65535 ||
            (backend.BackendDirectory is { } folder && !Path.IsPathFullyQualified(folder)))
            throw new IOException($"Check the backend folder and port in {LauncherSettings} before installing.");
        return new BackendLocation(backend.BackendDirectory ?? DefaultBackend, backend.Port ?? DefaultPort);
    }

    public InstallPlan Plan(string appFolder, string? installed, BackendLocation? savedBackend, BackendLocation? selected)
    {
        if (RuntimeInformation.OSArchitecture != RuntimeInformation.ProcessArchitecture)
            throw new IOException($"Download the {RuntimeInformation.OSArchitecture} PROX installer for this PC.");
        var app = Path.TrimEndingDirectorySeparator(Path.GetFullPath(appFolder));
        if (app.StartsWith(@"\\", StringComparison.Ordinal) || app == Path.GetPathRoot(app))
            throw new IOException("Choose a program folder on a local drive.");
        var backend = savedBackend ?? selected;
        var data = backend?.BackendDirectory ?? DefaultBackend;
        if (Overlaps(app, UserData) || Overlaps(app, data))
            throw new IOException("Choose a program folder separate from your settings and accounts.");
        if (File.Exists(Path.Combine(app, "PROX.exe")) && !string.Equals(app, installed, StringComparison.OrdinalIgnoreCase))
            throw new IOException("This folder already contains a PROX.exe. Choose another folder for the program files.");
        return new InstallPlan(app, data, backend?.Port ?? DefaultPort, selected);
    }

    private static bool Overlaps(string first, string second) =>
        Contains(first, second) || Contains(second, first);

    private static bool Contains(string parent, string child)
    {
        var relative = Path.GetRelativePath(parent, child);
        return relative != ".." && !relative.StartsWith(@"..\", StringComparison.Ordinal) && !Path.IsPathRooted(relative);
    }
}

internal static class SetupInstall
{
    public static async Task InstallAsync(InstallPaths paths, InstallPlan plan)
    {
        Shortcut.EnsureAvailable(paths.StartLink, plan.Executable);
        Directory.CreateDirectory(plan.AppDirectory);
        using var updateLock = UpdateFiles.TakeLock(plan.AppDirectory);
        var id = Guid.NewGuid().ToString("N");
        var staged = Path.Combine(plan.AppDirectory, $".prox-setup-{id}.exe");
        var backup = Path.Combine(plan.AppDirectory, $".prox-setup-{id}.bak");
        var pendingSettings = Path.Combine(paths.UserData, $".prox-setup-{id}.json");
        var shortcutExisted = File.Exists(paths.StartLink);
        bool appChanged = false, settingsWritten = false, linkWritten = false;
        try
        {
            await ExtractAsync("Launcher", staged);
            await InstallWebViewRuntimeAsync();
            await ExitOrRecoverInstalledAppAsync(staged, plan);
            CheckForPortableInstance(plan.BackendDirectory);

            if (plan.NewBackend is { } backend)
            {
                Directory.CreateDirectory(paths.UserData);
                await File.WriteAllTextAsync(pendingSettings, JsonSerializer.Serialize(backend, InstallPaths.SettingsJson));
                File.Move(pendingSettings, paths.LauncherSettings);
                settingsWritten = true;
            }

            if (File.Exists(plan.Executable)) File.Replace(staged, plan.Executable, backup);
            else File.Move(staged, plan.Executable);
            appChanged = true;
            var icon = PublishIcon(plan.Executable);
            Shortcut.Create(paths.StartLink, plan.Executable, icon);
            linkWritten = true;
            paths.RecordInstall(plan.AppDirectory);
            Shortcut.RefreshOwnedLinks(plan.Executable, icon);
        }
        catch
        {
            // A previous shortcut points at the same installed path and stays usable after recovery.
            if (appChanged)
            {
                if (File.Exists(backup)) File.Move(backup, plan.Executable, overwrite: true);
                else File.Delete(plan.Executable);
            }
            if (settingsWritten) File.Delete(paths.LauncherSettings);
            if (linkWritten && !shortcutExisted) File.Delete(paths.StartLink);
            throw;
        }
        finally
        {
            TryDelete(staged);
            TryDelete(pendingSettings);
        }
        TryDelete(backup);
    }

    private static async Task ExitOrRecoverInstalledAppAsync(string staged, InstallPlan plan)
    {
        var pending = Path.Combine(plan.AppDirectory, UpdateFiles.PendingName);
        if (!File.Exists(pending))
        {
            await ExitInstalledAppAsync(staged, plan.AppDirectory);
            UpdateFiles.CleanStages(plan.AppDirectory);
            return;
        }

        // The lock is held by Setup here. An existing pending file belongs to an abandoned trial.
        try { await ExitInstalledAppAsync(staged, plan.AppDirectory); }
        catch (IOException)
        {
            using var current = Process.GetCurrentProcess();
            foreach (var candidate in Process.GetProcessesByName("PROX"))
            {
                using (candidate)
                {
                    if (candidate.HasExited || candidate.SessionId != current.SessionId ||
                        !MatchesExecutable(candidate, plan.Executable)) continue;
                    try { candidate.Kill(); }
                    catch (InvalidOperationException) when (candidate.HasExited) { }
                    using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    await candidate.WaitForExitAsync(wait.Token);
                }
            }
        }
        File.Move(pending, plan.Executable, overwrite: true);
        UpdateFiles.CleanStages(plan.AppDirectory);
    }

    private static bool MatchesExecutable(Process process, string executable)
    {
        try { return string.Equals(process.MainModule?.FileName, executable, StringComparison.OrdinalIgnoreCase); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }

    private static void CheckForPortableInstance(string directory)
    {
        var lockPath = Path.Combine(directory, ".prox.lock");
        if (!File.Exists(lockPath)) return;
        try { using var handle = File.Open(lockPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); }
        catch (IOException error)
        {
            throw new IOException("Close the earlier PROX window for this CLIProxyAPI folder, then click Install again.", error);
        }
    }

    private static async Task ExitInstalledAppAsync(string executable, string folder)
    {
        using var process = Process.Start(new ProcessStartInfo(executable, "--setup-exit") { WorkingDirectory = folder })
            ?? throw new IOException("Setup could not check whether PROX is still open.");
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
            throw new IOException("PROX could not stop for installation. Finish any backend update or use Quit Proxy, then click Install again.");
    }

    private static async Task InstallWebViewRuntimeAsync()
    {
        if (HasWebViewRuntime()) return;
        var bootstrapper = Path.Combine(Path.GetTempPath(), $"PROX-WebView2-{Guid.NewGuid():N}.exe");
        try
        {
            await ExtractAsync("WebViewBootstrapper", bootstrapper);
            using var process = Process.Start(new ProcessStartInfo(bootstrapper, "/silent /install"))
                ?? throw new IOException("The Microsoft Edge WebView2 Runtime installer could not open.");
            await process.WaitForExitAsync();
            if (!HasWebViewRuntime())
                throw new IOException($"WebView2 setup did not finish (exit code {process.ExitCode}). Check your internet connection or install the Microsoft Edge WebView2 Runtime, then retry.");
        }
        finally { TryDelete(bootstrapper); }
    }

    private static bool HasWebViewRuntime()
    {
        const string key = @"Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
        using var machine = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\WOW6432Node\{key}");
        using var user = Registry.CurrentUser.OpenSubKey($@"Software\{key}");
        return IsInstalled(machine) || IsInstalled(user);
    }

    private static bool IsInstalled(RegistryKey? key) =>
        Version.TryParse(key?.GetValue("pv") as string, out var version) && version.Major > 0;

    public static string PublishIcon(string executable)
    {
        using var icon = OpenResource("ShellIcon");
        return Shortcut.PublishIcon(executable, icon);
    }

    internal static async Task ExtractAsync(string name, string destination)
    {
        using var resource = OpenResource(name);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await resource.CopyToAsync(output);
    }

    public static string ReadText(string name)
    {
        using var reader = new StreamReader(OpenResource(name));
        return reader.ReadToEnd();
    }

    private static Stream OpenResource(string name) =>
        Assembly.GetExecutingAssembly().GetManifestResourceStream($"PROX.Setup.{name}")
        ?? throw new IOException($"The setup file is missing {name}. Download a new copy of PROX Setup.");

    private static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

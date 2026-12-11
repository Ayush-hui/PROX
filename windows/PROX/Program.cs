using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using Shortcut = Prox.Windows.Shortcut;
using UpdateFiles = Prox.Windows.UpdateFiles;

namespace Prox;

internal static class Program
{
    private static readonly HttpClient Http = new();

    [STAThread]
    public static int Main(string[] args)
    {
        bool setupExit = args.Contains("--setup-exit", StringComparer.Ordinal);
        bool updateProcess = args.Any(arg => arg.StartsWith("--prox-update-", StringComparison.Ordinal));
        try
        {
            var executable = Environment.ProcessPath!;
            if (AppUpdate.IsHelper(args)) return AppUpdate.RunHelper(executable);
            var installed = AppUpdate.InstalledExecutable(executable);
            var restart = AppUpdate.LoadLaunchArguments(args, installed, out var updateLaunch);
            var options = LauncherOptions.Parse(restart is null ? args : [restart]);
            if (updateLaunch?.Plan.Port is { } port) options = options with { Port = port };
            var installedRoot = updateLaunch is null && options.BackendDirectory is null && !options.SetupExit && installed is not null
                ? Path.GetDirectoryName(installed) : null;
            using var instance = new LauncherInstance(options.BackendDirectory);
            AppUpdatePlan? interrupted = null;
            for (int attempt = 0; ; attempt++)
            {
                // Check before the singleton. The previous process and its mutex may be gone
                // while the helper still owns the executable and is starting the trial.
                using (var gate = installedRoot is null ? null : TryOpenStartupGate(installedRoot))
                {
                    if (installedRoot is not null && gate is null) return 0;
                    if (instance.TryOwn())
                    {
                        if (installedRoot is not null) interrupted = AppUpdate.ReadInterrupted(installed!);
                        break;
                    }
                }
                if (attempt != 0) return 1;
                var forwarded = instance.Forward(options.SetupExit);
                if (forwarded is not null) return forwarded.Value ? 0 : 1;
            }
            if (options.SetupExit) return 0;
            if (interrupted is not null)
            {
                AppUpdate.RecoverInterrupted(installed!, interrupted);
                return 0;
            }

            var installedMode = installed is not null && options.BackendDirectory is null;
            SetCurrentProcessExplicitAppUserModelID(installedMode ? Shortcut.ApplicationId : $"{Shortcut.ApplicationId}.Portable");
            var shellIcon = installedMode ? AppUpdate.RefreshShellIcon(installed!) : null;
            ApplicationConfiguration.Initialize();
            var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var location = options.ResolveLocation(localData);
            if (!location.Adopt) Directory.CreateDirectory(location.Directory);
            var machine = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? Machine.Arm64 : Machine.Amd64;
            var source = new ReleaseSource(Http);
            var checksFile = options.BackendDirectory is null ? Path.Combine(localData, "PROX", "update-checks.json")
                : Path.Combine(location.Directory, ".prox-update-checks.json");
            using var checks = new UpdateChecks(checksFile, machine, source);
            var appUpdate = new AppUpdate(options.BackendDirectory is null ? installed : null, machine, source);
            if (updateLaunch is not null)
            {
                appUpdate.LoadOutcome(updateLaunch);
                AppUpdate.ScheduleCleanup(updateLaunch);
            }
            using var backend = new BackendManager(location.Directory, location.Port);
            using var window = new ProxWindow(backend, location, checks, appUpdate, updateLaunch);
            if (shellIcon is not null)
            {
                try { Shortcut.SetWindowIdentity(window.Handle, installed!, shellIcon); }
                catch (COMException) { }
            }
            // WinForms shows a context's MainForm when its message loop starts.
            using var context = new ApplicationContext();
            window.FormClosed += (_, _) => context.ExitThread();
            instance.Listen(window);
            if (updateLaunch is { Trial: false })
                File.WriteAllText(Path.Combine(updateLaunch.Stage, "restart.ready"), "");
            window.BeginInvoke(async () => await window.LaunchAsync(options.Show));
            Application.Run(context);
            return 0;
        }
        catch (Exception error)
        {
            if (!setupExit && !updateProcess) MessageBox.Show(error.Message, "PROX", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    private static FileStream? TryOpenStartupGate(string folder)
    {
        try { return UpdateFiles.TakeLock(folder); }
        catch (IOException failure) when ((failure.HResult & 0xFFFF) is 32 or 33) { return null; }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
}

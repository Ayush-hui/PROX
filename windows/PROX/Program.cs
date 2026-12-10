using System.Runtime.InteropServices;

namespace Prox;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        bool setupExit = args.Contains("--setup-exit", StringComparer.Ordinal);
        try
        {
            var options = LauncherOptions.Parse(args);
            using var instance = new LauncherInstance(options.BackendDirectory);
            if (!instance.TryOwn())
            {
                var forwarded = instance.Forward(options.SetupExit);
                if (forwarded is not null) return forwarded.Value ? 0 : 1;
                // The first instance may have exited before its pipe accepted us.
                if (!instance.TryOwn()) return 1;
            }
            if (options.SetupExit) return 0;

            SetCurrentProcessExplicitAppUserModelID("AyushHui.PROX");
            ApplicationConfiguration.Initialize();
            var location = options.ResolveLocation(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            if (!location.Adopt) Directory.CreateDirectory(location.Directory);
            using var backend = new BackendManager(location.Directory, location.Port);
            using var window = new ProxWindow(backend, location);
            // WinForms shows a context's MainForm when its message loop starts.
            using var context = new ApplicationContext();
            window.FormClosed += (_, _) => context.ExitThread();
            instance.Listen(window);
            window.BeginInvoke(async () => await window.LaunchAsync(options.Show));
            Application.Run(context);
            return 0;
        }
        catch (Exception error)
        {
            if (!setupExit) MessageBox.Show(error.Message, "PROX", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
}

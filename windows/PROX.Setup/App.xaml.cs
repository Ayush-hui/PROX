using System.IO;
using System.Windows;

namespace PROX.Setup;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs args)
    {
        base.OnStartup(args);
        if (args.Args.Length == 0)
        {
            MainWindow = new SetupWindow();
            MainWindow.Show();
            return;
        }

        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            if (args.Args is not ["--extract-launcher", var path] || !Path.IsPathFullyQualified(path) ||
                Path.GetFileName(path) != "candidate.exe" || Path.GetFileName(Path.GetDirectoryName(path)) is not { } folder ||
                !folder.StartsWith(".prox-update-", StringComparison.Ordinal) ||
                !Guid.TryParseExact(folder[13..], "N", out _))
                throw new IOException("Invalid PROX installer extraction path.");
            await SetupInstall.ExtractAsync("Launcher", path);
            Shutdown(0);
        }
        catch (Exception) { Shutdown(1); }
    }
}

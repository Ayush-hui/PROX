using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Prox.Windows;

namespace PROX.Setup;

public partial class SetupWindow : Window
{
    private readonly InstallPaths paths;
    private readonly Mutex setupLock;
    private readonly bool ownsLock;
    private readonly StackPanel[] pages;
    private readonly string? existingInstall;
    private readonly BackendLocation? savedBackend;
    private int step;
    private bool busy;
    private bool findingBackend;
    private InstallPlan? plan;

    public SetupWindow()
    {
        InitializeComponent();
        pages = [Welcome, Location, Review, Finish];
        using var user = WindowsIdentity.GetCurrent();
        setupLock = new Mutex(false, $@"Local\PROX.Setup.{user.User!.Value}");
        try { ownsLock = setupLock.WaitOne(0); }
        catch (AbandonedMutexException) { ownsLock = true; }
        if (!ownsLock)
        {
            MessageBox.Show("A PROX Setup window is already open.", "PROX Setup", MessageBoxButton.OK);
            Loaded += (_, _) => Close();
        }

        paths = new InstallPaths();
        try
        {
            existingInstall = paths.ReadInstallDirectory();
            savedBackend = paths.ReadBackend();
            AppFolder.Text = existingInstall ?? paths.DefaultApp;
            InstallFolderHint.Text = existingInstall is null ? "Recommended for your Windows account."
                : "Setup uses your existing program folder so pinned shortcuts keep working.";
            BrowseAppButton.Visibility = existingInstall is null ? Visibility.Visible : Visibility.Collapsed;
            Terms.Text = SetupInstall.ReadText("License") + "\n\nDM Sans font\n\n" + SetupInstall.ReadText("FontLicense") +
                "\n\nYamlDotNet\n\n" + SetupInstall.ReadText("YamlLicense");
            DesktopShortcut.IsChecked = Shortcut.PointsTo(paths.DesktopLink, Path.Combine(AppFolder.Text, "PROX.exe"));
            UseExisting.Visibility = savedBackend is null && existingInstall is null
                ? Visibility.Visible : Visibility.Collapsed;
            Port.Text = InstallPaths.DefaultPort.ToString(CultureInfo.InvariantCulture);
            ShowStep(0);
            RefreshDataLocation();
        }
        catch (Exception error)
        {
            ShowError(error);
            AcceptTerms.IsEnabled = false;
        }
    }

    private void ShowStep(int next)
    {
        step = next;
        for (int index = 0; index < pages.Length; index++)
            pages[index].Visibility = index == step ? Visibility.Visible : Visibility.Collapsed;
        StepLabel.Text = $"{step + 1} of {pages.Length}";
        NextButton.Content = step switch { 2 => "Install", 3 => "Finish", _ => "Next" };
        BackButton.Visibility = step is 1 or 2 ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.Visibility = step < 3 ? Visibility.Visible : Visibility.Collapsed;
        ErrorText.Visibility = Visibility.Collapsed;
        Body.ScrollToTop();
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        if (NextButton is null) return;
        NextButton.IsEnabled = !busy && (step != 0 || AcceptTerms.IsChecked == true) &&
            (step != 1 || UseExisting.IsChecked != true || !findingBackend || BackendFolder.Text.Length > 0);
        BackButton.IsEnabled = !busy;
        CancelButton.IsEnabled = !busy;
    }

    private void OnTermsChanged(object sender, RoutedEventArgs args) => UpdateButtons();

    private async void OnDataChoice(object sender, RoutedEventArgs args)
    {
        ExistingFields.Visibility = UseExisting.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        RefreshDataLocation();
        if (UseExisting.IsChecked != true || findingBackend || BackendFolder.Text.Length != 0)
        {
            UpdateButtons();
            return;
        }

        findingBackend = true;
        var originalPort = Port.Text;
        DiscoveryHint.Text = "Looking for CLIProxyAPI…";
        UpdateButtons();
        try
        {
            var found = await Task.Run(() => BackendDiscovery.Find(paths));
            if (UseExisting.IsChecked != true || BackendFolder.Text.Length != 0) return;
            if (found is null)
            {
                DiscoveryHint.Text = "No installation found. Browse to the folder containing cli-proxy-api.exe and config.yaml.";
                return;
            }
            BackendFolder.Text = found.BackendDirectory;
            if (Port.Text == originalPort) Port.Text = found.Port.ToString(CultureInfo.InvariantCulture);
            DiscoveryHint.Text = "Found an installation. Confirm the folder and port, or browse to choose another.";
        }
        catch (Exception)
        {
            DiscoveryHint.Text = "Automatic detection was unavailable. Browse to choose your CLIProxyAPI folder.";
        }
        finally
        {
            findingBackend = false;
            UpdateButtons();
            if (ExistingFields.IsVisible) ExistingFields.BringIntoView();
        }
    }

    private void RefreshDataLocation()
    {
        var root = savedBackend?.BackendDirectory ?? paths.DefaultBackend;
        bool useExisting = UseExisting.IsChecked == true;
        DataLocation.Text = useExisting ? "Choose your existing CLIProxyAPI folder below." : root;
        AccountLocation.Text = DescribeAccounts(root, useExisting);
    }

    private static string DescribeAccounts(string backendFolder, bool useExisting) =>
        useExisting || File.Exists(Path.Combine(backendFolder, "config.yaml"))
            ? "The directory set by oauth.auth-dir in your existing config.yaml."
            : Path.Combine(backendFolder, "accounts");

    private void BrowseApp(object sender, RoutedEventArgs args)
    {
        if (BrowseFolder("Choose the PROX program folder", AppFolder.Text) is { } folder)
        {
            AppFolder.Text = folder;
            DesktopShortcut.IsChecked = Shortcut.PointsTo(paths.DesktopLink, Path.Combine(folder, "PROX.exe"));
        }
    }

    private void BrowseBackend(object sender, RoutedEventArgs args)
    {
        var initial = BackendFolder.Text.Length > 0 ? BackendFolder.Text
            : Path.Combine(paths.LocalData, "CLIProxyAPI");
        if (BrowseFolder("Choose your CLIProxyAPI folder", initial) is { } folder)
        {
            BackendFolder.Text = folder;
            if (BackendDiscovery.ReadPort(folder) is { } port) Port.Text = port.ToString(CultureInfo.InvariantCulture);
            DiscoveryHint.Text = "Confirm the folder and local port before continuing.";
            UpdateButtons();
        }
    }

    private string? BrowseFolder(string title, string initial)
    {
        var dialog = new OpenFolderDialog
        {
            Title = title,
            InitialDirectory = Directory.Exists(initial) ? initial : paths.LocalData,
        };
        return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
    }

    private async void Next(object sender, RoutedEventArgs args)
    {
        if (busy || !ownsLock) return;
        ErrorText.Visibility = Visibility.Collapsed;
        try
        {
            switch (step)
            {
                case 0:
                    if (AcceptTerms.IsChecked == true) ShowStep(1);
                    break;
                case 1:
                    plan = CreatePlan();
                    ReviewAppFolder.Text = plan.AppDirectory;
                    ReviewDataLocation.Text = $"{plan.BackendDirectory} · port {plan.Port}";
                    ReviewAccountLocation.Text = DescribeAccounts(plan.BackendDirectory, plan.NewBackend is not null);
                    RestartNotice.Visibility = existingInstall is not null ? Visibility.Visible : Visibility.Collapsed;
                    ShowStep(2);
                    break;
                case 2:
                    busy = true;
                    UpdateButtons();
                    Installing.Visibility = Visibility.Visible;
                    await SetupInstall.InstallAsync(paths, plan!);
                    ShowStep(3);
                    break;
                case 3:
                    if (DesktopShortcut.IsChecked == true)
                        Shortcut.Create(paths.DesktopLink, plan!.Executable, SetupInstall.PublishIcon(plan.Executable));
                    if (LaunchNow.IsChecked == true)
                        Process.Start(new ProcessStartInfo(plan!.Executable, "--show") { WorkingDirectory = plan.AppDirectory });
                    Close();
                    break;
            }
        }
        catch (Exception error) { ShowError(error); }
        finally
        {
            busy = false;
            Installing.Visibility = Visibility.Collapsed;
            UpdateButtons();
        }
    }

    private InstallPlan CreatePlan()
    {
        BackendLocation? selected = null;
        if (UseExisting.IsChecked == true)
        {
            if (!int.TryParse(Port.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var port) ||
                port is < 1 or > 65535)
                throw new IOException("Enter the existing server's port, from 1 to 65535.");
            if (!BackendDiscovery.ContainsInstallation(BackendFolder.Text))
                throw new IOException("Choose a CLIProxyAPI folder containing cli-proxy-api.exe and config.yaml.");
            selected = new BackendLocation(BackendFolder.Text, port);
        }
        return paths.Plan(AppFolder.Text, existingInstall, savedBackend, selected);
    }

    private void Back(object sender, RoutedEventArgs args) => ShowStep(step - 1);
    private void Cancel(object sender, RoutedEventArgs args) => Close();

    private void ShowError(Exception error)
    {
        ErrorText.Text = error.Message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void OnClosing(object? sender, CancelEventArgs args)
    {
        if (busy) { args.Cancel = true; return; }
        if (ownsLock) setupLock.ReleaseMutex();
        setupLock.Dispose();
    }
}

using System.Diagnostics;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Prox;

internal sealed class ProxWindow : Form
{
    private const string Channel = "prox-backend";
    private const int WmSettingChange = 0x001A;
    private const int WmPowerBroadcast = 0x0218;
    private const int PowerResumeAutomatic = 0x0012;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly WebView2 view = new() { Dock = DockStyle.Fill, AllowExternalDrop = false, Visible = false };
    private readonly StartupIndicator loading = new() { Dock = DockStyle.Fill };
    private readonly Label dashboardError = new()
    {
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleCenter,
        Text = "The PROX dashboard could not open.\nReopen it from the PROX tray icon to retry.",
        Visible = false,
    };
    private readonly BackendManager backend;
    private readonly LauncherLocation location;
    private readonly UpdateChecks checks;
    private readonly AppUpdate appUpdate;
    private readonly AppUpdateLaunch? updateLaunch;
    private readonly Uri page;
    private readonly Icon applicationIcon = LoadApplicationIcon();
    private readonly NotifyIcon tray;
    private readonly ContextMenuStrip trayMenu = new();
    private readonly ToolStripMenuItem proxyCommand = new("Quit Proxy");
    private readonly System.Windows.Forms.Timer statusTimer = new() { Interval = 1000 };
    private readonly System.Windows.Forms.Timer updateTimer = new() { Interval = 60_000 };
    private bool launching = true;
    private bool prompting;
    private bool shuttingDown;
    private bool initializingView;
    private bool dashboardReady;
    private bool VerifyingUpdate => updateLaunch is { Trial: true } &&
        !File.Exists(Path.Combine(updateLaunch.Stage, "result.done")) &&
        File.Exists(Path.Combine(Path.GetDirectoryName(Environment.ProcessPath!)!, Prox.Windows.UpdateFiles.PendingName));

    internal ProxWindow(BackendManager backend, LauncherLocation location, UpdateChecks checks, AppUpdate appUpdate,
        AppUpdateLaunch? updateLaunch)
    {
        this.backend = backend;
        this.location = location;
        this.checks = checks;
        this.appUpdate = appUpdate;
        this.updateLaunch = updateLaunch;
        page = new Uri(backend.Origin, "management.html");
        Text = "PROX";
        Icon = applicationIcon;
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(410, 470);
        ClientSize = new Size(1250, 820);
        Controls.Add(view);
        Controls.Add(loading);
        Controls.Add(dashboardError);

        var open = new ToolStripMenuItem("Open Dashboard");
        open.Click += (_, _) => ShowDashboard();
        proxyCommand.Click += async (_, _) =>
        {
            if (backend.Status.Running) await QuitProxyAsync(fromTray: true);
            else await StartProxyAsync();
        };
        trayMenu.Items.AddRange([open, proxyCommand]);
        trayMenu.Opening += (_, _) => UpdateTray();
        tray = new NotifyIcon
        {
            ContextMenuStrip = trayMenu, Icon = applicationIcon,
            Text = "PROX", Visible = true,
        };
        tray.MouseDoubleClick += (_, args) => { if (args.Button == MouseButtons.Left) ShowDashboard(); };
        tray.BalloonTipClicked += (_, _) => ShowDashboard();
        statusTimer.Tick += (_, _) => UpdateTray();
        statusTimer.Start();
        updateTimer.Tick += (_, _) => _ = checks.CheckDueAsync();
        UpdateTray();
    }

    public async Task LaunchAsync(bool show)
    {
        if (show || !backend.Status.SetupComplete) ShowDashboard();
        _ = checks.CheckDueAsync();
        updateTimer.Start();
        try
        {
            if (updateLaunch?.Plan.WasRunning != false) await StartProxyAsync(notify: true);
            else await backend.QuitProxyAsync();
            if (updateLaunch?.Trial == true && updateLaunch.Plan.WasRunning && !backend.Status.Available)
                File.WriteAllText(Path.Combine(updateLaunch.Stage, "trial.failed"), "");
        }
        finally
        {
            launching = false;
            UpdateTray();
            if (Visible) await EnsureDashboardAsync();
        }
    }

    public bool ShowDashboard()
    {
        if (shuttingDown || IsDisposed) return false;
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        if (!launching) _ = EnsureDashboardAsync();
        return true;
    }

    private async Task<BackendStatus> StartProxyAsync(bool notify = false)
    {
        if (shuttingDown || prompting || backend.IsBusy || appUpdate.IsBusy || backend.Status.Running) return backend.Status;
        string? key = null;
        if (!location.Adopt && !File.Exists(backend.Config))
        {
            prompting = true;
            UpdateTray();
            try
            {
                ShowDashboard();
                // Return to WebView2 before opening a modal native setup dialog.
                await Task.Yield();
                key = RequestManagementKey();
                if (key is null) return backend.Status;
            }
            finally
            {
                prompting = false;
                UpdateTray();
            }
        }
        var operation = backend.StartProxyAsync(location.Adopt, key);
        UpdateTray();
        var result = await operation;
        UpdateTray();
        if (notify && !Visible && result.LifecycleError is { } error)
            tray.ShowBalloonTip(5000, "PROX could not start CLIProxyAPI", error, ToolTipIcon.Error);
        return result;
    }

    private async Task<BackendStatus> QuitProxyAsync(bool fromTray = false)
    {
        if (shuttingDown || prompting || launching || backend.IsBusy || appUpdate.IsBusy || VerifyingUpdate) return backend.Status;
        var operation = backend.QuitProxyAsync();
        UpdateTray();
        var result = await operation;
        UpdateTray();
        if (result.Phase == "stopped" && !Visible) ExitLauncher();
        else if (fromTray && result.LifecycleError is { } error)
            MessageBox.Show(error, "PROX could not quit CLIProxyAPI", MessageBoxButtons.OK, MessageBoxIcon.Error);
        return result;
    }

    public async Task<bool> PrepareSetupExitAsync()
    {
        if (shuttingDown || prompting || launching || backend.IsBusy || appUpdate.IsBusy) return false;
        shuttingDown = true;
        var operation = backend.QuitProxyAsync();
        UpdateTray();
        var result = await operation;
        if (result.Phase == "stopped") return true;
        shuttingDown = false;
        UpdateTray();
        return false;
    }

    public void ExitLauncher()
    {
        shuttingDown = true;
        Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs args)
    {
        if (!shuttingDown && args.CloseReason == CloseReason.UserClosing)
        {
            if (launching || prompting || backend.IsBusy || appUpdate.IsBusy || backend.Status.Running)
            {
                args.Cancel = true;
                Hide();
            }
            else
            {
                shuttingDown = true;
            }
        }
        base.OnFormClosing(args);
    }

    protected override void WndProc(ref Message message)
    {
        base.WndProc(ref message);
        if (message.Msg == WmSettingChange && loading?.Visible == true) loading.RefreshAnimation();
        if (message.Msg == WmPowerBroadcast && message.WParam.ToInt32() == PowerResumeAutomatic && IsHandleCreated)
            BeginInvoke(() => _ = checks.CheckDueAsync());
    }

    private void UpdateTray()
    {
        var state = backend.Status;
        tray.Text = launching ? "PROX · Starting" : state.Phase switch
        {
            "starting" => "PROX · Starting",
            "stopping" => "PROX · Stopping",
            _ => state.Available ? "PROX · Running" : state.Running ? "PROX · Unavailable" : "PROX · Stopped",
        };
        bool canQuit = launching || prompting || backend.IsBusy || state.Running;
        proxyCommand.Text = canQuit ? "Quit Proxy" : "Start Proxy";
        proxyCommand.Enabled = !shuttingDown && !launching && !prompting && !backend.IsBusy && !appUpdate.IsBusy && !VerifyingUpdate;
    }

    private async Task EnsureDashboardAsync()
    {
        if (shuttingDown || dashboardReady || initializingView) return;
        initializingView = true;
        try
        {
            var profile = Path.Combine(location.Directory, ".prox-webview");
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: profile);
            if (shuttingDown || IsDisposed) return;
            await view.EnsureCoreWebView2Async(environment);
            if (shuttingDown || IsDisposed) return;
            var core = view.CoreWebView2;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.AddWebResourceRequestedFilter(backend.Origin.AbsoluteUri + "*", CoreWebView2WebResourceContext.All,
                CoreWebView2WebResourceRequestSourceKinds.All);
            core.WebResourceRequested += (sender, args) =>
            {
                if (args.ResourceContext == CoreWebView2WebResourceContext.Document && IsManagementPage(args.Request.Uri))
                {
                    var html = typeof(ProxWindow).Assembly.GetManifestResourceStream("PROX.management.html")!;
                    args.Response = environment.CreateWebResourceResponse(html, 200, "OK",
                        "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nContent-Security-Policy: frame-ancestors 'none'; base-uri 'none'");
                }
                else if (IsManagedOrigin(args.Request.Uri, out _) && !backend.CanRouteRequests)
                {
                    // Keep the embedded management page usable while protecting its credentials
                    // from a different process that binds the same loopback port.
                    args.Response = environment.CreateWebResourceResponse(null, 503, "CLIProxyAPI unavailable", "Cache-Control: no-store");
                }
            };
            core.NavigationStarting += (_, args) => args.Cancel = !IsManagementPage(args.Uri);
            core.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
                if (Uri.TryCreate(args.Uri, UriKind.Absolute, out var target) && target.Scheme is "http" or "https")
                    Process.Start(new ProcessStartInfo(target.AbsoluteUri) { UseShellExecute = true });
            };
            core.WebMessageReceived += ReceiveMessage;
            if (updateLaunch?.Trial == true) core.NavigationCompleted += ConfirmUpdateStartup;
            await core.AddScriptToExecuteOnDocumentCreatedAsync("""
                if (window.top === window && location.pathname === '/management.html') {
                  Object.defineProperty(window, '__PROX_DESKTOP__', { value: true });
                }
                """);
            if (shuttingDown || IsDisposed) return;
            dashboardReady = true;
            view.Visible = true;
            loading.Visible = false;
            dashboardError.Visible = false;
            core.Navigate(page.AbsoluteUri);
        }
        catch (Exception error)
        {
            if (shuttingDown || IsDisposed) return;
            loading.Visible = false;
            dashboardError.Visible = true;
            if (updateLaunch?.Trial == true)
            {
                File.WriteAllText(Path.Combine(updateLaunch.Stage, "trial.failed"), "");
                return;
            }
            MessageBox.Show(this, error.Message, "PROX could not open the dashboard", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            initializingView = false;
        }
    }

    private async void ReceiveMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (!IsManagementPage(args.Source) || !IsManagementPage(view.CoreWebView2.Source)) return;
        try
        {
            var request = JsonSerializer.Deserialize<BridgeRequest>(args.WebMessageAsJson, Json);
            if (request is null || request.Channel != Channel || request.Id <= 0) return;
            if (shuttingDown && request.Action != "status") return;
            var operation = request.Action switch
            {
                "status" => Task.FromResult(backend.Status),
                "start" when !VerifyingUpdate => StartProxyAsync(),
                "quit" => QuitProxyAsync(),
                "complete-setup" when request.Key is { Length: > 0 and <= 1024 } key =>
                    backend.CompleteSetupAsync(key),
                "install" or "restore" when !appUpdate.IsBusy && !VerifyingUpdate && request.Key is { Length: > 0 } key =>
                    backend.ChangeAsync(request.Action, request.Version, key),
                "check-prox" => CheckReleaseAsync(prox: true),
                "check-backend" => CheckReleaseAsync(prox: false),
                "install-prox" when !backend.IsBusy && !launching && !prompting && !VerifyingUpdate => InstallProxAsync(request.Version),
                _ => null,
            };
            if (operation is null) return;
            var state = operation.IsCompleted ? await operation : backend.Status;
            var appStatus = VerifyingUpdate ? appUpdate.Status with { Phase = "restarting" } : appUpdate.Status;
            state = state with { Updates = new DesktopUpdates(checks.Prox, checks.Backend, appStatus) };
            if (!IsDisposed && (!shuttingDown || request.Action == "status") && IsManagementPage(view.CoreWebView2.Source))
                view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { channel = Channel, request.Id, state }, Json));
            await operation;
        }
        catch (JsonException) { }
    }

    private async Task<BackendStatus> CheckReleaseAsync(bool prox)
    {
        await checks.CheckAsync(prox);
        return backend.Status;
    }

    private async Task<BackendStatus> InstallProxAsync(string? version)
    {
        var running = backend.Status.Running;
        await appUpdate.InstallAsync(version, running,
            async () => (await backend.QuitProxyAsync(forUpdate: true)).Phase == "stopped",
            () => backend.StartProxyAsync(location.Adopt, null), ExitLauncher, location.Port);
        return backend.Status;
    }

    private async void ConfirmUpdateStartup(object? sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        if (updateLaunch is null || !args.IsSuccess || !IsManagementPage(view.CoreWebView2.Source)) return;
        if (updateLaunch.Plan.WasRunning && !backend.Status.Available) return;
        try
        {
            for (int attempt = 0; attempt < 30 && !IsDisposed; attempt++)
            {
                var ready = await view.CoreWebView2.ExecuteScriptAsync("Boolean(window.__PROX_DESKTOP__ && document.querySelector('#root main'))");
                if (ready == "true")
                {
                    File.WriteAllText(Path.Combine(updateLaunch.Stage, "trial.ready"), "");
                    view.CoreWebView2.NavigationCompleted -= ConfirmUpdateStartup;
                    return;
                }
                await Task.Delay(500);
            }
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or System.Runtime.InteropServices.COMException) { }
    }

    private bool IsManagementPage(string url) => IsManagedOrigin(url, out var uri) &&
        uri!.AbsolutePath == page.AbsolutePath;

    private bool IsManagedOrigin(string url, out Uri? uri) => Uri.TryCreate(url, UriKind.Absolute, out uri) &&
        uri.Scheme == page.Scheme && uri.Host == page.Host && uri.Port == page.Port && uri.UserInfo.Length == 0;

    private string? RequestManagementKey()
    {
        using var dialog = new ManagementKeyDialog(applicationIcon);
        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.Key : null;
    }

    private static Icon LoadApplicationIcon()
    {
        using var stream = typeof(ProxWindow).Assembly.GetManifestResourceStream("PROX.ShellIcon")!;
        return new Icon(stream);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            statusTimer.Dispose();
            updateTimer.Dispose();
            tray.Dispose();
            trayMenu.Dispose();
        }
        base.Dispose(disposing);
        if (disposing) applicationIcon.Dispose();
    }

    private sealed record BridgeRequest(string Channel, int Id, string Action, string? Version, string? Key);
}

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Prox;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        try
        {
            var (directory, port) = ReadOptions(args);
            var root = directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PROX", "backend");
            if (directory is null) Directory.CreateDirectory(root);
            using var backend = new BackendManager(root, port);
            var key = directory is null && !File.Exists(backend.Config) ? RequestManagementKey() : null;
            if (directory is null && !File.Exists(backend.Config) && key is null) return;
            using var window = new ProxWindow(backend, directory is not null, key, Path.Combine(root, ".prox-webview"));
            Application.Run(window);
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "PROX", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static (string? Directory, int Port) ReadOptions(string[] args)
    {
        string? directory = null;
        int port = 8317;
        for (int index = 0; index < args.Length; index += 2)
        {
            if (index + 1 == args.Length) throw Usage();
            if (args[index] == "--backend-dir") directory = Path.GetFullPath(args[index + 1]);
            else if (args[index] != "--port" || !int.TryParse(args[index + 1], NumberStyles.None,
                CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535) throw Usage();
        }
        return (directory, port);
    }

    private static ArgumentException Usage() => new("Usage: PROX.exe [--backend-dir DIRECTORY] [--port PORT]");

    private static string? RequestManagementKey()
    {
        using var dialog = new Form
        {
            Text = "Set up PROX", AutoSize = true, Padding = new Padding(16),
            FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterScreen,
            MinimizeBox = false, MaximizeBox = false,
        };
        var layout = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        var label = new Label { AutoSize = true, Text = "Choose a management key with 16–72 letters, numbers, or symbols. Use it to sign in." };
        var input = new TextBox { Width = 360, UseSystemPasswordChar = true, AccessibleName = "Management key" };
        var start = new Button { Text = "Start PROX", AutoSize = true, DialogResult = DialogResult.OK, Enabled = false };
        input.TextChanged += (_, _) => start.Enabled = input.Text.Length >= 16 &&
            Encoding.UTF8.GetByteCount(input.Text) <= 72 && input.Text == input.Text.Trim() &&
            input.Text.All(character => character is >= '!' and <= '~');
        layout.Controls.AddRange([label, input, start]);
        dialog.Controls.Add(layout);
        dialog.AcceptButton = start;
        return dialog.ShowDialog() == DialogResult.OK ? input.Text : null;
    }
}

internal sealed class ProxWindow : Form
{
    private const string Channel = "prox-backend";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly WebView2 view = new() { Dock = DockStyle.Fill, AllowExternalDrop = false, Visible = false };
    private readonly Label loading = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Text = "Starting CLIProxyAPI…" };
    private readonly BackendManager backend;
    private readonly Uri page;
    private bool closing;

    internal ProxWindow(BackendManager backend, bool adopt, string? newKey, string profile)
    {
        this.backend = backend;
        page = new Uri(backend.Origin, "management.html");
        Text = "PROX";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(410, 470);
        ClientSize = new Size(1250, 820);
        Controls.Add(view);
        Controls.Add(loading);
        Shown += async (_, _) => await InitializeAsync(adopt, newKey, profile);
        FormClosing += CloseBackend;
    }

    private async Task InitializeAsync(bool adopt, string? newKey, string profile)
    {
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: profile);
            await view.EnsureCoreWebView2Async(environment);
            var core = view.CoreWebView2;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.AddWebResourceRequestedFilter(page.AbsoluteUri + "*", CoreWebView2WebResourceContext.Document,
                CoreWebView2WebResourceRequestSourceKinds.Document);
            core.WebResourceRequested += (_, args) =>
            {
                if (!IsManagementPage(args.Request.Uri)) return;
                var html = typeof(ProxWindow).Assembly.GetManifestResourceStream("PROX.management.html")!;
                args.Response = environment.CreateWebResourceResponse(html, 200, "OK",
                    "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nContent-Security-Policy: frame-ancestors 'none'; base-uri 'none'");
            };
            core.NavigationStarting += (_, args) => args.Cancel = !IsManagementPage(args.Uri);
            core.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
                if (Uri.TryCreate(args.Uri, UriKind.Absolute, out var target) && target.Scheme is "http" or "https")
                    Process.Start(new ProcessStartInfo(target.AbsoluteUri) { UseShellExecute = true });
            };
            core.WebMessageReceived += ReceiveMessage;
            await backend.InitializeAsync(adopt, newKey);
            view.Visible = true;
            loading.Visible = false;
            core.Navigate(page.AbsoluteUri);
        }
        catch (Exception error)
        {
            MessageBox.Show(this, error.Message, "PROX could not start", MessageBoxButtons.OK, MessageBoxIcon.Error);
            closing = true;
            Close();
        }
    }

    private async void ReceiveMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (closing || !IsManagementPage(args.Source) || !IsManagementPage(view.CoreWebView2.Source)) return;
        try
        {
            var request = JsonSerializer.Deserialize<BridgeRequest>(args.WebMessageAsJson, Json);
            if (request is null || request.Channel != Channel || request.Id <= 0) return;
            var operation = request.Action switch
            {
                "status" => Task.FromResult(backend.Status),
                "install" or "restore" when request.Key is { Length: > 0 } key =>
                    backend.ChangeAsync(request.Action, request.Version, key),
                _ => null,
            };
            if (operation is null) return;
            var state = operation.IsCompleted ? await operation : backend.Status;
            if (!closing && IsManagementPage(view.CoreWebView2.Source))
                view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { channel = Channel, request.Id, state }, Json));
            await operation;
        }
        catch (JsonException) { }
    }

    private bool IsManagementPage(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.Scheme == page.Scheme && uri.Host == page.Host && uri.Port == page.Port &&
        uri.UserInfo.Length == 0 && uri.AbsolutePath == page.AbsolutePath;

    private async void CloseBackend(object? sender, FormClosingEventArgs args)
    {
        if (closing) return;
        args.Cancel = true;
        if (backend.IsBusy) return;
        closing = true;
        try { await backend.StopAsync(); }
        catch (Exception error)
        {
            MessageBox.Show(this, error.Message, "PROX", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        Close();
    }

    private sealed record BridgeRequest(string Channel, int Id, string Action, string? Version, string? Key);
}

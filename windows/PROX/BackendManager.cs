using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Prox;

internal sealed record BackendStatus(string Phase, string? Version, bool CanRestore, string? Error,
    bool Running, bool Available, string? LifecycleError, bool SetupComplete)
{
    public DesktopUpdates? Updates { get; init; }
}

internal sealed class BackendManager : IDisposable
{
    private static readonly HttpClient GitHub = new();
    private static readonly HttpClient Loopback = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
        { Timeout = TimeSpan.FromSeconds(2) };
    private static readonly TimeSpan StartupStability = TimeSpan.FromSeconds(4);

    private readonly string root;
    private readonly int port;
    private readonly string executable;
    private readonly string previous;
    private readonly string pending;
    private readonly string staging;
    private readonly string setupMarker;
    private readonly FileStream installationLock;
    private readonly WindowsBackendProcess process;
    private readonly ReleaseSource releases = new(GitHub);
    private string phase = "offline";
    private Version? version;
    private string? error;
    private string? lifecycleError;
    private bool setupComplete;
    private bool verified;

    internal BackendManager(string root, int port)
    {
        this.root = root;
        this.port = port;
        Origin = new Uri($"http://127.0.0.1:{port}/");
        executable = Path.Combine(root, "cli-proxy-api.exe");
        previous = Path.Combine(root, "cli-proxy-api.previous.exe");
        pending = Path.Combine(root, "cli-proxy-api.pending.exe");
        staging = Path.Combine(root, $".prox-stage-{Guid.NewGuid():N}");
        Config = Path.Combine(root, "config.yaml");
        setupMarker = Path.Combine(root, ".prox-launcher-setup");
        setupComplete = File.Exists(setupMarker) && File.Exists(Config);
        installationLock = File.Open(Path.Combine(root, ".prox.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try { process = new WindowsBackendProcess(); }
        catch { installationLock.Dispose(); throw; }
    }

    public Uri Origin { get; }
    public string Config { get; }
    private bool IsOperationInProgress => phase is "starting" or "stopping" or "downloading" or "restarting";
    public bool IsBusy => IsOperationInProgress || (phase == "stop-timed-out" && process.IsRunning);
    public bool CanRouteRequests => verified && phase is not ("starting" or "stopping" or "restarting") &&
        process.OwnsListener(port);

    public BackendStatus Status
    {
        get
        {
            bool running = process.IsRunning;
            bool waitingForExit = phase == "stop-timed-out";
            bool lateStop = waitingForExit && !running;
            bool busy = IsOperationInProgress || (waitingForExit && running);
            bool available = running && CanRouteRequests;
            string statusPhase = lateStop ? "stopped" : phase;
            if (!busy && !running && statusPhase != "stopped") statusPhase = "offline";
            string? statusError = lateStop ? null : lifecycleError;
            if (statusPhase == "offline" && verified) statusError ??= "CLIProxyAPI exited unexpectedly.";
            return new BackendStatus(
                statusPhase,
                version?.ToString(),
                !busy && available && File.Exists(previous) && !File.Exists(pending),
                error, running, available, statusError,
                setupComplete);
        }
    }

    public async Task<BackendStatus> StartProxyAsync(bool adopt, string? newKey)
    {
        if (IsBusy || process.IsRunning) return Status;

        error = null;
        lifecycleError = null;
        verified = false;
        phase = "starting";
        ClearStaging();
        try
        {
            if (IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(listener => listener.Port == port))
                throw new IOException($"Port {port} is already in use. Close the server using it or select another port.");
            if (File.Exists(pending)) RestorePending();
            if (adopt && (!File.Exists(executable) || !File.Exists(Config)))
                throw new IOException("The selected installation needs cli-proxy-api.exe and config.yaml.");

            Version? expected = null;
            if (!File.Exists(executable))
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                var machine = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? Machine.Arm64 : Machine.Amd64;
                var release = await releases.LatestAsync(machine, deadline.Token);
                Directory.CreateDirectory(staging);
                await releases.StageAsync(release, machine, staging, deadline.Token);
                expected = release.Version;
                File.Move(Path.Combine(staging, "cli-proxy-api.exe"), executable);
            }

            if (!File.Exists(Config)) WriteConfig(newKey ?? throw new IOException("A management key is required for setup."));
            version = await StartAsync(expected, newKey);
            if (File.Exists(pending)) File.Delete(pending);
            verified = true;
            phase = "ready";
        }
        catch (Exception failure)
        {
            lifecycleError = Describe(failure);
            try { await process.StopAsync(force: true); }
            catch (Exception stopFailure) { lifecycleError += $" {Describe(stopFailure)}"; }
            phase = "failed";
        }
        finally
        {
            ClearStaging();
        }
        return Status;
    }

    public async Task<BackendStatus> CompleteSetupAsync(string key)
    {
        if (!setupComplete && !IsBusy && CanRouteRequests)
        {
            try
            {
                if (await ReadVersionAsync(key, CancellationToken.None) != version || IsBusy || !CanRouteRequests)
                    return Status;
                File.WriteAllText(setupMarker, "");
                setupComplete = true;
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or
                HttpRequestException or InvalidOperationException or OperationCanceledException)
            {
                lifecycleError = Describe(failure);
            }
        }
        return Status;
    }

    public async Task<BackendStatus> ChangeAsync(string action, string? requested, string key)
    {
        if (IsBusy) return Status;
        bool restoring = action == "restore";
        if (version is null || !CanRouteRequests || File.Exists(pending) || (restoring && !Status.CanRestore))
            return Status with { Phase = "failed", Error = "The managed server or its recovery copy is unavailable." };

        var originalVersion = version;
        var originalStopped = false;
        error = null;
        lifecycleError = null;
        phase = restoring ? "restarting" : "downloading";
        try
        {
            if (await ReadVersionAsync(key, CancellationToken.None) != originalVersion)
                throw new InvalidOperationException("The connected CLIProxyAPI session could not be verified.");

            ClearStaging();
            Directory.CreateDirectory(staging);
            var candidate = Path.Combine(staging, "cli-proxy-api.exe");
            Version? expected = null;
            if (restoring)
            {
                File.Copy(previous, candidate);
            }
            else
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                var machine = ReleaseSource.ReadMachine(executable);
                var release = await releases.LatestAsync(machine, deadline.Token);
                if (release.Version <= originalVersion || ReleaseSource.ParseVersion(requested) != release.Version)
                    throw new InvalidOperationException("The release changed. Check for updates again.");
                expected = release.Version;
                await releases.StageAsync(release, machine, staging, deadline.Token);
            }

            if (!restoring && await ReadVersionAsync(key, CancellationToken.None) != originalVersion)
                throw new InvalidOperationException("The connected CLIProxyAPI session changed while downloading.");
            phase = "restarting";
            await process.StopAsync();
            originalStopped = true;
            verified = false;
            var saved = Path.Combine(staging, "original.exe");
            File.Copy(executable, saved);
            File.Move(saved, pending);
            File.Move(candidate, executable, overwrite: true);
            version = await StartAsync(expected, key);
            // Publishing the backup also commits the update. An interrupted swap leaves pending intact.
            File.Move(pending, previous, overwrite: true);
            verified = true;
            phase = restoring ? "restored" : "updated";
        }
        catch (Exception failure)
        {
            error = Describe(failure);
            phase = "failed";
            if (originalStopped)
            {
                phase = "restarting";
                try
                {
                    await process.StopAsync(force: true);
                    if (File.Exists(pending)) RestorePending();
                    version = await StartAsync(originalVersion, key);
                    if (File.Exists(pending)) File.Delete(pending);
                    verified = true;
                    phase = "recovered";
                }
                catch (Exception recoveryFailure)
                {
                    error = $"{error} Recovery failed. {Describe(recoveryFailure)}";
                    phase = "failed";
                }
            }
        }
        finally
        {
            ClearStaging();
        }
        return Status;
    }

    public async Task<BackendStatus> QuitProxyAsync(bool forUpdate = false)
    {
        if (IsBusy) return Status;
        lifecycleError = null;
        var previousPhase = phase;
        phase = "stopping";
        try
        {
            await process.StopAsync(gracefulTimeout: forUpdate ? null : TimeSpan.FromSeconds(30));
            verified = false;
            phase = "stopped";
        }
        catch (TimeoutException failure)
        {
            // Ctrl+C was sent. Keep tracking the same child until its process handle signals exit.
            phase = "stop-timed-out";
            lifecycleError = Describe(failure);
        }
        catch (Exception failure)
        {
            phase = previousPhase;
            lifecycleError = Describe(failure);
        }
        return Status;
    }

    private async Task<Version> StartAsync(Version? expected, string? key)
    {
        using var startup = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        process.Start(executable, Config, root);
        try
        {
            var healthy = new Stopwatch();
            while (process.IsRunning)
            {
                bool responding = false;
                try
                {
                    using var response = process.OwnsListener(port)
                        ? await Loopback.GetAsync(new Uri(Origin, "healthz"), HttpCompletionOption.ResponseHeadersRead, startup.Token)
                        : null;
                    responding = response?.StatusCode == HttpStatusCode.OK;
                }
                catch (HttpRequestException) { }
                catch (OperationCanceledException) when (!startup.IsCancellationRequested) { }
                if (responding) healthy.Start();
                else healthy.Reset();
                if (healthy.Elapsed >= StartupStability) break;
                await Task.Delay(400, startup.Token);
            }

            var runningVersion = await ReadVersionAsync(key, startup.Token);
            if (runningVersion.Major < 8 || (expected is not null && runningVersion != expected))
                throw new InvalidDataException("The running CLIProxyAPI version did not match the expected build.");
            return runningVersion;
        }
        catch (OperationCanceledException)
        {
            throw new IOException($"CLIProxyAPI did not become ready on port {port}.");
        }
    }

    private async Task<Version> ReadVersionAsync(string? key, CancellationToken cancellationToken)
    {
        if (!process.OwnsListener(port)) throw new IOException("The managed CLIProxyAPI process is not listening.");
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Origin, "v8/management/config"));
        if (key is not null)
        {
            if (key.Length is < 1 or > 1024 || key.Contains('\r') || key.Contains('\n'))
                throw new InvalidOperationException("Sign in to the managed CLIProxyAPI instance to continue.");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }
        using var response = await Loopback.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if ((!response.IsSuccessStatusCode && (key is not null || response.StatusCode != HttpStatusCode.Unauthorized)) ||
            !process.OwnsListener(port) || !response.Headers.TryGetValues("X-CPA-VERSION", out var values) ||
            ReleaseSource.ParseVersion(values.FirstOrDefault()) is not { } runningVersion)
            throw new IOException("The managed server did not return a verifiable version. Check its port and management login.");
        return runningVersion;
    }

    private void RestorePending()
    {
        Directory.CreateDirectory(staging);
        var recovery = Path.Combine(staging, "recover.exe");
        File.Copy(pending, recovery, overwrite: true);
        File.Move(recovery, executable, overwrite: true);
    }

    private void WriteConfig(string key)
    {
        Directory.CreateDirectory(staging);
        var config = Path.Combine(staging, "config.yaml");
        var clientKey = $"prox-{Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant()}";
        File.WriteAllText(config, $"""
            server:
              host: "127.0.0.1"
              port: {port}
            management:
              allow-remote: false
              secret-key: {JsonSerializer.Serialize(key)}
              disable-auto-update-panel: true
              disable-control-panel: true
            access:
              api-keys: ["{clientKey}"]
            oauth:
              auth-dir: {JsonSerializer.Serialize(Path.Combine(root, "accounts"))}
            config-version: 8
            """);
        File.Move(config, Config);
    }

    private void ClearStaging()
    {
        try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string Describe(Exception exception) => exception is OperationCanceledException
        ? "The operation timed out." : exception.Message;

    public void Dispose()
    {
        process.Dispose();
        installationLock.Dispose();
    }
}

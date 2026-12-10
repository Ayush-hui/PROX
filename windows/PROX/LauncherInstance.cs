using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Prox;

internal sealed class LauncherInstance : IDisposable
{
    private const byte Show = 1;
    private const byte SetupExit = 2;
    private const byte Accepted = 1;
    private const byte Refused = 0;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(45);
    private readonly string name;
    private readonly Mutex mutex;
    private readonly CancellationTokenSource shutdown = new();

    public LauncherInstance(string? explicitDirectory)
    {
        using var identity = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        var scope = explicitDirectory is null ? "installed" :
            Path.TrimEndingDirectorySeparator(explicitDirectory).ToUpperInvariant();
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)));
        name = $"AyushHui.PROX.{identity.User!.Value}.{process.SessionId}.{key}";
        mutex = new Mutex(false, $@"Local\{name}");
    }

    public bool TryOwn()
    {
        try { return mutex.WaitOne(0); }
        catch (AbandonedMutexException) { return true; }
    }

    public bool? Forward(bool setupExit)
    {
        try { return ForwardAsync(setupExit).GetAwaiter().GetResult(); }
        catch (IOException) { return false; }
        catch (OperationCanceledException) { return false; }
    }

    private async Task<bool?> ForwardAsync(bool setupExit)
    {
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try { await pipe.ConnectAsync((int)ConnectTimeout.TotalMilliseconds); }
        catch (TimeoutException) { return null; }

        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out int processId)) return false;
        using var server = Process.GetProcessById(processId);
        // Open a handle before asking the server to exit. A recycled PID cannot satisfy the wait.
        if (server.SafeHandle.IsInvalid) return false;
        if (!setupExit) AllowSetForegroundWindow(processId);
        using var deadline = new CancellationTokenSource(RequestTimeout);
        await pipe.WriteAsync(new byte[] { setupExit ? SetupExit : Show }, deadline.Token);
        var answer = new byte[1];
        if (await pipe.ReadAsync(answer, deadline.Token) != 1 || answer[0] != Accepted) return false;
        if (setupExit) await server.WaitForExitAsync(deadline.Token);
        return true;
    }

    public void Listen(ProxWindow window)
    {
        // Acquire the HWND on the UI thread before the first forwarding request.
        _ = window.Handle;
        _ = RunServerAsync(window, shutdown.Token);
    }

    private async Task RunServerAsync(ProxWindow window, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            bool exit = false;
            try
            {
                await using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                using var readDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                readDeadline.CancelAfter(ConnectTimeout);
                var request = new byte[1];
                if (await pipe.ReadAsync(request, readDeadline.Token).ConfigureAwait(false) != 1) continue;

                bool accepted = request[0] switch
                {
                    Show => await window.InvokeAsync(window.ShowDashboard, cancellationToken).ConfigureAwait(false),
                    SetupExit => await window.InvokeAsync(async _ => await window.PrepareSetupExitAsync(),
                        cancellationToken).ConfigureAwait(false),
                    _ => false,
                };
                exit = accepted && request[0] == SetupExit;
                await pipe.WriteAsync(new byte[] { accepted ? Accepted : Refused }, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException) { }
            catch (OperationCanceledException) { }
            finally
            {
                if (exit) await window.InvokeAsync(window.ExitLauncher, cancellationToken).ConfigureAwait(false);
            }
            if (exit) return;
        }
    }

    public void Dispose()
    {
        shutdown.Cancel();
        shutdown.Dispose();
        mutex.Dispose();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int processId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AllowSetForegroundWindow(int processId);
}

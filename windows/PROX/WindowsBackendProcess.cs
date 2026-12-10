using System.ComponentModel;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Prox;

internal sealed class WindowsBackendProcess : IDisposable
{
    private const uint CreateSuspended = 0x4;
    private const uint CreateNewConsole = 0x10;
    private const int UseShowWindow = 0x1;
    private const int ExtendedJobLimits = 9;
    private const uint KillOnJobClose = 0x2000;
    private const int TcpOwnerPidListener = 3;
    private const uint CtrlC = 0;
    private const uint WaitSignalled = 0;
    private const uint WaitTimedOut = 258;
    // Register a handler only on the launcher. The NULL handler's Ctrl+C-ignore
    // flag is inherited by child processes and would break the next restart.
    private static readonly ConsoleHandler IgnoreLauncherCtrlC = controlEvent => controlEvent == CtrlC;

    private readonly SafeFileHandle job = CreateJobObject(IntPtr.Zero, null);
    private SafeProcessHandle? child;
    private int childId;

    public WindowsBackendProcess()
    {
        var limits = new JobLimits();
        limits.Basic.Flags = KillOnJobClose;
        if (job.IsInvalid || !SetInformationJobObject(job, ExtendedJobLimits, ref limits, Marshal.SizeOf<JobLimits>()))
        {
            var error = new Win32Exception();
            job.Dispose();
            throw error;
        }
    }

    public bool IsRunning => child is { } process && WaitForSingleObject(process, 0) switch
    {
        WaitSignalled => false,
        WaitTimedOut => true,
        _ => throw new Win32Exception(),
    };

    public void Start(string exe, string config, string workingDirectory)
    {
        var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Flags = UseShowWindow, ShowWindow = 0 };
        var command = new StringBuilder($"\"{exe}\" -config \"{config}\"");
        // A private hidden console lets PROX send Ctrl+C to exactly this child. Assign the
        // suspended process to the job before any backend code can run.
        if (!CreateProcess(exe, command, IntPtr.Zero, IntPtr.Zero, false, CreateSuspended | CreateNewConsole,
            IntPtr.Zero, workingDirectory, ref startup, out var process))
            throw new Win32Exception();

        var handle = new SafeProcessHandle(process.Process, ownsHandle: true);
        using var thread = new SafeFileHandle(process.Thread, ownsHandle: true);
        if (!AssignProcessToJobObject(job, handle) || ResumeThread(thread) == uint.MaxValue)
        {
            var error = new Win32Exception();
            TerminateProcess(handle, 1);
            handle.Dispose();
            throw error;
        }
        // Keep the handle returned by Windows even when the child exits before Start returns.
        child?.Dispose();
        child = handle;
        childId = process.ProcessId;
    }

    public async Task StopAsync(bool force = false, TimeSpan? gracefulTimeout = null)
    {
        if (!IsRunning) return;
        if (AttachConsole((uint)childId))
        {
            try
            {
                if (SetConsoleCtrlHandler(IgnoreLauncherCtrlC, true) && GenerateConsoleCtrlEvent(CtrlC, 0))
                {
                    if (!force)
                    {
                        // The backend applies its own shutdown-timeout to active requests. Once
                        // signalled, follow the exit through so the next backend can be started.
                        if (await WaitForExitAsync(gracefulTimeout) || !IsRunning) return;
                        throw new TimeoutException("CLIProxyAPI did not exit before the shutdown deadline.");
                    }
                    if (await WaitForExitAsync(TimeSpan.FromSeconds(15))) return;
                }
            }
            finally
            {
                FreeConsole();
            }
        }
        if (!IsRunning) return;
        if (!force) throw new IOException("CLIProxyAPI did not stop. Its executable was left in place.");
        if (!TerminateProcess(child!, 1) && IsRunning) throw new Win32Exception();
        if (!await WaitForExitAsync(TimeSpan.FromSeconds(10)))
            throw new IOException("The CLIProxyAPI process did not exit.");
    }

    public bool OwnsListener(int port)
    {
        if (!IsRunning) return false;
        // The Windows IPv4 table takes precedence for 127.0.0.1. Go can also bind a
        // dual-stack wildcard socket that Windows lists only in the IPv6 table.
        var owner = FindListener(port, AddressFamily.InterNetwork) ?? FindListener(port, AddressFamily.InterNetworkV6);
        return owner == childId && IsRunning;
    }

    private static int? FindListener(int port, AddressFamily family)
    {
        bool ipv4 = family == AddressFamily.InterNetwork;
        // Layouts are MIB_TCPROW_OWNER_PID and MIB_TCP6ROW_OWNER_PID respectively.
        int rowSize = ipv4 ? 24 : 56;
        int portOffset = ipv4 ? 8 : 20;
        int pidOffset = ipv4 ? 20 : 52;
        int size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, true, family, TcpOwnerPidListener, 0);
        if (size < sizeof(int)) return null;
        var table = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(table, ref size, true, family, TcpOwnerPidListener, 0) != 0) return null;
            int count = Marshal.ReadInt32(table);
            int? wildcard = null;
            for (int index = 0; index < count; index++)
            {
                var row = IntPtr.Add(table, sizeof(int) + index * rowSize);
                var networkPort = unchecked((short)Marshal.ReadInt32(row, portOffset));
                if ((ushort)System.Net.IPAddress.NetworkToHostOrder(networkPort) != port) continue;
                var pid = Marshal.ReadInt32(row, pidOffset);
                if (ipv4 && Marshal.ReadInt32(row, 4) == 0x0100007f) return pid;
                if (ipv4 ? Marshal.ReadInt32(row, 4) == 0 :
                    Marshal.ReadInt64(row) == 0 && Marshal.ReadInt64(row, 8) == 0) wildcard = pid;
            }
            return wildcard;
        }
        finally
        {
            Marshal.FreeHGlobal(table);
        }
    }

    private Task<bool> WaitForExitAsync(TimeSpan? timeout = null)
    {
        var handle = child!;
        var milliseconds = timeout is { } limit ? (uint)limit.TotalMilliseconds : uint.MaxValue;
        return Task.Run(() => WaitForSingleObject(handle, milliseconds) switch
        {
            WaitSignalled => true,
            WaitTimedOut => false,
            _ => throw new Win32Exception(),
        });
    }

    public void Dispose()
    {
        job.Dispose();
        child?.Dispose();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public IntPtr Reserved, Desktop, Title;
        public int X, Y, XSize, YSize, XChars, YChars, Fill, Flags;
        public short ShowWindow, ReservedSize;
        public IntPtr ReservedPointer, StdIn, StdOut, StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobLimits
    {
        public BasicLimits Basic;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int type, ref JobLimits limits, int size);

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string application, StringBuilder command, IntPtr processAttributes,
        IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string workingDirectory,
        ref StartupInfo startup, out ProcessInfo process);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);

    [DllImport("kernel32", SetLastError = true)]
    private static extern uint ResumeThread(SafeFileHandle thread);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool TerminateProcess(SafeProcessHandle process, uint exitCode);

    [DllImport("kernel32", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool AttachConsole(uint processId);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool SetConsoleCtrlHandler(ConsoleHandler handler, bool add);

    private delegate bool ConsoleHandler(uint controlEvent);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool GenerateConsoleCtrlEvent(uint controlEvent, uint group);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool FreeConsole();

    [DllImport("iphlpapi")]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, AddressFamily family, int kind, uint reserved);
}

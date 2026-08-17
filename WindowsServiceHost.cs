using System.ComponentModel;
using System.Runtime.InteropServices;

namespace CspWebConfigService;

// Minimal Win32 service host. This avoids the Windows Services NuGet package
// while retaining normal Service Control Manager start/stop behaviour.
internal static class WindowsServiceHost
{
    private const uint ServiceWin32OwnProcess = 0x00000010;
    private const uint ServiceStartPending = 0x00000002;
    private const uint ServiceStopPending = 0x00000003;
    private const uint ServiceRunning = 0x00000004;
    private const uint ServiceStopped = 0x00000001;
    private const uint ServiceAcceptStop = 0x00000001;
    private const uint ServiceAcceptShutdown = 0x00000004;
    private const uint ServiceControlStop = 0x00000001;
    private const uint ServiceControlShutdown = 0x00000005;

    private static string _serviceName = string.Empty;
    private static Func<CancellationToken, Task>? _runAsync;
    private static CancellationTokenSource? _cancellation;
    private static IntPtr _statusHandle;
    private static ServiceMainFunction? _serviceMain;
    private static HandlerExFunction? _controlHandler;

    public static void Run(string serviceName, Func<CancellationToken, Task> runAsync)
    {
        _serviceName = serviceName;
        _runAsync = runAsync;
        _serviceMain = ServiceMain;

        var table = new[]
        {
            new ServiceTableEntry { ServiceName = serviceName, ServiceMain = _serviceMain },
            new ServiceTableEntry()
        };

        if (!StartServiceCtrlDispatcher(table))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not connect to the Windows Service Control Manager.");
    }

    private static void ServiceMain(uint argumentCount, IntPtr argumentValues)
    {
        _controlHandler = HandleControl;
        _statusHandle = RegisterServiceCtrlHandlerEx(_serviceName, _controlHandler, IntPtr.Zero);
        if (_statusHandle == IntPtr.Zero)
            return;

        try
        {
            ReportStatus(ServiceStartPending, 0, 5000);
            _cancellation = new CancellationTokenSource();
            ReportStatus(ServiceRunning, ServiceAcceptStop | ServiceAcceptShutdown, 0);
            _runAsync!(_cancellation.Token).GetAwaiter().GetResult();
            ReportStatus(ServiceStopped, 0, 0);
        }
        catch
        {
            ReportStatus(ServiceStopped, 0, 0, 1);
        }
        finally
        {
            _cancellation?.Dispose();
            _cancellation = null;
        }
    }

    private static uint HandleControl(uint control, uint eventType, IntPtr eventData, IntPtr context)
    {
        if (control is ServiceControlStop or ServiceControlShutdown)
        {
            ReportStatus(ServiceStopPending, 0, 10000);
            _cancellation?.Cancel();
        }

        return 0;
    }

    private static void ReportStatus(uint state, uint controlsAccepted, uint waitHint, uint win32ExitCode = 0)
    {
        if (_statusHandle == IntPtr.Zero)
            return;

        var status = new ServiceStatus
        {
            ServiceType = ServiceWin32OwnProcess,
            CurrentState = state,
            ControlsAccepted = controlsAccepted,
            Win32ExitCode = win32ExitCode,
            WaitHint = waitHint
        };
        SetServiceStatus(_statusHandle, ref status);
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void ServiceMainFunction(uint argumentCount, IntPtr argumentValues);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint HandlerExFunction(uint control, uint eventType, IntPtr eventData, IntPtr context);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ServiceTableEntry
    {
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? ServiceName;
        [MarshalAs(UnmanagedType.FunctionPtr)]
        public ServiceMainFunction? ServiceMain;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool StartServiceCtrlDispatcher([In] ServiceTableEntry[] serviceTable);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr RegisterServiceCtrlHandlerEx(
        string serviceName,
        HandlerExFunction handler,
        IntPtr context);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetServiceStatus(IntPtr serviceStatusHandle, ref ServiceStatus status);
}

using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Microsoft.Win32;
using System.Runtime.Versioning;

namespace AIKeepAwake;

// Windows에 이 프로세스의 시스템 절전 방지 요청만 등록한다.
// 디스플레이와 전원 구성표, 다른 앱의 요청은 수정하지 않는다.
[SupportedOSPlatform("windows")]
internal sealed class WindowsSleepRequest : SleepRequest
{
    private const uint SimpleString = 1;
    private const int SystemRequired = 1;
    private SafeFileHandle? handle;
    public override bool Active => handle is not null;
    public WindowsSleepRequest() => SystemEvents.PowerModeChanged += PowerChanged;

    private void PowerChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) OnResumed();
    }

    public override void Set(bool needed)
    {
        if (!needed) { Release(); return; }
        if (Active) return;

        var reason = new ReasonContext
        {
            Flags = SimpleString,
            Reason = "AI Keep Awake · Local AI task in progress"
        };
        var request = PowerCreateRequest(ref reason);
        if (request.IsInvalid || !PowerSetRequest(request, SystemRequired))
        {
            ErrorCode = Marshal.GetLastWin32Error();
            request.Dispose();
            return;
        }
        handle = request;
        ErrorCode = null;
    }

    private void Release()
    {
        ErrorCode = null;
        if (handle is not { } request) return;
        handle = null;
        // 명시적인 해제가 실패해도 핸들을 닫아 요청을 남기지 않는다.
        using (request)
            if (!PowerClearRequest(request, SystemRequired))
                ErrorCode = Marshal.GetLastWin32Error();
    }

    public override void Dispose()
    {
        SystemEvents.PowerModeChanged -= PowerChanged;
        Release();
    }

    // REASON_CONTEXT의 공용체는 64비트에서 최대 24바이트다.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Size = 32)]
    private struct ReasonContext
    {
        public uint Version;
        public uint Flags;
        [MarshalAs(UnmanagedType.LPWStr)] public string Reason;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle PowerCreateRequest(ref ReasonContext reason);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PowerSetRequest(SafeFileHandle request, int requestType);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PowerClearRequest(SafeFileHandle request, int requestType);

    private static readonly Guid SleepGroup = new("238c9fa8-0aad-41ed-83f4-97be242c8f20");
    private static readonly Guid Standby = new("29f6c1db-86da-48c5-9fdb-f2b67b1f44da");
    private static readonly Guid Hibernate = new("9d7815a6-7ee4-497e-8888-515a05f02364");
    private const int SystemExecutionState = 16;
    private const uint SystemRequiredFlag = 1;

    public override PowerState Read()
    {
        bool? plugged = GetSystemPowerStatus(out var status) ? status.Line switch
        {
            0 => false, 1 => true, _ => null
        } : null;
        bool? required = CallNtPowerInformation(SystemExecutionState, 0, 0, out uint flags, sizeof(uint)) == 0
            ? (flags & SystemRequiredFlag) != 0 : null;
        if (!plugged.HasValue || PowerGetActiveScheme(0, out var plan) != 0 || plan == 0)
            return new(plugged, null, null, required);
        try
        {
            return new(plugged, ReadSeconds(plan, plugged.Value, Standby),
                ReadSeconds(plan, plugged.Value, Hibernate), required);
        }
        finally { LocalFree(plan); }
    }

    private static uint? ReadSeconds(nint plan, bool ac, Guid key)
    {
        uint result = ac ? PowerReadACValueIndex(0, plan, in SleepGroup, in key, out var seconds)
                         : PowerReadDCValueIndex(0, plan, in SleepGroup, in key, out seconds);
        return result == 0 ? seconds : null;
    }

    [StructLayout(LayoutKind.Sequential, Size = 12)]
    private struct SystemPowerStatus { public byte Line; }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);
    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint memory);
    [DllImport("powrprof.dll")]
    private static extern int CallNtPowerInformation(int level, nint input, uint inputSize, out uint state, uint size);
    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(nint root, out nint activeScheme);
    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACValueIndex(nint root, nint plan, in Guid group, in Guid key, out uint value);
    [DllImport("powrprof.dll")]
    private static extern uint PowerReadDCValueIndex(nint root, nint plan, in Guid group, in Guid key, out uint value);
}

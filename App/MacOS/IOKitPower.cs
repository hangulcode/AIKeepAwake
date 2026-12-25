using System.Runtime.InteropServices;

namespace AIKeepAwake;

internal sealed class IOKitPower : IMacPower
{
    private const string IOKit = "/System/Library/Frameworks/IOKit.framework/IOKit";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string IdleSystem = "PreventUserIdleSystemSleep";
    private const uint LevelOn = 255;
    private const uint MinutesToDim = 1, MinutesToSleep = 3;

    public int Create(out uint assertion)
    {
        // 사용자에 의한 잠자기와 디스플레이 꺼짐을 방해하지 않는 요청만 만든다.
        using var type = new CFString(IdleSystem);
        using var reason = new CFString("AI Keep Awake · Local AI task in progress");
        return IOPMAssertionCreateWithName(type.Handle, LevelOn, reason.Handle, out assertion);
    }

    public int Release(uint assertion) => IOPMAssertionRelease(assertion);

    public PowerState Read()
    {
        bool? plugged = ReadSource();
        bool? required = ReadAssertions(plugged);
        uint root = IOPMFindPowerManagement(0);
        if (root == 0) return new(plugged, null, null, required);
        try
        {
            return new(plugged, ReadSeconds(root, MinutesToSleep), ReadSeconds(root, MinutesToDim), required);
        }
        finally { IOServiceClose(root); }
    }

    private static uint? ReadSeconds(uint root, uint key) =>
        IOPMGetAggressiveness(root, key, out nuint minutes) == 0 && minutes <= uint.MaxValue / 60
            ? (uint)minutes * 60 : null;

    private static bool? ReadSource()
    {
        nint info = IOPSCopyPowerSourcesInfo();
        if (info == 0) return null;
        try
        {
            // Get 계열의 반환값은 원본이 소유한다.
            nint source = IOPSGetProvidingPowerSourceType(info);
            if (source == 0) return null;
            using var ac = new CFString("AC Power");
            using var battery = new CFString("Battery Power");
            if (CFEqual(source, ac.Handle) != 0) return true;
            if (CFEqual(source, battery.Handle) != 0) return false;
            return null;
        }
        finally { CFRelease(info); }
    }

    private static bool? ReadAssertions(bool? plugged)
    {
        if (IOPMCopyAssertionsStatus(out nint status) != 0 || status == 0) return null;
        try
        {
            bool? Level(string name)
            {
                using var key = new CFString(name);
                nint value = CFDictionaryGetValue(status, key.Handle);
                const int signed32 = 3;
                if (value == 0 || CFNumberGetValue(value, signed32, out int level) == 0) return null;
                return level != 0;
            }
            return IsBlocked(Level(IdleSystem), Level("PreventUserIdleDisplaySleep"),
                Level("PreventSystemSleep"), plugged);
        }
        finally { CFRelease(status); }
    }

    // 화면을 계속 켜 두는 요청도 유휴 절전을 막는다. PreventSystemSleep은 AC 전원에서만 유효하다.
    internal static bool? IsBlocked(bool? idle, bool? display, bool? system, bool? plugged)
    {
        if (idle == true || display == true || (system == true && plugged == true)) return true;
        if (system == true && plugged == null) return null;
        return idle;
    }

    private sealed class CFString(string text) : IDisposable
    {
        private const uint Utf8 = 0x08000100;
        public nint Handle { get; } = CFStringCreateWithCString(0, text, Utf8);
        public void Dispose()
        {
            if (Handle != 0) CFRelease(Handle);
        }
    }

    [DllImport(IOKit)]
    private static extern int IOPMAssertionCreateWithName(nint type, uint level, nint name, out uint assertion);
    [DllImport(IOKit)]
    private static extern int IOPMAssertionRelease(uint assertion);
    [DllImport(IOKit)]
    private static extern int IOPMCopyAssertionsStatus(out nint assertions);
    [DllImport(IOKit)]
    private static extern nint IOPSCopyPowerSourcesInfo();
    [DllImport(IOKit)]
    private static extern nint IOPSGetProvidingPowerSourceType(nint info);
    [DllImport(IOKit)]
    private static extern uint IOPMFindPowerManagement(uint port);
    [DllImport(IOKit)]
    private static extern int IOPMGetAggressiveness(uint connection, nuint type, out nuint minutes);
    [DllImport(IOKit)]
    private static extern int IOServiceClose(uint connection);
    [DllImport(CoreFoundation)]
    private static extern nint CFStringCreateWithCString(nint allocator, [MarshalAs(UnmanagedType.LPUTF8Str)] string text, uint encoding);
    [DllImport(CoreFoundation)]
    private static extern nint CFDictionaryGetValue(nint dictionary, nint key);
    [DllImport(CoreFoundation)]
    private static extern byte CFNumberGetValue(nint number, nint type, out int value);
    [DllImport(CoreFoundation)]
    private static extern byte CFEqual(nint a, nint b);
    [DllImport(CoreFoundation)]
    private static extern void CFRelease(nint value);
}

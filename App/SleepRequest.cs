namespace AIKeepAwake;

// 요청 소유권과 운영체제가 보고하는 전체 요청 상태를 따로 관리한다.
internal abstract class SleepRequest : IDisposable
{
    public static SleepRequest Create()
    {
        if (OperatingSystem.IsWindows()) return new WindowsSleepRequest();
        if (OperatingSystem.IsMacOS()) return new MacSleepRequest(new IOKitPower());
        throw new PlatformNotSupportedException("AI Keep Awake requires Windows or macOS.");
    }

    public abstract bool Active { get; }
    public int? ErrorCode { get; protected set; }
    public abstract PowerState Read();
    public abstract void Set(bool needed);
    public abstract void Dispose();
    public event Action? Resumed;
    protected void OnResumed() => Resumed?.Invoke();
}

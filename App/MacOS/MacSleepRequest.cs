namespace AIKeepAwake;

internal interface IMacPower
{
    int Create(out uint assertion);
    int Release(uint assertion);
    PowerState Read();
}

internal sealed class MacSleepRequest(IMacPower power) : SleepRequest
{
    private uint? assertion;
    public override bool Active => assertion.HasValue;
    public override PowerState Read() => power.Read();

    public override void Set(bool needed)
    {
        ErrorCode = null;
        if (needed == Active) return;

        if (needed)
        {
            int result = power.Create(out uint id);
            if (result == 0) assertion = id;
            else ErrorCode = result;
        }
        else if (assertion is uint id)
        {
            // 해제 실패 시 기존 ID로 재시도한다. 이미 사라진 요청은 다시 해제하지 않는다.
            const int notFound = unchecked((int)0xe00002f0);
            int result = power.Release(id);
            if (result is 0 or notFound) assertion = null;
            else ErrorCode = result;
        }
    }

    public override void Dispose() => Set(false);
}

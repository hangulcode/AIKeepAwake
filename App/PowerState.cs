namespace AIKeepAwake;

// 시스템의 시간 설정과 프로그램들이 등록한 절전 방지 요청은 서로 별개다.
internal readonly record struct PowerState(bool? PluggedIn, uint? SleepSeconds, uint? SecondarySeconds, bool? Required)
{
    public string Source => PluggedIn switch { true => "Plugged in", false => "On battery", _ => "Unknown power source" };

    public static string Duration(uint? seconds) => seconds switch
    {
        null => "Unknown",
        0 => "Never",
        uint n when n % 60 == 0 => $"{n / 60} min",
        uint n when n < 60 => $"{n} sec",
        uint n => $"{n / 60} min {n % 60} sec"
    };

    public string Request => Required switch { true => "Yes", false => "No", _ => "Unknown" };
}

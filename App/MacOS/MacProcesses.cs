using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace AIKeepAwake;

internal static class MacProcesses
{
    private const string LibProc = "/usr/lib/libproc.dylib";
    private const uint UidOnly = 4;
    private const int PidBsdInfo = 3;
    private const uint Zombie = 5;
    private const int InfoSize = 136;

    public static DateTime? OldestCodex()
    {
        // 터미널과 Dock에서 실행한 프로세스의 세션 ID는 다를 수 있어 현재 사용자로 제한한다.
        uint uid = geteuid();
        int bytes = proc_listpids(UidOnly, uid, null, 0);
        if (bytes <= 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        int[] pids = new int[bytes / sizeof(int) + 32];
        bytes = proc_listpids(UidOnly, uid, pids, pids.Length * sizeof(int));
        if (bytes <= 0) throw new Win32Exception(Marshal.GetLastPInvokeError());

        DateTime? oldest = null;
        foreach (int pid in pids.AsSpan(0, bytes / sizeof(int)))
        {
            if (!TryRead(pid, uid, out var info) || !IsCodex(info.Name)) continue;
            var started = info.Start.UtcDateTime;
            if (oldest is null || started < oldest) oldest = started;
        }
        return oldest;
    }

    internal static bool IsCodex(string name) =>
        name.Equals("codex", StringComparison.OrdinalIgnoreCase) ||
        name is "codex-aarch64-apple-darwin" or "codex-x86_64-apple-darwin";

    public static bool ClaudeAlive(int pid, string? identity) =>
        TryRead(pid, geteuid(), out var info) && MatchesClaude(info.Name, info.Start, identity);

    internal static bool MatchesClaude(string name, DateTimeOffset started, string? identity)
    {
        if (identity is null or "0")
            return name.Equals("claude", StringComparison.OrdinalIgnoreCase);

        // ps의 lstart는 한 자리 날짜 앞의 공백 수가 다르고 초까지만 기록한다.
        if (DateTime.TryParseExact(identity, "ddd MMM d HH:mm:ss yyyy", CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces, out var local))
            return local.Ticks / TimeSpan.TicksPerSecond == started.LocalDateTime.Ticks / TimeSpan.TicksPerSecond;

        if (long.TryParse(identity, NumberStyles.None, CultureInfo.InvariantCulture, out long value))
        {
            return identity.Length switch
            {
                10 => started.ToUnixTimeSeconds() == value,
                13 => started.ToUnixTimeMilliseconds() == value,
                16 => (started.UtcTicks - DateTime.UnixEpoch.Ticks) / 10 == value,
                _ => throw new FormatException()
            };
        }
        throw new FormatException();
    }

    private static bool TryRead(int pid, uint uid, out BsdInfo info) =>
        proc_pidinfo(pid, PidBsdInfo, 0, out info, InfoSize) == InfoSize &&
        info.Pid == pid && info.Uid == uid && info.Status != Zombie && info.Seconds > 0;

    // Darwin sys/proc_info.h의 proc_bsdinfo 중 두 64비트 아키텍처에서 공통으로 읽는 필드다.
    [InlineArray(16)] private struct Command { private byte first; }
    [InlineArray(32)] private struct ProcessName { private byte first; }

    [StructLayout(LayoutKind.Explicit, Size = InfoSize)]
    private struct BsdInfo
    {
        [FieldOffset(4)] public uint Status;
        [FieldOffset(12)] public int Pid;
        [FieldOffset(20)] public uint Uid;
        [FieldOffset(48)] private Command command;
        [FieldOffset(64)] private ProcessName name;
        [FieldOffset(120)] public long Seconds;
        [FieldOffset(128)] public long Microseconds;

        public DateTimeOffset Start => DateTimeOffset.FromUnixTimeSeconds(Seconds).AddTicks(Microseconds * 10);
        public string Name => name[0] != 0 ? Decode(name) : Decode(command);
        private static string Decode(ReadOnlySpan<byte> bytes) => Encoding.UTF8.GetString(bytes.TrimEnd((byte)0));
    }

    [DllImport("/usr/lib/libSystem.B.dylib")]
    private static extern uint geteuid();
    [DllImport(LibProc, SetLastError = true)]
    private static extern int proc_listpids(uint type, uint uid, [Out] int[]? pids, int size);
    [DllImport(LibProc, SetLastError = true)]
    private static extern int proc_pidinfo(int pid, int flavor, ulong arg, out BsdInfo buffer, int size);
}

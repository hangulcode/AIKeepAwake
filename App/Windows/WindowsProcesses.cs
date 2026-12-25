using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace AIKeepAwake;

internal static class WindowsProcesses
{
    // 프로세스 존재 여부는 종료 후 남은 파일을 거르는 용도로만 쓴다.
    public static DateTime? OldestCodex()
    {
        DateTime? start = null;
        using var self = Process.GetCurrentProcess();
        int session = self.SessionId;
        foreach (var name in new[] { "codex", "codex-x86_64-pc-windows-msvc", "codex-aarch64-pc-windows-msvc" })
        foreach (var process in Process.GetProcessesByName(name))
        {
            using (process)
            {
                try
                {
                    if (process.SessionId != session || process.HasExited) continue;
                    var date = process.StartTime.ToUniversalTime();
                    if (start is null || date < start) start = date;
                }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException) { }
            }
        }
        return start;
    }

    public static bool ClaudeAlive(int pid, string? identity)
    {
        long started = 0;
        if (identity != null && !long.TryParse(identity, NumberStyles.None, CultureInfo.InvariantCulture, out started))
            throw new FormatException();
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited && (started > 0
                ? process.StartTime.ToFileTimeUtc() == started
                : process.ProcessName.Equals("claude", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception) { return false; }
    }
}

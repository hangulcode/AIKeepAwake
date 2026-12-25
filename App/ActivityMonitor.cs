using System.ComponentModel;
using System.IO;
using System.Text.Json;

namespace AIKeepAwake;

internal readonly record struct ProviderState(int Working, int Waiting, int Unknown)
{
    public ProviderState With(Activity activity) => activity switch
    {
        Activity.Working => this with { Working = Working + 1 },
        Activity.Waiting => this with { Waiting = Waiting + 1 },
        Activity.Unknown => this with { Unknown = Unknown + 1 },
        _ => this
    };
}

internal readonly record struct Snapshot(ProviderState Codex, ProviderState Claude)
{
    public int Working => Codex.Working + Claude.Working;
    public int Waiting => Codex.Waiting + Claude.Waiting;
    public bool HasErrors => Codex.Unknown + Claude.Unknown > 0;
}

internal sealed class ActivityMonitor
{
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static readonly StringComparer Paths = StringComparer.FromComparison(PathComparison);
    private readonly string codexDir, claudeDir;
    private readonly Func<DateTime?> oldestCodex;
    private readonly Func<int, string?, bool> claudeAlive;
    private readonly byte[] buffer = CodexLog.NewBuffer();
    private readonly Dictionary<string, CodexLog> logs = new(Paths);
    private readonly Dictionary<string, (Activity State, DateTime At)> recent = new(Paths);

    private static string Sessions(string variable, string folder)
    {
        string? home = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrWhiteSpace(home))
            home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), folder);
        return Path.Combine(home, "sessions");
    }

    public ActivityMonitor() : this(Sessions("CODEX_HOME", ".codex"), Sessions("CLAUDE_CONFIG_DIR", ".claude"),
        OperatingSystem.IsMacOS() ? MacProcesses.OldestCodex : WindowsProcesses.OldestCodex,
        OperatingSystem.IsMacOS() ? MacProcesses.ClaudeAlive : WindowsProcesses.ClaudeAlive) { }

    internal ActivityMonitor(string codexDir, string claudeDir, Func<DateTime?> oldestCodex, Func<int, string?, bool> claudeAlive)
    {
        this.codexDir = codexDir;
        this.claudeDir = claudeDir;
        this.oldestCodex = oldestCodex;
        this.claudeAlive = claudeAlive;
    }

    public Snapshot Scan()
    {
        var now = DateTime.UtcNow;
        var codex = ReadSessions(codexDir, true, now);
        var claude = ReadSessions(claudeDir, false, now);
        return new(codex, claude);
    }

    private ProviderState ReadSessions(string folder, bool codex, DateTime now)
    {
        var state = new ProviderState();
        var seen = new HashSet<string>(Paths);
        try
        {
            DateTime? start = codex ? oldestCodex() : DateTime.MinValue;
            if (start is not null && Directory.Exists(folder))
            {
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = codex, IgnoreInaccessible = false,
                    AttributesToSkip = FileAttributes.ReparsePoint, MaxRecursionDepth = 5
                };
                var files = new DirectoryInfo(folder).EnumerateFiles(codex ? "rollout-*.jsonl" : "*.json", options);
                foreach (var file in files)
                {
                    // 이미 종료된 프로세스에서 남긴 과거 기록과 압축 아카이브는 열지 않는다.
                    if (codex && file.LastWriteTimeUtc < start.Value.AddSeconds(-2)) continue;
                    var path = file.FullName;
                    seen.Add(path);
                    try
                    {
                        Activity value;
                        if (codex)
                        {
                            if (!logs.TryGetValue(path, out var log)) logs[path] = log = new CodexLog();
                            value = log.Read(file, buffer);
                        }
                        else value = ReadClaude(file);
                        state = state.With(value);
                        if (value == Activity.Working) recent[path] = (value, now);
                        else recent.Remove(path);
                    }
                    catch (Exception e) when (IsReadError(e))
                    {
                        // 기록 교체·부분 쓰기와 경합할 때 한 번의 읽기 실패로 보호를 끊지 않는다.
                        state = state.With(Activity.Unknown);
                        if (recent.TryGetValue(path, out var last) && now - last.At < TimeSpan.FromSeconds(15))
                            state = state.With(last.State);
                    }
                }
            }
            if (codex)
                foreach (var path in logs.Keys.Where(path => !seen.Contains(path)).ToArray()) logs.Remove(path);
            foreach (var path in recent.Keys.Where(path => Path.GetDirectoryName(path) is { } dir &&
                (dir.Equals(folder, PathComparison) ||
                 dir.StartsWith(folder + Path.DirectorySeparatorChar, PathComparison)) &&
                !seen.Contains(path)).ToArray()) recent.Remove(path);
        }
        catch (Exception e) when (IsReadError(e) || e is Win32Exception)
        {
            state = state.With(Activity.Unknown);
        }
        return state;
    }

    private static bool IsReadError(Exception e) =>
        e is UnauthorizedAccessException or IOException or JsonException or FormatException or InvalidOperationException;

    private Activity ReadClaude(FileInfo file)
    {
        if (!int.TryParse(Path.GetFileNameWithoutExtension(file.Name), out int pid) || pid <= 0)
            return Activity.Idle;
        using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > 65536) return Activity.Unknown;
        using var doc = JsonDocument.Parse(stream);
        var json = doc.RootElement;
        if (!json.TryGetProperty("pid", out var p) || p.GetInt32() != pid) return Activity.Unknown;
        // Windows의 FILETIME과 macOS의 현지 시각 문자열을 각 플랫폼에서 해석한다.
        string? start = json.TryGetProperty("procStart", out var procStart) && procStart.ValueKind != JsonValueKind.Null
            ? procStart.ToString() : null;
        if (!claudeAlive(pid, start)) return Activity.Idle;
        if (!json.TryGetProperty("status", out var status)) return Activity.Unknown;
        return status.GetString() switch
        {
            "busy" or "running" or "working" => Activity.Working,
            "waiting" or "blocked" or "needs_input" or "waiting_for_input" or "waiting_for_permission" => Activity.Waiting,
            "idle" or "stopped" or "done" or "completed" or "exited" => Activity.Idle,
            _ => Activity.Unknown
        };
    }
}

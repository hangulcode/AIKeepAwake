using System.Diagnostics;
using System.Globalization;
using AIKeepAwake;

internal static partial class Program
{
    private static void TestPlatformProcesses(string root)
    {
        Check(MacProcesses.IsCodex("Codex") && MacProcesses.IsCodex("codex"), "Mac GUI and CLI");
        Check(MacProcesses.IsCodex("codex-aarch64-apple-darwin"), "Apple Silicon CLI");
        Check(MacProcesses.IsCodex("codex-x86_64-apple-darwin"), "Intel CLI");
        Check(!MacProcesses.IsCodex("Codex Helper") && !MacProcesses.IsCodex("codex-other"), "skip helpers");

        var started = new DateTimeOffset(new DateTime(2026, 12, 4, 13, 5, 1, 123, DateTimeKind.Local));
        const string stamp = "Fri Dec  4 13:05:01 2026";
        Check(MacProcesses.MatchesClaude("claude", started, stamp), "Mac ps local start");
        Check(!MacProcesses.MatchesClaude("claude", started.AddSeconds(1), stamp), "Mac recycled PID");
        Check(MacProcesses.MatchesClaude("claude", started, null), "missing start and matching name");
        Check(!MacProcesses.MatchesClaude("node", started, null), "missing start and unrelated name");
        Check(MacProcesses.MatchesClaude("node", started, started.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)),
            "Unix milliseconds");

        var folder = Directory.CreateDirectory(Path.Combine(root, "mac-sessions")).FullName;
        var file = Path.Combine(folder, "42.json");
        var monitor = new ActivityMonitor(root, folder, () => null,
            (pid, identity) => pid == 42 && MacProcesses.MatchesClaude("claude", started, identity));
        void Status(string identity, string status) => File.WriteAllText(file,
            System.Text.Json.JsonSerializer.Serialize(new { pid = 42, procStart = identity, status }));
        Status(stamp, "busy");
        Check(monitor.Scan().Claude.Working == 1, "Mac status with text timestamp");
        Status(stamp, "waiting_for_permission");
        Check(monitor.Scan() is { Working: 0, Waiting: 1 }, "Mac permission wait");
        Status("invalid", "busy");
        Check(monitor.Scan() is { Working: 0, HasErrors: true }, "invalid Mac timestamp");
        Status("Fri Dec  4 13:05:00 2026", "busy");
        Check(monitor.Scan() == default, "stale Mac session");

        using var self = Process.GetCurrentProcess();
        if (OperatingSystem.IsWindows())
        {
            var time = self.StartTime.ToFileTimeUtc();
            Check(WindowsProcesses.ClaudeAlive(self.Id, time.ToString(CultureInfo.InvariantCulture)), "Windows FILETIME");
            Check(!WindowsProcesses.ClaudeAlive(self.Id, (time + 1).ToString(CultureInfo.InvariantCulture)), "Windows PID reuse");
            Check(!WindowsProcesses.ClaudeAlive(self.Id, null), "Windows name fallback");
        }
        if (OperatingSystem.IsMacOS())
        {
            var time = self.StartTime;
            string Identity(DateTime t) => t.ToString("ddd MMM d HH:mm:ss yyyy", CultureInfo.InvariantCulture);
            Check(MacProcesses.ClaudeAlive(self.Id, Identity(time)), "libproc reads current process");
            Check(!MacProcesses.ClaudeAlive(self.Id, Identity(time.AddMinutes(-1))), "libproc rejects stale PID");
            Check(!MacProcesses.ClaudeAlive(self.Id, null), "libproc name fallback");
            _ = MacProcesses.OldestCodex();
        }
    }

    private sealed class FakeMacPower : IMacPower
    {
        public int CreateResult, ReleaseResult, Created, Released;
        public uint? Held;
        public bool External, OnBattery;

        public int Create(out uint assertion)
        {
            Created++;
            assertion = 42;
            if (CreateResult == 0) Held = assertion;
            return CreateResult;
        }

        public int Release(uint assertion)
        {
            Check(assertion == Held, "release our own assertion");
            Released++;
            if (ReleaseResult == 0) Held = null;
            return ReleaseResult;
        }

        public PowerState Read() => new(!OnBattery, OnBattery ? 60u : 600u, 120, External || Held.HasValue);
    }

    private static void TestMacPower()
    {
        Check(IOKitPower.IsBlocked(false, false, false, true) == false, "no assertion");
        Check(IOKitPower.IsBlocked(true, false, false, false) == true, "idle assertion on battery");
        Check(IOKitPower.IsBlocked(false, true, false, false) == true, "external display assertion");
        Check(IOKitPower.IsBlocked(false, false, true, true) == true, "AC-only assertion");
        Check(IOKitPower.IsBlocked(false, false, true, false) == false, "AC-only assertion on battery");
        Check(IOKitPower.IsBlocked(null, null, null, null) == null, "unreadable assertion state");

        var api = new FakeMacPower { CreateResult = -20 };
        var request = new MacSleepRequest(api);
        var active = new Snapshot(new(1, 0, 0), default);
        var window = new MainWindow(request, () => active, startEnabled: App.StartsEnabled(["--on"]));
        try
        {
            Check(window.Protection.IsChecked == true && api.Created == 0, "on flag enables monitoring before the first task");
            window.Apply(default);
            Check(!request.Active && api.Created == 0, "on flag does not block sleep while idle");
            Check(window.SecondaryTitle.Text == "Display off after" && window.BeforeSecondary.Text == "2 min",
                "Mac display timer");
            window.Apply(active);
            Check(!request.Active && request.ErrorCode == -20 && window.Warning.IsVisible, "failed assertion");
            api.CreateResult = 0;
            window.Apply(active);
            Check(request.Active && !window.Warning.IsVisible && window.Headline.Text == "Keeping your Mac awake",
                "Mac assertion retry");
            api.OnBattery = true;
            window.Apply(active);
            Check(api.Created == 2 && window.BeforeSleep.Text == "10 min" && window.NowSleep.Text == "1 min",
                "power source change without duplicate request");
            api.ReleaseResult = -21;
            window.SetAutomatic(false);
            Check(request.Active && request.ErrorCode == -21, "preserve failed release ID");
            api.ReleaseResult = 0;
            api.External = true;
            window.Apply(active);
            Check(!request.Active && api.Released == 2 && window.NowBlock.Text == "Yes · external", "retry release");
            window.SetAutomatic(true);
            Check(window.IsBlocking && api.Created == 3, "Mac switch back on");
        }
        finally { window.Close(); }
        Check(api.Released == 3 && !request.Active && api.External, "Mac close preserves external request");
        request.Dispose();
        Check(api.Released == 3, "no double release");
    }
}

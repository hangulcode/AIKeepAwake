using System.IO;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using AIKeepAwake;

internal static partial class Program
{
    private static int checks;

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
        checks++;
    }

    private static string Event(string name) =>
        JsonSerializer.Serialize(new { timestamp = "2026-12-25T01:00:00Z", ordinal = 1,
            type = "event_msg", payload = new { type = name } }) + "\n";
    private static string Tool(string name) =>
        JsonSerializer.Serialize(new { type = "response_item", payload = new { type = "function_call", name } }) + "\n";

    private static void TestSessions(string root)
    {
        var codex = Directory.CreateDirectory(Path.Combine(root, "codex")).FullName;
        var dir = Directory.CreateDirectory(Path.Combine(codex, "2026", "12", "25")).FullName;
        var claude = Directory.CreateDirectory(Path.Combine(root, "claude")).FullName;
        string a = Path.Combine(dir, "rollout-a.jsonl"), b = Path.Combine(dir, "rollout-b.jsonl");
        DateTime? started = DateTime.UtcNow.AddMinutes(-1);
        bool alive = true;
        var monitor = new ActivityMonitor(codex, claude, () => started,
            (pid, time) => alive && pid == 42 && time == "123456789012345678");
        void Status(string name, int pid = 42) => File.WriteAllText(Path.Combine(claude, $"{pid}.json"),
            JsonSerializer.Serialize(new { pid, status = name, procStart = "123456789012345678" }));
        Check(monitor.Scan() == default, "empty folders");
        File.WriteAllText(a, Event("task_started") + Event("token_count"));
        Check(monitor.Scan().Codex.Working == 1, "started before launch");
        Check(monitor.Scan().Working == 1, "unchanged running task");
        File.AppendAllText(a, Tool("request_user_input_async"));
        Check(monitor.Scan().Working == 1, "async question does not suspend");
        File.AppendAllText(a, Tool("request_user_input"));
        Check(monitor.Scan() is { Working: 0, Waiting: 1 }, "synchronous input waits");
        File.AppendAllText(a, "{\"type\":\"response_item\",\"payload\":{\"type\":\"function_call_output\",\"output\":\"ok\"}}\n");
        Check(monitor.Scan().Working == 1, "answer resumes turn");
        File.AppendAllText(a, Event("exec_approval_request"));
        Status("busy");
        Check(monitor.Scan() is { Waiting: 1, Working: 1, Claude.Working: 1 }, "approval and active peer");
        Status("waiting");
        Check(monitor.Scan() is { Waiting: 2, Working: 0 }, "both waiting");
        File.AppendAllText(a, Event("approval_response"));
        File.WriteAllText(b, Event("task_started"));
        Status("busy");
        Check(monitor.Scan().Working == 3, "two Codex sessions and one Claude session");
        File.AppendAllText(b, Event("turn_aborted"));
        Check(monitor.Scan().Working == 2, "interrupt one session");
        File.AppendAllText(a, Event("task_complete") + Event("token_count"));
        Check(monitor.Scan() is { Working: 1, Claude.Working: 1 }, "completed with trailing metrics");
        Status("idle");
        Check(monitor.Scan() == default, "last task finished");
        File.AppendAllText(a, "{\"type\":\"response_item\",\"payload\":{\"type\":\"function_call_output\"}}\n");
        Check(monitor.Scan() == default, "late tool output does not start new task");
        Status("busy", 43);
        Check(monitor.Scan() == default, "PID mismatch");
        Status("busy");
        Check(monitor.Scan().Working == 1, "Claude running");
        File.WriteAllText(Path.Combine(claude, "42.json"), "{");
        Check(monitor.Scan() is { Working: 1, HasErrors: true }, "brief read error");
        Status("busy");
        alive = false;
        Check(monitor.Scan() == default, "Claude exited");
        File.AppendAllText(a, Event("task_started").TrimEnd());
        Check(monitor.Scan() == default, "incomplete last line");
        File.AppendAllText(a, "\n");
        Check(monitor.Scan().Working == 1, "last line committed");
        started = null;
        Check(monitor.Scan() == default, "Codex process gone");
        started = DateTime.UtcNow.AddMinutes(2);
        Check(monitor.Scan() == default, "old orphan after relaunch");
        started = DateTime.UtcNow.AddMinutes(-1);
        File.WriteAllText(a, Event("task_complete"));
        Check(monitor.Scan() == default, "file replaced");
        File.WriteAllText(a, Event("task_started") + "{broken}\n");
        Check(monitor.Scan().Working == 1, "recover older event from a malformed record");
        File.Delete(a);
        Check(monitor.Scan() == default, "deleted log");
    }

    private static void TestTail(string root)
    {
        var path = Path.Combine(root, "tail.jsonl");
        var scratch = CodexLog.NewBuffer();
        var header = Event("task_started");
        for (int i = 0; i <= header.Length + 2; i++)
        {
            var reader = new CodexLog();
            string data = Event("task_complete") + header + new string('x', 65536 - i) + "\n";
            File.WriteAllText(path, data);
            Check(reader.Read(new FileInfo(path), scratch) == Activity.Working, "block boundary " + i);
            File.AppendAllText(path, Event("task_complete"));
            Check(reader.Read(new FileInfo(path), scratch) == Activity.Idle, "incremental completion " + i);
        }
        File.WriteAllText(path, Event("task_started") + new string('x', 5_000_000) +
            "\n{\"type\":\"response_item\",\"payload\":{\"type\":\"message\",\"content\":\"task_complete\"}}\n");
        var tail = new CodexLog();
        Check(tail.Read(new FileInfo(path), scratch) == Activity.Working, "large output is ignored");
        File.AppendAllText(path, Event("turn_aborted"));
        Check(tail.Read(new FileInfo(path), scratch) == Activity.Idle, "latest event wins");
    }

    private static void TestRefresh()
    {
        var scanned = new TaskCompletionSource();
        var window = new MainWindow(SleepRequest.Create(), () => { scanned.TrySetResult(); return default; });
        try
        {
            Check(window.Frequency.Text == "Every 10 seconds", "automatic scan interval");
            // 창을 열기 전에는 자동 검사가 없으므로 버튼에서 시작한 검사만 확인할 수 있다.
            window.RefreshButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Check(scanned.Task.Wait(TimeSpan.FromSeconds(2)), "Check now bypasses the timer");
        }
        finally { window.Close(); }
    }

    private static void TestWindow(string? preview)
    {
        Check(!App.StartsEnabled(null) && !App.StartsEnabled([]), "no arguments start off");
        Check(!App.StartsEnabled(["off"]) && !App.StartsEnabled(["--only"]), "unrecognized arguments stay off");
        Check(App.StartsEnabled(["on"]) && App.StartsEnabled(["ON"]), "on argument");
        Check(App.StartsEnabled(["--on"]) && App.StartsEnabled(["--On"]), "on flag");
        using var observer = SleepRequest.Create();
        var working = new Snapshot(default, new(1, 0, 0));
        var window = new MainWindow(SleepRequest.Create(), () => working);
        var original = observer.Read();
        try
        {
            Check(window.Protection.IsChecked == false, "switch starts off before the first scan");
            window.Apply(working);
            Check(!window.IsBlocking && observer.Read().Required == original.Required, "no request on a busy launch");
            Check(window.Headline.Text == "Sleep protection is off" && window.ClaudeDetail.Text == "1 running",
                "monitoring starts while protection is off");
            if (preview != null) Render(window, preview);
            window.SetAutomatic(true);
            Check(window.IsBlocking, "turning on after launch protects a task already in progress");
            window.Apply(default);
            Check(!window.IsBlocking, "idle after enabling");
            window.Apply(new(new(1, 0, 0), new(1, 0, 0)));
            Check(window.IsBlocking, "system request accepted");
            var active = observer.Read();
            Check(active.Required == true, "OS reported a system request");
            Check(active.SleepSeconds == original.SleepSeconds && active.SecondarySeconds == original.SecondarySeconds,
                "power plan unchanged while active");
            Check(window.BeforeBlock.Text == original.Request && window.NowBlock.Text == "Yes · this app",
                "original and current requests distinguished");
            window.SetAutomatic(false);
            Check(!window.IsBlocking && observer.Read().Required == original.Required, "off releases immediately");
            window.Apply(new(default, new(2, 0, 0)));
            Check(!window.IsBlocking && window.ClaudeDetail.Text?.Contains("2 running") == true, "off still monitors new tasks");
            window.SetAutomatic(true);
            Check(window.IsBlocking && observer.Read().Required == true, "on protects running tasks");
            using (var other = SleepRequest.Create())
            {
                other.Set(true);
                window.SetAutomatic(false);
                Check(!window.IsBlocking && other.Active && observer.Read().Required == true
                    && window.NowBlock.Text == "Yes · external", "other program's request survives switch off");
                window.Apply(default);
                window.SetAutomatic(true);
                Check(!window.IsBlocking && observer.Read().Required == true, "idle does not remove external requests");
            }
            window.Apply(default);
            Check(observer.Read().Required == original.Required, "external request released");
            window.Apply(new(new(0, 1, 0), new(1, 0, 0)));
            Check(window.IsBlocking, "peer holds the request");
            window.Apply(new(new(0, 1, 0), default));
            Check(!window.IsBlocking, "all waiting");
            window.Apply(new(default, new(1, 0, 0)));
            Check(window.IsBlocking, "re-acquire request");
            window.Apply(default);
            Check(!window.IsBlocking, "release after completion");
            window.Apply(new(new(1, 0, 0), default));
        }
        finally { window.Close(); }
        Check(!window.IsBlocking, "release on close");
        Check(observer.Read() == original, "OS state restored after close");
        Check(PowerState.Duration(0) == "Never" && PowerState.Duration(null) == "Unknown" &&
            PowerState.Duration(3600) == "60 min", "duration labels");
        window.Apply(new(new(1, 0, 0), default));
        Check(!window.IsBlocking, "late result cannot reacquire");
    }

    private static void Render(Window window, string output)
    {
        window.Show();
        using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No rendered frame");
        frame.Save(output, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    // 문서용 예시에는 실제 컴퓨터의 전원 설정과 다른 앱의 절전 요청을 노출하지 않는다.
    private sealed class ExamplePower : SleepRequest
    {
        private bool active;
        public override bool Active => active;
        public override PowerState Read() => new(true, 3600, 7200, active);
        public override void Set(bool needed) => active = needed;
        public override void Dispose() => active = false;
    }

    private static void RenderScreenshots(string folder)
    {
        Directory.CreateDirectory(folder);
        var working = new Snapshot(default, new(1, 0, 0));
        var window = new MainWindow(new ExamplePower(), () => working);
        try
        {
            window.Apply(working);
            Render(window, Path.Combine(folder, "protection-off.png"));
            window.SetAutomatic(true);
            Render(window, Path.Combine(folder, "protection-on.png"));
        }
        finally { window.Close(); }
    }

    [STAThread]
    public static int Main(string[] args)
    {
        var root = Directory.CreateTempSubdirectory("aikeepawake-tests-");
        try
        {
            TestSessions(root.FullName);
            TestTail(root.FullName);
            AppBuilder.Configure<App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
            TestRefresh();
            int index = Array.IndexOf(args, "--preview");
            TestWindow(index >= 0 ? args[index + 1] : null);
            TestPlatformProcesses(root.FullName);
            TestMacPower();
            int screenshots = Array.IndexOf(args, "--screenshots");
            if (screenshots >= 0) RenderScreenshots(args[screenshots + 1]);
            Console.WriteLine($"Passed {checks} checks.");
            if (args.Contains("--live"))
                Console.WriteLine(new ActivityMonitor().Scan());
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e);
            return 1;
        }
        finally
        {
            if (root.Parent?.FullName == Path.TrimEndingDirectorySeparator(Path.GetTempPath())
                && root.Name.StartsWith("aikeepawake-tests-", StringComparison.Ordinal))
                root.Delete(true);
        }
    }
}

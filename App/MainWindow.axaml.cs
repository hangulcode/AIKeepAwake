using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;

namespace AIKeepAwake;

public partial class MainWindow : Window
{
    private readonly Func<Snapshot> scan;
    private readonly SleepRequest request;
    private readonly string system, device;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(10) };
    private bool scanning, closed;
    private Snapshot? previous;
    private readonly PowerState original;
    private PowerState current;
    private bool automatic;
    private bool previousRequest;
    private int? previousError;

    public MainWindow() : this(false) { }

    internal MainWindow(bool startEnabled) : this(SleepRequest.Create(), new ActivityMonitor().Scan, startEnabled) { }

    internal MainWindow(SleepRequest request, Func<Snapshot> scan, bool startEnabled = false)
    {
        this.request = request;
        this.scan = scan;
        (system, device) = request is MacSleepRequest ? ("macOS", "Mac") : ("Windows", "PC");
        InitializeComponent();
        Frequency.Text = $"Every {timer.Interval.TotalSeconds} seconds";
        automatic = startEnabled;
        Protection.IsChecked = startEnabled;
        if (Screens.Primary is { } screen) MaxHeight = screen.WorkingArea.Height / screen.Scaling;
        if (request is MacSleepRequest)
        {
            ProtectionTitle.Text = "Keep Mac awake during AI tasks";
            AutomationProperties.SetName(Protection, ProtectionTitle.Text);
            SecondaryTitle.Text = "Display off after";
            DisplayNote.Text = "Your display still turns off according to macOS settings.";
        }
        original = request.Read();
        BeforeSleep.Text = PowerState.Duration(original.SleepSeconds);
        BeforeSecondary.Text = PowerState.Duration(original.SecondarySeconds);
        BeforeBlock.Text = original.Request;
        ShowPower(original);
        Protection.IsCheckedChanged += ToggleProtection;
        RefreshButton.Click += RefreshNow;
        timer.Tick += RefreshNow;
        Opened += Start;
    }

    private void Start(object? sender, EventArgs e)
    {
        Opened -= Start;
        request.Resumed += PowerChanged;
        timer.Start();
        RefreshNow(this, e);
    }

    private void ToggleProtection(object? sender, RoutedEventArgs e)
    {
        if (automatic == (Protection.IsChecked == true)) return;
        SetAutomatic(Protection.IsChecked == true);
        RefreshNow(sender, e);
    }

    internal void SetAutomatic(bool enabled)
    {
        if (closed || automatic == enabled) return;
        automatic = enabled;
        Protection.IsChecked = enabled;
        var last = previous;
        previous = null;
        Apply(last ?? default);
    }

    private void ShowPower(PowerState power)
    {
        current = power;
        Source.Text = power.PluggedIn == original.PluggedIn
            ? power.Source : $"{original.Source} → {power.Source}";
        NowSleep.Text = PowerState.Duration(power.SleepSeconds);
        NowSecondary.Text = PowerState.Duration(power.SecondarySeconds);
        NowBlock.Text = power.Required == true ? (request.Active ? "Yes · this app" : "Yes · external") : power.Request;
        NowBlock.Foreground = Brush(power.Required == true ? "#096048" : "#182333");
    }

    private void PowerChanged()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (closed) return;
            // 수동 절전 뒤에는 이전 요청이 Windows에서 사라질 수 있다.
            request.Set(false);
            RefreshNow(this, EventArgs.Empty);
        });
    }

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        timer.Stop();
        request.Resumed -= PowerChanged;
        request.Dispose();
        base.OnClosed(e);
    }

    private async void RefreshNow(object? sender, EventArgs e)
    {
        if (closed || scanning) return;
        scanning = true;
        try
        {
            var snapshot = await Task.Run(scan);
            if (closed) return;
            Apply(snapshot);
        }
        finally { scanning = false; }
    }

    internal bool IsBlocking => request.Active;

    internal void Apply(Snapshot snapshot)
    {
        if (closed) return;
        request.Set(automatic && snapshot.Working > 0);
        var power = request.Read();
        LastCheck.Text = $"Last checked   {DateTime.Now:HH:mm:ss}";
        if (previous == snapshot && current == power &&
            previousRequest == request.Active && previousError == request.ErrorCode) return;
        ShowPower(power);
        previous = snapshot;
        previousRequest = request.Active;
        previousError = request.ErrorCode;

        ShowProvider(snapshot.Codex, CodexDetail, CodexBadge, CodexLabel);
        ShowProvider(snapshot.Claude, ClaudeDetail, ClaudeBadge, ClaudeLabel);

        bool active = request.Active;
        bool mismatch = active && power.Required == false;
        bool problem = request.ErrorCode.HasValue || snapshot.HasErrors || mismatch;
        bool external = !active && power.Required == true;
        Banner.Background = Brush(active ? "#DBF4E9" : problem ? "#FFF0DA" : "#E5EDF8");
        SymbolBox.Background = Brush(active ? "#13735B" : problem ? "#A75909" : "#3B628F");
        Headline.Foreground = Brush(active ? "#105342" : problem ? "#824508" : "#204266");
        Summary.Foreground = Brush(active ? "#286351" : problem ? "#854C16" : "#3C5372");
        Indicator.Fill = Brush(problem ? "#D58A22" : "#19977A");
        Symbol.Data = Geometry.Parse(active
            ? "M12,1 L22,5 V12 Q22,20 12,25 Q2,20 2,12 V5 Z M7,12 L11,16 17,9"
            : problem ? "M12,1 A11,11 0 1 0 12,23 A11,11 0 1 0 12,1 M12,6 V13 M12,17 V18"
                      : "M13,2 A10,10 0 1 0 22,15 A9,9 0 0 1 13,2 Z");

        (Headline.Text, Summary.Text) = (request.ErrorCode, mismatch, active, automatic, external) switch
        {
            (not null, _, _, _, _) or (_, true, _, _, _) =>
                ("Check sleep protection", $"{system} could not confirm the sleep request."),
            (_, _, true, _, _) =>
                ($"Keeping your {device} awake", snapshot.Working == 1
                    ? "One task is running. Protection ends when it finishes."
                    : $"{snapshot.Working} tasks are running. Protection ends when they finish."),
            (_, _, _, false, true) =>
                ("Sleep protection is off", $"Another request is still keeping your {device} awake."),
            (_, _, _, false, false) =>
                ("Sleep protection is off", "Monitoring continues without blocking sleep."),
            (_, _, _, _, true) =>
                ("Sleep blocked elsewhere", $"{system} reports a request from another source."),
            _ when snapshot.HasErrors =>
                ("Activity partially unavailable", "This app is not blocking sleep."),
            _ => ($"Using {system} settings", snapshot.Waiting > 0
                ? "Waiting for input. Sleep protection is paused."
                : "Sleep protection starts when an AI task runs.")
        };
        Warning.Text = request.ErrorCode is int code ? $"{system} error {code}. Retrying at the next check."
            : mismatch ? $"{system} has not applied the sleep request."
            : snapshot.HasErrors ? "Some sessions are unreadable or have an unknown status. Checking again shortly." : "";
        Warning.IsVisible = problem;
    }

    private static void ShowProvider(ProviderState state, TextBlock detail, Border badge, TextBlock label)
    {
        var (name, text, background) = state switch
        {
            { Working: > 0 } => ("Working", "#086048", "#DEF4EA"),
            { Unknown: > 0 } => ("Unavailable", "#87470A", "#FFEFDB"),
            { Waiting: > 0 } => ("Needs input", "#89510A", "#FFF0CF"),
            _ => ("Idle", "#495D75", "#ECF0F5")
        };
        label.Text = name;
        label.Foreground = Brush(text);
        badge.Background = Brush(background);
        List<string> parts = [];
        if (state.Working > 0) parts.Add($"{state.Working} running");
        if (state.Waiting > 0) parts.Add($"{state.Waiting} waiting");
        if (state.Unknown > 0) parts.Add("Status delayed");
        detail.Text = parts.Count == 0 ? "No tasks running" : string.Join("  ·  ", parts);
    }

    private static SolidColorBrush Brush(string color) =>
        new(Color.Parse(color));
}

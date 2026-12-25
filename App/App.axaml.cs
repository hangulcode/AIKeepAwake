using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;

namespace AIKeepAwake;

public partial class App : Application
{
    [STAThread]
    public static int Main(string[] args)
    {
        // 같은 로그인 세션이나 Mac 사용자 계정에 요청을 중복 등록하지 않는다.
        using var instance = new Mutex(false, "AIKeepAwake", new NamedWaitHandleOptions { CurrentUserOnly = true }, out bool first);
        return AppBuilder.Configure(() => new App { firstInstance = first })
            .UsePlatformDetect()
            .StartWithClassicDesktopLifetime(args, ShutdownMode.OnMainWindowClose);
    }

    private bool firstInstance = true;
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    internal static bool StartsEnabled(string[]? args) =>
        args?.Any(arg => arg.Equals("on", StringComparison.OrdinalIgnoreCase) ||
                         arg.Equals("--on", StringComparison.OrdinalIgnoreCase)) == true;

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = firstInstance ? new MainWindow(StartsEnabled(desktop.Args)) : DuplicateNotice();
        base.OnFrameworkInitializationCompleted();
    }

    private static Window DuplicateNotice()
    {
        var ok = new Button { Content = "OK", IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right };
        var window = new Window
        {
            Title = "AI Keep Awake",
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = new StackPanel
            {
                Margin = new Thickness(20), Spacing = 16,
                Children =
                {
                    new TextBlock { Text = OperatingSystem.IsMacOS()
                        ? "AI Keep Awake is already running. Open it from the Dock."
                        : "AI Keep Awake is already running. Open it from the taskbar." },
                    ok
                }
            }
        };
        ok.Click += (_, _) => window.Close();
        return window;
    }
}

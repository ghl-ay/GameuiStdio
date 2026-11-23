using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using MessageBox = System.Windows.MessageBox;

namespace GameUIStudio.Host;

public partial class App : System.Windows.Application
{
    private Mutex? _mutex;

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder text, int count);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int command);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, int message, IntPtr wParam, IntPtr lParam);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    protected override void OnStartup(StartupEventArgs e)
    {
        var startHidden = Services.StartupRegistrationService.IsBackgroundLaunch(e.Args);
        _mutex = new Mutex(true, "GameUIStudioHost.SingleInstance", out var createdNew);
        if (!createdNew)
        {
            // 自启实例如果发现已有程序在运行，应静默退出，不能把用户正在使用的窗口强行唤回前台。
            if (!startHidden && !TryActivateExistingWindow())
            {
                MessageBox.Show(
                    "已有一个 Game UI Studio 在运行，但它没有可见窗口。\n\n" +
                    "请在任务管理器里结束 GameUIStudioHost.exe 后重试。",
                    "Game UI Studio", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            Shutdown();
            return;
        }
        base.OnStartup(e);
        ThemeManager.Initialize();
        var startupConfig = new HostConfigStore().Load();
        ThemeManager.Apply(startupConfig.ThemePreference);
        var window = new MainWindow(startHidden);
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ThemeManager.Shutdown();
        _mutex?.Dispose();
        base.OnExit(e);
    }

    private static bool TryActivateExistingWindow()
    {
        var found = IntPtr.Zero;
        EnumWindows((hWnd, _) =>
        {
            var title = new StringBuilder(256);
            GetWindowTextW(hWnd, title, 256);
            if (!string.Equals(title.ToString(), "Game UI Studio", StringComparison.Ordinal)) return true;

            GetWindowThreadProcessId(hWnd, out var ownerProcessId);
            if (ownerProcessId == (uint)Environment.ProcessId) return true;

            found = hWnd;
            return false;
        }, IntPtr.Zero);

        if (found == IntPtr.Zero) return false;

        // 不能用 ShowWindow 了事：窗口隐藏到托盘时 ShowInTaskbar 被置为 false，
        // 只 ShowWindow 会留下一个「没有任务栏按钮、也没法再最大化」的窗口。
        // 改成投递自定义消息，让 MainWindow 走它自己的 RestoreWindow()。
        if (PostMessage(found, Services.TrayIconService.WM_SHOW_MAIN_WINDOW, IntPtr.Zero, IntPtr.Zero)) return true;

        // 消息投递失败（极少见）时退回到直接显示，至少让窗口可见。
        const int SwShow = 5;
        const int SwRestore = 9;
        ShowWindow(found, SwShow);
        ShowWindow(found, SwRestore);
        SetForegroundWindow(found);
        return true;
    }
}

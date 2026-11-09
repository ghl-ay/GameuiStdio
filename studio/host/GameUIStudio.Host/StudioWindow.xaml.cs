using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;

namespace GameUIStudio.Host;

public partial class StudioWindow : Window
{
    private readonly string _url;

    public StudioWindow(string url)
    {
        InitializeComponent();
        _url = url;
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    private static void Log(string message)
    {
        try
        {
            System.IO.Directory.CreateDirectory(AppPaths.LogsDirectory);
            System.IO.File.AppendAllText(
                System.IO.Path.Combine(AppPaths.LogsDirectory, "studio-window.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
        }
        catch
        {
            // 日志失败不影响窗口启动
        }
    }

    private string DescribeLayout()
    {
        try
        {
            var handle = new WindowInteropHelper(this).Handle;
            var dpi = handle != IntPtr.Zero ? GetDpiForWindow(handle) : 0u;
            return $"dpi={dpi} scale={(dpi == 0 ? 0 : dpi / 96.0):F2} " +
                   $"window={ActualWidth:F0}x{ActualHeight:F0} " +
                   $"webview={StudioWebView.ActualWidth:F0}x{StudioWebView.ActualHeight:F0}";
        }
        catch (Exception error)
        {
            return "布局信息读取失败: " + error.Message;
        }
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            // 浏览器参数默认留空（走 GPU 合成）。历史上这里固定传了
            // "--disable-gpu --disable-gpu-compositing"，在 150% 显示缩放下会导致
            // 网页只画在左上角 (客户区 ÷ 1.5) 的区域、其余部分是 #0D1110 窗口底色。
            // 需要退回旧行为时设环境变量 GAMEUI_WEBVIEW_BROWSER_ARGS。
            var browserArgs = Environment.GetEnvironmentVariable("GAMEUI_WEBVIEW_BROWSER_ARGS") ?? "";
            browserArgs = browserArgs.Trim();
            if (string.Equals(browserArgs, "none", StringComparison.OrdinalIgnoreCase)) browserArgs = "";
            Log($"启动 WebView2, args='{browserArgs}', {DescribeLayout()}");

            var options = string.IsNullOrEmpty(browserArgs)
                ? new CoreWebView2EnvironmentOptions()
                : new CoreWebView2EnvironmentOptions(browserArgs);
            var environment = await CoreWebView2Environment.CreateAsync(null, AppPaths.WebViewDataDirectory, options);
            await StudioWebView.EnsureCoreWebView2Async(environment);
            Log($"WebView2 就绪, {DescribeLayout()}");

            StudioWebView.CoreWebView2!.Settings.IsStatusBarEnabled = false;
            StudioWebView.CoreWebView2!.Settings.AreDevToolsEnabled = true;
            StudioWebView.CoreWebView2!.Settings.IsZoomControlEnabled = true;
            StudioWebView.CoreWebView2!.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
                try { Process.Start(new ProcessStartInfo(args.Uri) { UseShellExecute = true }); } catch { }
            };
            StudioWebView.NavigationCompleted += (_, args) =>
            {
                if (args.IsSuccess)
                {
                    LoadingOverlay.Visibility = Visibility.Collapsed;
                    Log($"页面加载完成, {DescribeLayout()}");
                }
                else
                {
                    LoadingText.Text = $"创作台加载失败：{args.WebErrorStatus}";
                    Log($"页面加载失败: {args.WebErrorStatus}");
                }
            };
            StudioWebView.Source = new Uri(_url);
        }
        catch (Exception error)
        {
            LoadingText.Text = $"创作台启动失败：{error.Message}";
            Log($"创作台启动失败: {error}");
        }
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        try { StudioWebView.Dispose(); } catch { }
    }
}

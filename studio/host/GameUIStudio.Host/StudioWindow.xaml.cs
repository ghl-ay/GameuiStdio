using System.Diagnostics;
using System.Windows;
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

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var options = new CoreWebView2EnvironmentOptions("--disable-gpu --disable-gpu-compositing");
            var environment = await CoreWebView2Environment.CreateAsync(null, AppPaths.WebViewDataDirectory, options);
            await StudioWebView.EnsureCoreWebView2Async(environment);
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
                if (args.IsSuccess) LoadingOverlay.Visibility = Visibility.Collapsed;
                else LoadingText.Text = $"创作台加载失败：{args.WebErrorStatus}";
            };
            StudioWebView.Source = new Uri(_url);
        }
        catch (Exception error)
        {
            LoadingText.Text = $"创作台启动失败：{error.Message}";
        }
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        try { StudioWebView.Dispose(); } catch { }
    }
}
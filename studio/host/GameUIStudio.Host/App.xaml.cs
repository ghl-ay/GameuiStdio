using System.Threading;
using System.Windows;
using MessageBox = System.Windows.MessageBox;

namespace GameUIStudio.Host;

public partial class App : System.Windows.Application
{
    private Mutex? _mutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        _mutex = new Mutex(true, "GameUIStudioHost.SingleInstance", out var createdNew);
        if (!createdNew)
        {
            MessageBox.Show("Game UI Studio 已在运行。", "Game UI Studio", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }
        base.OnStartup(e);
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _mutex?.Dispose();
        base.OnExit(e);
    }
}




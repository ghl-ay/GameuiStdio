using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Interop;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GameUIStudio.Host.Services;
using TextBox = System.Windows.Controls.TextBox;
using Button = System.Windows.Controls.Button;
using Orientation = System.Windows.Controls.Orientation;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Forms = System.Windows.Forms;
using Application = System.Windows.Application;
using MessageBox = System.Windows.MessageBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Clipboard = System.Windows.Clipboard;
using RadioButton = System.Windows.Controls.RadioButton;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;
using Color = System.Windows.Media.Color;

namespace GameUIStudio.Host;

public partial class MainWindow : Window
{
    private readonly HostConfigStore _configStore = new();
    private readonly ComfyUiService _comfy = new();
    private readonly FirewallService _firewall = new();
    private readonly WorkflowInstaller _workflowInstaller = new();
    private ClientDistributionServer? _distribution;
    private HostConfig _config = new();
    private Forms.NotifyIcon? _tray;
    private bool _exitRequested;
    private string? _lanAddress;
    private string? _lanSubnet;
    private string? _lanInterface;

    public MainWindow()
    {
        InitializeComponent();
        _comfy.LogReceived += AppendLog;
        _comfy.StatusChanged += status => Dispatcher.Invoke(() => UpdateServiceStatus(status));
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        AppPaths.EnsureDataDirectories();
        _config = _configStore.Load();
        if (string.IsNullOrWhiteSpace(_config.ClientDistDirectory))
            _config.ClientDistDirectory = AppPaths.ClientDistDirectory;
        if (string.IsNullOrWhiteSpace(_config.ComfyUiRoot))
            _config.ComfyUiRoot = ComfyUiService.DiscoverRoot() ?? "";
        PopulateNetworkSelection();
        PopulateControls();
        CreateTrayIcon();
        LoadCatalogChoices(_config.ClientDistDirectory);
        AppendLog($"Data: {AppPaths.DataDirectory}");
        AppendLog($"Config: {AppPaths.ConfigPath}");
        DataDirectoryText.Text = AppPaths.DataDirectory;
        ConfigPathText.Text = AppPaths.ConfigPath;
        LogDirectoryText.Text = AppPaths.LogsDirectory;
        UpdateEndpointLabels();
        NavigateTo("overview");
        SetButtonsForState(false);
    }

    private void PopulateControls()
    {
        ComfyRootBox.Text = _config.ComfyUiRoot;
        ComfyPortBox.Text = _config.ComfyUiPort.ToString();
        ListenModeCombo.SelectedIndex = _config.ListenMode == ListenMode.Lan ? 1 : 0;
        ExtraArgsBox.Text = _config.ExtraArguments;
        ClientDistBox.Text = _config.ClientDistDirectory;
        DistributionPortBox.Text = _config.DistributionPort.ToString();
        LanAddressBox.Text = _config.LanAddress;
        LanSubnetBox.Text = _config.LanSubnet;
        InterfaceAliasBox.Text = _config.LanInterfaceAlias;
        if (!string.IsNullOrWhiteSpace(_config.LanAddress))
        {
            _lanAddress = _config.LanAddress;
            _lanSubnet = _config.LanSubnet;
            _lanInterface = _config.LanInterfaceAlias;
        }
        TargetClientCombo.SelectedIndex = 0;
    }

    private async void StartButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ReadConfigFromUi();
            _configStore.Save(_config);
            SetButtonsForState(true);
            UpdateServiceStatus(new ServiceStatus(true, false, "ComfyUI 正在启动…"));
            await _comfy.StartAsync(_config);
            AppendLog("ComfyUI health check passed.");
            await StartDistributionAsync();
            SetButtonsForState(false);
        }
        catch (Exception error)
        {
            Error("启动失败", error);
            SetButtonsForState(false);
        }
    }

    private async Task StartDistributionAsync()
    {
        if (_distribution is not null)
        {
            await _distribution.DisposeAsync();
            _distribution = null;
        }
        if (!File.Exists(Path.Combine(_config.ClientDistDirectory, "catalog.json")))
        {
            AppendLog($"客户端 catalog 未找到，安装页未启动：{_config.ClientDistDirectory}");
            DistributionUrlText.Text = "未找到 catalog.json";
            OverviewClientUrlText.Text = "未找到 catalog.json";
            return;
        }
        var publicHost = _config.ListenMode == ListenMode.Lan ? _lanAddress : "127.0.0.1";
        if (string.IsNullOrWhiteSpace(publicHost))
            throw new InvalidOperationException("局域网模式下没有检测到 IPv4 地址。");
        var bind = _config.ListenMode == ListenMode.Lan ? IPAddress.Any : IPAddress.Loopback;
        _distribution = new ClientDistributionServer();
        await _distribution.StartAsync(bind, _config.DistributionPort, _config.ClientDistDirectory, publicHost, _config.ComfyUiPort, LoadOrCreateDistributionToken());
        DistributionUrlText.Text = _distribution.PageUrl;
        OverviewClientUrlText.Text = _distribution.PageUrl;
        AppendLog($"Client install page: {_distribution.PageUrl}");
        LoadCatalogChoices(_config.ClientDistDirectory);
        RefreshPromptPreview();
    }

    private async void StopButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await StopServicesAsync();
        }
        catch (Exception error)
        {
            Error("停止失败", error);
        }
    }

    private async Task StopServicesAsync()
    {
        if (_distribution is not null)
        {
            await _distribution.DisposeAsync();
            _distribution = null;
        }
        _comfy.Stop();
        UpdateServiceStatus(new ServiceStatus(false, false, "未启动"));
        DistributionUrlText.Text = "启动服务后显示";
        OverviewClientUrlText.Text = "启动服务后生成安装页";
        SetButtonsForState(false);
        AppendLog("Services stopped.");
    }

    private async void RestartButton_Click(object sender, RoutedEventArgs e)
    {
        await StopServicesAsync();
        StartButton_Click(sender, e);
    }

    private void OpenButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ReadConfigFromUi();
            var host = _config.ListenMode == ListenMode.Lan && !string.IsNullOrWhiteSpace(_lanAddress)
                ? _lanAddress
                : "127.0.0.1";
            OpenUrl($"http://{host}:{_config.ComfyUiPort}/");
        }
        catch (Exception error)
        {
            Error("无法打开 ComfyUI", error);
        }
    }

    private async void QwenButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ReadConfigFromUi();
            QwenStatusText.Text = "正在检查 FLUX 3 / Qwen 2.1 / BiRefNet…";
            var result = await _comfy.CheckBackendsAsync(_config.ComfyUiPort);
            QwenStatusText.Text = result.Message;
            SetReadiness(FluxReadinessText, result.FluxReady);
            SetReadiness(QwenReadinessText, result.QwenReady);
            SetReadiness(BirefnetReadinessText, result.BirefnetReady);
            GpuSummaryText.Text = result.GpuSummary;
            AppendLog(result.Message);
        }
        catch (Exception error)
        {
            QwenStatusText.Text = "后端检查失败";
            SetReadiness(FluxReadinessText, false);
            SetReadiness(QwenReadinessText, false);
            SetReadiness(BirefnetReadinessText, false);
            Error("后端检查失败", error);
        }
    }

    private void CopyPromptButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_distribution is null)
            {
                CopyStatusText.Text = "请先启动服务";
                return;
            }
            var prompt = BuildCurrentPrompt();
            PromptPreviewBox.Text = prompt.Text;
            var owner = new WindowInteropHelper(this).Handle;
            if (NativeClipboard.TrySetText(owner, prompt.Text, out var clipboardError))
            {
                CopyStatusText.Text = "已复制";
                AppendLog($"Copied {prompt.Client} / {prompt.Platform} install prompt.");
            }
            else
            {
                CopyStatusText.Text = "剪贴板暂不可用，提示词已显示";
                PromptPreviewBox.Focus();
                PromptPreviewBox.SelectAll();
                AppendLog($"Clipboard copy failed: {clipboardError}");
            }
        }
        catch (Exception error)
        {
            CopyStatusText.Text = "生成提示词失败";
            Error("生成提示词失败", error);
        }
    }

    private GeneratedPrompt BuildCurrentPrompt()
    {
        if (_distribution is null)
            throw new InvalidOperationException("客户端安装页尚未启动，请先启动服务。");
        var platform = SelectedTag(TargetPlatformCombo);
        var client = SelectedTag(TargetClientCombo);
        var host = _config.ListenMode == ListenMode.Lan && !string.IsNullOrWhiteSpace(_lanAddress)
            ? $"http://{_lanAddress}:{_config.ComfyUiPort}"
            : $"http://127.0.0.1:{_config.ComfyUiPort}";
        return _distribution.BuildPrompt(platform, client, host);
    }

    private void PromptSelection_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) RefreshPromptPreview();
    }

    private void RefreshPromptPreview()
    {
        if (_distribution is null || TargetPlatformCombo.SelectedItem is null || TargetClientCombo.SelectedItem is null)
        {
            PromptPreviewBox.Text = "启动服务后在此显示安装提示词。";
            return;
        }
        try
        {
            PromptPreviewBox.Text = BuildCurrentPrompt().Text;
            CopyStatusText.Text = "";
        }
        catch
        {
            PromptPreviewBox.Text = "请先启动服务后再生成安装提示词。";
        }
    }

    private async void OpenInstallPageButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_distribution is null) await StartDistributionAsync();
            if (_distribution is null) throw new InvalidOperationException("安装页没有启动。");
            OpenUrl(_distribution.PageUrl);
        }
        catch (Exception error)
        {
            Error("打开安装页失败", error);
        }
    }

    private void InstallWorkflowsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ReadConfigFromUi();
            var result = _workflowInstaller.Install(_config.ComfyUiRoot);
            AppendLog($"Installed {result.Copied} workflows to {result.TargetDirectory}; backed up {result.BackedUp}.");
            MessageBox.Show($"已安装 {result.Copied} 个 workflow。\n{result.TargetDirectory}", "完成",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception error)
        {
            Error("安装 workflow 失败", error);
        }
    }

    private async void FirewallButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ReadConfigFromUi();
            if (string.IsNullOrWhiteSpace(_config.LanSubnet))
                throw new InvalidOperationException("没有检测到局域网子网。");
            await _firewall.ApplyAsync(_config);
            AppendLog($"Firewall rules applied for {_config.ComfyUiPort} and {_config.DistributionPort} from {_config.LanSubnet}.");
        }
        catch (Exception error)
        {
            Error("防火墙配置失败", error);
        }
    }

    private void BrowseRootButton_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new Forms.FolderBrowserDialog { Description = "选择 ComfyUI Desktop 或便携版根目录" };
        if (dialog.ShowDialog() == Forms.DialogResult.OK)
        {
            ComfyRootBox.Text = dialog.SelectedPath;
            ReadConfigFromUi();
        }
    }

    private void DetectRootButton_Click(object sender, RoutedEventArgs e)
    {
        var root = ComfyUiService.DiscoverRoot();
        if (string.IsNullOrWhiteSpace(root))
        {
            MessageBox.Show("没有找到 ComfyUI。请手动选择根目录。", "自动检测", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        ComfyRootBox.Text = root;
        ReadConfigFromUi();
    }

    private void BrowseClientDistButton_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new Forms.FolderBrowserDialog { Description = "选择包含 catalog.json 的客户端分发包目录" };
        if (dialog.ShowDialog() == Forms.DialogResult.OK)
        {
            ClientDistBox.Text = dialog.SelectedPath;
            LoadCatalogChoices(dialog.SelectedPath);
        }
    }

    private async void RefreshCatalogButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ReadConfigFromUi();
            LoadCatalogChoices(_config.ClientDistDirectory);
            if (_distribution is not null) await StartDistributionAsync();
            MessageBox.Show("catalog 已刷新。", "Game UI Studio", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception error)
        {
            Error("刷新 catalog 失败", error);
        }
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string page }) NavigateTo(page);
    }

    private void NavigateTo(string page)
    {
        OverviewPanel.Visibility = page == "overview" ? Visibility.Visible : Visibility.Collapsed;
        ComfyPanel.Visibility = page == "comfy" ? Visibility.Visible : Visibility.Collapsed;
        ClientPanel.Visibility = page == "client" ? Visibility.Visible : Visibility.Collapsed;
        LogsPanel.Visibility = page == "logs" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPanel.Visibility = page == "settings" ? Visibility.Visible : Visibility.Collapsed;
        (PageTitleText.Text, PageSubtitleText.Text) = page switch
        {
            "comfy" => ("ComfyUI", "配置安装目录、监听方式、局域网访问和 Qwen 工作流。"),
            "client" => ("客户端安装", "生成安装提示词，让目标电脑的 AI 自动部署技能与 MCP。"),
            "logs" => ("运行日志", "查看 ComfyUI 输出、服务操作和错误信息。"),
            "settings" => ("设置", "查看本地数据、配置文件和日志位置。"),
            _ => ("概览", "查看 ComfyUI 服务、模型就绪状态和客户端入口。"),
        };
    }

    private void UpdateServiceStatus(ServiceStatus status)
    {
        StatusText.Text = status.Message;
        SidebarStatusText.Text = status.Message;
        OverviewHeadlineText.Text = status.Healthy ? "ComfyUI 正在运行" : status.Running ? "ComfyUI 正在启动" : "准备启动";
        var color = status.Healthy ? Color.FromRgb(46, 125, 90) : status.Running ? Color.FromRgb(183, 121, 40) : Color.FromRgb(152, 161, 154);
        var brush = new SolidColorBrush(color);
        StatusDot.Fill = brush;
        SidebarStatusDot.Fill = brush;
        StatusBadge.Background = status.Healthy ? new SolidColorBrush(Color.FromRgb(234, 243, 237)) : status.Running ? new SolidColorBrush(Color.FromRgb(250, 242, 226)) : new SolidColorBrush(Color.FromRgb(239, 241, 236));
        UpdateEndpointLabels();
    }

    private void UpdateEndpointLabels()
    {
        var host = _config.ListenMode == ListenMode.Lan && !string.IsNullOrWhiteSpace(_lanAddress)
            ? _lanAddress
            : "127.0.0.1";
        var endpoint = $"http://{host}:{_config.ComfyUiPort}";
        OverviewEndpointText.Text = endpoint;
        SidebarEndpointText.Text = _comfy.IsRunning ? endpoint : "ComfyUI 未运行";
    }

    private static void SetReadiness(TextBlock target, bool ready)
    {
        target.Text = ready ? "Ready" : "不可用";
        target.Foreground = new SolidColorBrush(ready ? Color.FromRgb(46, 125, 90) : Color.FromRgb(179, 77, 77));
    }

    private void OpenDataFolderButton_Click(object sender, RoutedEventArgs e) => OpenFolder(AppPaths.DataDirectory);

    private void OpenLogFolderButton_Click(object sender, RoutedEventArgs e) => OpenFolder(AppPaths.LogsDirectory);

    private void OpenConfigButton_Click(object sender, RoutedEventArgs e)
    {
        AppPaths.EnsureDataDirectories();
        if (!File.Exists(AppPaths.ConfigPath))
        {
            _configStore.Save(_config);
        }
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{AppPaths.ConfigPath}\"")
        {
            UseShellExecute = true,
        });
    }

    private void CopyLogButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(LogBox.Text)) return;
        NativeClipboard.TrySetText(new WindowInteropHelper(this).Handle, LogBox.Text, out _);
    }

    private void ClearLogButton_Click(object sender, RoutedEventArgs e) => LogBox.Clear();

    private static void OpenFolder(string path)
    {
        Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private static string LoadOrCreateDistributionToken()
    {
        try
        {
            if (File.Exists(AppPaths.DistributionTokenPath))
            {
                var existing = File.ReadAllText(AppPaths.DistributionTokenPath).Trim();
                if (existing.Length == 24 && existing.All(Uri.IsHexDigit)) return existing.ToLowerInvariant();
            }
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
            Directory.CreateDirectory(AppPaths.DataDirectory);
            File.WriteAllText(AppPaths.DistributionTokenPath, token + Environment.NewLine);
            return token;
        }
        catch
        {
            return Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        }
    }

    private void LoadCatalogChoices(string directory)
    {
        TargetPlatformCombo.Items.Clear();
        var catalogPath = Path.Combine(directory, "catalog.json");
        if (!File.Exists(catalogPath))
        {
            TargetPlatformCombo.Items.Add(new ComboBoxItem { Content = "未找到 catalog.json", Tag = "" });
            TargetPlatformCombo.SelectedIndex = 0;
            return;
        }
        var catalog = JsonSerializer.Deserialize<CatalogDocument>(File.ReadAllText(catalogPath));
        if (catalog is null) return;
        foreach (var entry in catalog.Entries.Values.OrderBy(item => item.Platform))
        {
            TargetPlatformCombo.Items.Add(new ComboBoxItem
            {
                Content = $"{entry.Label} · {entry.MinimumOs}+",
                Tag = entry.Platform,
            });
        }
        if (TargetPlatformCombo.Items.Count > 0) TargetPlatformCombo.SelectedIndex = 0;
    }

    private void ReadConfigFromUi()
    {
        if (!int.TryParse(ComfyPortBox.Text, out var comfyPort) || comfyPort is < 1 or > 65535)
            throw new InvalidOperationException("ComfyUI 端口无效。");
        if (!int.TryParse(DistributionPortBox.Text, out var distributionPort) || distributionPort is < 1 or > 65535)
            throw new InvalidOperationException("客户端分发端口无效。");
        var modeItem = ListenModeCombo.SelectedItem as ComboBoxItem;
        var mode = string.Equals(modeItem?.Tag?.ToString(), "Lan", StringComparison.OrdinalIgnoreCase)
            ? ListenMode.Lan
            : ListenMode.Local;
        _config = new HostConfig
        {
            SchemaVersion = 1,
            ComfyUiRoot = ComfyRootBox.Text.Trim(),
            PythonExecutable = _config.PythonExecutable,
            MainScript = _config.MainScript,
            ComfyUiPort = comfyPort,
            ListenMode = mode,
            LanAddress = _lanAddress ?? LanAddressBox.Text.Trim(),
            LanSubnet = _lanSubnet ?? LanSubnetBox.Text.Trim(),
            LanInterfaceAlias = _lanInterface ?? InterfaceAliasBox.Text.Trim(),
            ExtraArguments = ExtraArgsBox.Text.Trim(),
            DistributionPort = distributionPort,
            ClientDistDirectory = ClientDistBox.Text.Trim(),
        };
    }

    private void PopulateNetworkSelection()
    {
        foreach (var network in NetworkInterface.GetAllNetworkInterfaces()
                     .Where(item => item.OperationalStatus == OperationalStatus.Up &&
                                    item.NetworkInterfaceType != NetworkInterfaceType.Loopback))
        {
            foreach (var address in network.GetIPProperties().UnicastAddresses)
            {
                if (address.Address.AddressFamily != AddressFamily.InterNetwork ||
                    IPAddress.IsLoopback(address.Address)) continue;
                var prefix = address.PrefixLength;
                if (prefix is < 1 or > 32) continue;
                var mask = prefix == 0 ? 0u : uint.MaxValue << (32 - prefix);
                var bytes = address.Address.GetAddressBytes();
                var value = ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
                var networkValue = value & mask;
                var networkAddress = new IPAddress(new[]
                {
                    (byte)(networkValue >> 24), (byte)(networkValue >> 16), (byte)(networkValue >> 8), (byte)networkValue,
                });
                _lanAddress ??= address.Address.ToString();
                _lanSubnet ??= $"{networkAddress}/{prefix}";
                _lanInterface ??= network.Name;
                return;
            }
        }
    }

    private void CreateTrayIcon()
    {
        _tray = new Forms.NotifyIcon
        {
            Text = "Game UI Studio",
            Icon = System.Drawing.SystemIcons.Application,
            Visible = true,
        };
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("打开", null, (_, _) => RestoreWindow());
        menu.Items.Add("退出", null, async (_, _) => await ExitApplicationAsync());
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => RestoreWindow();
    }

    private void RestoreWindow()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private async void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_exitRequested) return;
        e.Cancel = true;
        Hide();
        AppendLog("Window hidden to tray.");
        await Task.CompletedTask;
    }

    private async Task ExitApplicationAsync()
    {
        _exitRequested = true;
        await StopServicesAsync();
        _tray?.Dispose();
        _tray = null;
        Application.Current.Shutdown();
    }

    private void SetButtonsForState(bool busy)
    {
        StartButton.IsEnabled = !busy && !_comfy.IsRunning;
        StopButton.IsEnabled = !busy && _comfy.IsRunning;
        RestartButton.IsEnabled = !busy;
        QwenButton.IsEnabled = !busy && _comfy.IsRunning;
    }

    private void AppendLog(string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => AppendLog(message), DispatcherPriority.Background);
            return;
        }
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        LogBox.AppendText(line + Environment.NewLine);
        LogBox.ScrollToEnd();
        try
        {
            File.AppendAllText(Path.Combine(AppPaths.LogsDirectory, $"host-{DateTime.Now:yyyyMMdd}.log"),
                line + Environment.NewLine);
        }
        catch
        {
            // Logging must not stop the launcher.
        }
    }

    private void Error(string title, Exception error)
    {
        AppendLog($"{title}: {error.Message}");
        MessageBox.Show(error.Message, title, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private static string SelectedTag(ComboBox combo)
    {
        return (combo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "";
    }

    private static void OpenUrl(string url)
    {
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }
}




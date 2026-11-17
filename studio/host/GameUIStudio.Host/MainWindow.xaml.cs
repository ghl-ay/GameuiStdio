using System.Diagnostics;
using System.Collections.Concurrent;
using System.Net.Http;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using System.Windows.Interop;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using GameUIStudio.Host.Services;
using GameUIStudio.Host.Services.Workbench;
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

public sealed class RecentSessionItem
{
    public string Title { get; init; } = "";
    public string Kind { get; init; } = "";
    public string Updated { get; init; } = "";
    public string Glyph { get; init; } = "";
}
public partial class MainWindow : Window
{
    private readonly HostConfigStore _configStore = new();
    private readonly ComfyUiService _comfy = new();
    private readonly FirewallService _firewall = new();
    private readonly WorkflowInstaller _workflowInstaller = new();
    private readonly ClientPromptBuilder _promptBuilder = new();
    private readonly StartupRegistrationService _startupRegistration = new();
    private readonly SemaphoreSlim _serviceOperationGate = new(1, 1);
    private readonly ConcurrentQueue<string> _pendingUiLogs = new();
    private readonly Channel<string> _logFileChannel = Channel.CreateBounded<string>(
        new BoundedChannelOptions(10_000)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });
    private readonly CancellationTokenSource _logWriterCts = new();
    private readonly DispatcherTimer _logFlushTimer;
    private readonly Task _logWriterTask;
    private ClientDistributionServer? _distribution;
    private WorkbenchStore? _studioStore;
    private GenerationRunner? _studioRunner;
    private StudioServer? _studioServer;
    private StudioWindow? _studioWindow;
    private bool _studioInitializing;
    private HostConfig _config = new();
    private Services.TrayIconService? _trayIcon;
    private bool _exitRequested;
    private bool _trayHintShown;
    private bool _trayUnavailable;
    private ServiceStatus? _lastServiceStatus;
    private BackendReadiness? _backendReadiness;
    private bool _backendChecking;
    private int _pendingUiLogCount;
    private int _visibleLogLength;
    private bool _initializingControls = true;
    private bool _suppressListenModeChange;
    private bool _suppressThemePreferenceChange;
    private bool _suppressStartupToggleChange;
    private bool _serviceBusy;
    private bool _startHidden;
    private readonly bool _launchedInBackground;
    private bool _autoStarting;
    private string? _autoStartError;
    private double? _lastStartupSeconds;
    private bool _backendCheckFailed;
    private volatile bool _workbenchWritesBlocked;
    private string? _outputDirectoryWarning;
    private DateTime? _lastBackendProbeAt;
    private bool? _firewallConfigured;
    private string? _lanAddress;
    private string? _lanSubnet;
    private string? _lanInterface;
    private bool _autoSelectLanInterface = true;
    private bool _suppressLanInterfaceChange;
    private const int MaxVisibleLogCharacters = 200_000;

    private sealed record LanInterfaceChoice(
        string Alias,
        string DisplayName,
        LanNetworkEndpoint? Endpoint,
        bool IsAutomatic)
    {
        public override string ToString() => DisplayName;
    }

    public MainWindow() : this(startHidden: false)
    {
    }

    public MainWindow(bool startHidden)
    {
        _launchedInBackground = startHidden;
        _startHidden = startHidden;
        InitializeComponent();
        if (startHidden)
        {
            // Window_Loaded 会在托盘注册成功后真正隐藏；先用透明和隐藏任务栏避免启动瞬间闪窗。
            Opacity = 0;
            ShowInTaskbar = false;
            ShowActivated = false;
        }
        ThemeManager.ThemeChanged += ThemeManager_ThemeChanged;
        Closed += (_, _) => ThemeManager.ThemeChanged -= ThemeManager_ThemeChanged;
        _comfy.LogReceived += AppendLog;
        _comfy.StatusChanged += status =>
        {
            if (Dispatcher.HasShutdownStarted) return;
            var wasHealthy = _lastServiceStatus is { Healthy: true };
            Dispatcher.BeginInvoke(() =>
            {
                UpdateServiceStatus(status);

                // 服务刚变成就绪时顺手探一次后端：否则概览页会一直停在「未检查」，
                // 用户看到「正在运行」却配着三张「未检查」卡片，很割裂。
                if (status.Healthy && !wasHealthy) _ = ProbeBackendsAsync(quiet: true);
            }, DispatcherPriority.Background);
        };
        _logFlushTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(120),
        };
        _logFlushTimer.Tick += (_, _) => FlushPendingLogs();
        _logFlushTimer.Start();
        _logWriterTask = Task.Run(WriteLogQueueAsync);
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _initializingControls = true;
        SetButtonsForState(true);
        try
        {
            AppPaths.EnsureDataDirectories();
            _config = _configStore.Load();
            if (string.IsNullOrWhiteSpace(_config.ClientDistDirectory))
                _config.ClientDistDirectory = AppPaths.ClientDistDirectory;
            if (string.IsNullOrWhiteSpace(_config.ComfyUiRoot))
                _config.ComfyUiRoot = ComfyUiService.DiscoverRoot() ?? "";
            PopulateControls();
            RefreshStartupRegistration(repair: true);
            CreateTrayIcon();
            LoadCatalogChoices(_config.ClientDistDirectory);
            AppendLog($"Data: {AppPaths.DataDirectory}");
            AppendLog($"Config: {AppPaths.ConfigPath}");
            DataDirectoryText.Text = AppPaths.DataDirectory;
            ConfigPathText.Text = AppPaths.ConfigPath;
            LogDirectoryText.Text = AppPaths.LogsDirectory;
            UpdateEndpointLabels();
            NavigateTo("overview");
            _configStore.Save(_config);
            _studioStore = CreateWorkbenchStore();
            _configStore.Save(_config);
            OutputDirectoryBox.Text = _studioStore.RootDirectory;
            OutputDirectoryStatusText.Text = _outputDirectoryWarning ?? "";
            _studioRunner = new GenerationRunner(_studioStore, () => _config);
            await _studioRunner.StartAsync();
            AppendLog($"Workbench: {_studioStore.RootDirectory}");
            try
            {
                if (_config.ListenMode == ListenMode.Lan)
                    ValidateNetworkSettings(_config);
                _studioServer = new StudioServer(_studioStore, _studioRunner, () => _workbenchWritesBlocked);
                await _studioServer.StartAsync(_config.ListenMode == ListenMode.Lan ? _config.LanAddress : null);
                AppendLog($"Workbench server: {_studioServer.Url}");
                if (_studioServer.LanUrl is not null) AppendLog($"Workbench LAN: {_studioServer.LanUrl}");
            }
            catch (Exception error)
            {
                AppendLog($"Workbench server auto-start failed: {error.Message}");
            }
        }
        finally
        {
            _initializingControls = false;
            SetButtonsForState(false);
            UpdateNetworkActionState();
            UpdateNetworkStatus();
            RefreshMcpPage();
            RefreshUpdateSkillPromptPreview();
            UpdateThemeControls();
            ApplyInitialVisibility();
        }

        _ = AutoStartServicesAsync();

        if (_config.ListenMode == ListenMode.Lan && _studioServer?.LanUrl is not null)
        {
            await RefreshFirewallStatusAsync(quiet: true);
            await RunLanSelfTestAsync(quiet: true);
        }
    }

    private void ApplyInitialVisibility()
    {
        if (!_startHidden) return;
        _startHidden = false;

        if (_trayIcon is { IsRegistered: true })
        {
            Hide();
            ShowInTaskbar = false;
            Opacity = 1;
            AppendLog("Background launch hidden to tray.");
            return;
        }

        // 托盘不可用时必须回退为可见窗口，否则后台启动会变成“看不见也找不到”的进程。
        ShowInTaskbar = true;
        Opacity = 1;
        WindowState = WindowState.Normal;
        Activate();
        AppendLog("Tray unavailable; background launch fell back to a visible window.");
    }

    private void RefreshStartupRegistration(bool repair)
    {
        try
        {
            if (repair && _startupRegistration.RepairIfNeeded())
                AppendLog("Startup registration path repaired for the current executable.");

            var enabled = _startupRegistration.IsRegistered();
            _suppressStartupToggleChange = true;
            StartupAtLoginToggle.IsChecked = enabled;
            StartupPreferenceSummaryText.Text = enabled ? "已加入启动项 · 静默托盘" : "未加入启动项";
            StartupRegistrationStatusText.Text = enabled
                ? $"已加入启动项：{StartupRegistrationService.CurrentExecutablePath()}"
                : "未加入启动项";
            StartupRegistrationStatusText.Foreground = enabled
                ? ThemeManager.GetBrush("SuccessBrush")
                : ThemeManager.GetBrush("MutedBrush");
        }
        catch (Exception error)
        {
            _suppressStartupToggleChange = true;
            StartupAtLoginToggle.IsChecked = false;
            StartupPreferenceSummaryText.Text = "启动项状态不可用";
            StartupRegistrationStatusText.Text = $"无法读取启动项：{error.Message}";
            StartupRegistrationStatusText.Foreground = ThemeManager.GetBrush("DangerBrush");
            AppendLog($"Startup registration read failed: {error.Message}");
        }
        finally
        {
            _suppressStartupToggleChange = false;
        }
    }

    private void StartupAtLoginToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_initializingControls || _suppressStartupToggleChange || !IsLoaded) return;
        SetStartupRegistration(StartupAtLoginToggle.IsChecked == true, useBalloon: false);
    }

    private bool SetStartupRegistration(bool enabled, bool useBalloon)
    {
        try
        {
            _startupRegistration.SetEnabled(enabled);
            RefreshStartupRegistration(repair: false);
            AppendLog(enabled ? "Startup registration enabled." : "Startup registration disabled.");
            return true;
        }
        catch (Exception error)
        {
            RefreshStartupRegistration(repair: false);
            AppendLog($"Startup registration update failed: {error.Message}");
            if (useBalloon)
                _trayIcon?.ShowBalloon("开机自启设置失败", error.Message);
            else
                Error("更新开机自启失败", error);
            return false;
        }
    }

    private void NotifyBackgroundStartupFailure(string message)
    {
        if (!_launchedInBackground) return;
        _trayIcon?.ShowBalloon("Game UI Studio 启动异常", $"{message}\n\n双击托盘图标打开窗口查看详情。");
    }

    private void Window_Activated(object? sender, EventArgs e)
    {
        if (!IsLoaded) return;
        RefreshRecentSessions();
        UpdateWindowSizeText();
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateWindowSizeText();
    }

    private void UpdateWindowSizeText()
    {
        if (TitleWindowSizeText is null) return;
        TitleWindowSizeText.Text = $"{ActualWidth:0} × {ActualHeight:0}";
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (WindowFrame is null || MaximizeButton is null) return;
        var maximized = WindowState == WindowState.Maximized;
        WindowFrame.CornerRadius = maximized ? new CornerRadius(0) : new CornerRadius(8);
        MaximizeButton.Content = maximized ? "❐" : "□";
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeButton_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
    private WorkbenchStore CreateWorkbenchStore()
    {
        var configured = (_config.OutputDirectory ?? "").Trim();
        var useDefault = string.IsNullOrWhiteSpace(configured);
        try
        {
            var path = useDefault
                ? WorkbenchStore.DefaultRootDirectory
                : WorkbenchDirectoryManager.ValidateConfiguredDirectory(configured);
            var store = new WorkbenchStore(path);
            if (useDefault) _config.OutputDirectory = store.RootDirectory;
            _outputDirectoryWarning = null;
            return store;
        }
        catch (Exception error) when (!useDefault)
        {
            _outputDirectoryWarning = $"配置的输出目录不可用，当前使用默认目录：{error.GetBaseException().Message}";
            AppendLog(_outputDirectoryWarning);
            return new WorkbenchStore(WorkbenchStore.DefaultRootDirectory);
        }
    }
    private void PopulateControls()
    {
        ComfyRootBox.Text = _config.ComfyUiRoot;
        ComfyPortBox.Text = _config.ComfyUiPort.ToString();
        SetThemePreferenceSelection(_config.ThemePreference);
        SetListenModeSelection(_config.ListenMode);
        ExtraArgsBox.Text = _config.ExtraArguments;
        ClientDistBox.Text = _config.ClientDistDirectory;
        OutputDirectoryBox.Text = _config.OutputDirectory ?? "";
        DistributionPortBox.Text = _config.DistributionPort.ToString();
        RefreshNetworkInterfaceChoices(_config.AutoSelectLanInterface, _config.LanInterfaceAlias);
        _config.LanAddress = _lanAddress ?? "";
        _config.LanSubnet = _lanSubnet ?? "";
        _config.LanInterfaceAlias = _lanInterface ?? "";
        TargetClientCombo.SelectedIndex = 0;
    }

    private async void StartButton_Click(object sender, RoutedEventArgs e)
    {
        var startedAt = Stopwatch.StartNew();
        await RunServiceOperationAsync("启动失败", async () =>
        {
            try
            {
                await StartServicesAsync("ComfyUI 正在启动…");
                _lastStartupSeconds = startedAt.Elapsed.TotalSeconds;
            }
            catch (Exception error)
            {
                _autoStartError = error.Message;
                UpdateServiceStatus(new ServiceStatus(false, false, "启动失败"));
                throw;
            }
        });
    }

    /// <summary>
    /// 应用启动后直接准备 ComfyUI，用户不再需要点左下角启动按钮。
    /// 如果启动失败，只把失败原因留在首页，并露出可重试的启动按钮。
    /// </summary>
    private async Task AutoStartServicesAsync()
    {
        if (_comfy.IsRunning)
        {
            await ProbeBackendsAsync(quiet: true);
            return;
        }

        if (string.IsNullOrWhiteSpace(_config.ComfyUiRoot))
        {
            _autoStartError = "未找到 ComfyUI 安装目录。请前往“设置 > ComfyUI 服务”选择目录。";
            UpdateServiceStatus(new ServiceStatus(false, false, "等待配置 ComfyUI"));
            NotifyBackgroundStartupFailure(_autoStartError);
            return;
        }

        if (!await _serviceOperationGate.WaitAsync(0)) return;

        _autoStarting = true;
        _autoStartError = null;
        _lastStartupSeconds = null;
        var startedAt = Stopwatch.StartNew();
        SetButtonsForState(true);
        UpdateServiceStatus(new ServiceStatus(true, false, "正在自动启动 ComfyUI…"));
        try
        {
            await StartServicesAsync("ComfyUI 正在自动启动…");
            _lastStartupSeconds = startedAt.Elapsed.TotalSeconds;
            AppendLog($"ComfyUI 自动启动完成，用时 {_lastStartupSeconds:0.0} 秒。");
        }
        catch (Exception error)
        {
            _autoStartError = error.Message;
            AppendLog($"ComfyUI 自动启动失败: {error.Message}");
            UpdateServiceStatus(new ServiceStatus(false, false, "自动启动失败"));
            NotifyBackgroundStartupFailure($"ComfyUI 自动启动失败：{error.Message}");
        }
        finally
        {
            _autoStarting = false;
            SetButtonsForState(false);
            RefreshRuntimeState();
            _serviceOperationGate.Release();
        }
    }

    private async Task StartServicesAsync(string statusMessage)
    {
        _autoStartError = null;
        _backendCheckFailed = false;
        RefreshLanEndpoint();
        ReadConfigFromUi();
        ValidateNetworkSettings(_config);
        await EnsureFirewallMatchesModeAsync(_config);
        _configStore.Save(_config);
        await EnsureStudioServerMatchesConfigAsync();
        UpdateServiceStatus(new ServiceStatus(true, false, statusMessage));
        await _comfy.StartAsync(_config);
        AppendLog("ComfyUI health check passed.");
        await StartDistributionAsync();
        await ProbeBackendsAsync(quiet: true);
        UpdateNetworkActionState();
        UpdateNetworkStatus();
    }

    private void ListenModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializingControls || _suppressListenModeChange || !IsLoaded) return;
        UpdateNetworkActionState();
        UpdateNetworkStatus();
    }

    private async void ApplyNetworkButton_Click(object sender, RoutedEventArgs e)
    {
        var appliedMode = _config.ListenMode;
        if (!await RunServiceOperationAsync("应用网络设置失败", ApplyNetworkSettingsAsync))
        {
            SetListenModeSelection(appliedMode);
            UpdateNetworkActionState();
        }
    }

    private void SetListenModeSelection(ListenMode mode)
    {
        _suppressListenModeChange = true;
        try
        {
            ListenModeCombo.SelectedIndex = mode == ListenMode.Lan ? 1 : 0;
        }
        finally
        {
            _suppressListenModeChange = false;
        }
    }

    private ListenMode SelectedListenMode =>
        string.Equals(SelectedTag(ListenModeCombo), "Lan", StringComparison.OrdinalIgnoreCase)
            ? ListenMode.Lan
            : ListenMode.Local;

    private bool HasPendingNetworkChanges =>
        IsLoaded &&
        (SelectedListenMode != _config.ListenMode ||
         _autoSelectLanInterface != _config.AutoSelectLanInterface ||
         !string.Equals(_lanAddress ?? "", _config.LanAddress, StringComparison.Ordinal) ||
         !string.Equals(LanSubnetBox.Text.Trim(), _config.LanSubnet, StringComparison.Ordinal) ||
         !string.Equals(_lanInterface ?? "", _config.LanInterfaceAlias, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 网络模式切换是一个事务：先验证并保存新配置，再按需重启 ComfyUI、重绑 MCP 与分发服务。
    /// 任一步失败都会恢复原配置和原服务监听，避免界面显示“局域网”但实际仍只监听 127.0.0.1。
    /// </summary>
    private async Task ApplyNetworkSettingsAsync()
    {
        var previous = CloneConfig(_config);
        var previousComfyRunning = _comfy.IsRunning;
        var previousDistributionRunning = _distribution?.IsRunning == true;
        var comfyMutationAttempted = false;
        var firewallMutationAttempted = false;
        var firewallMutationCanceled = false;
        var firewallChanged = false;

        var requested = CloneConfig(_config);
        try
        {
            RefreshLanEndpoint();
            ReadConfigFromUi(includePendingNetworkSelection: true);
            requested = CloneConfig(_config);
            ValidateNetworkSettings(requested);
            UpdateNetworkStatus("正在应用网络设置…", warning: true);

            var modeChanged = previous.ListenMode != requested.ListenMode;
            var requiresComfyRestart = previousComfyRunning && RequiresComfyRestart(previous, requested);
            var requiresExternalTakeover = requiresComfyRestart && _comfy.IsExternalRunning;
            if (modeChanged || requiresComfyRestart)
            {
                var target = requested.ListenMode == ListenMode.Lan
                    ? $"局域网（{requested.LanAddress}）"
                    : "仅本机（127.0.0.1）";
                var message = modeChanged
                    ? $"网络访问范围将切换为{target}，并同步重绑 ComfyUI、MCP 和客户端分发服务。"
                    : "ComfyUI 服务配置已发生变化，需要重新应用网络和服务设置。";
                if (requiresComfyRestart)
                    message += "\n\nComfyUI 将被重启，正在执行的生成任务会中断。";
                if (requiresExternalTakeover)
                    message += "\n\n检测到外部启动的 ComfyUI；继续后将关闭该进程，并由 Game UI Studio 重新启动。";
                message += "\n\n是否继续？";

                var confirmation = MessageBox.Show(
                    message,
                    "应用网络设置",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No);
                if (confirmation != MessageBoxResult.Yes)
                    throw new OperationCanceledException("已取消应用网络设置。");
            }

            if (requiresExternalTakeover)
            {
                UpdateServiceStatus(new ServiceStatus(true, false, "正在关闭外部 ComfyUI…"));
                await _comfy.StopExternalAsync(TimeSpan.FromSeconds(15));
                comfyMutationAttempted = true;
                AppendLog("External ComfyUI stopped for LAN takeover.");
            }

            if (requested.ListenMode == ListenMode.Local && previous.ListenMode == ListenMode.Lan)
            {
                NetworkApplyStatusText.Text = "正在请求管理员权限并移除旧防火墙规则…";
                NetworkApplyStatusText.Foreground = ThemeManager.GetBrush("WarningBrush");
                firewallMutationAttempted = true;
                try
                {
                    await _firewall.RemoveAsync(previous);
                    firewallChanged = true;
                }
                catch (OperationCanceledException)
                {
                    firewallMutationCanceled = true;
                    throw;
                }
            }

            if (previousComfyRunning && RequiresComfyRestart(previous, requested))
            {
                comfyMutationAttempted = true;
                UpdateServiceStatus(new ServiceStatus(true, false, "正在重启 ComfyUI 以应用网络设置…"));
                if (!await _comfy.StopAsync(TimeSpan.FromSeconds(15)))
                    throw new TimeoutException("ComfyUI 未能停止，无法应用网络设置。");
                await _comfy.StartAsync(requested);
            }

            _config = requested;
            _configStore.Save(_config);
            await EnsureStudioServerMatchesConfigAsync();
            if (previousComfyRunning || previousDistributionRunning)
                await StartDistributionAsync();

            if (_config.ListenMode == ListenMode.Lan)
            {
                var testMessage = await VerifyLanMcpAsync(_config);
                McpCheckResultText.Text = testMessage;
                AppendLog(testMessage);

                NetworkApplyStatusText.Text = "正在请求管理员权限并配置防火墙…";
                NetworkApplyStatusText.Foreground = ThemeManager.GetBrush("WarningBrush");
                firewallMutationAttempted = true;
                try
                {
                    await _firewall.ApplyAsync(requested);
                    firewallChanged = true;
                    _firewallConfigured = true;
                }
                catch (OperationCanceledException)
                {
                    firewallMutationCanceled = true;
                    throw;
                }
            }
            else
            {
                _firewallConfigured = null;
            }

            _configStore.Save(_config);
            UpdateEndpointLabels();
            UpdateNetworkActionState();
            UpdateNetworkStatus();
            RefreshMcpPage();
            AppendLog($"Network mode applied: {_config.ListenMode} {_config.LanAddress}:{StudioServer.PreferredPort}");
        }
        catch (OperationCanceledException) when (!comfyMutationAttempted && !firewallMutationAttempted && !firewallChanged)
        {
            _config = previous;
            ApplyConfigToControls(previous);
            UpdateNetworkActionState();
            UpdateNetworkStatus("已取消应用网络设置，当前配置未改变。", warning: true);
            throw;
        }
        catch (Exception error)
        {
            var rollbackErrors = await RestoreNetworkSettingsAsync(previous, requested, previousComfyRunning, previousDistributionRunning, comfyMutationAttempted);
            if (firewallChanged || firewallMutationAttempted && !firewallMutationCanceled)
            {
                try
                {
                    if (previous.ListenMode == ListenMode.Lan)
                        await _firewall.ApplyAsync(previous);
                    else
                        await _firewall.RemoveAsync(previous);
                }
                catch (Exception firewallError)
                {
                    rollbackErrors.Add($"防火墙恢复失败：{firewallError.GetBaseException().Message}");
                }
            }
            await RefreshFirewallStatusAsync(quiet: true);
            var detail = error.GetBaseException().Message;
            var rollback = rollbackErrors.Count == 0
                ? "原设置已恢复。"
                : $"原设置恢复时仍有问题：{string.Join("；", rollbackErrors)}";
            UpdateNetworkStatus($"网络设置未应用：{detail} · {rollback}", error: true);
            throw new InvalidOperationException($"网络设置未应用：{detail}\n{rollback}", error);
        }
    }

    private static void ValidateNetworkSettings(HostConfig config)
    {
        if (config.ComfyUiPort == config.DistributionPort ||
            config.ComfyUiPort == StudioServer.PreferredPort ||
            config.DistributionPort == StudioServer.PreferredPort)
        {
            throw new InvalidOperationException(
                $"端口不能重复：ComfyUI={config.ComfyUiPort}，客户端分发={config.DistributionPort}，MCP={StudioServer.PreferredPort}。");
        }

        if (config.ListenMode != ListenMode.Lan) return;
        if (!IPAddress.TryParse(config.LanAddress, out var address) || address.AddressFamily != AddressFamily.InterNetwork)
            throw new InvalidOperationException("没有检测到有效的局域网 IPv4 地址。");
        try
        {
            LanAddressPolicy.ValidateUnicast(address, nameof(config.LanAddress));
        }
        catch (ArgumentException error)
        {
            throw new InvalidOperationException(error.Message, error);
        }
        if (string.IsNullOrWhiteSpace(config.LanSubnet))
            throw new InvalidOperationException("没有检测到局域网子网。");
        if (string.IsNullOrWhiteSpace(config.LanInterfaceAlias))
            throw new InvalidOperationException("没有检测到局域网网络接口。");

        var network = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(item =>
            string.Equals(item.Name, config.LanInterfaceAlias, StringComparison.OrdinalIgnoreCase));
        if (network is null || network.OperationalStatus != OperationalStatus.Up)
            throw new InvalidOperationException($"网络接口“{config.LanInterfaceAlias}”当前不可用。");
        if (!network.GetIPProperties().UnicastAddresses.Any(item =>
                item.Address.AddressFamily == AddressFamily.InterNetwork && item.Address.Equals(address)))
        {
            throw new InvalidOperationException($"地址 {address} 不属于网络接口“{config.LanInterfaceAlias}”。");
        }
    }

    private static bool RequiresComfyRestart(HostConfig previous, HostConfig requested)
    {
        return previous.ListenMode != requested.ListenMode ||
               previous.ComfyUiPort != requested.ComfyUiPort ||
               !string.Equals(previous.ExtraArguments, requested.ExtraArguments, StringComparison.Ordinal) ||
               !string.Equals(previous.ComfyUiRoot, requested.ComfyUiRoot, StringComparison.OrdinalIgnoreCase) ||
               !string.Equals(previous.PythonExecutable, requested.PythonExecutable, StringComparison.OrdinalIgnoreCase) ||
               !string.Equals(previous.MainScript, requested.MainScript, StringComparison.OrdinalIgnoreCase);
    }

    private async Task EnsureStudioServerMatchesConfigAsync()
    {
        if (_studioStore is null || _studioRunner is null)
            throw new InvalidOperationException("创作台服务尚未初始化。");

        var expectedLan = _config.ListenMode == ListenMode.Lan ? _config.LanAddress : null;
        var current = _studioServer;
        if (current is { IsRunning: true } && StudioLanMatches(current.LanUrl, expectedLan)) return;

        if (current is not null)
        {
            _studioServer = null;
            await current.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        }

        var replacement = new StudioServer(_studioStore, _studioRunner, () => _workbenchWritesBlocked);
        await replacement.StartAsync(expectedLan);
        _studioServer = replacement;
        AppendLog($"MCP endpoint rebound: {replacement.Url}" +
                  (replacement.LanUrl is null ? "" : $" | LAN {replacement.LanUrl}"));
    }

    private static bool StudioLanMatches(string? currentLanUrl, string? expectedAddress)
    {
        if (string.IsNullOrWhiteSpace(expectedAddress)) return string.IsNullOrWhiteSpace(currentLanUrl);
        return Uri.TryCreate(currentLanUrl, UriKind.Absolute, out var uri) &&
               string.Equals(uri.Host, expectedAddress, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<List<string>> RestoreNetworkSettingsAsync(
        HostConfig previous,
        HostConfig requested,
        bool comfyWasRunning,
        bool distributionWasRunning,
        bool comfyMutationAttempted)
    {
        var errors = new List<string>();
        _config = previous;
        ApplyConfigToControls(previous);
        try
        {
            _configStore.Save(previous);
        }
        catch (Exception error)
        {
            errors.Add($"配置保存失败：{error.Message}");
        }

        if (comfyWasRunning && (comfyMutationAttempted || !_comfy.IsRunning))
        {
            try
            {
                if (_comfy.IsRunning && !await _comfy.StopAsync(TimeSpan.FromSeconds(15)))
                    throw new TimeoutException("ComfyUI 停止超时。");
                await _comfy.StartAsync(previous);
            }
            catch (Exception error)
            {
                errors.Add($"ComfyUI 恢复失败：{error.GetBaseException().Message}");
            }
        }

        try
        {
            await EnsureStudioServerMatchesConfigAsync();
        }
        catch (Exception error)
        {
            errors.Add($"MCP 端点恢复失败：{error.GetBaseException().Message}");
        }

        try
        {
            await StopDistributionAsync();
            if (distributionWasRunning)
                await StartDistributionAsync();
        }
        catch (Exception error)
        {
            errors.Add($"客户端分发页恢复失败：{error.GetBaseException().Message}");
        }

        UpdateEndpointLabels();
        UpdateNetworkActionState();
        UpdateNetworkStatus();
        RefreshMcpPage();
        return errors;
    }

    private void ApplyConfigToControls(HostConfig config)
    {
        ComfyRootBox.Text = config.ComfyUiRoot;
        ComfyPortBox.Text = config.ComfyUiPort.ToString();
        ExtraArgsBox.Text = config.ExtraArguments;
        ClientDistBox.Text = config.ClientDistDirectory;
        OutputDirectoryBox.Text = config.OutputDirectory ?? "";
        DistributionPortBox.Text = config.DistributionPort.ToString();
        RefreshNetworkInterfaceChoices(config.AutoSelectLanInterface, config.LanInterfaceAlias);
        SetThemePreferenceSelection(config.ThemePreference);
        SetListenModeSelection(config.ListenMode);
    }

    private async Task RunLanSelfTestAsync(bool quiet)
    {
        try
        {
            var message = await VerifyLanMcpAsync(_config);
            McpCheckResultText.Text = message;
            UpdateNetworkStatus();
            if (!quiet) AppendLog(message);
        }
        catch (Exception error)
        {
            var message = $"局域网已绑定，但本机自检失败：{error.GetBaseException().Message}";
            McpCheckResultText.Text = message;
            UpdateNetworkStatus(message, error: true);
            if (!quiet) Error("局域网自检失败", error);
            else AppendLog(message);
        }
    }

    private async Task RefreshFirewallStatusAsync(bool quiet)
    {
        if (_config.ListenMode != ListenMode.Lan)
        {
            _firewallConfigured = null;
            UpdateNetworkStatus();
            return;
        }

        try
        {
            _firewallConfigured = await _firewall.IsConfiguredAsync(_config);
            UpdateNetworkStatus();
        }
        catch (Exception error)
        {
            _firewallConfigured = null;
            UpdateNetworkStatus($"局域网已绑定，但无法读取防火墙状态：{error.GetBaseException().Message}", warning: true);
            if (!quiet) AppendLog($"Firewall status check failed: {error.Message}");
        }
    }

    private async Task EnsureFirewallMatchesModeAsync(HostConfig config)
    {
        if (config.ListenMode == ListenMode.Lan)
        {
            if (await _firewall.IsConfiguredAsync(config)) return;
            NetworkApplyStatusText.Text = "正在请求管理员权限并更新防火墙规则…";
            NetworkApplyStatusText.Foreground = ThemeManager.GetBrush("WarningBrush");
            await _firewall.ApplyAsync(config);
            _firewallConfigured = true;
            return;
        }

        if (await _firewall.HasAnyRulesAsync())
            await _firewall.RemoveAsync(config);
        _firewallConfigured = null;
    }

    private static async Task<string> VerifyLanMcpAsync(HostConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.LanAddress))
            throw new InvalidOperationException("没有可测试的局域网地址。");

        var endpoint = $"http://{config.LanAddress}:{StudioServer.PreferredPort}/mcp";
        using var handler = new HttpClientHandler { UseProxy = false };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        var payload = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = 1,
            method = "initialize",
            @params = new
            {
                protocolVersion = "2025-06-18",
                capabilities = new { },
                clientInfo = new { name = "game-ui-studio-self-test", version = "0" },
            },
        });
        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(endpoint, content);
        var body = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"{(int)response.StatusCode} {response.ReasonPhrase}: {body.Trim()}");
        using var document = JsonDocument.Parse(body);
        var serverName = document.RootElement.GetProperty("result").GetProperty("serverInfo").GetProperty("name").GetString();
        if (!string.Equals(serverName, "game-ui-studio", StringComparison.Ordinal))
            throw new InvalidOperationException($"MCP 自检返回了意外服务：{serverName ?? "(空)"}");
        return $"局域网自检通过 · {endpoint}";
    }

    private static HostConfig CloneConfig(HostConfig source) => new()
    {
        SchemaVersion = source.SchemaVersion,
        ComfyUiRoot = source.ComfyUiRoot,
        PythonExecutable = source.PythonExecutable,
        MainScript = source.MainScript,
        ComfyUiPort = source.ComfyUiPort,
        ListenMode = source.ListenMode,
        LanAddress = source.LanAddress,
        LanSubnet = source.LanSubnet,
        LanInterfaceAlias = source.LanInterfaceAlias,
        AutoSelectLanInterface = source.AutoSelectLanInterface,
        ExtraArguments = source.ExtraArguments,
        DistributionPort = source.DistributionPort,
        ClientDistDirectory = source.ClientDistDirectory,
        ThemePreference = source.ThemePreference,
        OutputDirectory = source.OutputDirectory ?? "",
    };

    private async Task<bool> RunServiceOperationAsync(string errorTitle, Func<Task> operation)
    {
        if (!await _serviceOperationGate.WaitAsync(0))
        {
            AppendLog("已有服务操作正在执行，请稍候。");
            return false;
        }

        var succeeded = false;
        SetButtonsForState(true);
        try
        {
            await operation();
            succeeded = true;
        }
        catch (OperationCanceledException)
        {
            AppendLog($"{errorTitle}: 已取消。");
        }
        catch (Exception error)
        {
            Error(errorTitle, error);
        }
        finally
        {
            SetButtonsForState(false);
            _serviceOperationGate.Release();
        }
        return succeeded;
    }

    private async Task StartDistributionAsync()
    {
        await StopDistributionAsync();
        if (!File.Exists(Path.Combine(_config.ClientDistDirectory, "catalog.json")))
        {
            AppendLog($"客户端 catalog 未找到，安装页未启动：{_config.ClientDistDirectory}");
            DistributionUrlText.Text = "未找到 catalog.json";
            return;
        }
        var publicHost = _config.ListenMode == ListenMode.Lan ? _lanAddress : "127.0.0.1";
        if (string.IsNullOrWhiteSpace(publicHost))
            throw new InvalidOperationException("局域网模式下没有检测到 IPv4 地址。");
        var bind = _config.ListenMode == ListenMode.Lan
            ? IPAddress.Parse(_config.LanAddress)
            : IPAddress.Loopback;
        _distribution = new ClientDistributionServer();
        var studioUrl = _config.ListenMode == ListenMode.Lan && !string.IsNullOrWhiteSpace(_lanAddress)
            ? $"http://{_lanAddress}:{StudioServer.PreferredPort}"
            : $"http://127.0.0.1:{StudioServer.PreferredPort}";
        await _distribution.StartAsync(bind, _config.DistributionPort, _config.ClientDistDirectory, publicHost, _config.ComfyUiPort, LoadOrCreateDistributionToken(), studioUrl);
        DistributionUrlText.Text = _distribution.PageUrl;
        AppendLog($"Client install page: {_distribution.PageUrl}");
        LoadCatalogChoices(_config.ClientDistDirectory);
        RefreshPromptPreview();
    }

    private async void StopButton_Click(object sender, RoutedEventArgs e)
    {
        await RunServiceOperationAsync("停止失败", StopServicesAsync);
    }

    /// <summary>
    /// 彻底退出：关托盘、停创作台服务、停 ComfyUI，然后结束进程。
    /// 因为关窗口只是最小化，必须有一个明确的退出入口，否则用户只能去任务管理器杀进程。
    /// </summary>
    private void ExitButton_Click(object sender, RoutedEventArgs e)
    {
        var confirmed = MessageBox.Show(
            "退出后将关闭 AI 创作台后台服务和 ComfyUI，正在生成的图片会被中断。\n\n确定退出吗？",
            "Game UI Studio",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);

        if (confirmed != MessageBoxResult.Yes) return;
        RequestExit();
    }

    private async Task StopServicesAsync()
    {
        UpdateServiceStatus(new ServiceStatus(true, false, "正在停止 ComfyUI…"));
        AppendLog("Stopping ComfyUI...");
        await StopDistributionAsync();
        var stopped = await _comfy.StopAsync(TimeSpan.FromSeconds(15));
        if (!stopped)
            throw new TimeoutException("ComfyUI 未能在限定时间内完全停止，请查看运行日志或任务管理器。");
        UpdateServiceStatus(new ServiceStatus(false, false, "未启动"));
        DistributionUrlText.Text = "启动服务后显示";
        AppendLog("Services stopped.");
    }

    private async Task StopDistributionAsync()
    {
        var distribution = _distribution;
        _distribution = null;
        if (distribution is null) return;
        try
        {
            await distribution.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (TimeoutException)
        {
            AppendLog("Client distribution page stop timed out; continuing.");
        }
        catch (Exception error)
        {
            AppendLog($"Client distribution page stop failed: {error.Message}");
        }
    }

    private async void RestartButton_Click(object sender, RoutedEventArgs e)
    {
        await RunServiceOperationAsync("重启失败", async () =>
        {
            AppendLog("Restarting services...");
            await StopServicesAsync();
            await StartServicesAsync("ComfyUI 正在重新启动…");
            AppendLog("Service restart completed.");
        });
    }

    private void RefreshRecentSessions()
    {
        if (_studioStore is null) return;
        try
        {
            var projects = _studioStore.ListProjects();
            var active = projects.FirstOrDefault();
            TitleProjectText.Text = active?.Name ?? "未命名项目";
            FooterOutputText.Text = $"输出 {_studioStore.RootDirectory}";

            var jobs = projects
                .SelectMany(project => _studioStore.ListJobs(project.Id, 12))
                .OrderByDescending(JobTime)
                .Take(4)
                .Select(ToRecentSession)
                .ToList();

            RecentSessionsList.ItemsSource = jobs;
            RecentSessionsEmptyText.Visibility = jobs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            RecentSessionsCountText.Text = jobs.Count == 0 ? "本地记录" : $"本地记录 · {jobs.Count} 条";

            var queue = _studioRunner?.ActiveJobCount ?? 0;
            FooterQueueText.Text = queue == 0 ? "队列空闲" : $"队列 {queue}";
        }
        catch (Exception error)
        {
            AppendLog($"最近会话读取失败: {error.Message}");
        }
    }

    private static RecentSessionItem ToRecentSession(StudioJob job)
    {
        var kind = RecentKindLabel(job);
        var title = job.Label?.Trim();
        if (string.IsNullOrWhiteSpace(title) && job.Generation?.Prompt is { Length: > 0 } prompt)
            title = prompt.Trim();
        if (string.IsNullOrWhiteSpace(title)) title = $"{kind}任务";
        if (title.Length > 42) title = title[..42].TrimEnd() + "…";

        return new RecentSessionItem
        {
            Title = title,
            Kind = kind,
            Updated = RelativeJobTime(job),
            Glyph = RecentGlyph(job),
        };
    }

    private static string RecentKindLabel(StudioJob job)
    {
        if (job.Generation is { } generation)
        {
            return generation.Mode switch
            {
                "page" => "整屏 UI",
                "component" => "组件",
                "panel" => "九宫格",
                "character" => "角色设计",
                "reference" => "参考构图",
                "qwen21" => "文生图",
                "qwen21-edit" => "参考改图",
                "moss" => "MOSS 文生图",
                "moss-layout" => "MOSS 排版",
                "moss-edit" => "MOSS 改图",
                _ => generation.Mode,
            };
        }
        return job.Tool switch
        {
            "cutout" => "抠图",
            "upscale" => "放大",
            "restyle" => "风格重绘",
            "local-edit" => "局部编辑",
            "crop" => "裁切",
            "outpaint" => "扩图",
            "decompose" => "组件拆解",
            _ => job.Tool,
        };
    }


    private static string RecentGlyph(StudioJob job)
    {
        if (job.Generation is { } generation)
        {
            return generation.Mode switch
            {
                "page" or "reference" => "▦",
                "component" or "panel" => "◇",
                "character" => "◉",
                _ => "✦",
            };
        }
        return job.Tool == "decompose" ? "▦" : "◇";
    }

    private static DateTime JobTime(StudioJob job)
    {
        var raw = job.FinishedAt ?? job.CreatedAt;
        return DateTimeOffset.TryParse(raw, out var parsed) ? parsed.LocalDateTime : DateTime.MinValue;
    }

    private static string RelativeJobTime(StudioJob job)
    {
        var time = JobTime(job);
        if (time == DateTime.MinValue) return "—";
        var age = DateTime.Now - time;
        if (age < TimeSpan.FromMinutes(1)) return "刚刚";
        if (age < TimeSpan.FromHours(1)) return $"{Math.Max(1, (int)age.TotalMinutes)} 分钟前";
        if (time.Date == DateTime.Today) return $"今天 {time:HH:mm}";
        if (time.Date == DateTime.Today.AddDays(-1)) return $"昨天 {time:HH:mm}";
        return time.ToString("M 月 d 日");
    }
    private async void OpenStudioButton_Click(object sender, RoutedEventArgs e)
    {
        await RunServiceOperationAsync("无法打开 AI 创作台", OpenStudioWindowAsync);
    }

    private async void LoadReferenceButton_Click(object sender, RoutedEventArgs e)
    {
        if (_studioStore is null)
        {
            await RunServiceOperationAsync("无法载入参考图", EnsureStudioServerAsync);
            if (_studioStore is null) return;
        }

        var project = _studioStore.ListProjects().FirstOrDefault()
                      ?? _studioStore.CreateProject("我的游戏", "本地游戏美术资产项目");
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "载入参考图",
            Filter = "图片文件|*.png;*.jpg;*.jpeg;*.webp|所有文件|*.*",
            Multiselect = false,
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var bytes = File.ReadAllBytes(dialog.FileName);
            WorkbenchAssetUpload.SaveFromBytes(_studioStore, project.Id, "reference", Path.GetFileName(dialog.FileName), bytes);
            RefreshRecentSessions();
            await RunServiceOperationAsync("无法打开 AI 创作台", OpenStudioWindowAsync);
        }
        catch (Exception error)
        {
            Error("载入参考图失败", error);
        }
    }

    private async void OpenAllSessionsButton_Click(object sender, RoutedEventArgs e)
    {
        await RunServiceOperationAsync("无法打开 AI 创作台", OpenStudioWindowAsync);
    }

    private async void RecentSessionButton_Click(object sender, RoutedEventArgs e)
    {
        await RunServiceOperationAsync("无法打开 AI 创作台", OpenStudioWindowAsync);
    }

    private void OpenOutputFolderButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            OpenFolder(_studioStore?.RootDirectory ?? AppPaths.DataDirectory);
        }
        catch (Exception error)
        {
            Error("无法打开输出目录", error);
        }
    }
    private void BrowseOutputDirectoryButton_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new Forms.FolderBrowserDialog
        {
            Description = "选择新的 Game UI Studio 工作区输出目录",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
            SelectedPath = _studioStore?.RootDirectory ?? WorkbenchStore.DefaultRootDirectory,
        };
        if (dialog.ShowDialog() == Forms.DialogResult.OK)
            OutputDirectoryBox.Text = dialog.SelectedPath;
    }

    private async void UseDefaultOutputDirectoryButton_Click(object sender, RoutedEventArgs e)
    {
        OutputDirectoryBox.Text = WorkbenchStore.DefaultRootDirectory;
        await ApplyOutputDirectoryFromUiAsync(OutputDirectoryBox.Text);
    }

    private async void ApplyOutputDirectoryButton_Click(object sender, RoutedEventArgs e)
        => await ApplyOutputDirectoryFromUiAsync(OutputDirectoryBox.Text);


    private void OpenOutputDirectoryButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            OpenFolder(_studioStore?.RootDirectory ?? WorkbenchStore.DefaultRootDirectory);
        }
        catch (Exception error)
        {
            Error("无法打开输出目录", error);
        }
    }

    private async Task ApplyOutputDirectoryFromUiAsync(string targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            OutputDirectoryStatusText.Text = "请输入输出目录。";
            return;
        }

        await RunServiceOperationAsync("切换输出目录失败", () => ApplyWorkbenchDirectoryAsync(targetPath));
    }

    private async Task ApplyWorkbenchDirectoryAsync(string targetPath)
    {
        if (_studioStore is null)
            throw new InvalidOperationException("工作区尚未初始化。");
        if (_studioRunner?.ActiveJobCount > 0)
            throw new InvalidOperationException("当前仍有运行中或排队中的任务，请等待任务完成或取消后再切换输出目录。");

        var source = _studioStore.RootDirectory;
        var normalizedTarget = Path.GetFullPath(targetPath.Trim());
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(Path.GetFullPath(source), normalizedTarget, comparison))
        {
            _config.OutputDirectory = normalizedTarget;
            _configStore.Save(_config);
            _outputDirectoryWarning = null;
            OutputDirectoryBox.Text = normalizedTarget;
            OutputDirectoryStatusText.Text = "当前已经使用这个输出目录。";
            RefreshRuntimeState();
            return;
        }

        var target = WorkbenchDirectoryManager.ValidateSwitch(source, normalizedTarget);
        var previousConfigOutput = _config.OutputDirectory;
        var previousWarning = _outputDirectoryWarning;
        var reopenStudio = _studioWindow is not null;

        _workbenchWritesBlocked = true;
        try
        {
            // 写入闸门生效后再复查一次，避免校验期间新任务或上传进入。
            if (_studioRunner?.ActiveJobCount > 0)
                throw new InvalidOperationException("当前仍有运行中或排队中的任务，请等待任务完成或取消后再切换输出目录。");

            if (reopenStudio)
            {
                _studioWindow!.Close();
                _studioWindow = null;
            }

            var servicesStoppedForSwitch = false;
            var targetCopyCreated = false;
            try
            {
                OutputDirectoryStatusText.Text = "正在暂停创作台服务并复制工作区…";
                await StopWorkbenchServicesAsync();
                servicesStoppedForSwitch = true;
                await WorkbenchDirectoryManager.CopyAtomicAsync(source, target);
                targetCopyCreated = true;
                await StartWorkbenchServicesAsync(target);
                _config.OutputDirectory = target;
                _configStore.Save(_config);
                _outputDirectoryWarning = null;
                OutputDirectoryBox.Text = target;
                OutputDirectoryStatusText.Text = "输出目录已切换，旧目录已保留。";
                RefreshRecentSessions();
                RefreshRuntimeState();
                RefreshMcpPage();
                AppendLog($"Workbench output directory changed: {source} -> {target}");
                if (reopenStudio) await OpenStudioWindowAsync();
            }
            catch (Exception error)
            {
                _config.OutputDirectory = previousConfigOutput;
                _outputDirectoryWarning = previousWarning;
                try
                {
                    _configStore.Save(_config);
                }
                catch (Exception saveError)
                {
                    AppendLog($"Output directory rollback config save failed: {saveError.Message}");
                }

                OutputDirectoryStatusText.Text = $"切换失败：{error.GetBaseException().Message}";
                if (!servicesStoppedForSwitch)
                {
                    OutputDirectoryStatusText.Text += "；旧服务未确认完全停止，未继续复制或启动替代服务。";
                    AppendLog("Output directory switch aborted because workbench services did not stop cleanly.");
                    RefreshRecentSessions();
                    RefreshRuntimeState();
                    RefreshMcpPage();
                    throw;
                }

                var targetStopped = false;
                try
                {
                    await StopWorkbenchServicesAsync();
                    targetStopped = true;
                }
                catch (Exception stopError)
                {
                    OutputDirectoryStatusText.Text += $"；新目录服务未确认停止，目标副本已保留：{stopError.GetBaseException().Message}";
                    AppendLog($"Failed target service cleanup failed: {stopError.GetBaseException().Message}");
                }

                if (targetStopped)
                {
                    if (targetCopyCreated)
                        WorkbenchDirectoryManager.CleanupFailedTarget(target);

                    try
                    {
                        await StartWorkbenchServicesAsync(source);
                        AppendLog("Workbench services restored to previous output directory.");
                        if (reopenStudio) await OpenStudioWindowAsync();
                    }
                    catch (Exception restoreError)
                    {
                        OutputDirectoryStatusText.Text += $"；旧目录服务恢复失败：{restoreError.GetBaseException().Message}";
                        AppendLog($"Workbench restore after output switch failed: {restoreError.GetBaseException().Message}");
                    }
                }

                OutputDirectoryBox.Text = source;
                RefreshRecentSessions();
                RefreshRuntimeState();
                RefreshMcpPage();
                throw;
            }
        }
        finally
        {
            _workbenchWritesBlocked = false;
        }
    }

    private async Task StopWorkbenchServicesAsync()
    {
        Exception? failure = null;

        var server = _studioServer;
        if (server is not null)
        {
            try
            {
                await server.DisposeAsync();
                _studioServer = null;
            }
            catch (Exception error)
            {
                failure = error;
            }
        }

        var runner = _studioRunner;
        if (runner is not null)
        {
            try
            {
                await runner.DisposeAsync();
                _studioRunner = null;
            }
            catch (Exception error)
            {
                failure ??= error;
            }
        }

        if (failure is null) _studioStore = null;
        if (failure is not null) throw failure;
    }

    private async Task StartWorkbenchServicesAsync(string rootDirectory)
    {
        var store = new WorkbenchStore(rootDirectory);
        var runner = new GenerationRunner(store, () => _config);
        StudioServer? server = null;
        try
        {
            await runner.StartAsync();
            server = new StudioServer(store, runner, () => _workbenchWritesBlocked);
            await server.StartAsync(_config.ListenMode == ListenMode.Lan ? _config.LanAddress : null);
        }
        catch
        {
            if (server is not null)
            {
                try { await server.DisposeAsync(); } catch { }
            }
            try { await runner.DisposeAsync(); } catch { }
            throw;
        }

        _studioStore = store;
        _studioRunner = runner;
        _studioServer = server;
        AppendLog($"Workbench rebound: {store.RootDirectory}");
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
        ReadConfigFromUi();
        await ProbeBackendsAsync(quiet: false);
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

    private void UpdateSkillPrompt_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) RefreshUpdateSkillPromptPreview();
    }

    private void RefreshUpdateSkillPromptPreview()
    {
        try
        {
            var platform = SelectedTag(UpdateSkillPlatformCombo);
            var client = SelectedTag(UpdateSkillClientCombo);
            if (string.IsNullOrWhiteSpace(platform) || string.IsNullOrWhiteSpace(client))
            {
                UpdateSkillPromptBox.Text = "请选择目标平台和 AI 客户端。";
                return;
            }
            UpdateSkillPromptBox.Text = _promptBuilder.BuildSkillUpdate(platform, client).Text;
            UpdateSkillCopyStatusText.Text = "";
        }
        catch (Exception error)
        {
            UpdateSkillPromptBox.Text = $"提示词生成失败：{error.Message}";
        }
    }

    private void CopyUpdateSkillPromptButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(UpdateSkillPromptBox.Text))
                RefreshUpdateSkillPromptPreview();

            var owner = new WindowInteropHelper(this).Handle;
            if (NativeClipboard.TrySetText(owner, UpdateSkillPromptBox.Text, out var clipboardError))
            {
                UpdateSkillCopyStatusText.Text = "已复制";
                AppendLog($"Copied skill update prompt: {SelectedTag(UpdateSkillPlatformCombo)} / {SelectedTag(UpdateSkillClientCombo)}.");
            }
            else
            {
                UpdateSkillCopyStatusText.Text = "剪贴板暂不可用，提示词已选中";
                UpdateSkillPromptBox.Focus();
                UpdateSkillPromptBox.SelectAll();
                AppendLog($"Skill update prompt clipboard copy failed: {clipboardError}");
            }
        }
        catch (Exception error)
        {
            UpdateSkillCopyStatusText.Text = "复制失败";
            Error("复制更新提示词失败", error);
        }
    }
    private async void OpenInstallPageButton_Click(object sender, RoutedEventArgs e)
    {
        await RunServiceOperationAsync("打开安装页失败", async () =>
        {
            RefreshLanEndpoint();
            ReadConfigFromUi();
            ValidateNetworkSettings(_config);
            await EnsureFirewallMatchesModeAsync(_config);
            if (_distribution is null) await StartDistributionAsync();
            if (_distribution is null) throw new InvalidOperationException("安装页没有启动。");
            OpenUrl(_distribution.PageUrl);
        });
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
        await RunServiceOperationAsync("防火墙配置失败", async () =>
        {
            ReadConfigFromUi();
            ValidateNetworkSettings(_config);
            if (string.IsNullOrWhiteSpace(_config.LanSubnet))
                throw new InvalidOperationException("没有检测到局域网子网。");
            await _firewall.ApplyAsync(_config);
            _configStore.Save(_config);
            _firewallConfigured = true;
            AppendLog($"Firewall rules applied for {_config.ComfyUiPort} and {_config.DistributionPort} from {_config.LanSubnet}.");
            UpdateNetworkStatus("防火墙规则已更新。");
        });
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
        await RunServiceOperationAsync("刷新 catalog 失败", async () =>
        {
            ReadConfigFromUi();
            ValidateNetworkSettings(_config);
            await EnsureFirewallMatchesModeAsync(_config);
            LoadCatalogChoices(_config.ClientDistDirectory);
            if (_distribution is not null) await StartDistributionAsync();
            MessageBox.Show("catalog 已刷新。", "Game UI Studio", MessageBoxButton.OK, MessageBoxImage.Information);
        });
    }

    private void SettingsSectionToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string section }) return;
        var target = SettingsPanelFor(section);
        if (target is null) return;

        if (target.Visibility == Visibility.Visible)
        {
            target.Visibility = Visibility.Collapsed;
            UpdateSettingsSectionToggleLabels();
            return;
        }

        ShowSettingsSection(section);
    }

    private void ShowSettingsSection(string section)
    {
        var target = SettingsPanelFor(section);
        if (target is null) return;

        ComfyDetailsPanel.Visibility = Visibility.Collapsed;
        NetworkDetailsPanel.Visibility = Visibility.Collapsed;
        WorkspaceDetailsPanel.Visibility = Visibility.Collapsed;
        AppearanceDetailsPanel.Visibility = Visibility.Collapsed;
        StartupDetailsPanel.Visibility = Visibility.Collapsed;
        AdvancedDetailsPanel.Visibility = Visibility.Collapsed;
        target.Visibility = Visibility.Visible;
        UpdateSettingsSectionToggleLabels();
    }

    private Border? SettingsPanelFor(string section) => section switch
    {
        "comfy" => ComfyDetailsPanel,
        "network" => NetworkDetailsPanel,
        "workspace" => WorkspaceDetailsPanel,
        "appearance" => AppearanceDetailsPanel,
        "startup" => StartupDetailsPanel,
        "advanced" => AdvancedDetailsPanel,
        _ => null,
    };

    private void UpdateSettingsSectionToggleLabels()
    {
        ComfySettingsToggleButton.Content = ComfyDetailsPanel.Visibility == Visibility.Visible ? "收起 ▴" : "展开 ▾";
        NetworkSettingsToggleButton.Content = NetworkDetailsPanel.Visibility == Visibility.Visible ? "收起 ▴" : "展开 ▾";
        WorkspaceSettingsToggleButton.Content = WorkspaceDetailsPanel.Visibility == Visibility.Visible ? "收起 ▴" : "展开 ▾";
        AppearanceSettingsToggleButton.Content = AppearanceDetailsPanel.Visibility == Visibility.Visible ? "收起 ▴" : "展开 ▾";
        StartupSettingsToggleButton.Content = StartupDetailsPanel.Visibility == Visibility.Visible ? "收起 ▴" : "展开 ▾";
        AdvancedSettingsToggleButton.Content = AdvancedDetailsPanel.Visibility == Visibility.Visible ? "收起 ▴" : "展开 ▾";
    }

    private void ThemeToggleButton_Click(object sender, RoutedEventArgs e)
    {
        var target = ThemeManager.IsDark ? AppThemePreference.Light : AppThemePreference.Dark;
        ApplyThemePreference(target);
    }

    private void ThemePreferenceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializingControls || _suppressThemePreferenceChange || !IsLoaded) return;
        if (ThemePreferenceCombo.SelectedItem is ComboBoxItem { Tag: string tag } &&
            Enum.TryParse<AppThemePreference>(tag, out var preference))
        {
            ApplyThemePreference(preference);
        }
    }

    private void ApplyThemePreference(AppThemePreference preference)
    {
        _config.ThemePreference = preference;
        ThemeManager.Apply(preference);
        try
        {
            _configStore.Save(_config);
        }
        catch (Exception error)
        {
            Error("保存主题设置失败", error);
        }
    }

    private void SetThemePreferenceSelection(AppThemePreference preference)
    {
        _suppressThemePreferenceChange = true;
        try
        {
            ThemePreferenceCombo.SelectedIndex = preference switch
            {
                AppThemePreference.Light => 1,
                AppThemePreference.Dark => 2,
                _ => 0,
            };
        }
        finally
        {
            _suppressThemePreferenceChange = false;
        }
    }

    private void UpdateThemeControls()
    {
        var preference = ThemeManager.Preference;
        var preferenceLabel = preference switch
        {
            AppThemePreference.Light => "明亮",
            AppThemePreference.Dark => "暗色",
            _ => "跟随系统",
        };
        var effectiveLabel = ThemeManager.IsDark ? "暗色" : "明亮";
        ThemePreferenceSummaryText.Text = $"{preferenceLabel} · 当前{effectiveLabel}";
        EffectiveThemeText.Text = $"当前实际效果：{effectiveLabel}";
        ThemeToggleIcon.Text = ThemeManager.IsDark ? "☀" : "☾";
        ThemeToggleButton.ToolTip = ThemeManager.IsDark ? "切换到明亮主题" : "切换到暗色主题";
        SetThemePreferenceSelection(preference);
    }

    private void ThemeManager_ThemeChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => ThemeManager_ThemeChanged(sender, e));
            return;
        }

        UpdateThemeControls();
        RefreshRuntimeState();
        UpdateNetworkStatus();
        RefreshMcpPage();
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string page }) NavigateTo(page);
    }

    private void NavigateTo(string page)
    {
        var overview = page == "overview";
        OverviewPanel.Visibility = overview ? Visibility.Visible : Visibility.Collapsed;
        ClientPanel.Visibility = page == "client" ? Visibility.Visible : Visibility.Collapsed;
        McpPanel.Visibility = page == "mcp" ? Visibility.Visible : Visibility.Collapsed;
        LogsPanel.Visibility = page == "logs" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPanel.Visibility = page == "settings" ? Visibility.Visible : Visibility.Collapsed;
        PageHost.Margin = new Thickness(34, 30, 34, 24);
        PageHeaderPanel.Visibility = Visibility.Visible;
        (PageTitleText.Text, PageSubtitleText.Text) = page switch
        {
            "client" => ("集成与客户端", "生成安装提示词，让目标电脑的 AI 自动部署技能与 MCP。"),
            "mcp" => ("MCP 服务", "查看 MCP 端点与连接状态，一键生成 AI 连接提示词。"),
            "logs" => ("运行日志", "查看 ComfyUI 输出、服务操作和错误信息。"),
            "settings" => ("设置", "先看摘要，展开卡片后再修改详细配置。"),
            _ => ("创作台", "环境已就绪。生成整屏界面，或从参考图拆出可复用的按钮、图标与面板。"),
        };
        if (overview)
        {
            RefreshRecentSessions();
            RefreshRuntimeState();
        }
        if (page == "mcp") RefreshMcpPage();
    }

    private string McpEndpointUrl
    {
        get
        {
            var baseUri = _studioServer?.IsRunning == true && !string.IsNullOrWhiteSpace(_studioServer.LanUrl) && McpPromptTargetRemote
                ? _studioServer.LanUrl
                : _studioServer?.Url;
            return $"{(string.IsNullOrWhiteSpace(baseUri) ? $"http://127.0.0.1:{StudioServer.PreferredPort}" : baseUri.TrimEnd('/'))}/mcp";
        }
    }

    private bool McpPromptTargetRemote =>
        McpPromptTargetCombo.SelectedItem is ComboBoxItem { Tag: "remote" };

    private void RefreshMcpPage()
    {
        var running = _studioServer is { IsRunning: true };
        McpStatusText.Text = running ? "运行中" : "未启动";
        McpStatusText.Foreground = running ? ThemeManager.GetBrush("SuccessBrush") : ThemeManager.GetBrush("WarningBrush");
        McpLocalUrlText.Text = running ? $"{_studioServer!.Url.TrimEnd('/')}/mcp" : $"http://127.0.0.1:{StudioServer.PreferredPort}/mcp";
        McpLanUrlText.Text = running && !string.IsNullOrWhiteSpace(_studioServer!.LanUrl)
            ? $"{_studioServer.LanUrl.TrimEnd('/')}/mcp"
            : "未开启（仅本机）";
        McpToolCountText.Text = running ? _studioServer!.McpToolCount.ToString() : "—";
        McpSessionCountText.Text = running ? _studioServer!.McpSessionCount.ToString() : "—";

        if (running) BuildMcpConnectPrompt();
        else McpPromptBox.Text = "启动服务后在此显示连接提示词。";
    }

    private void McpPromptTarget_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_studioServer is { IsRunning: true }) BuildMcpConnectPrompt();
    }

    private void BuildMcpConnectPrompt()
    {
        if (_studioServer is not { IsRunning: true })
        {
            McpPromptBox.Text = "启动服务后在此显示连接提示词。";
            return;
        }
        var remote = McpPromptTargetRemote;
        var endpoint = McpEndpointUrl;
        if (remote)
        {
            var lanEndpoint = string.IsNullOrWhiteSpace(_studioServer!.LanUrl)
                ? $"http://<主机局域网IP>:{StudioServer.PreferredPort}/mcp（当前未启用局域网，请先在“设置 > 网络与访问”中开启局域网模式）"
                : $"{_studioServer.LanUrl.TrimEnd('/')}/mcp";
            McpPromptBox.Text = $"""
请把下面的 MCP 服务接入你的配置，并验证连通后向我报告。

传输方式：Streamable HTTP
端点：{lanEndpoint}

步骤：
1. 在你的 MCP 配置中新增该服务（使用你支持的 Streamable HTTP/url 形式）。
2. 验证连接：向该端点 POST JSON-RPC initialize，预期返回 result.serverInfo.name = "game-ui-studio"。
3. 调用 tools/list，应返回 20 个 studio_* 工具（生成、图像工具、拆解、资产管理等）。
4. 调用 studio_health 工具，向我报告 ComfyUI 与后端就绪状态。
5. 新开会话后，直接用 studio_* 工具响应我的日常请求即可。

注意：局域网内该端点不校验 Token，仅在可信网络中使用。
""";
            return;
        }
        McpPromptBox.Text = """
请连接 Game UI Studio MCP（本机运行中），并验证连通后向我报告。

1. 检查你的 MCP 配置中是否已有 game-ui-studio 条目：
   - Codex: ~/.codex/config.toml 的 [mcp_servers.game-ui-studio]
   - Cursor: ~/.cursor/mcp.json 的 mcpServers["game-ui-studio"]
2. 若缺失，按下面内容添加（路径按实际安装位置调整；随包安装默认如下）：
   command = <Bun 路径>（随包安装为 ~/.game-ui-studio/runtime/bun/bun.exe）
   args = ['~/.game-ui-studio/bin/game-ui-studio-mcp.ts']
   env = { GAME_UI_STUDIO_API_URL = 'http://127.0.0.1:8191', GAME_UI_STUDIO_HOME = '~/.game-ui-studio' }
3. 先直接验证服务可用（无需重启）：
   POST __ENDPOINT__
   body: {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"self","version":"0"}}}
   预期返回 result.serverInfo.name = "game-ui-studio"。
4. 配置就绪后重启你的会话（MCP 在会话启动时加载）。
5. 新会话中调用 studio_health 工具并向我报告结果；此时你的工具清单应包含 22 个
   （20 个 studio_* 业务工具 + studio_upload_asset_file / studio_download_asset_file 两个本地文件工具）。
""".Replace("__ENDPOINT__", endpoint);
    }

    private async void McpCheckButton_Click(object sender, RoutedEventArgs e)
    {
        McpCheckButton.IsEnabled = false;
        McpCheckResultText.Text = "正在检测…";
        try
        {
            if (_studioServer is not { IsRunning: true })
                throw new InvalidOperationException("创作台服务未启动。");
            if (McpPromptTargetRemote && string.IsNullOrWhiteSpace(_studioServer.LanUrl))
                throw new InvalidOperationException("局域网端点未开启，请先切换到局域网并应用网络设置。");
            using var handler = new HttpClientHandler { UseProxy = !McpPromptTargetRemote };
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
            var endpoint = McpEndpointUrl;
            var initialize = new
            {
                jsonrpc = "2.0",
                id = 1,
                method = "initialize",
                @params = new
                {
                    protocolVersion = "2025-06-18",
                    capabilities = new { },
                    clientInfo = new { name = "launcher", version = "1.0" },
                },
            };
            using var response = await http.PostAsync(
                endpoint,
                new StringContent(JsonSerializer.Serialize(initialize), Encoding.UTF8, "application/json"));
            response.EnsureSuccessStatusCode();
            var body = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
            var version = body.GetProperty("result").GetProperty("protocolVersion").GetString();
            var toolCount = 0;
            if (response.Headers.TryGetValues("Mcp-Session-Id", out var sessionValues))
            {
                using var listRequest = new HttpRequestMessage(HttpMethod.Post, endpoint)
                {
                    Content = new StringContent(
                        JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 2, method = "tools/list", @params = new { } }),
                        Encoding.UTF8,
                        "application/json"),
                };
                listRequest.Headers.Add("Mcp-Session-Id", sessionValues.First());
                using var listResponse = await http.SendAsync(listRequest);
                var listBody = JsonSerializer.Deserialize<JsonElement>(await listResponse.Content.ReadAsStringAsync());
                toolCount = listBody.GetProperty("result").GetProperty("tools").GetArrayLength();
            }
            McpCheckResultText.Text = $"连接正常 · 协议 {version} · 工具 {toolCount} 个 · 检测时间 {DateTime.Now:HH:mm:ss}";
            RefreshMcpPage();
            if (McpPromptTargetRemote) UpdateNetworkStatus($"局域网自检通过 · {endpoint}");
        }
        catch (Exception error)
        {
            McpCheckResultText.Text = $"检测失败：{error.Message}";
        }
        finally
        {
            McpCheckButton.IsEnabled = true;
        }
    }

    private void McpCopyPromptButton_Click(object sender, RoutedEventArgs e)
    {
        var owner = new WindowInteropHelper(this).Handle;
        var prompt = McpPromptBox.Text;
        McpCopyStatusText.Text = NativeClipboard.TrySetText(owner, prompt, out _)
            ? "连接提示词已复制"
            : "剪贴板暂不可用，提示词已显示";
        if (McpCopyStatusText.Text != "连接提示词已复制")
        {
            McpPromptBox.Focus();
            McpPromptBox.SelectAll();
        }
    }

    private void McpCopyEndpointButton_Click(object sender, RoutedEventArgs e)
    {
        var owner = new WindowInteropHelper(this).Handle;
        McpCopyStatusText.Text = NativeClipboard.TrySetText(owner, McpEndpointUrl, out _)
            ? $"/mcp 地址已复制"
            : "剪贴板暂不可用";
    }

    private async Task OpenStudioWindowAsync()
    {
        if (_studioInitializing) return;
        _studioInitializing = true;
        try
        {
            var url = await EnsureStudioServerAsync();
            if (_studioWindow is { IsVisible: true })
            {
                _studioWindow.Activate();
                return;
            }
            _studioWindow = new StudioWindow(url);
            _studioWindow.Closed += (_, _) => { _studioWindow = null; RefreshRecentSessions(); };
            _studioWindow.Show();
        }
        catch (Exception error)
        {
            AppendLog($"Workbench start failed: {error.Message}");
            MessageBox.Show(error.Message, "无法打开 AI 创作台", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _studioInitializing = false;
        }
    }

    private async Task<string> EnsureStudioServerAsync()
    {
        _studioStore ??= new WorkbenchStore();
        _studioRunner ??= new GenerationRunner(_studioStore, () => _config);
        await _studioRunner.StartAsync();
        await EnsureStudioServerMatchesConfigAsync();
        AppendLog($"Workbench server: {_studioServer!.Url}");

        var health = await _studioRunner.GetHealthAsync();
        if (health.Ok)
        {
            // 走统一入口，不要再单独改这几个控件：否则头部徽章、左下角卡片
            // 和概览大标题会各自显示不同的文案。
            UpdateServiceStatus(new ServiceStatus(true, true, health.Message));
        }
        return _studioServer.Url;
    }

    private void UpdateServiceStatus(ServiceStatus status)
    {
        _lastServiceStatus = status;
        if (!status.Running)
        {
            _backendReadiness = null;
            _backendCheckFailed = false;
            _lastBackendProbeAt = null;
        }

        var color = status.Healthy
            ? ThemeManager.GetColor("SuccessBrush")
            : status.Running
                ? ThemeManager.GetColor("WarningBrush")
                : !string.IsNullOrWhiteSpace(_autoStartError)
                    ? ThemeManager.GetColor("DangerBrush")
                    : ThemeManager.GetColor("NeutralStatusBrush");
        var brush = new SolidColorBrush(color);
        StatusDot.Fill = brush;
        FooterStatusDot.Fill = brush;
        StatusDot.ToolTip = status.Message;
        FooterStatusDot.ToolTip = status.Message;
        OverviewHeadlineText.ToolTip = status.Message;

        _trayIcon?.SetTooltip(BuildTrayTooltip(status));

        UpdateEndpointLabels();
        RefreshRuntimeState();
    }

    private string BuildTrayTooltip(ServiceStatus status)
    {
        var state = status.Healthy
            ? "ComfyUI 已就绪"
            : status.Running
                ? "ComfyUI 正在启动"
                : !string.IsNullOrWhiteSpace(_autoStartError)
                    ? "ComfyUI 启动失败"
                    : "ComfyUI 未启动";
        return $"Game UI Studio · {state}";
    }

    private void RefreshRuntimeState()
    {
        var service = _lastServiceStatus;
        var readiness = _backendReadiness;
        var running = service?.Running == true;
        var healthy = service?.Healthy == true;
        var probed = readiness is { Probed: true };
        var fluxReady = probed && readiness!.FluxReady;
        var qwenReady = probed && readiness!.QwenReady;
        var mossReady = probed && readiness!.MossReady;
        var birefnetReady = probed && readiness!.BirefnetReady;
        var readyCount = (fluxReady ? 1 : 0) + (qwenReady ? 1 : 0) + (mossReady ? 1 : 0) + (birefnetReady ? 1 : 0);

        BackendScoreText.Text = $"{readyCount} / 4";

        if (healthy)
        {
            if (_backendChecking)
                SetStatusHeading("正在检查", ThemeManager.GetColor("WarningBrush"));
            else if (_backendCheckFailed)
                SetStatusHeading("检查失败", ThemeManager.GetColor("DangerBrush"));
            else if (probed)
                SetStatusHeading(
                    readyCount == 4 ? "已就绪" : readyCount > 0 ? "部分可用" : "需要处理",
                    readyCount == 4 ? ThemeManager.GetColor("SuccessBrush") : readyCount > 0 ? ThemeManager.GetColor("WarningBrush") : ThemeManager.GetColor("DangerBrush"));
            else
                SetStatusHeading("服务就绪", ThemeManager.GetColor("SuccessBrush"));
        }
        else if (running)
        {
            SetStatusHeading("正在启动", ThemeManager.GetColor("WarningBrush"));
        }
        else if (!string.IsNullOrWhiteSpace(_autoStartError))
        {
            SetStatusHeading("需要处理", ThemeManager.GetColor("DangerBrush"));
        }
        else
        {
            SetStatusHeading("未启动", ThemeManager.GetColor("Muted2Brush"));
        }

        if (probed)
        {
            var gpuName = string.IsNullOrWhiteSpace(readiness!.GpuName) ? "GPU 信息不可用" : CleanGpuName(readiness.GpuName);
            var used = Math.Max(0, readiness.VramTotalGb - readiness.VramFreeGb);
            GpuSummaryText.Text = gpuName;
            GpuSummaryText.ToolTip = gpuName;
            FooterVramText.Text = readiness.VramTotalGb > 0 ? $"显存 {used:0.#} / {readiness.VramTotalGb:0.#} GB" : "显存 —";
        }
        else
        {
            GpuSummaryText.Text = running ? (_backendChecking ? "正在读取设备信息…" : "尚未检查") : "等待 ComfyUI 启动";
            GpuSummaryText.ToolTip = null;
            FooterVramText.Text = "显存 —";
        }

        var queueCount = _studioRunner?.ActiveJobCount ?? 0;
        FooterQueueText.Text = queueCount == 0 ? "队列空闲" : $"队列 {queueCount}";
        FooterStartupText.Text = _lastStartupSeconds is double startup ? $"启动 {startup:0.0} s" : "启动 —";
        RuntimeStatusText.Text = BuildRuntimeText(running, healthy);
        LastCheckText.Text = FormatLastCheck();

        if (OverviewPanel.Visibility == Visibility.Visible)
        {
            PageSubtitleText.Text = healthy
                ? readyCount == 4
                    ? "环境已就绪。生成整屏界面，或从参考图拆出可复用的按钮、图标与面板。"
                    : "ComfyUI 已连接，正在检查模型后端。"
                : running
                    ? "正在自动准备本地创作环境。"
                    : "ComfyUI 未运行，请检查环境或启动服务。";
        }

        FooterOutputText.Text = _studioStore is null ? "输出 —" : $"输出 {_studioStore.RootDirectory}";
        if (!string.IsNullOrWhiteSpace(_outputDirectoryWarning))
        {
            FooterOutputText.Foreground = ThemeManager.GetBrush("DangerBrush");
            if (OverviewPanel.Visibility == Visibility.Visible)
                PageSubtitleText.Text = _outputDirectoryWarning;
        }
        else
        {
            FooterOutputText.Foreground = ThemeManager.GetBrush("Muted2Brush");
        }

        if (_backendChecking)
            SetBackendMessage("正在检查 FLUX 3 Klein、Qwen-Image 2.1、MOSS-Image、BiRefNet…", false);
        else if (readiness is { Message.Length: > 0 })
            SetBackendMessage(readiness.Message, _backendCheckFailed);
        else if (running)
            SetBackendMessage("服务已连接，正在等待模型状态检查。", false);
        else
            SetBackendMessage(_autoStartError ?? "ComfyUI 尚未运行。", !string.IsNullOrWhiteSpace(_autoStartError));

        QwenStatusText.Visibility = _backendChecking || _backendCheckFailed || !healthy || readyCount < 4
            ? Visibility.Visible
            : Visibility.Collapsed;
        UpdateActionAvailability();
    }

    private string FormatLastCheck()
    {
        if (_backendChecking) return "检查中";
        if (_lastBackendProbeAt is not { } checkedAt) return "未检查";
        var age = DateTime.Now - checkedAt;
        if (age < TimeSpan.FromMinutes(1)) return "刚刚检查";
        if (age < TimeSpan.FromHours(1)) return $"{Math.Max(1, (int)age.TotalMinutes)} 分钟前";
        return checkedAt.ToString("HH:mm");
    }

    private void SetStatusHeading(string heading, Color color)
    {
        OverviewHeadlineText.Text = heading;
        OverviewHeadlineText.Foreground = new SolidColorBrush(color);
    }

    private void SetBackendMessage(string message, bool error)
    {
        QwenStatusText.Text = message;
        QwenStatusText.ToolTip = message;
        QwenStatusText.Foreground = ThemeManager.GetBrush(error ? "DangerBrush" : "WarningBrush");
    }

    private string BuildRuntimeText(bool running, bool healthy)
    {
        if (_autoStarting) return "正在自动启动 ComfyUI，请稍候…";
        if (healthy)
            return _lastStartupSeconds is double seconds
                ? $"ComfyUI 运行中 · 启动 {seconds:0.0} s"
                : "ComfyUI 运行中 · 后台服务保持运行";
        if (running) return "ComfyUI 正在启动…";
        if (!string.IsNullOrWhiteSpace(_autoStartError)) return $"自动启动失败：{_autoStartError}";
        return "ComfyUI 未运行。";
    }

    private void UpdateActionAvailability()
    {
        var running = _lastServiceStatus?.Running == true;
        var healthy = _lastServiceStatus?.Healthy == true;
        var canInteract = !_serviceBusy && !_autoStarting;

        HeroOpenStudioButton.Content = healthy ? "进入创作台  →" : running ? "正在准备…" : "进入创作台  →";
        HeroOpenStudioButton.IsEnabled = healthy && canInteract;
        LoadReferenceButton.IsEnabled = healthy && canInteract;
        QwenButton.IsEnabled = running && canInteract && !_backendChecking;
        StartButton.Content = string.IsNullOrWhiteSpace(_autoStartError) ? "启动服务" : "重试启动";
        StartButton.Visibility = !running && !_autoStarting && !_serviceBusy ? Visibility.Visible : Visibility.Collapsed;
        StartButton.IsEnabled = !running && canInteract;
    }
    private static string CleanGpuName(string name)
        => name.Replace("cuda:0 ", "").Replace(" : cudaMallocAsync", "").Trim();


    /// <summary>
    /// 跑一次真实后端探测并刷新首页。结果来自 ComfyUI 状态检查脚本。
    /// </summary>
    private async Task ProbeBackendsAsync(bool quiet)
    {
        if (_backendChecking) return;
        if (!_comfy.IsRunning)
        {
            if (!quiet) SetBackendMessage("ComfyUI 未运行，无法检查后端。", true);
            return;
        }

        _backendChecking = true;
        _backendCheckFailed = false;
        RefreshRuntimeState();
        try
        {
            var result = await _comfy.CheckBackendsAsync(_config.ComfyUiPort);
            _backendReadiness = result;
            _backendCheckFailed = !result.Probed;
            _lastBackendProbeAt = DateTime.Now;
            if (!quiet) AppendLog(result.Message);
        }
        catch (Exception error)
        {
            _backendReadiness = BackendReadiness.Unavailable($"后端检查失败：{error.Message}");
            _backendCheckFailed = true;
            _lastBackendProbeAt = DateTime.Now;
            if (!quiet) Error("后端检查失败", error);
            else AppendLog($"后端自动检查失败: {error.Message}");
        }
        finally
        {
            _backendChecking = false;
            RefreshRuntimeState();
            SetButtonsForState(_serviceBusy);
        }
    }

    private void UpdateEndpointLabels()
    {
        var host = _config.ListenMode == ListenMode.Lan && !string.IsNullOrWhiteSpace(_lanAddress)
            ? _lanAddress
            : "127.0.0.1";
        var endpoint = $"http://{host}:{_config.ComfyUiPort}";
        FooterEndpointText.Text = "ComfyUI " + endpoint.Replace("http://", "");
        FooterEndpointText.ToolTip = endpoint;
    }
    private void UpdateNetworkActionState()
    {
        ApplyNetworkButton.Content = HasPendingNetworkChanges ? "保存并应用" : "重新应用网络设置";
        FirewallButton.IsEnabled = _config.ListenMode == ListenMode.Lan &&
                                    !HasPendingNetworkChanges &&
                                    _serviceOperationGate.CurrentCount > 0;
    }

    private void UpdateNetworkStatus(string? message = null, bool warning = false, bool error = false)
    {
        if (!string.IsNullOrWhiteSpace(message))
        {
            NetworkApplyStatusText.Text = message;
            NetworkApplyStatusText.Foreground = ThemeManager.GetBrush(error ? "DangerBrush" : warning ? "WarningBrush" : "SuccessBrush");
            return;
        }

        if (HasPendingNetworkChanges)
        {
            var current = _config.ListenMode == ListenMode.Lan ? "局域网" : "仅本机";
            var pending = SelectedListenMode == ListenMode.Lan ? "局域网" : "仅本机";
            var detail = SelectedListenMode == _config.ListenMode
                ? "网络接口或允许子网有未应用更改"
                : $"当前为{current}，待应用为{pending}";
            NetworkApplyStatusText.Text = $"有未应用更改：{detail}。请点击“保存并应用”。";
            NetworkApplyStatusText.Foreground = ThemeManager.GetBrush("WarningBrush");
            return;
        }

        if (_config.ListenMode == ListenMode.Lan && !string.IsNullOrWhiteSpace(_studioServer?.LanUrl))
        {
            var firewall = _firewallConfigured switch
            {
                true => "防火墙已配置",
                false => "防火墙规则缺失",
                _ => "防火墙状态未确认",
            };
            NetworkApplyStatusText.Text = $"局域网已启用 · {firewall} · {_studioServer.LanUrl.TrimEnd('/')}/mcp";
            NetworkApplyStatusText.Foreground = ThemeManager.GetBrush(_firewallConfigured == true ? "SuccessBrush" : "WarningBrush");
        }
        else if (_config.ListenMode == ListenMode.Lan)
        {
            NetworkApplyStatusText.Text = "局域网设置尚未生效，请点击“重新应用网络设置”。";
            NetworkApplyStatusText.Foreground = ThemeManager.GetBrush("WarningBrush");
        }
        else
        {
            NetworkApplyStatusText.Text = "当前：仅本机模式 · 如需远程访问，请选择局域网并保存并应用";
            NetworkApplyStatusText.Foreground = ThemeManager.GetBrush("NeutralStatusBrush");
        }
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

    private void ClearLogButton_Click(object sender, RoutedEventArgs e)
    {
        while (_pendingUiLogs.TryDequeue(out _))
            Interlocked.Decrement(ref _pendingUiLogCount);
        LogBox.Clear();
        _visibleLogLength = 0;
    }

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

    private void ReadConfigFromUi(bool includePendingNetworkSelection = false)
    {
        if (!int.TryParse(ComfyPortBox.Text, out var comfyPort) || comfyPort is < 1 or > 65535)
            throw new InvalidOperationException("ComfyUI 端口无效。");
        if (!int.TryParse(DistributionPortBox.Text, out var distributionPort) || distributionPort is < 1 or > 65535)
            throw new InvalidOperationException("客户端分发端口无效。");
        var mode = includePendingNetworkSelection ? SelectedListenMode : _config.ListenMode;
        _config = new HostConfig
        {
            SchemaVersion = 1,
            ComfyUiRoot = ComfyRootBox.Text.Trim(),
            PythonExecutable = _config.PythonExecutable,
            MainScript = _config.MainScript,
            ComfyUiPort = comfyPort,
            ListenMode = mode,
            LanAddress = _lanAddress ?? "",
            LanSubnet = LanSubnetBox.Text.Trim(),
            LanInterfaceAlias = _lanInterface ?? "",
            AutoSelectLanInterface = _autoSelectLanInterface,
            ExtraArguments = ExtraArgsBox.Text.Trim(),
            DistributionPort = distributionPort,
            ClientDistDirectory = ClientDistBox.Text.Trim(),
            OutputDirectory = _config.OutputDirectory ?? "",
            ThemePreference = _config.ThemePreference,
        };
    }

    private void RefreshLanEndpoint()
    {
        var preferredAlias = _lanInterface ?? _config.LanInterfaceAlias;
        RefreshNetworkInterfaceChoices(_autoSelectLanInterface, preferredAlias);

        _config.LanAddress = _lanAddress ?? "";
        _config.LanSubnet = _lanSubnet ?? "";
        _config.LanInterfaceAlias = _lanInterface ?? "";
        _config.AutoSelectLanInterface = _autoSelectLanInterface;
        UpdateEndpointLabels();
    }

    private void RefreshNetworkInterfaceChoices(bool automatic, string? preferredAlias)
    {
        var endpoints = LanNetworkEndpointSelector.GetAvailableEndpoints();
        var automaticEndpoint = endpoints.FirstOrDefault();
        var choices = new List<LanInterfaceChoice>
        {
            new(
                automaticEndpoint?.InterfaceAlias ?? "",
                automaticEndpoint is null
                    ? "自动选择（当前没有可用网卡）"
                    : $"自动选择（当前：{automaticEndpoint.InterfaceAlias} · {automaticEndpoint.Address}）",
                automaticEndpoint,
                IsAutomatic: true),
        };
        choices.AddRange(endpoints.Select(endpoint => new LanInterfaceChoice(
            endpoint.InterfaceAlias,
            BuildLanInterfaceLabel(endpoint),
            endpoint,
            IsAutomatic: false)));

        LanInterfaceChoice selected;
        if (automatic || string.IsNullOrWhiteSpace(preferredAlias))
        {
            selected = choices[0];
        }
        else
        {
            selected = choices.FirstOrDefault(choice =>
                !choice.IsAutomatic &&
                string.Equals(choice.Alias, preferredAlias, StringComparison.OrdinalIgnoreCase)) ??
                new LanInterfaceChoice(
                    preferredAlias,
                    $"{preferredAlias}（当前不可用）",
                    Endpoint: null,
                    IsAutomatic: false);
            if (!choices.Contains(selected)) choices.Add(selected);
        }

        _suppressLanInterfaceChange = true;
        try
        {
            LanInterfaceCombo.ItemsSource = choices;
            LanInterfaceCombo.SelectedItem = selected;
        }
        finally
        {
            _suppressLanInterfaceChange = false;
        }

        ApplyLanInterfaceChoice(selected);
    }

    private void LanInterfaceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializingControls || _suppressLanInterfaceChange || !IsLoaded) return;
        if (LanInterfaceCombo.SelectedItem is not LanInterfaceChoice choice) return;

        ApplyLanInterfaceChoice(choice);
        UpdateEndpointLabels();
        UpdateNetworkActionState();
        UpdateNetworkStatus();
    }

    private void ApplyLanInterfaceChoice(LanInterfaceChoice choice)
    {
        _autoSelectLanInterface = choice.IsAutomatic;
        if (choice.Endpoint is not null)
        {
            _lanAddress = choice.Endpoint.Address;
            _lanSubnet = choice.Endpoint.Subnet;
            _lanInterface = choice.Endpoint.InterfaceAlias;
        }
        else
        {
            _lanAddress = "";
            _lanSubnet = "";
            _lanInterface = choice.Alias;
        }

        LanAddressBox.Text = _lanAddress;
        LanSubnetBox.Text = _lanSubnet;
    }

    private static string BuildLanInterfaceLabel(LanNetworkEndpoint endpoint)
    {
        var type = endpoint.InterfaceType switch
        {
            NetworkInterfaceType.Wireless80211 => "WiFi",
            NetworkInterfaceType.Ethernet or
            NetworkInterfaceType.GigabitEthernet or
            NetworkInterfaceType.FastEthernetT or
            NetworkInterfaceType.FastEthernetFx => "以太网",
            _ => endpoint.InterfaceType.ToString(),
        };
        var state = endpoint.IsDefaultRoute
            ? " · 当前联网"
            : endpoint.HasDefaultGateway
                ? " · 有网关"
                : "";
        var virtualText = endpoint.IsVirtual ? " · 虚拟" : "";
        return $"{endpoint.InterfaceAlias} · {endpoint.Address} · {type}{state}{virtualText}";
    }

    private void CreateTrayIcon()
    {
        // 用自研的 Shell_NotifyIcon 封装：失败会写 tray.log，不再静默吞错。
        // 不做 Window_Closing 的阻塞，注册失败也不影响主流程。
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
        {
            AppendLog("托盘图标跳过：窗口句柄尚未创建。");
            return;
        }

        _trayIcon = new Services.TrayIconService(handle, "Game UI Studio · ComfyUI 未启动");
        if (_trayIcon.TryAdd())
        {
            _trayIcon.SetTooltip(BuildTrayTooltip(_lastServiceStatus ?? new ServiceStatus(false, false, "未启动")));
            AppendLog("托盘图标已注册。");
        }
        else
        {
            // 注册失败时不再依赖托盘，用户仍可通过任务栏找回程序。
            AppendLog("托盘图标注册失败，详见 logs\\tray.log；已改为任务栏最小化方式。");
            _trayIcon.Dispose();
            _trayIcon = null;
            _trayUnavailable = true;
            return;
        }

        // 托盘交互靠窗口过程接收 Shell_NotifyIcon 的回调消息，必须自己挂钩子。
        // 旧版用 WinForms.NotifyIcon 时有自带的 Click 事件，换成原生 API 后
        // 要手写这一段，否则图标看得见、点不动。
        var source = HwndSource.FromHwnd(handle);
        source?.AddHook(TrayMessageHook);
    }

    /// <summary>
    /// 窗口消息钩子：处理托盘图标回调与 explorer 重启后的重注册。
    /// </summary>
    private IntPtr TrayMessageHook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_trayIcon is not null && (uint)message == _trayIcon.TaskbarCreatedMessage)
        {
            // explorer 重启会把托盘清空，不重新 NIM_ADD 图标就永久消失了。
            AppendLog("检测到 explorer 重启，重新注册托盘图标。");
            _trayIcon.Recreate();
            return IntPtr.Zero;
        }

        if (message == Services.TrayIconService.WM_SHOW_MAIN_WINDOW)
        {
            // 第二个实例启动时投递过来的：把它当作一次「打开」，完整恢复任务栏按钮。
            RestoreWindow();
            handled = true;
            return IntPtr.Zero;
        }

        if (message != Services.TrayIconService.WM_TRAYICON) return IntPtr.Zero;

        // v4 协议：鼠标事件在 lParam 的低 16 位，wParam 的低位是图标 ID。
        var mouseMessage = (int)(lParam.ToInt64() & 0xFFFF);
        switch (mouseMessage)
        {
            case Services.TrayIconService.WM_LBUTTONUP:
            case Services.TrayIconService.WM_LBUTTONDBLCLK:
                RestoreWindow();
                break;
            case Services.TrayIconService.WM_RBUTTONUP:
                ShowTrayMenu();
                break;
        }

        handled = true;
        return IntPtr.Zero;
    }

    /// <summary>托盘右键菜单：打开、常用设置、服务操作和退出。</summary>
    private void ShowTrayMenu()
    {
        var menu = new ContextMenu();

        var open = new MenuItem { Header = "打开 Game UI Studio" };
        open.Click += (_, _) => RestoreWindow();
        menu.Items.Add(open);

        var studio = new MenuItem { Header = "打开创作台" };
        studio.Click += async (_, _) => await RunServiceOperationAsync("无法打开 AI 创作台", OpenStudioWindowAsync);
        menu.Items.Add(studio);

        menu.Items.Add(new Separator());

        var startup = new MenuItem
        {
            Header = "开机自启",
            IsCheckable = true,
            IsChecked = IsStartupRegisteredSafe(),
        };
        startup.Click += (_, _) =>
        {
            var requested = startup.IsChecked;
            if (!SetStartupRegistration(requested, useBalloon: true))
                startup.IsChecked = !requested;
        };
        menu.Items.Add(startup);

        var theme = new MenuItem { Header = "主题" };
        theme.Items.Add(CreateTrayThemeItem("跟随系统", AppThemePreference.System));
        theme.Items.Add(CreateTrayThemeItem("明亮", AppThemePreference.Light));
        theme.Items.Add(CreateTrayThemeItem("暗色", AppThemePreference.Dark));
        menu.Items.Add(theme);

        var comfy = new MenuItem { Header = "ComfyUI" };
        var serviceToggle = new MenuItem
        {
            Header = _comfy.IsRunning ? "停止服务" : "启动服务",
            IsEnabled = !_serviceBusy,
        };
        serviceToggle.Click += async (_, _) =>
        {
            if (_comfy.IsRunning)
                await RunServiceOperationAsync("停止失败", StopServicesAsync);
            else
                await RunServiceOperationAsync("启动失败", () => StartServicesAsync("ComfyUI 正在启动…"));
        };
        comfy.Items.Add(serviceToggle);

        var openComfy = new MenuItem { Header = "打开 ComfyUI 页面", IsEnabled = !_serviceBusy };
        openComfy.Click += (_, _) => OpenComfyUiFromTray();
        comfy.Items.Add(openComfy);
        menu.Items.Add(comfy);

        var settings = new MenuItem { Header = "打开设置" };
        settings.Click += (_, _) => OpenStartupSettings();
        menu.Items.Add(settings);

        var data = new MenuItem { Header = "打开数据目录" };
        data.Click += (_, _) => OpenFolderFromTray(AppPaths.DataDirectory, "数据目录");
        menu.Items.Add(data);

        var logs = new MenuItem { Header = "打开日志目录" };
        logs.Click += (_, _) => OpenFolderFromTray(AppPaths.LogsDirectory, "日志目录");
        menu.Items.Add(logs);

        menu.Items.Add(new Separator());

        var about = new MenuItem { Header = "关于 Game UI Studio" };
        about.Click += (_, _) => ShowAboutDialog();
        menu.Items.Add(about);

        var exit = new MenuItem { Header = "退出", IsEnabled = !_serviceBusy };
        exit.Click += (_, _) =>
        {
            if (_serviceBusy)
            {
                _trayIcon?.ShowBalloon("服务操作进行中", "请等待网络设置或服务启动完成后再退出。");
                return;
            }
            RequestExit();
        };
        menu.Items.Add(exit);

        // 菜单必须显式置前台，否则点别处关不掉（WPF 的已知行为）。
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;

        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero) SetForegroundWindow(handle);
    }

    private MenuItem CreateTrayThemeItem(string header, AppThemePreference preference)
    {
        var item = new MenuItem
        {
            Header = header,
            IsCheckable = true,
            IsChecked = _config.ThemePreference == preference,
        };
        item.Click += (_, _) => ApplyThemePreference(preference);
        return item;
    }

    private bool IsStartupRegisteredSafe()
    {
        try
        {
            return _startupRegistration.IsRegistered();
        }
        catch (Exception error)
        {
            AppendLog($"Startup registration read failed: {error.Message}");
            return false;
        }
    }

    private void OpenStartupSettings()
    {
        RestoreWindow();
        if (NavSettings.IsChecked != true) NavSettings.IsChecked = true;
        NavigateTo("settings");
        ShowSettingsSection("startup");
        Dispatcher.BeginInvoke(
            new Action(() => StartupSettingsCard.BringIntoView()),
            DispatcherPriority.Loaded);
    }

    private void OpenComfyUiFromTray()
    {
        try
        {
            OpenButton_Click(this, new RoutedEventArgs());
        }
        catch (Exception error)
        {
            AppendLog($"Open ComfyUI from tray failed: {error.Message}");
            _trayIcon?.ShowBalloon("无法打开 ComfyUI", error.Message);
        }
    }

    private void OpenFolderFromTray(string path, string label)
    {
        try
        {
            OpenFolder(path);
        }
        catch (Exception error)
        {
            AppendLog($"Open {label} from tray failed: {error.Message}");
            _trayIcon?.ShowBalloon($"无法打开{label}", error.Message);
        }
    }

    private void ShowAboutDialog()
    {
        MessageBox.Show(
            $"Game UI Studio 0.1.0\n\nWindows ComfyUI 主机与客户端安装中心\n\n数据目录：{AppPaths.DataDirectory}",
            "关于 Game UI Studio",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    /// <summary>托盘左键 / 菜单「打开」后，把窗口从托盘唤回前台。</summary>
    private void RestoreWindow()
    {
        if (_exitRequested) return;
        ShowInTaskbar = true;
        Show();
        WindowState = WindowState.Normal;
        Activate();

        // WPF 的 Activate() 在窗口刚恢复时不一定能抢到前台，用 Topmost 抖动
        // 配合 SetForegroundWindow 保证真的弹到最前。
        Topmost = true;
        Topmost = false;

        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero) SetForegroundWindow(handle);
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        // 真正退出走托盘菜单 / 「退出程序」按钮；点 × 只收进托盘，后台继续跑。
        if (_exitRequested) return;

        if (_trayUnavailable)
        {
            // 托盘注册失败时不能隐藏，否则窗口没了、托盘也没图标，用户找不到程序。
            // 退回最小化到任务栏保底。
            e.Cancel = true;
            WindowState = WindowState.Minimized;
            AppendLog("Window minimized to taskbar (tray unavailable).");
            return;
        }

        e.Cancel = true;
        Hide();
        AppendLog("Window hidden to tray.");

        if (!_trayHintShown && _trayIcon is { IsRegistered: true })
        {
            _trayHintShown = true;
            _trayIcon.ShowBalloon("Game UI Studio 仍在后台运行", "双击托盘图标可以重新打开窗口，右键可以退出。");
        }
    }

    private void RequestExit()
    {
        if (_exitRequested) return;
        _exitRequested = true;

        var tray = _trayIcon;
        _trayIcon = null;
        if (tray is not null)
        {
            try { tray.Dispose(); } catch { }
        }

        // 先从用户视野移除窗口和托盘，再在后台清理服务。
        // 原实现直接在 UI 线程 Wait 三个异步清理任务，最坏会冻结 10 秒以上。
        try { Hide(); } catch { }
        try { _studioWindow?.Hide(); } catch { }
        AppendLog("Application exit requested.");
        _ = CleanupAndExitAsync();
    }

    private async Task CleanupAndExitAsync()
    {
        var server = _studioServer;
        var runner = _studioRunner;
        _studioServer = null;
        _studioRunner = null;

        try
        {
            await Task.Run(async () =>
            {
                if (server is not null)
                {
                    try { await server.DisposeAsync().ConfigureAwait(false); }
                    catch (Exception error) { AppendLog($"Exit cleanup failed (studio server): {error.Message}"); }
                }

                if (runner is not null)
                {
                    try { await runner.DisposeAsync().ConfigureAwait(false); }
                    catch (Exception error) { AppendLog($"Exit cleanup failed (runner): {error.Message}"); }
                }

                try { await _comfy.StopAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
                catch (Exception error) { AppendLog($"Exit cleanup failed (ComfyUI): {error.Message}"); }
            });
        }
        catch (Exception error)
        {
            AppendLog($"Exit cleanup failed: {error.Message}");
        }
        finally
        {
            _studioStore = null;
            try { await StopLoggingAsync(); } catch { }

            // App.xaml 是 ShutdownMode="OnExplicitShutdown"，必须显式关停。
            if (!Dispatcher.HasShutdownStarted)
            {
                _ = Dispatcher.BeginInvoke(
                    new Action(() => Application.Current.Shutdown()),
                    DispatcherPriority.Background);
            }
        }
    }

    private void SetButtonsForState(bool busy)
    {
        _serviceBusy = busy;
        StopButton.IsEnabled = !busy && _comfy.IsRunning;
        RestartButton.IsEnabled = !busy;
        ComfyOpenButton.IsEnabled = !busy;
        BrowseRootButton.IsEnabled = !busy;
        DetectRootButton.IsEnabled = !busy;
        InstallWorkflowsButton.IsEnabled = !busy;
        BrowseClientDistButton.IsEnabled = !busy;
        OpenInstallPageButton.IsEnabled = !busy;
        RefreshCatalogButton.IsEnabled = !busy;
        ComfyRootBox.IsEnabled = !busy;
        ComfyPortBox.IsEnabled = !busy;
        ExtraArgsBox.IsEnabled = !busy;
        LanSubnetBox.IsEnabled = !busy;
        DistributionPortBox.IsEnabled = !busy;
        ClientDistBox.IsEnabled = !busy;

        ExitButton.IsEnabled = !busy;
        ListenModeCombo.IsEnabled = !busy;
        ApplyNetworkButton.IsEnabled = !busy;
        FirewallButton.IsEnabled = !busy && _config.ListenMode == ListenMode.Lan && !HasPendingNetworkChanges;
        UpdateActionAvailability();
    }

    private void AppendLog(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        _pendingUiLogs.Enqueue(line);
        _logFileChannel.Writer.TryWrite(line);
        if (Interlocked.Increment(ref _pendingUiLogCount) > 5_000 &&
            _pendingUiLogs.TryDequeue(out _))
        {
            Interlocked.Decrement(ref _pendingUiLogCount);
        }
    }

    private void FlushPendingLogs()
    {
        var batch = new StringBuilder();
        var count = 0;
        while (count < 600 && _pendingUiLogs.TryDequeue(out var line))
        {
            Interlocked.Decrement(ref _pendingUiLogCount);
            batch.AppendLine(line);
            count++;
        }
        if (batch.Length == 0) return;

        var text = batch.ToString();
        LogBox.AppendText(text);
        _visibleLogLength += text.Length;
        if (_visibleLogLength > MaxVisibleLogCharacters)
        {
            var existing = LogBox.Text;
            var keep = MaxVisibleLogCharacters * 4 / 5;
            var trimmed = existing.Length > keep ? existing[^keep..] : existing;
            LogBox.Text = trimmed;
            LogBox.CaretIndex = trimmed.Length;
            _visibleLogLength = trimmed.Length;
        }
        if (LogsPanel.Visibility == Visibility.Visible)
            LogBox.ScrollToEnd();
    }

    private async Task WriteLogQueueAsync()
    {
        var token = _logWriterCts.Token;
        try
        {
            while (await _logFileChannel.Reader.WaitToReadAsync(token).ConfigureAwait(false))
            {
                var batch = new StringBuilder();
                var count = 0;
                while (count < 500 && _logFileChannel.Reader.TryRead(out var line))
                {
                    batch.AppendLine(line);
                    count++;
                }
                if (batch.Length == 0) continue;
                try
                {
                    Directory.CreateDirectory(AppPaths.LogsDirectory);
                    await File.AppendAllTextAsync(
                        Path.Combine(AppPaths.LogsDirectory, $"host-{DateTime.Now:yyyyMMdd}.log"),
                        batch.ToString(),
                        token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    // Logging must not stop the launcher.
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task StopLoggingAsync()
    {
        _logFlushTimer.Stop();
        FlushPendingLogs();
        _logFileChannel.Writer.TryComplete();
        try
        {
            await Task.WhenAny(_logWriterTask, Task.Delay(TimeSpan.FromSeconds(1)));
        }
        catch
        {
        }
        _logWriterCts.Cancel();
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

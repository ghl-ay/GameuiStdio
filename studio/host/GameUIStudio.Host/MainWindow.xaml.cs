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

public partial class MainWindow : Window
{
    private readonly HostConfigStore _configStore = new();
    private readonly ComfyUiService _comfy = new();
    private readonly FirewallService _firewall = new();
    private readonly WorkflowInstaller _workflowInstaller = new();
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
    private string? _lanAddress;
    private string? _lanSubnet;
    private string? _lanInterface;
    private const int MaxVisibleLogCharacters = 200_000;

    public MainWindow()
    {
        InitializeComponent();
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
        _configStore.Save(_config);
        SetButtonsForState(false);
        _studioStore = new WorkbenchStore();
        _studioRunner = new GenerationRunner(_studioStore, () => _config);
        await _studioRunner.StartAsync();
        AppendLog($"Workbench: {_studioStore.RootDirectory}");
        try
        {
            _studioServer = new StudioServer(_studioStore, _studioRunner);
            await _studioServer.StartAsync(_config.ListenMode == ListenMode.Lan ? _config.LanAddress : null);
            AppendLog($"Workbench server: {_studioServer.Url}");
            if (_studioServer.LanUrl is not null) AppendLog($"Workbench LAN: {_studioServer.LanUrl}");
        }
        catch (Exception error)
        {
            AppendLog($"Workbench server auto-start failed: {error.Message}");
        }
    }

    private void PopulateControls()
    {
        ComfyRootBox.Text = _config.ComfyUiRoot;
        ComfyPortBox.Text = _config.ComfyUiPort.ToString();
        ListenModeCombo.SelectedIndex = _config.ListenMode == ListenMode.Lan ? 1 : 0;
        ExtraArgsBox.Text = _config.ExtraArguments;
        ClientDistBox.Text = _config.ClientDistDirectory;
        DistributionPortBox.Text = _config.DistributionPort.ToString();
        if (!string.IsNullOrWhiteSpace(_config.LanAddress))
        {
            _lanAddress ??= _config.LanAddress;
            _lanSubnet ??= _config.LanSubnet;
            _lanInterface ??= _config.LanInterfaceAlias;
        }
        _config.LanAddress = _lanAddress ?? "";
        _config.LanSubnet = _lanSubnet ?? "";
        _config.LanInterfaceAlias = _lanInterface ?? "";
        LanAddressBox.Text = _config.LanAddress;
        LanSubnetBox.Text = _config.LanSubnet;
        InterfaceAliasBox.Text = _config.LanInterfaceAlias;
        TargetClientCombo.SelectedIndex = 0;
    }

    private async void StartButton_Click(object sender, RoutedEventArgs e)
    {
        await RunServiceOperationAsync(
            "启动失败",
            () => StartServicesAsync("ComfyUI 正在启动…"));
    }

    private async Task StartServicesAsync(string statusMessage)
    {
        RefreshLanEndpoint();
        ReadConfigFromUi();
        _configStore.Save(_config);
        UpdateServiceStatus(new ServiceStatus(true, false, statusMessage));
        await _comfy.StartAsync(_config);
        AppendLog("ComfyUI health check passed.");
        await StartDistributionAsync();
    }

    private async Task RunServiceOperationAsync(string errorTitle, Func<Task> operation)
    {
        if (!await _serviceOperationGate.WaitAsync(0))
        {
            AppendLog("已有服务操作正在执行，请稍候。");
            return;
        }

        SetButtonsForState(true);
        try
        {
            await operation();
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
    }

    private async Task StartDistributionAsync()
    {
        await StopDistributionAsync();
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
        var studioUrl = _config.ListenMode == ListenMode.Lan && !string.IsNullOrWhiteSpace(_lanAddress)
            ? $"http://{_lanAddress}:{StudioServer.PreferredPort}"
            : $"http://127.0.0.1:{StudioServer.PreferredPort}";
        await _distribution.StartAsync(bind, _config.DistributionPort, _config.ClientDistDirectory, publicHost, _config.ComfyUiPort, LoadOrCreateDistributionToken(), studioUrl);
        DistributionUrlText.Text = _distribution.PageUrl;
        OverviewClientUrlText.Text = _distribution.PageUrl;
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
        OverviewClientUrlText.Text = "启动服务后生成安装页";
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
        if (page == "studio")
        {
            _ = OpenStudioWindowAsync();
            NavOverview.IsChecked = true;
            return;
        }

        OverviewPanel.Visibility = page == "overview" ? Visibility.Visible : Visibility.Collapsed;
        ComfyPanel.Visibility = page == "comfy" ? Visibility.Visible : Visibility.Collapsed;
        ClientPanel.Visibility = page == "client" ? Visibility.Visible : Visibility.Collapsed;
        McpPanel.Visibility = page == "mcp" ? Visibility.Visible : Visibility.Collapsed;
        LogsPanel.Visibility = page == "logs" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPanel.Visibility = page == "settings" ? Visibility.Visible : Visibility.Collapsed;
        PageHeaderPanel.Visibility = Visibility.Visible;
        (PageTitleText.Text, PageSubtitleText.Text) = page switch
        {
            "comfy" => ("ComfyUI", "配置安装目录、监听方式、局域网访问和 Qwen 工作流。"),
            "client" => ("客户端安装", "生成安装提示词，让目标电脑的 AI 自动部署技能与 MCP。"),
            "mcp" => ("MCP 服务", "查看 MCP 端点与连接状态，一键生成 AI 连接提示词。"),
            "logs" => ("运行日志", "查看 ComfyUI 输出、服务操作和错误信息。"),
            "settings" => ("设置", "查看本地数据、配置文件和日志位置。"),
            _ => ("概览", "查看 ComfyUI 服务、模型就绪状态和客户端入口。"),
        };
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
        McpStatusText.Foreground = running ? new SolidColorBrush(Color.FromRgb(24, 132, 82)) : new SolidColorBrush(Color.FromRgb(166, 106, 36));
        McpLocalUrlText.Text = running ? $"{_studioServer!.Url.TrimEnd('/')}/mcp" : $"http://127.0.0.1:{StudioServer.PreferredPort}/mcp";
        McpLanUrlText.Text = running && !string.IsNullOrWhiteSpace(_studioServer!.LanUrl)
            ? $"{_studioServer.LanUrl.TrimEnd('/')}/mcp"
            : "未启用局域网";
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
                ? $"http://<主机局域网IP>:{StudioServer.PreferredPort}/mcp（当前未启用局域网，请先在 ComfyUI 页开启局域网模式）"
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
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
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
            _studioWindow.Closed += (_, _) => _studioWindow = null;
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
        if (_studioServer?.IsRunning == true) return _studioServer.Url;
        _studioStore ??= new WorkbenchStore();
        _studioRunner ??= new GenerationRunner(_studioStore, () => _config);
        await _studioRunner.StartAsync();
        _studioServer ??= new StudioServer(_studioStore, _studioRunner);
        if (!_studioServer.IsRunning) await _studioServer.StartAsync(_config.ListenMode == ListenMode.Lan ? _config.LanAddress : null);
        AppendLog($"Workbench server: {_studioServer.Url}");

        var health = await _studioRunner.GetHealthAsync();
        if (health.Ok)
        {
            // 走统一入口，不要再单独改这几个控件：否则头部徽章、左下角卡片
            // 和概览大标题会各自显示不同的文案。
            UpdateServiceStatus(new ServiceStatus(true, true, health.Message));
            SidebarEndpointText.Text = health.ComfyUrl;
        }
        return _studioServer.Url;
    }

    private void UpdateServiceStatus(ServiceStatus status)
    {
        _lastServiceStatus = status;

        // 服务停止时后端状态必然失效，清回「未检查」，避免残留上一次的 Ready。
        if (!status.Running) _backendReadiness = null;

        StatusText.Text = status.Message;
        SidebarStatusText.Text = status.Message;
        OverviewHeadlineText.Text = status.Healthy ? "ComfyUI 正在运行" : status.Running ? "ComfyUI 正在启动" : "准备启动";
        var color = status.Healthy ? Color.FromRgb(49, 88, 214) : status.Running ? Color.FromRgb(166, 106, 36) : Color.FromRgb(139, 152, 174);
        var brush = new SolidColorBrush(color);
        StatusDot.Fill = brush;
        SidebarStatusDot.Fill = brush;
        StatusBadge.Background = status.Healthy ? new SolidColorBrush(Color.FromRgb(234, 238, 255)) : status.Running ? new SolidColorBrush(Color.FromRgb(250, 242, 226)) : new SolidColorBrush(Color.FromRgb(237, 241, 248));

        // 服务停了，后端探测结论也就作废了：清掉头部那行，否则会残留
        // 「FLUX 3 Klein 与 Qwen-Image 2.1 均已就绪」这种过期信息。
        if (!status.Running)
        {
            _backendReadiness = null;
            QwenStatusText.Text = "后端状态未检查";
            SetReadinessIdle(FluxReadinessText);
            SetReadinessIdle(QwenReadinessText);
            SetReadinessIdle(BirefnetReadinessText);
        }

        UpdateEndpointLabels();
        RefreshDevicePanel();
    }

    /// <summary>
    /// 渲染「运行设备 / 模型后端」面板。
    ///
    /// 这里的关键是设备面板要跟着服务状态走：服务已经运行但还没探测过后端时，
    /// 显示「检查中/未检查」而不是「等待 ComfyUI 启动」——后者只在服务确实没起来时才对。
    /// 之前的实现把这两件事混在一处，于是出现过「ComfyUI 正在运行」和
    /// 「等待 ComfyUI 启动」同时出现在屏幕上的矛盾画面。
    /// </summary>
    private void RefreshDevicePanel()
    {
        var service = _lastServiceStatus;

        if (_backendReadiness is { Probed: true } readiness)
        {
            GpuSummaryText.Text = string.IsNullOrWhiteSpace(readiness.GpuName)
                ? "GPU 信息不可用"
                : CleanGpuName(readiness.GpuName);
            GpuVramText.Text = readiness.VramTotalGb > 0
                ? $"{readiness.VramTotalGb:0.##} GB 显存 · {readiness.VramFreeGb:0.##} GB 可用"
                : "";

            SetBackendRow(PanelFluxDot, PanelFluxText, readiness.FluxReady);
            SetBackendRow(PanelQwenDot, PanelQwenText, readiness.QwenReady);
            SetBackendRow(PanelBirefnetDot, PanelBirefnetText, readiness.BirefnetReady);
            return;
        }

        // 没探测过：服务在跑就说明「还没检查」，没跑才是「等待启动」。
        GpuSummaryText.Text = service is { Running: true }
            ? (_backendChecking ? "正在读取设备信息…" : "尚未检查")
            : "等待 ComfyUI 启动";
        GpuVramText.Text = service is { Running: true } && !_backendChecking
            ? "点「检查全部后端」读取显卡与模型状态"
            : "";

        var idleText = service is { Running: true } ? "未检查" : "—";
        SetBackendRowIdle(PanelFluxDot, PanelFluxText, idleText);
        SetBackendRowIdle(PanelQwenDot, PanelQwenText, idleText);
        SetBackendRowIdle(PanelBirefnetDot, PanelBirefnetText, idleText);
    }

    private static string CleanGpuName(string name)
        => name.Replace("cuda:0 ", "").Replace(" : cudaMallocAsync", "").Trim();

    private static void SetBackendRow(System.Windows.Shapes.Ellipse dot, TextBlock text, bool ready)
    {
        dot.Fill = new SolidColorBrush(ready ? Color.FromRgb(47, 125, 98) : Color.FromRgb(200, 75, 86));
        text.Text = ready ? "就绪" : "缺失";
        text.Foreground = new SolidColorBrush(ready ? Color.FromRgb(47, 125, 98) : Color.FromRgb(200, 75, 86));
    }

    private static void SetBackendRowIdle(System.Windows.Shapes.Ellipse dot, TextBlock text, string label)
    {
        dot.Fill = new SolidColorBrush(Color.FromRgb(182, 191, 206));
        text.Text = label;
        text.Foreground = new SolidColorBrush(Color.FromRgb(102, 112, 133));
    }

    /// <summary>
    /// 跑一次后端探测并刷新界面。服务刚就绪时自动调用，用户不必手动点按钮。
    /// </summary>
    private async Task ProbeBackendsAsync(bool quiet)
    {
        if (_backendChecking) return;
        if (!_comfy.IsRunning)
        {
            if (!quiet) QwenStatusText.Text = "ComfyUI 未运行，无法检查后端。";
            return;
        }

        _backendChecking = true;
        try
        {
            QwenStatusText.Text = "正在检查 FLUX 3 / Qwen 2.1 / BiRefNet…";
            RefreshDevicePanel();

            var result = await _comfy.CheckBackendsAsync(_config.ComfyUiPort);
            _backendReadiness = result;

            QwenStatusText.Text = result.Message;
            SetReadiness(FluxReadinessText, result.FluxReady);
            SetReadiness(QwenReadinessText, result.QwenReady);
            SetReadiness(BirefnetReadinessText, result.BirefnetReady);
            RefreshDevicePanel();

            if (!quiet) AppendLog(result.Message);
        }
        catch (Exception error)
        {
            _backendReadiness = null;
            QwenStatusText.Text = "后端检查失败";
            SetReadiness(FluxReadinessText, false);
            SetReadiness(QwenReadinessText, false);
            SetReadiness(BirefnetReadinessText, false);
            RefreshDevicePanel();
            if (!quiet) Error("后端检查失败", error);
            else AppendLog($"后端自动检查失败: {error.Message}");
        }
        finally
        {
            _backendChecking = false;
            SetButtonsForState(false);
        }
    }

    private void UpdateEndpointLabels()
    {
        var host = _config.ListenMode == ListenMode.Lan && !string.IsNullOrWhiteSpace(_lanAddress)
            ? _lanAddress
            : "127.0.0.1";
        var endpoint = $"http://{host}:{_config.ComfyUiPort}";
        OverviewEndpointText.Text = endpoint;

        // 左下角那行只负责显示地址，状态由 SidebarStatusText 表达。
        // 之前这里在未运行时写死「ComfyUI 未运行」，会把上面更精确的状态文案
        // （比如「ComfyUI 停止超时，仍在运行」）覆盖掉，两行自相矛盾。
        SidebarEndpointText.Text = _comfy.IsRunning ? endpoint : "ComfyUI 未运行";
    }

    private static void SetReadiness(TextBlock target, bool ready)
    {
        target.Text = ready ? "Ready" : "不可用";
        target.Foreground = new SolidColorBrush(ready ? Color.FromRgb(49, 88, 214) : Color.FromRgb(200, 75, 86));
    }

    private static void SetReadinessIdle(TextBlock target)
    {
        target.Text = "未检查";
        target.Foreground = new SolidColorBrush(Color.FromRgb(102, 112, 133));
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

    private void RefreshLanEndpoint()
    {
        var preferredAlias = _lanInterface ?? _config.LanInterfaceAlias;
        _lanAddress = null;
        _lanSubnet = null;
        _lanInterface = null;
        PopulateNetworkSelection(preferredAlias);

        if (string.IsNullOrWhiteSpace(_lanAddress))
        {
            _lanAddress = _config.LanAddress;
            _lanSubnet = _config.LanSubnet;
            _lanInterface = _config.LanInterfaceAlias;
        }

        _config.LanAddress = _lanAddress ?? "";
        _config.LanSubnet = _lanSubnet ?? "";
        _config.LanInterfaceAlias = _lanInterface ?? "";
        LanAddressBox.Text = _config.LanAddress;
        LanSubnetBox.Text = _config.LanSubnet;
        InterfaceAliasBox.Text = _config.LanInterfaceAlias;
    }

    private void PopulateNetworkSelection(string? preferredAlias = null)
    {
        var networks = NetworkInterface.GetAllNetworkInterfaces()
            .Where(item => item.OperationalStatus == OperationalStatus.Up &&
                           item.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .ToList();
        var preferred = !string.IsNullOrWhiteSpace(preferredAlias)
            ? networks.FirstOrDefault(item => string.Equals(item.Name, preferredAlias, StringComparison.OrdinalIgnoreCase))
            : null;
        var candidates = new List<NetworkInterface>();
        if (preferred is not null) candidates.Add(preferred);
        candidates.AddRange(networks
            .Where(item => preferred is null || item.Id != preferred.Id)
            .OrderBy(item => IsVirtualNetwork(item) ? 2 : item.NetworkInterfaceType == NetworkInterfaceType.Ethernet ? 0 : 1));

        foreach (var network in candidates)
        {
            if (!TryGetIpv4Endpoint(network, out var address, out var subnet)) continue;
            _lanAddress = address;
            _lanSubnet = subnet;
            _lanInterface = network.Name;
            return;
        }
    }

    private static bool TryGetIpv4Endpoint(NetworkInterface network, out string address, out string subnet)
    {
        foreach (var unicast in network.GetIPProperties().UnicastAddresses)
        {
            if (unicast.Address.AddressFamily != AddressFamily.InterNetwork ||
                IPAddress.IsLoopback(unicast.Address) ||
                unicast.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
            {
                continue;
            }
            var prefix = unicast.PrefixLength;
            if (prefix is < 1 or > 32) continue;
            var mask = prefix == 0 ? 0u : uint.MaxValue << (32 - prefix);
            var bytes = unicast.Address.GetAddressBytes();
            var value = ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
            var networkValue = value & mask;
            var networkAddress = new IPAddress(new[]
            {
                (byte)(networkValue >> 24), (byte)(networkValue >> 16), (byte)(networkValue >> 8), (byte)networkValue,
            });
            address = unicast.Address.ToString();
            subnet = $"{networkAddress}/{prefix}";
            return true;
        }

        address = "";
        subnet = "";
        return false;
    }

    private static bool IsVirtualNetwork(NetworkInterface network)
    {
        var description = network.Description.ToLowerInvariant();
        return description.Contains("virtual") ||
               description.Contains("vmware") ||
               description.Contains("hyper-v") ||
               description.Contains("vethernet");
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

        _trayIcon = new Services.TrayIconService(handle, "Game UI Studio（后台运行中）");
        if (_trayIcon.TryAdd())
        {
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

    /// <summary>托盘右键菜单：打开 / 退出。程序本身没有主菜单栏，这是唯一的退出入口。</summary>
    private void ShowTrayMenu()
    {
        var menu = new ContextMenu();

        var open = new MenuItem { Header = "打开 Game UI Studio" };
        open.Click += (_, _) => RestoreWindow();
        menu.Items.Add(open);

        menu.Items.Add(new Separator());

        var exit = new MenuItem { Header = "退出" };
        exit.Click += (_, _) => RequestExit();
        menu.Items.Add(exit);

        // 菜单必须显式置前台，否则点别处关不掉（WPF 的已知行为）。
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;

        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero) SetForegroundWindow(handle);
    }

    /// <summary>托盘左键 / 菜单「打开」后，把窗口从托盘唤回前台。</summary>
    private void RestoreWindow()
    {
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

        try
        {
            try { _studioWindow?.Close(); } catch { }
            try { _studioServer?.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(3)); } catch { }
            try { _studioRunner?.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(3)); } catch { }
            _comfy.Stop();
            AppendLog("Application exit requested.");
        }
        catch (Exception error)
        {
            AppendLog($"Exit cleanup failed: {error.Message}");
        }
        finally
        {
            StopLogging();
        }

        // App.xaml 是 ShutdownMode="OnExplicitShutdown"，必须显式关停。
        Dispatcher.BeginInvoke(
            new Action(() => Application.Current.Shutdown()),
            DispatcherPriority.Background);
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

    private void StopLogging()
    {
        _logFlushTimer.Stop();
        FlushPendingLogs();
        _logFileChannel.Writer.TryComplete();
        try
        {
            _logWriterTask.Wait(TimeSpan.FromSeconds(1));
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




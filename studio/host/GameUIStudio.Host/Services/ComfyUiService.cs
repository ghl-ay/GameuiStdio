using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GameUIStudio.Host.Services;

public sealed class ComfyUiService : IDisposable
{
    private readonly HttpClient _http;
    private Process? _process;
    private ComfyUiInstallation? _installation;
    private bool _ownsProcess;
    private bool _externalRunning;
    private int _port = 8188;
    private CancellationTokenSource? _logTailCts;

    public event Action<string>? LogReceived;
    public event Action<ServiceStatus>? StatusChanged;

    public ComfyUiService()
    {
        var handler = new HttpClientHandler { UseProxy = false };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
    }

    public bool IsRunning => _externalRunning || _process is { HasExited: false };

    public bool IsExternalRunning => _externalRunning;

    public ComfyUiInstallation? Installation => _installation;

    public static ComfyUiInstallation Locate(HostConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.ComfyUiRoot))
        {
            throw new InvalidOperationException("请选择 ComfyUI 安装目录。");
        }
        var root = Path.GetFullPath(config.ComfyUiRoot);
        if (!Directory.Exists(root))
        {
            throw new DirectoryNotFoundException($"ComfyUI 目录不存在：{root}");
        }

        var pythonCandidates = new[]
        {
            Path.Combine(root, "ComfyUI", ".venv", "Scripts", "python.exe"),
            Path.Combine(root, ".venv", "Scripts", "python.exe"),
            Path.Combine(root, "ComfyUI", "venv", "Scripts", "python.exe"),
            Path.Combine(root, "venv", "Scripts", "python.exe"),
            Path.Combine(root, "standalone-env", "python.exe"),
            Path.Combine(root, "python_embeded", "python.exe"),
            Path.Combine(root, "python_embedded", "python.exe"),
        };
        var python = !string.IsNullOrWhiteSpace(config.PythonExecutable) && File.Exists(config.PythonExecutable)
            ? config.PythonExecutable
            : pythonCandidates.FirstOrDefault(path => File.Exists(path) && HasTorch(path))
              ?? FirstExisting(pythonCandidates);
        var main = FirstExisting(
            config.MainScript,
            Path.Combine(root, "ComfyUI", "main.py"),
            Path.Combine(root, "main.py"));
        if (python is null || main is null)
        {
            throw new FileNotFoundException(
                "未找到 ComfyUI 的 Python 或 main.py。请选择 Desktop 根目录，或手动指定 python.exe 和 main.py。");
        }
        return new ComfyUiInstallation(root, python, main, Path.GetDirectoryName(main)!);
    }

    public static string? DiscoverRoot()
    {
        var env = Environment.GetEnvironmentVariable("GAME_UI_STUDIO_COMFYUI_ROOT");
        var candidates = new[]
        {
            env,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "ComfyUI"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "ComfyUI"),
            @"C:\ComfyUI",
            @"D:\ComfyUI",
            @"F:\Comfy-Desktop\ComfyUI-Installs\ComfyUI",
        };
        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            try
            {
                Locate(new HostConfig { ComfyUiRoot = candidate, PythonExecutable = null, MainScript = null });
                return Path.GetFullPath(candidate);
            }
            catch
            {
                // Keep looking.
            }
        }
        return null;
    }

    public static IReadOnlyList<string> BuildArguments(HostConfig config, ComfyUiInstallation installation)
    {
        var args = new List<string>
        {
            installation.MainScript,
            "--listen",
            config.ListenMode == ListenMode.Local ? "127.0.0.1" : "0.0.0.0",
            "--port",
            config.ComfyUiPort.ToString(),
        };
        args.AddRange(SplitArguments(config.ExtraArguments));
        return args;
    }

    public static IReadOnlyList<string> SplitArguments(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return Array.Empty<string>();
        var matches = Regex.Matches(value, "\"(?:\\\\.|[^\"])*\"|\\S+");
        return matches.Select(match =>
        {
            var item = match.Value;
            return item.Length >= 2 && item[0] == '"' && item[^1] == '"'
                ? Regex.Unescape(item[1..^1])
                : item;
        }).ToList();
    }

    public async Task StartAsync(HostConfig config, CancellationToken cancellationToken = default)
    {
        if (IsRunning) return;
        _port = config.ComfyUiPort;
        _installation = Locate(config);
        if (IsPortInUse(config.ComfyUiPort))
        {
            StatusChanged?.Invoke(new ServiceStatus(true, false, "检测到已运行的 ComfyUI，正在验证服务…"));
            var healthy = await WaitForHealthyAsync(config.ComfyUiPort, TimeSpan.FromSeconds(5), cancellationToken);
            if (!healthy)
                throw new InvalidOperationException($"端口 {config.ComfyUiPort} 已被其他进程占用，且无法连接 ComfyUI。");
            _externalRunning = true;
            _ownsProcess = false;
            StatusChanged?.Invoke(new ServiceStatus(true, true, "已连接外部运行的 ComfyUI"));
            return;
        }

        AppPaths.EnsureDataDirectories();
        var logPath = Path.Combine(AppPaths.LogsDirectory, $"comfyui-{DateTime.Now:yyyyMMdd-HHmmss}.log");
        var arguments = BuildArguments(config, _installation);
        var command = string.Join(" ", new[] { _installation.PythonExecutable }.Concat(arguments).Select(QuoteCmd));
        var psi = new ProcessStartInfo
        {
            FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
            WorkingDirectory = _installation.WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.Arguments = $"/d /s /c \"{command} >> {QuoteCmd(logPath)} 2>&1\"";
        psi.Environment["PYTHONUNBUFFERED"] = "1";
        psi.Environment["PYTHONUTF8"] = "1";
        psi.Environment["PYTHONIOENCODING"] = "utf-8";

        _process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        _process.Exited += (_, _) =>
        {
            EmitLog("ComfyUI process exited.");
            StatusChanged?.Invoke(new ServiceStatus(false, false, "ComfyUI 已停止"));
        };
        if (!_process.Start()) throw new InvalidOperationException("无法启动 ComfyUI。");
        _ownsProcess = true;
        _externalRunning = false;
        var launchedProcess = _process;
        EmitLog($"ComfyUI log: {logPath}");
        StartLogTail(logPath);
        EmitLog("ComfyUI process started; waiting for health check.");
        StatusChanged?.Invoke(new ServiceStatus(true, false, "ComfyUI 已启动，正在等待服务就绪…"));

        try
        {
            var healthy = await WaitForHealthyAsync(
                config.ComfyUiPort,
                TimeSpan.FromSeconds(90),
                cancellationToken,
                launchedProcess);
            if (!healthy)
            {
                if (launchedProcess is { HasExited: true })
                    throw new InvalidOperationException("ComfyUI 进程已退出，请查看运行日志。");
                throw new TimeoutException("ComfyUI 在 90 秒内没有通过健康检查。");
            }
            StatusChanged?.Invoke(new ServiceStatus(true, true, "ComfyUI 正在运行"));
        }
        catch
        {
            await StopAsync(TimeSpan.FromSeconds(8));
            throw;
        }
    }

    private static string QuoteCmd(string value) => $"\"{value.Replace("\"", "\\\"")}\"";

    private void StartLogTail(string logPath)
    {
        _logTailCts?.Cancel();
        _logTailCts = new CancellationTokenSource();
        var token = _logTailCts.Token;
        _ = Task.Run(async () =>
        {
            while (!File.Exists(logPath) && !token.IsCancellationRequested)
            {
                await Task.Delay(200, token).ContinueWith(_ => { }, TaskScheduler.Default);
            }
            if (token.IsCancellationRequested) return;
            try
            {
                await using var stream = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                var idleReads = 0;
                while (!token.IsCancellationRequested)
                {
                    var line = await reader.ReadLineAsync(token);
                    if (line is not null)
                    {
                        idleReads = 0;
                        EmitLog(line);
                        continue;
                    }
                    idleReads++;
                    if (_process is null || _process.HasExited && idleReads > 4) break;
                    await Task.Delay(250, token).ContinueWith(_ => { }, TaskScheduler.Default);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception error)
            {
                EmitLog($"Log tail stopped: {error.Message}");
            }
        }, token);
    }

    public async Task<bool> WaitForHealthyAsync(
        int port,
        TimeSpan timeout,
        CancellationToken cancellationToken = default,
        Process? process = null)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline && !cancellationToken.IsCancellationRequested)
        {
            if (process is { HasExited: true }) return false;
            try
            {
                using var response = await _http.GetAsync($"http://127.0.0.1:{port}/system_stats", cancellationToken);
                if (response.IsSuccessStatusCode) return true;
            }
            catch
            {
                // Keep polling while the process initializes.
            }
            await Task.Delay(1000, cancellationToken);
        }
        return false;
    }

    public async Task<BackendReadiness> CheckBackendsAsync(int port, CancellationToken cancellationToken = default)
    {
        if (_installation is null) return BackendReadiness.Unavailable("ComfyUI 尚未启动。");
        var script = Path.Combine(AppPaths.ToolsDirectory, "comfyui_ui.py");
        if (!File.Exists(script)) return BackendReadiness.Unavailable($"缺少状态检查脚本：{script}");
        var psi = new ProcessStartInfo
        {
            FileName = _installation.PythonExecutable,
            WorkingDirectory = AppPaths.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add(script);
        psi.ArgumentList.Add("status");
        psi.ArgumentList.Add("--host");
        psi.ArgumentList.Add($"http://127.0.0.1:{port}");
        psi.ArgumentList.Add("--backend");
        psi.ArgumentList.Add("auto");
        using var process = Process.Start(psi);
        if (process is null) return BackendReadiness.Unavailable("无法启动后端状态检查。");
        var stdout = await process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = await process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        try
        {
            using var document = JsonDocument.Parse(stdout);
            var root = document.RootElement;
            var fluxReady = root.TryGetProperty("flux3_ready", out var flux) && flux.GetBoolean();
            var qwenReady = root.TryGetProperty("qwen21_ready", out var qwen) && qwen.GetBoolean();
            var mossReady = root.TryGetProperty("moss_ready", out var moss) && moss.GetBoolean();
            var birefnetReady = root.TryGetProperty("birefnet_ready", out var birefnet) && birefnet.GetBoolean();
            var readyNames = new List<string>();
            var missingNames = new List<string>();
            (fluxReady ? readyNames : missingNames).Add("FLUX 3 Klein");
            (qwenReady ? readyNames : missingNames).Add("Qwen-Image 2.1");
            (mossReady ? readyNames : missingNames).Add("MOSS-Image");
            var message = missingNames.Count == 0
                ? string.Join("、", readyNames) + " 均已就绪。"
                : readyNames.Count == 0
                    ? string.Join("、", missingNames) + " 均未就绪。"
                    : string.Join("、", readyNames) + " 已就绪，" + string.Join("、", missingNames) + " 缺少模型或节点。";
            message += birefnetReady ? " BiRefNet 已就绪。" : " BiRefNet 未就绪。";
            var gpuName = "";
            var vramTotal = 0d;
            var vramFree = 0d;
            var gpuSummary = "GPU 信息不可用";
            if (root.TryGetProperty("gpu", out var gpu))
            {
                gpuName = gpu.TryGetProperty("name", out var gpuNameValue)
                    ? gpuNameValue.GetString() ?? ""
                    : "";
                vramTotal = gpu.TryGetProperty("vram_total_gb", out var totalValue) ? totalValue.GetDouble() : 0;
                vramFree = gpu.TryGetProperty("vram_free_gb", out var freeValue) ? freeValue.GetDouble() : 0;
                if (!string.IsNullOrWhiteSpace(gpuName))
                    gpuSummary = $"{gpuName.Replace("cuda:0 ", "").Replace(" : cudaMallocAsync", "")} · {vramTotal:0.##} GB 显存 · {vramFree:0.##} GB 可用";
            }
            return new BackendReadiness(fluxReady, qwenReady, birefnetReady, message, gpuSummary, gpuName, vramTotal, vramFree, MossReady: mossReady);
        }
        catch
        {
            var detail = string.IsNullOrWhiteSpace(stderr) ? stdout.Trim() : stderr.Trim();
            return BackendReadiness.Unavailable(
                string.IsNullOrWhiteSpace(detail) ? $"后端检查失败，退出码 {process.ExitCode}。" : detail);
        }
    }

    public async Task<bool> StopAsync(TimeSpan? timeout = null)
    {
        _logTailCts?.Cancel();
        _logTailCts?.Dispose();
        _logTailCts = null;
        var process = _process;
        _process = null;
        _externalRunning = false;
        if (process is null || !_ownsProcess)
        {
            _ownsProcess = false;
            StatusChanged?.Invoke(new ServiceStatus(false, false, "已断开外部 ComfyUI"));
            return true;
        }
        _ownsProcess = false;
        var stopped = false;
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(8));
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                using var timeoutCts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(8));
                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            if (process.HasExited)
            {
                var remaining = deadline - DateTime.UtcNow;
                if (remaining > TimeSpan.Zero && IsPortInUse(_port))
                {
                    EmitLog($"Waiting for port {_port} to be released...");
                    stopped = await WaitForPortReleasedAsync(_port, remaining).ConfigureAwait(false);
                }
                else
                {
                    stopped = !IsPortInUse(_port);
                }
            }
        }
        catch (OperationCanceledException)
        {
            EmitLog("ComfyUI did not exit before the stop timeout.");
            stopped = process.HasExited;
        }
        catch (Exception error)
        {
            EmitLog($"Stop error: {error.Message}");
            stopped = process.HasExited;
        }
        finally
        {
            if (!stopped && !process.HasExited)
            {
                _process = process;
                _ownsProcess = true;
                StatusChanged?.Invoke(new ServiceStatus(true, false, "ComfyUI 停止超时，仍在运行"));
            }
            else
            {
                process.Dispose();
                StatusChanged?.Invoke(new ServiceStatus(false, false, "ComfyUI 已停止"));
            }
        }
        return stopped;
    }

    /// <summary>
    /// 关闭占用端口的外部 ComfyUI。仅允许关闭 python 进程，调用方必须先向用户确认。
    /// </summary>
    public async Task<bool> StopExternalAsync(TimeSpan? timeout = null)
    {
        if (!_externalRunning) return false;

        var pid = FindListeningProcessId(_port);
        if (pid is null)
        {
            _externalRunning = false;
            StatusChanged?.Invoke(new ServiceStatus(false, false, "已断开外部 ComfyUI"));
            return true;
        }

        using var listener = Process.GetProcessById(pid.Value);
        var processName = listener.ProcessName;
        if (!processName.Contains("python", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"端口 {_port} 被进程 {processName}（PID {pid.Value}）占用，无法自动关闭。请手动结束该进程后重试。");
        }

        try
        {
            listener.Kill(entireProcessTree: true);
            using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(15));
            await listener.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException("外部 ComfyUI 未能在限定时间内退出。");
        }
        finally
        {
            _externalRunning = false;
            _ownsProcess = false;
            _process = null;
        }

        if (!await WaitForPortReleasedAsync(_port, timeout ?? TimeSpan.FromSeconds(15)).ConfigureAwait(false))
            throw new TimeoutException($"外部 ComfyUI 已结束，但端口 {_port} 仍未释放。");

        StatusChanged?.Invoke(new ServiceStatus(false, false, "已关闭外部 ComfyUI"));
        return true;
    }

    private static int? FindListeningProcessId(int port)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "netstat.exe"),
                Arguments = "-ano -p tcp",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
            },
        };
        if (!process.Start()) return null;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit(3000);
        foreach (var line in output.Split('\n'))
        {
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 5 || !parts[3].Equals("LISTENING", StringComparison.OrdinalIgnoreCase)) continue;
            if (!parts[1].EndsWith($":{port}", StringComparison.OrdinalIgnoreCase)) continue;
            if (int.TryParse(parts[4], out var pid)) return pid;
        }
        return null;
    }
    public void Stop()
    {
        StopAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
    }

    private static bool HasTorch(string pythonExecutable)
    {
        var scripts = Path.GetDirectoryName(pythonExecutable);
        var environment = scripts is null ? null : Path.GetDirectoryName(scripts);
        return environment is not null &&
               File.Exists(Path.Combine(environment, "Lib", "site-packages", "torch", "__init__.py"));
    }

    private static string? FirstExisting(params string?[] candidates)
    {
        foreach (var path in candidates)
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)) return path;
        }
        return null;
    }

    private static bool IsPortInUse(int port)
    {
        return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(endpoint => endpoint.Port == port);
    }

    private static async Task<bool> WaitForPortReleasedAsync(int port, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (!IsPortInUse(port)) return true;
            await Task.Delay(200).ConfigureAwait(false);
        }
        return !IsPortInUse(port);
    }

    private void EmitLog(string? line)
    {
        if (!string.IsNullOrWhiteSpace(line)) LogReceived?.Invoke(line);
    }

    public void Dispose()
    {
        Stop();
        _http.Dispose();
    }
}

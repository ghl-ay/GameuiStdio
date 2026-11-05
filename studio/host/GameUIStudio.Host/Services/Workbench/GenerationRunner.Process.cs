using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace GameUIStudio.Host.Services.Workbench;

public sealed partial class GenerationRunner
{
    public static List<string> BuildGenerationArguments(
        GenerationRequest request,
        IEnumerable<string> inputPaths,
        string outputPath,
        string host)
    {
        var mode = ResolveWorkflowMode((request.Mode ?? "page").Trim().ToLowerInvariant(), (request.Model ?? "auto").Trim().ToLowerInvariant());
        var args = new List<string>
        {
            mode,
            "--host", host,
            "--prompt", request.Prompt,
            "--output", outputPath,
            "--aspect", string.IsNullOrWhiteSpace(request.Aspect) ? "16:9" : request.Aspect,
            "--megapixels", request.Megapixels.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
            "--seed", request.Seed.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--steps", request.Steps.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--timeout", "1200",
            "--force",
        };
        if (!string.IsNullOrWhiteSpace(request.NegativePrompt))
        {
            args.Add("--negative");
            args.Add(request.NegativePrompt);
        }
        foreach (var inputPath in inputPaths)
        {
            if (!File.Exists(inputPath)) throw new FileNotFoundException("参考图不存在。", inputPath);
            args.Add("--image");
            args.Add(inputPath);
        }
        if (mode.StartsWith("qwen21", StringComparison.OrdinalIgnoreCase))
        {
            args.Add("--cache-device");
            args.Add("cpu");
            args.Add("--cache-dtype");
            args.Add("int8");
        }
        return args;
    }

    public static string ResolveWorkflowMode(string generationMode, string model)
    {
        var mode = string.IsNullOrWhiteSpace(generationMode) ? "page" : generationMode.Trim().ToLowerInvariant();
        var selected = string.IsNullOrWhiteSpace(model) ? "auto" : model.Trim().ToLowerInvariant();
        if (selected == "flux3")
        {
            return mode switch
            {
                "qwen21" => "page",
                "qwen21-edit" => "reference",
                _ => mode,
            };
        }
        if (selected == "qwen21")
        {
            return mode switch
            {
                "reference" or "layout" or "qwen21-edit" => "qwen21-edit",
                _ => "qwen21",
            };
        }
        return mode;
    }

    private static List<string> BuildCutoutArguments(string inputPath, string outputPath, string host) => new()
    {
        "cutout",
        "--host", host,
        "--image", inputPath,
        "--output", outputPath,
        "--timeout", "1200",
        "--force",
    };

    private static List<string> BuildInpaintArguments(string inputPath, string maskPath, string prompt, string negative, string outputPath, string host) => new()
    {
        "qwen21-inpaint",
        "--host", host,
        "--image", inputPath,
        "--mask", maskPath,
        "--prompt", prompt,
        "--negative", negative,
        "--output", outputPath,
        "--steps", "30",
        "--seed", "7",
        "--cache-device", "cpu",
        "--cache-dtype", "int8",
        "--timeout", "1200",
        "--force",
    };

    private static List<string> BuildEditArguments(string inputPath, string prompt, string outputPath, string host) => new()
    {
        "qwen21-edit",
        "--host", host,
        "--image", inputPath,
        "--prompt", prompt,
        "--output", outputPath,
        "--megapixels", "1.0",
        "--steps", "25",
        "--seed", "42",
        "--cache-device", "cpu",
        "--cache-dtype", "int8",
        "--timeout", "1200",
        "--force",
    };

    private async Task RunComfyCommandAsync(
        string jobId,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken,
        Action<double> reportProgress)
    {
        var config = _configProvider();
        var python = ResolvePython(config);
        var script = ResolveComfyScript();
        var logPath = _store.GetJobLogPath(jobId);
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);

        var startInfo = new ProcessStartInfo
        {
            FileName = python,
            WorkingDirectory = _store.RootDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        startInfo.Environment["PYTHONUTF8"] = "1";
        startInfo.Environment["PYTHONIOENCODING"] = "utf-8";
        startInfo.ArgumentList.Add(script);
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = startInfo };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        var logLock = new object();
        await using var logStream = new FileStream(logPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
        await using var logWriter = new StreamWriter(logStream, new UTF8Encoding(false)) { AutoFlush = true };
        await logWriter.WriteLineAsync($"$ {python} {script} {string.Join(' ', arguments.Select(QuoteForDisplay))}");
        await logWriter.WriteLineAsync($"cwd: {_store.RootDirectory}");
        await logWriter.WriteLineAsync();

        if (!process.Start()) throw new InvalidOperationException("无法启动 ComfyUI 生成进程。");
        var startedAt = DateTime.UtcNow;
        var stdoutTask = ReadProcessStreamAsync(process.StandardOutput, stdout, logWriter, logLock, "OUT");
        var stderrTask = ReadProcessStreamAsync(process.StandardError, stderr, logWriter, logLock, "ERR");
        using var registration = cancellationToken.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
        });

        try
        {
            while (!process.HasExited)
            {
                if (cancellationToken.IsCancellationRequested)
                    throw new OperationCanceledException(cancellationToken);
                var elapsed = (DateTime.UtcNow - startedAt).TotalSeconds;
                var simulated = Math.Min(89, 6 + elapsed / 150.0 * 80);
                reportProgress(simulated);
                await Task.Delay(900, CancellationToken.None).ConfigureAwait(false);
            }
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested) throw new OperationCanceledException(cancellationToken);
            reportProgress(93);

            var output = stdout.ToString().Trim();
            if (output.StartsWith('{'))
            {
                try
                {
                    using var document = JsonDocument.Parse(output);
                    if (document.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.False)
                    {
                        var error = document.RootElement.TryGetProperty("error", out var errorElement)
                            ? errorElement.GetString()
                            : "ComfyUI 生成失败。";
                        throw new InvalidOperationException(error);
                    }
                }
                catch (JsonException)
                {
                    // The output file check remains authoritative if the CLI prints extra logs.
                }
            }

            if (process.ExitCode != 0)
            {
                var detail = stderr.Length > 0 ? stderr.ToString().Trim() : stdout.ToString().Trim();
                if (detail.Length > 1600) detail = detail[^1600..];
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(detail)
                    ? $"生成进程退出，代码 {process.ExitCode}。"
                    : detail);
            }
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
            }
            try { await Task.WhenAny(Task.WhenAll(stdoutTask, stderrTask), Task.Delay(1500)).ConfigureAwait(false); } catch { }
        }
    }

    private async Task<HealthResponse> QueryComfyStatusAsync(CancellationToken cancellationToken)
    {
        var config = _configProvider();
        var host = $"http://127.0.0.1:{config.ComfyUiPort}";
        var result = new HealthResponse
        {
            ComfyUrl = host,
            ReadyBackends = new List<string>(),
            Message = "ComfyUI 未连接。",
        };
        try
        {
            var python = ResolvePython(config);
            var script = ResolveComfyScript();
            var startInfo = new ProcessStartInfo
            {
                FileName = python,
                WorkingDirectory = _store.RootDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            startInfo.Environment["PYTHONUTF8"] = "1";
            startInfo.Environment["PYTHONIOENCODING"] = "utf-8";
            foreach (var argument in new[] { script, "status", "--host", host, "--backend", "auto" }) startInfo.ArgumentList.Add(argument);

            using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("无法启动 ComfyUI 状态检查。");
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return result;
            }
            var stdout = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);
            var json = stdout.Trim();
            if (!json.StartsWith('{')) return result;
            var status = JsonSerializer.Deserialize<ComfyStatusDocument>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (status is null) return result;
            result.Ok = status.Ok;
            result.ComfyVersion = status.ComfyUiVersion;
            result.BirefnetReady = status.BirefnetReady;
            result.ReadyBackends = status.ReadyBackends ?? new List<string>();
            result.QueueRunning = status.Queue?.Running?.Count ?? 0;
            result.QueuePending = status.Queue?.Pending?.Count ?? 0;
            if (status.Gpu is not null)
                result.Gpu = $"{CleanGpuName(status.Gpu.Name)} · {status.Gpu.VramTotalGb:0.#}GB 显存 · {status.Gpu.VramFreeGb:0.#}GB 可用";
            result.Message = status.Ok
                ? $"FLUX 3 / Qwen 2.1 后端就绪，BiRefNet {(status.BirefnetReady ? "可用" : "未就绪")}。"
                : (string.IsNullOrWhiteSpace(status.Error) ? "ComfyUI 未就绪。" : status.Error);
            return result;
        }
        catch (Exception error)
        {
            try { File.AppendAllText(Path.Combine(_store.RootDirectory, "runner-errors.log"), $"[{DateTime.Now:O}] Health check failed: {error}\n"); } catch { }
            result.Message = error.Message;
            return result;
        }
    }

    private string ResolvePython(HostConfig config)
    {
        try
        {
            return ComfyUiService.Locate(config).PythonExecutable;
        }
        catch
        {
            return "python";
        }
    }

    private static string ResolveComfyScript()
    {
        var candidates = new[]
        {
            Path.Combine(AppPaths.ToolsDirectory, "comfyui_ui.py"),
            Path.Combine(Directory.GetCurrentDirectory(), "integrations", "comfyui", "comfyui_ui.py"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "integrations", "comfyui", "comfyui_ui.py")),
        };
        return candidates.FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException("找不到 comfyui_ui.py。请重新安装或构建 Game UI Studio。");
    }

    private static async Task ReadProcessStreamAsync(
        StreamReader reader,
        StringBuilder sink,
        StreamWriter log,
        object logLock,
        string prefix)
    {
        while (true)
        {
            var line = await reader.ReadLineAsync().ConfigureAwait(false);
            if (line is null) break;
            sink.AppendLine(line);
            lock (logLock)
            {
                log.WriteLine($"[{prefix}] {line}");
            }
        }
    }

    private static string QuoteForDisplay(string value) =>
        value.Contains(' ') || value.Contains('"') ? $"\"{value.Replace("\"", "\\\"")}\"" : value;

    private static string CleanGpuName(string? name) =>
        (name ?? "GPU").Replace("cuda:0 ", "", StringComparison.OrdinalIgnoreCase)
            .Replace(" : cudaMallocAsync", "", StringComparison.OrdinalIgnoreCase)
            .Trim();
}
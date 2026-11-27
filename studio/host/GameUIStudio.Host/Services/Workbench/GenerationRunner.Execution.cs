using System.Diagnostics;

namespace GameUIStudio.Host.Services.Workbench;

public sealed partial class GenerationRunner
{
    private async Task ExecuteJobAsync(string jobId)
    {
        var job = _store.GetJob(jobId);
        if (job is null) return;
        var startedAt = DateTimeOffset.UtcNow;
        var stopwatch = Stopwatch.StartNew();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        _running[jobId] = cts;
        _store.UpdateJob(jobId, item =>
        {
            item.Status = "running";
            item.Progress = 2;
            item.StartedAt = WorkbenchStore.Now();
            item.LogPath = _store.GetJobLogPath(jobId);
        });

        try
        {
            var asset = job.Tool == "generate"
                ? await ExecuteGenerationAsync(job, cts.Token).ConfigureAwait(false)
                : await ExecuteToolAsync(job, cts.Token).ConfigureAwait(false);

            if (cts.IsCancellationRequested)
                throw new OperationCanceledException(cts.Token);

            stopwatch.Stop();
            _store.UpdateJob(jobId, item =>
            {
                item.Status = "succeeded";
                item.Progress = 100;
                item.FinishedAt = WorkbenchStore.Now();
                item.Error = null;
                item.Result = new JobResult
                {
                    Assets = new List<GeneratedAssetRef> { new() { Id = asset.Id, FileUrl = asset.FileUrl } },
                    Message = "生成完成",
                    DurationMs = stopwatch.ElapsedMilliseconds,
                };
            });
        }
        catch (OperationCanceledException)
        {
            _store.UpdateJob(jobId, item =>
            {
                item.Status = "cancelled";
                item.FinishedAt = WorkbenchStore.Now();
                item.Progress = 0;
                item.Error = "任务已取消。";
            });
        }
        catch (Exception error)
        {
            _store.UpdateJob(jobId, item =>
            {
                item.Status = "failed";
                item.FinishedAt = WorkbenchStore.Now();
                item.Progress = 0;
                item.Error = error.Message;
            });
        }
        finally
        {
            _running.TryRemove(jobId, out _);
            _cachedHealth = null;
        }
    }

    private async Task<StudioAssetDto> ExecuteGenerationAsync(StudioJob job, CancellationToken cancellationToken)
    {
        var request = job.Generation ?? throw new InvalidOperationException("生成参数缺失。");
        var outputDirectory = _store.GetAssetDirectory(request.ProjectId);
        Directory.CreateDirectory(outputDirectory);
        var outputPath = Path.Combine(
            outputDirectory,
            $"{DateTime.Now:yyyyMMdd-HHmmss}_{Sanitize(request.Mode)}_{(request.Seed < 0 ? "random" : request.Seed)}_{job.Id[^6..]}.png");

        var inputAssets = request.InputAssetIds
            .Select(id => _store.GetAssetRecord(id))
            .Where(asset => asset is not null && File.Exists(asset.FilePath))
            .Cast<StudioAssetRecord>()
            .ToList();
        var config = _configProvider();
        var hasReferences = inputAssets.Count > 0;
        IReadOnlyCollection<string>? readyBackends = null;
        if (string.IsNullOrWhiteSpace(request.Model) || request.Model.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var health = await GetHealthAsync(cancellationToken).ConfigureAwait(false);
                if (health.Ok && health.ReadyBackends.Count > 0)
                    readyBackends = health.ReadyBackends;
            }
            catch
            {
                // Keep default routing when status probe is unavailable.
            }
        }
        var effectiveMode = ResolveWorkflowMode(request.Mode, request.Model, hasReferences, request.AllowText, readyBackends);
        var arguments = BuildGenerationArguments(
            request,
            inputAssets.Select(asset => asset.FilePath),
            outputPath,
            $"http://127.0.0.1:{config.ComfyUiPort}",
            readyBackends);

        var comfyResult = await RunComfyCommandAsync(job.Id, arguments, cancellationToken, progress =>
        {
            _store.UpdateJob(job.Id, item => item.Progress = Math.Clamp(progress, 3, 92));
        }).ConfigureAwait(false);

        if (!File.Exists(outputPath))
            throw new FileNotFoundException("生成命令结束，但没有找到输出图片。", outputPath);

        return RegisterAsset(
            request.ProjectId,
            outputPath,
            "generation",
            $"{ModeLabel(request.Mode)} {DateTime.Now:MM-dd HH:mm}",
            new Dictionary<string, object?>
            {
                ["prompt"] = request.Prompt,
                ["negativePrompt"] = request.NegativePrompt,
                ["mode"] = request.Mode,
                ["effectiveMode"] = effectiveMode,
                ["intent"] = ResolvePromptIntent(request.Mode),
                ["allowText"] = request.AllowText,
                ["effectivePrompt"] = comfyResult.PromptFinal ?? BuildModePrompt(request.Mode, request.Prompt, hasReferences),
                ["model"] = request.Model,
                ["aspect"] = request.Aspect,
                ["megapixels"] = request.Megapixels,
                ["seed"] = request.Seed,
                ["actualSeed"] = comfyResult.Seed,
                ["steps"] = request.Steps,
                ["jobId"] = job.Id,
                ["inputAssetIds"] = request.InputAssetIds,
            });
    }

    private async Task<StudioAssetDto> ExecuteToolAsync(StudioJob job, CancellationToken cancellationToken)
    {
        var request = job.ToolRequest ?? throw new InvalidOperationException("工具参数缺失。");
        var source = _store.GetAssetRecord(request.AssetId)
            ?? throw new FileNotFoundException("源资产不存在。");
        if (!File.Exists(source.FilePath))
            throw new FileNotFoundException("源资产文件不存在。", source.FilePath);

        var outputDirectory = _store.GetAssetDirectory(request.ProjectId);
        Directory.CreateDirectory(outputDirectory);
        var stem = $"{DateTime.Now:yyyyMMdd-HHmmss}_{Sanitize(request.Tool)}_{job.Id[^6..]}";
        var outputPath = Path.Combine(outputDirectory, $"{stem}.png");
        var config = _configProvider();

        if (request.Tool == "crop")
        {
            var region = request.Region ?? new RegionRect();
            _store.UpdateJob(job.Id, item => item.Progress = 22);
            await WorkbenchImageTools.CropAsync(source.FilePath, outputPath, region, cancellationToken).ConfigureAwait(false);
            _store.UpdateJob(job.Id, item => item.Progress = 92);
            return RegisterAsset(request.ProjectId, outputPath, "crop", $"裁切 {DateTime.Now:MM-dd HH:mm}",
                new Dictionary<string, object?>
                {
                    ["sourceAssetId"] = source.Id,
                    ["sourceName"] = source.Name,
                    ["region"] = new { region.X, region.Y, region.Width, region.Height },
                    ["jobId"] = job.Id,
                    ["tool"] = "crop",
                });
        }

        if (request.Tool == "outpaint")
        {
            var tempRoot = Path.Combine(_store.RootDirectory, "tmp", job.Id);
            Directory.CreateDirectory(tempRoot);
            var basePath = Path.Combine(tempRoot, "outpaint-base.png");
            var maskPath = Path.Combine(tempRoot, "outpaint-mask.png");
            var generatedPath = Path.Combine(tempRoot, "outpaint-generated.png");
            try
            {
                var ratio = string.IsNullOrWhiteSpace(request.OutpaintRatio) ? "16:9" : request.OutpaintRatio;
                var layout = await WorkbenchImageTools.PrepareOutpaintAsync(
                    source.FilePath,
                    basePath,
                    maskPath,
                    ratio,
                    cancellationToken).ConfigureAwait(false);
                _store.UpdateJob(job.Id, item => item.Progress = 12);
                var userPrompt = string.IsNullOrWhiteSpace(request.Prompt)
                    ? "Extend the scene naturally beyond the original frame."
                    : request.Prompt.Trim();
                var styleHint = WorkbenchImageTools.DescribeInpaintStyle(source.FilePath);
                var prompt = BuildOutpaintPrompt(userPrompt, styleHint);
                const string negative = "border, frame, panel, letterbox, collage, text, watermark, logo, UI, duplicated subject, hard seam";
                // 扩图同样是「创造新内容」任务：cfg 1.0 会复读输入（白边/黑边复现），提高到 2.5。
                const double outpaintCfg = 2.5;
                var arguments = BuildInpaintArguments(
                    basePath,
                    maskPath,
                    prompt,
                    negative,
                    generatedPath,
                    $"http://127.0.0.1:{config.ComfyUiPort}",
                    outpaintCfg);
                await RunComfyCommandAsync(job.Id, arguments, cancellationToken, progress =>
                    _store.UpdateJob(job.Id, item => item.Progress = Math.Clamp(10 + progress * 0.72, 12, 78))).ConfigureAwait(false);
                if (!File.Exists(generatedPath)) throw new FileNotFoundException("扩图完成，但没有找到输出图片。", generatedPath);
                _store.UpdateJob(job.Id, item => item.Progress = 84);
                await WorkbenchImageTools.CompositeOutpaintAsync(
                    generatedPath,
                    source.FilePath,
                    outputPath,
                    layout.SourceRect,
                    layout.Width,
                    layout.Height,
                    cancellationToken).ConfigureAwait(false);
                _store.UpdateJob(job.Id, item => item.Progress = 94);
                return RegisterAsset(request.ProjectId, outputPath, "edit", $"生成式扩图 {DateTime.Now:MM-dd HH:mm}",
                    new Dictionary<string, object?>
                    {
                        ["sourceAssetId"] = source.Id,
                        ["sourceName"] = source.Name,
                        ["prompt"] = request.Prompt,
                        ["outpaintRatio"] = ratio,
                        ["outputSize"] = new { layout.Width, layout.Height },
                        ["jobId"] = job.Id,
                        ["tool"] = "outpaint",
                        ["method"] = "qwen21-inpaint",
                    });
            }
            finally
            {
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        }

        if (request.Tool == "cutout")
        {
            var arguments = BuildCutoutArguments(source.FilePath, outputPath, $"http://127.0.0.1:{config.ComfyUiPort}");
            await RunComfyCommandAsync(job.Id, arguments, cancellationToken, progress =>
                _store.UpdateJob(job.Id, item => item.Progress = Math.Clamp(progress, 3, 92))).ConfigureAwait(false);
            if (!File.Exists(outputPath)) throw new FileNotFoundException("抠图完成，但没有找到输出图片。", outputPath);
            return RegisterAsset(request.ProjectId, outputPath, "cutout", $"透明抠图 {DateTime.Now:MM-dd HH:mm}",
                new Dictionary<string, object?>
                {
                    ["sourceAssetId"] = source.Id,
                    ["sourceName"] = source.Name,
                    ["jobId"] = job.Id,
                });
        }

        if (request.Tool == "upscale")
        {
            _store.UpdateJob(job.Id, item => item.Progress = 22);
            await WorkbenchImageTools.UpscaleAsync(source.FilePath, outputPath, request.Scale, cancellationToken).ConfigureAwait(false);
            _store.UpdateJob(job.Id, item => item.Progress = 92);
            return RegisterAsset(request.ProjectId, outputPath, "upscale", $"放大 {request.Scale:0.#}× {DateTime.Now:MM-dd HH:mm}",
                new Dictionary<string, object?>
                {
                    ["sourceAssetId"] = source.Id,
                    ["sourceName"] = source.Name,
                    ["scale"] = request.Scale,
                    ["jobId"] = job.Id,
                    ["method"] = "high-quality-bicubic",
                });
        }

        if (request.Tool == "restyle")
        {
            var arguments = BuildEditArguments(
                source.FilePath,
                request.Prompt ?? "",
                outputPath,
                $"http://127.0.0.1:{config.ComfyUiPort}");
            await RunComfyCommandAsync(job.Id, arguments, cancellationToken, progress =>
                _store.UpdateJob(job.Id, item => item.Progress = Math.Clamp(progress, 3, 92))).ConfigureAwait(false);
            if (!File.Exists(outputPath)) throw new FileNotFoundException("重绘完成，但没有找到输出图片。", outputPath);
            return RegisterAsset(request.ProjectId, outputPath, "edit", $"风格重绘 {DateTime.Now:MM-dd HH:mm}",
                new Dictionary<string, object?>
                {
                    ["sourceAssetId"] = source.Id,
                    ["sourceName"] = source.Name,
                    ["prompt"] = request.Prompt,
                    ["jobId"] = job.Id,
                    ["tool"] = "restyle",
                });
        }

        if (request.Tool == "text-edit")
        {
            var arguments = BuildEditArguments(
                source.FilePath,
                request.Prompt ?? "",
                outputPath,
                $"http://127.0.0.1:{config.ComfyUiPort}");
            await RunComfyCommandAsync(job.Id, arguments, cancellationToken, progress =>
                _store.UpdateJob(job.Id, item => item.Progress = Math.Clamp(progress, 3, 92))).ConfigureAwait(false);
            if (!File.Exists(outputPath)) throw new FileNotFoundException("文字修改完成，但没有找到输出图片。", outputPath);
            return RegisterAsset(request.ProjectId, outputPath, "edit", $"文字修改 {DateTime.Now:MM-dd HH:mm}",
                new Dictionary<string, object?>
                {
                    ["sourceAssetId"] = source.Id,
                    ["sourceName"] = source.Name,
                    ["prompt"] = request.Prompt,
                    ["jobId"] = job.Id,
                    ["tool"] = "text-edit",
                    ["method"] = "qwen21-edit",
                    ["model"] = "qwen21",
                });
        }

        if (request.Tool == "local-edit")
        {
            var tempRoot = Path.Combine(_store.RootDirectory, "tmp", job.Id);
            Directory.CreateDirectory(tempRoot);
            var maskPath = Path.Combine(tempRoot, "selection-mask.png");
            var generatedPath = Path.Combine(tempRoot, "generated-inpaint.png");
            try
            {
                var region = request.Region ?? new RegionRect();
                await WorkbenchImageTools.CreateInpaintMaskAsync(
                    source.FilePath,
                    maskPath,
                    region,
                    blurRadius: 8,
                    cancellationToken).ConfigureAwait(false);
                _store.UpdateJob(job.Id, item => item.Progress = 12);

                var userPrompt = string.IsNullOrWhiteSpace(request.Prompt)
                    ? "the requested new subject"
                    : request.Prompt.Trim();
                var removal = WantsRemoval(userPrompt);
                // 替换意图用更高的 CFG 让指令真正生效（默认 1.0 时模型复读原图，真机实验定参 2.5）；
                // 擦除意图要延续背景，保持 1.0。
                const double replaceCfg = 2.5;
                var cfg = removal ? 1.0 : replaceCfg;
                var prompt = removal
                    ? "Inpaint task: erase the selected content completely. " +
                      "The mask marks the area to be replaced by the surrounding background. " +
                      "Continue the adjacent surfaces seamlessly across the masked area: same clothing folds, linework, shading, texture and background tones. " +
                      "Leave no trace of the removed object: no outline, no shadow, no leftover parts. " +
                      "Do not add any new object, character, tool, text, border, logo or watermark. " +
                      "Match the original artwork medium, lighting direction and grain. " +
                      "User request: " + userPrompt
                    : BuildInpaintReplacementPrompt(userPrompt);
                var negative = removal
                    ? "leftover object, outline, hard edge, shadow, tool, weapon, text, watermark, border, frame, collage, duplicate subject, new character"
                    : "unchanged original, identical to source, empty background, text, watermark, border, frame, collage, duplicate subject";
                var arguments = BuildInpaintArguments(
                    source.FilePath,
                    maskPath,
                    prompt,
                    negative,
                    generatedPath,
                    $"http://127.0.0.1:{config.ComfyUiPort}",
                    cfg);
                await RunComfyCommandAsync(job.Id, arguments, cancellationToken, progress =>
                    _store.UpdateJob(job.Id, item => item.Progress = Math.Clamp(10 + progress * 0.72, 12, 78))).ConfigureAwait(false);
                if (!File.Exists(generatedPath)) throw new FileNotFoundException("局部重绘完成，但没有找到输出图片。", generatedPath);

                _store.UpdateJob(job.Id, item => item.Progress = 84);
                await WorkbenchImageTools.CompositeWithMaskAsync(
                    source.FilePath,
                    generatedPath,
                    maskPath,
                    outputPath,
                    cancellationToken).ConfigureAwait(false);
                _store.UpdateJob(job.Id, item => item.Progress = 94);
                return RegisterAsset(request.ProjectId, outputPath, "edit", $"选区重绘 {DateTime.Now:MM-dd HH:mm}",
                    new Dictionary<string, object?>
                    {
                        ["sourceAssetId"] = source.Id,
                        ["sourceName"] = source.Name,
                        ["prompt"] = request.Prompt,
                        ["region"] = new { region.X, region.Y, region.Width, region.Height },
                        ["jobId"] = job.Id,
                        ["tool"] = "local-edit",
                        ["method"] = "qwen21-inpaint",
                        ["editIntent"] = removal ? "remove" : "replace",
                        ["maskFeather"] = 8,
                    });
            }
            finally
            {
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        }

        if (request.Tool == "decompose")
        {
            var box = request.Boxes?.FirstOrDefault()
                ?? throw new InvalidOperationException("缺少组件框选区域。");
            var kind = string.IsNullOrWhiteSpace(box.Kind) ? "button" : box.Kind.Trim().ToLowerInvariant();
            var quick = string.Equals(request.Method, "quick", StringComparison.OrdinalIgnoreCase);
            var tempRoot = Path.Combine(_store.RootDirectory, "tmp", job.Id);
            Directory.CreateDirectory(tempRoot);
            try
            {
                // 1. 裁切组件区域（裁切工具自带最小 32px 保护与边界收敛）。
                var cropPath = Path.Combine(tempRoot, "component-crop.png");
                _store.UpdateJob(job.Id, item => item.Progress = 8);
                await WorkbenchImageTools.CropAsync(
                    source.FilePath,
                    cropPath,
                    new RegionRect { X = box.X, Y = box.Y, Width = box.Width, Height = box.Height },
                    cancellationToken).ConfigureAwait(false);

                var componentSource = cropPath;
                var promptUsed = request.Prompt;
                if (!quick)
                {
                    // 2. 小区域先放大到可用分辨率，再走 Qwen-Image 参考重绘，得到干净的独立组件。
                    var (cropWidth, cropHeight) = WorkbenchImageTools.GetDimensions(cropPath);
                    var factor = Math.Clamp(512.0 / Math.Max(1, Math.Min(cropWidth, cropHeight)), 1, 8);
                    componentSource = cropPath;
                    if (factor > 1.01)
                    {
                        var preparedPath = Path.Combine(tempRoot, "component-prepared.png");
                        await WorkbenchImageTools.UpscaleAsync(cropPath, preparedPath, factor, cancellationToken).ConfigureAwait(false);
                        componentSource = preparedPath;
                    }
                    var editedPath = Path.Combine(tempRoot, "component-edited.png");
                    var prompt = BuildComponentPrompt(kind);
                    var negative = "text, letters, numbers, watermark, logo, screenshot, scene, photo background, complex background, jpeg artifacts, noise, cropped edges, frame border";
                    var arguments = BuildComponentEditArguments(
                        componentSource,
                        prompt,
                        negative,
                        editedPath,
                        $"http://127.0.0.1:{config.ComfyUiPort}");
                    _store.UpdateJob(job.Id, item => item.Progress = 14);
                    await RunComfyCommandAsync(job.Id, arguments, cancellationToken, progress =>
                        _store.UpdateJob(job.Id, item => item.Progress = Math.Clamp(14 + progress * 0.62, 14, 76))).ConfigureAwait(false);
                    if (!File.Exists(editedPath))
                        throw new FileNotFoundException("组件重绘完成，但没有找到输出图片。", editedPath);
                    componentSource = editedPath;
                    promptUsed = prompt;
                    _store.UpdateJob(job.Id, item => item.Progress = 80);
                }
                else
                {
                    _store.UpdateJob(job.Id, item => item.Progress = 55);
                }

                // 3. BiRefNet 去底，输出透明 PNG 组件。
                await RunComfyCommandAsync(
                    job.Id,
                    BuildCutoutArguments(componentSource, outputPath, $"http://127.0.0.1:{config.ComfyUiPort}"),
                    cancellationToken,
                    progress => _store.UpdateJob(job.Id, item =>
                        item.Progress = Math.Clamp((quick ? 58 : 80) + progress * 0.14, quick ? 58 : 80, 94))).ConfigureAwait(false);
                if (!File.Exists(outputPath))
                    throw new FileNotFoundException("组件抠图完成，但没有找到输出图片。", outputPath);

                return RegisterAsset(request.ProjectId, outputPath, "component",
                    $"{ComponentKindLabel(kind)}组件 {DateTime.Now:MM-dd HH:mm}",
                    new Dictionary<string, object?>
                    {
                        ["sourceAssetId"] = source.Id,
                        ["sourceName"] = source.Name,
                        ["componentKind"] = kind,
                        ["method"] = quick ? "quick-cutout" : "ai-redraw",
                        ["region"] = new { box.X, box.Y, box.Width, box.Height },
                        ["prompt"] = promptUsed,
                        ["jobId"] = job.Id,
                        ["tool"] = "decompose",
                    });
            }
            finally
            {
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        }

        throw new InvalidOperationException($"未知图像工具：{request.Tool}");
    }

    private StudioAssetDto RegisterAsset(
        string projectId,
        string filePath,
        string kind,
        string name,
        Dictionary<string, object?> metadata)
    {
        var file = new FileInfo(filePath);
        var info = new FileInfo(filePath);
        int? width = null;
        int? height = null;
        try
        {
            var size = WorkbenchImageTools.GetDimensions(filePath);
            width = size.Width;
            height = size.Height;
        }
        catch
        {
            // Metadata is helpful but must not block a successful generation.
        }

        var asset = new StudioAssetRecord
        {
            Id = WorkbenchStore.NewId("ast"),
            ProjectId = projectId,
            Name = name,
            Kind = kind,
            FileName = file.Name,
            FilePath = file.FullName,
            MimeType = "image/png",
            Width = width,
            Height = height,
            FileSize = info.Length,
            Metadata = metadata,
            CreatedAt = WorkbenchStore.Now(),
        };
        return _store.AddAsset(asset);
    }

    private static string Sanitize(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(value.Select(ch => invalid.Contains(ch) ? '-' : ch).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(clean) ? "asset" : clean;
    }

    /// <summary>
    /// 「移除物体」类需求不该走替换提示词：编辑模型会按参考图把原物体画回来。
    /// 这里识别中英文删除意图，改用“擦除选区 + 延续周围背景”的提示词。
    /// </summary>
    private static bool WantsRemoval(string prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt)) return false;
        return System.Text.RegularExpressions.Regex.IsMatch(
            prompt,
            @"(移除|去掉|去除|删除|删掉|抹除|抹掉|擦除|擦掉|清除|清掉|消除|隐去|\bremove\b|\berase\b|\bdelete\b|\bwipe\b|\beliminate\b|\bget rid of\b)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }
}

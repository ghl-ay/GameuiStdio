using System.Diagnostics;
using System.Text.Json;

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
            IReadOnlyList<StudioAssetDto> assets = job.Tool == "generate"
                ? (string.Equals(job.Generation?.Mode, "ui-kit", StringComparison.OrdinalIgnoreCase)
                    ? await ExecuteUiKitGenerationAsync(job, cts.Token).ConfigureAwait(false)
                    : new[] { await ExecuteGenerationAsync(job, cts.Token).ConfigureAwait(false) })
                : new[] { await ExecuteToolAsync(job, cts.Token).ConfigureAwait(false) };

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
                    Assets = assets.Select(asset => new GeneratedAssetRef { Id = asset.Id, FileUrl = asset.FileUrl }).ToList(),
                    Message = assets.Count > 1 ? $"UI 套件生成完成（共 {assets.Count - 1} 个独立组件）" : "生成完成",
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

        if (request.Tool is "kit-refine" or "kit-reroll")
        {
            var isRefine = request.Tool == "kit-refine";
            var backdropHex = ReadMetadataString(source.Metadata, "backdrop") ?? "#F5F5F5";
            var backdrop = string.Equals(backdropHex, "#181A20", StringComparison.OrdinalIgnoreCase)
                ? UiKitBackdrop.DarkNeutral
                : UiKitBackdrop.LightNeutral;
            var presetId = ReadMetadataString(source.Metadata, "kitPreset") ?? "core";
            var slotId = ReadMetadataString(source.Metadata, "slotId") ?? "custom_slot";
            var slotLabel = ReadMetadataString(source.Metadata, "slotLabel") ?? source.Name;
            var sheetId = ReadMetadataString(source.Metadata, "kitSheetId");
            var artDirection = ReadMetadataString(source.Metadata, "artDirection");
            var promptHint = !string.IsNullOrWhiteSpace(request.Prompt)
                ? request.Prompt.Trim()
                : ReadMetadataString(source.Metadata, "effectivePrompt")
                  ?? ReadMetadataString(source.Metadata, "prompt")
                  ?? slotLabel;
            var negative = ReadMetadataString(source.Metadata, "negativePrompt")
                ?? "magenta tint, hollow cutout center, transparent hole inside panel, text, letters, numbers, watermark, cast shadow on background, collage";
            var stylePalette = ReadMetadataStringArray(source.Metadata, "stylePalette");
            var bbox = ReadMetadataBbox(source.Metadata, "bbox") ?? new[] { 100, 100, 900, 900 };
            var blueprint = UiKitBlueprintCatalog.Resolve(presetId);

            HealthResponse? health = null;
            try { health = await GetHealthAsync(cancellationToken).ConfigureAwait(false); } catch { }
            var comfyUrl = $"http://127.0.0.1:{config.ComfyUiPort}";
            var canUseBirefnet = health is null || !health.Ok || health.BirefnetReady;
            var mossReady = health is null || !health.Ok || health.ReadyBackends.Count == 0
                || health.ReadyBackends.Contains("moss", StringComparer.OrdinalIgnoreCase);
            var qwenReady = health is null || !health.Ok || health.ReadyBackends.Count == 0
                || health.ReadyBackends.Contains("qwen21", StringComparer.OrdinalIgnoreCase);

            var tempRoot = Path.Combine(Path.GetTempPath(), $"gameui-kitslot-{job.Id}");
            Directory.CreateDirectory(tempRoot);
            try
            {
                var backdropPhrase = backdrop == UiKitBackdrop.DarkNeutral
                    ? "clean uniform flat dark charcoal (#181A20) studio backdrop, completely unlit flat backdrop, zero cast shadow"
                    : "clean uniform flat soft off-white (#F5F5F5) studio backdrop, completely unlit flat backdrop, zero cast shadow";
                var styleLine = string.IsNullOrWhiteSpace(artDirection) ? "" : $"Art direction: {artDirection}. ";
                var paletteLine = stylePalette.Count > 0 ? $"Palette lock: {string.Join(", ", stylePalette)}. " : "";

                var candidateRawPath = Path.Combine(tempRoot, "candidate-raw.png");
                if (isRefine)
                {
                    var preparedInput = Path.Combine(tempRoot, "prepared-input.png");
                    _store.UpdateJob(job.Id, item => item.Progress = 8);
                    await WorkbenchImageTools.PrepareImageOnNeutralBackdropAsync(
                        source.FilePath, backdrop, 1024, preparedInput, cancellationToken).ConfigureAwait(false);

                    var refinePrompt =
                        "Refine and upscale this exact game UI component into crisp 1K commercial 2D game production quality. " +
                        "Strictly keep its overall silhouette, structure, proportions, borders, surface material, and color palette unchanged; enhance bevel crispness, carved details, shading micro-texture, and clean edges. " +
                        $"{styleLine}{paletteLine}Target component: {promptHint}. Set squarely centered on {backdropPhrase}, solid opaque interior surface, zero text.";
                    var useMossEdit = !qwenReady && mossReady;
                    var refineArgs = BuildSingleSlotRefineArguments(
                        preparedInput, refinePrompt, negative, candidateRawPath, comfyUrl, useMossEdit);
                    await RunComfyCommandAsync(job.Id, refineArgs, cancellationToken, progress =>
                        _store.UpdateJob(job.Id, item => item.Progress = Math.Clamp(12 + progress * 0.56, 12, 68))).ConfigureAwait(false);
                }
                else
                {
                    var rerollSeed = Random.Shared.Next(1000, int.MaxValue - 1);
                    var aspect = ComputeAspectForBbox(blueprint, bbox);
                    var rerollPrompt =
                        $"Single isolated solid 2D game UI component centered cleanly with generous margins on {backdropPhrase}. " +
                        $"{styleLine}{paletteLine}Component specification: {promptHint}. Solid textured interior fill, crisp carved silhouette, zero text, no other widgets.";
                    var useQwen = !mossReady && qwenReady;
                    var rerollArgs = BuildSingleSlotGenerationArguments(
                        rerollPrompt, negative, aspect, candidateRawPath, comfyUrl, rerollSeed, useQwen);
                    await RunComfyCommandAsync(job.Id, rerollArgs, cancellationToken, progress =>
                        _store.UpdateJob(job.Id, item => item.Progress = Math.Clamp(10 + progress * 0.58, 10, 68))).ConfigureAwait(false);
                }

                if (!File.Exists(candidateRawPath))
                    throw new FileNotFoundException("单件处理未生成输出图像。", candidateRawPath);

                string? birefnetOutPath = null;
                if (canUseBirefnet)
                {
                    var cutOut = Path.Combine(tempRoot, "cutout.png");
                    try
                    {
                        await RunComfyCommandAsync(
                            job.Id,
                            BuildCutoutArguments(candidateRawPath, cutOut, comfyUrl),
                            cancellationToken,
                            progress => _store.UpdateJob(job.Id, item => item.Progress = Math.Clamp(68 + progress * 0.22, 68, 90)))
                            .ConfigureAwait(false);
                        if (File.Exists(cutOut)) birefnetOutPath = cutOut;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { }
                }

                var finalSlotPath = Path.Combine(
                    outputDirectory,
                    $"{DateTime.Now:yyyyMMdd-HHmmss}_{(isRefine ? "refine" : "reroll")}_{Sanitize(slotId)}_{job.Id[^6..]}.png");
                var refined = await WorkbenchImageTools.RefineSlotCutoutAsync(
                    candidateRawPath,
                    birefnetOutPath,
                    backdrop,
                    finalSlotPath,
                    paddingPx: 4,
                    cancellationToken).ConfigureAwait(false);

                NineSliceMargins? nineSlice = WorkbenchImageTools.IsNineSliceSlot(slotId)
                    ? WorkbenchImageTools.EstimateNineSlice(finalSlotPath, slotId)
                    : null;

                var meta = new Dictionary<string, object?>
                {
                    ["sourceAssetId"] = source.Id,
                    ["sourceName"] = source.Name,
                    ["kitRole"] = "item",
                    ["kitSheetId"] = sheetId,
                    ["kitPreset"] = presetId,
                    ["kitPresetName"] = ReadMetadataString(source.Metadata, "kitPresetName") ?? blueprint.Name,
                    ["slotId"] = slotId,
                    ["slotLabel"] = slotLabel,
                    ["bbox"] = bbox,
                    ["prompt"] = ReadMetadataString(source.Metadata, "prompt") ?? promptHint,
                    ["effectivePrompt"] = promptHint,
                    ["negativePrompt"] = negative,
                    ["artDirection"] = artDirection,
                    ["backdrop"] = backdropHex,
                    ["keyColor"] = backdropHex,
                    ["plannerSource"] = ReadMetadataString(source.Metadata, "plannerSource") ?? "local",
                    ["usedChromaFallback"] = refined.UsedChromaFallback,
                    ["foregroundRatio"] = Math.Round(refined.ForegroundRatio, 4),
                    ["mode"] = "ui-kit",
                    ["tool"] = request.Tool,
                    ["jobId"] = job.Id,
                };
                if (stylePalette.Count > 0) meta["stylePalette"] = stylePalette;
                if (nineSlice is not null)
                    meta["nineSlice"] = new { left = nineSlice.Left, top = nineSlice.Top, right = nineSlice.Right, bottom = nineSlice.Bottom };

                var resultDto = RegisterAsset(
                    request.ProjectId,
                    finalSlotPath,
                    "component",
                    $"{slotLabel} · {(isRefine ? "1K精修" : "重抽")} {DateTime.Now:HH:mm}",
                    meta);

                _store.UpdateJob(job.Id, item => item.Progress = 95);
                if (!string.IsNullOrWhiteSpace(sheetId))
                {
                    await RefreshKitSheetAndZipAsync(sheetId, slotId, resultDto, cancellationToken).ConfigureAwait(false);
                }
                return resultDto;
            }
            finally
            {
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        }

        if (request.Tool == "kit-states")
        {
            _store.UpdateJob(job.Id, item => item.Progress = 20);
            var slotId = ReadMetadataString(source.Metadata, "slotId") ?? Sanitize(source.Name);
            var sheetId = ReadMetadataString(source.Metadata, "kitSheetId");
            var statesPrefix = $"{DateTime.Now:yyyyMMdd-HHmmss}_states_{Sanitize(slotId)}_{job.Id[^6..]}";
            var statesResult = await WorkbenchImageTools.GenerateButtonStatesAsync(
                source.FilePath, outputDirectory, statesPrefix, cancellationToken).ConfigureAwait(false);

            _store.UpdateJob(job.Id, item => item.Progress = 75);
            var stateFilesMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["normal"] = statesResult.NormalPath,
                ["hover"] = statesResult.HoverPath,
                ["pressed"] = statesResult.PressedPath,
                ["disabled"] = statesResult.DisabledPath,
            };

            if (!string.IsNullOrWhiteSpace(sheetId))
            {
                _store.UpdateAsset(source.Id, rec =>
                {
                    rec.Metadata["buttonStateFiles"] = stateFilesMap;
                });
                await RefreshKitSheetAndZipAsync(sheetId, null, null, cancellationToken).ConfigureAwait(false);
            }

            return RegisterAsset(
                request.ProjectId,
                statesResult.StripPath,
                "component",
                $"{source.Name} · 四态预览",
                new Dictionary<string, object?>
                {
                    ["sourceAssetId"] = source.Id,
                    ["sourceName"] = source.Name,
                    ["kitSheetId"] = sheetId,
                    ["slotId"] = slotId,
                    ["tool"] = "kit-states",
                    ["jobId"] = job.Id,
                    ["buttonStateFiles"] = stateFilesMap,
                });
        }

        throw new InvalidOperationException($"未知图像工具：{request.Tool}");
    }

    private async Task<IReadOnlyList<StudioAssetDto>> ExecuteUiKitGenerationAsync(
        StudioJob job,
        CancellationToken cancellationToken)
    {
        var request = job.Generation ?? throw new InvalidOperationException("生成参数缺失。");
        var blueprint = UiKitBlueprintCatalog.Resolve(request.KitPreset);

        StudioAssetRecord? styleRefAsset = request.InputAssetIds
            .Select(id => _store.GetAssetRecord(id))
            .FirstOrDefault(asset => asset is not null && File.Exists(asset.FilePath));
        UiKitReferenceStyle? referenceStyle = styleRefAsset is not null
            ? WorkbenchImageTools.ExtractUiStyleProfile(styleRefAsset.FilePath)
            : null;

        _store.UpdateJob(job.Id, item => item.Progress = 5);
        var plan = await UiKitPromptPlanner.BuildPlanAsync(
            request.Prompt,
            blueprint,
            referenceStyle,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        var config = _configProvider();
        var host = $"http://127.0.0.1:{config.ComfyUiPort}";
        HealthResponse? health = null;
        try
        {
            health = await GetHealthAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Continue with default MOSS-Layout routing if status probe fails.
        }

        var mossExplicitlyMissing = health is not null
            && health.Ok
            && health.ReadyBackends.Count > 0
            && !health.ReadyBackends.Contains("moss", StringComparer.OrdinalIgnoreCase);
        var qwenReady = health is not null
            && health.ReadyBackends.Contains("qwen21", StringComparer.OrdinalIgnoreCase);
        var useQwenFallback = request.Model.Equals("qwen21", StringComparison.OrdinalIgnoreCase)
            || (request.Model.Equals("auto", StringComparison.OrdinalIgnoreCase) && mossExplicitlyMissing && qwenReady);
        var canUseBirefnet = health is null || !health.Ok || health.BirefnetReady;

        var outputDirectory = _store.GetAssetDirectory(request.ProjectId);
        Directory.CreateDirectory(outputDirectory);
        var tempRoot = Path.Combine(Path.GetTempPath(), $"gameui-uikit-{job.Id}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var layoutPath = Path.Combine(tempRoot, "layout.json");
            var layoutElements = blueprint.Slots.Select(slot => new
            {
                type = "obj",
                desc = plan.SlotDescriptions.GetValueOrDefault(slot.SlotId, slot.RoleHint),
                bbox = slot.Bbox,
                color_palette = referenceStyle?.PaletteHex.ToList(),
            }).ToList();
            await File.WriteAllTextAsync(
                layoutPath,
                JsonSerializer.Serialize(layoutElements, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
                }),
                cancellationToken).ConfigureAwait(false);

            var rawSheetPath = Path.Combine(tempRoot, "raw-sheet.png");
            var args = useQwenFallback
                ? (styleRefAsset is not null
                    ? BuildUiKitReferenceQwenEditArguments(blueprint, plan, styleRefAsset.FilePath, rawSheetPath, host, request.Seed, request.Steps)
                    : BuildUiKitFallbackQwenArguments(blueprint, plan, rawSheetPath, host, request.Seed, request.Steps))
                : BuildMossLayoutArguments(blueprint, plan, layoutPath, rawSheetPath, host, request.Seed, request.Steps);

            var comfyResult = await RunComfyCommandAsync(job.Id, args, cancellationToken, progress =>
            {
                _store.UpdateJob(job.Id, item => item.Progress = Math.Clamp(6 + progress * 0.40, 6, 46));
            }).ConfigureAwait(false);

            if (!File.Exists(rawSheetPath))
                throw new FileNotFoundException("UI 套件排版底图生成失败，未找到输出图片。", rawSheetPath);

            var sheetAssetId = WorkbenchStore.NewId("ast");
            var backdropHex = plan.Backdrop == UiKitBackdrop.DarkNeutral ? "#181A20" : "#F5F5F5";
            var itemAssets = new List<StudioAssetDto>(blueprint.Slots.Count);
            var trimmedForSheet = new List<(string ImagePath, int[] Bbox)>(blueprint.Slots.Count);
            var zipEntries = new List<(string SlotId, string FilePath)>(blueprint.Slots.Count);
            var manifestSlots = new List<object>(blueprint.Slots.Count);
            var sheetSlotMeta = new List<object>(blueprint.Slots.Count);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");

            for (var i = 0; i < blueprint.Slots.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var slot = blueprint.Slots[i];
                var baseProgress = 46 + (i / (double)blueprint.Slots.Count) * 44;
                _store.UpdateJob(job.Id, item => item.Progress = Math.Clamp(baseProgress, 46, 90));

                var slotCropPath = Path.Combine(tempRoot, $"crop-{slot.SlotId}.png");
                await WorkbenchImageTools.CropNormalizedBboxAsync(rawSheetPath, slot.Bbox, 10, slotCropPath, cancellationToken)
                    .ConfigureAwait(false);

                string? birefnetOutPath = null;
                if (canUseBirefnet)
                {
                    var candidateOut = Path.Combine(tempRoot, $"cut-{slot.SlotId}.png");
                    try
                    {
                        await RunComfyCommandAsync(
                            job.Id,
                            BuildCutoutArguments(slotCropPath, candidateOut, host),
                            cancellationToken,
                            _ => { }).ConfigureAwait(false);
                        if (File.Exists(candidateOut))
                            birefnetOutPath = candidateOut;
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch
                    {
                        // Fall back cleanly to border flood-fill extraction on individual slot errors.
                    }
                }

                var finalComponentPath = Path.Combine(
                    outputDirectory,
                    $"{stamp}_uikit_{Sanitize(slot.SlotId)}_{job.Id[^6..]}.png");
                var refined = await WorkbenchImageTools.RefineSlotCutoutAsync(
                    slotCropPath,
                    birefnetOutPath,
                    plan.Backdrop,
                    finalComponentPath,
                    paddingPx: 4,
                    cancellationToken).ConfigureAwait(false);

                NineSliceMargins? nineSlice = WorkbenchImageTools.IsNineSliceSlot(slot.SlotId)
                    ? WorkbenchImageTools.EstimateNineSlice(finalComponentPath, slot.SlotId)
                    : null;

                var itemMetadata = new Dictionary<string, object?>
                {
                    ["kitRole"] = "item",
                    ["kitSheetId"] = sheetAssetId,
                    ["kitPreset"] = blueprint.Id,
                    ["kitPresetName"] = blueprint.Name,
                    ["slotId"] = slot.SlotId,
                    ["slotLabel"] = slot.Label,
                    ["bbox"] = slot.Bbox,
                    ["prompt"] = request.Prompt,
                    ["effectivePrompt"] = plan.SlotDescriptions.GetValueOrDefault(slot.SlotId, slot.RoleHint),
                    ["negativePrompt"] = plan.NegativePrompt,
                    ["artDirection"] = plan.ArtDirection,
                    ["plannerSource"] = plan.PlannerSource,
                    ["backdrop"] = backdropHex,
                    ["keyColor"] = backdropHex,
                    ["usedChromaFallback"] = refined.UsedChromaFallback,
                    ["foregroundRatio"] = Math.Round(refined.ForegroundRatio, 4),
                    ["jobId"] = job.Id,
                    ["mode"] = "ui-kit",
                    ["effectiveMode"] = useQwenFallback ? (styleRefAsset is not null ? "qwen21-edit" : "qwen21") : "moss-layout",
                };
                if (styleRefAsset is not null)
                {
                    itemMetadata["styleReferenceAssetId"] = styleRefAsset.Id;
                    itemMetadata["stylePalette"] = referenceStyle!.PaletteHex.ToList();
                }
                if (nineSlice is not null)
                {
                    itemMetadata["nineSlice"] = new { left = nineSlice.Left, top = nineSlice.Top, right = nineSlice.Right, bottom = nineSlice.Bottom };
                }

                var itemDto = RegisterAsset(
                    request.ProjectId,
                    finalComponentPath,
                    "component",
                    $"{slot.Label} · {blueprint.Name}",
                    itemMetadata);

                itemAssets.Add(itemDto);
                trimmedForSheet.Add((finalComponentPath, slot.Bbox));
                zipEntries.Add((slot.SlotId, finalComponentPath));
                sheetSlotMeta.Add(new
                {
                    slotId = slot.SlotId,
                    label = slot.Label,
                    assetId = itemDto.Id,
                    fileUrl = itemDto.FileUrl,
                    bbox = slot.Bbox,
                });
                manifestSlots.Add(new
                {
                    slotId = slot.SlotId,
                    label = slot.Label,
                    assetId = itemDto.Id,
                    fileName = $"components/{slot.SlotId}.png",
                    bbox = slot.Bbox,
                    width = refined.Width,
                    height = refined.Height,
                    nineSlice = nineSlice is null ? null : new { left = nineSlice.Left, top = nineSlice.Top, right = nineSlice.Right, bottom = nineSlice.Bottom },
                    usedChromaFallback = refined.UsedChromaFallback,
                    foregroundRatio = Math.Round(refined.ForegroundRatio, 4),
                });
            }

            _store.UpdateJob(job.Id, item => item.Progress = 92);
            var sheetOutputPath = Path.Combine(
                outputDirectory,
                $"{stamp}_uikit_{Sanitize(blueprint.Id)}_{job.Id[^6..]}_sheet.png");
            await WorkbenchImageTools.ComposeTransparentKitSheetAsync(
                blueprint.Width,
                blueprint.Height,
                trimmedForSheet,
                sheetOutputPath,
                cancellationToken).ConfigureAwait(false);

            _store.UpdateJob(job.Id, item => item.Progress = 96);
            var zipOutputPath = Path.Combine(outputDirectory, $"{sheetAssetId}_kit.zip");
            var manifestJson = JsonSerializer.Serialize(new
            {
                preset = blueprint.Id,
                presetName = blueprint.Name,
                aspect = blueprint.Aspect,
                width = blueprint.Width,
                height = blueprint.Height,
                prompt = request.Prompt,
                effectivePrompt = comfyResult.PromptFinal ?? plan.GlobalPrompt,
                artDirection = plan.ArtDirection,
                plannerSource = plan.PlannerSource,
                backdrop = backdropHex,
                styleReferenceAssetId = styleRefAsset?.Id,
                stylePalette = referenceStyle?.PaletteHex,
                effectiveMode = useQwenFallback ? (styleRefAsset is not null ? "qwen21-edit" : "qwen21") : "moss-layout",
                seed = comfyResult.Seed ?? request.Seed,
                createdAt = WorkbenchStore.Now(),
                components = manifestSlots,
            }, new JsonSerializerOptions
            {
                WriteIndented = true,
                DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
            });

            await WorkbenchImageTools.BuildKitZipAsync(
                sheetOutputPath,
                zipEntries,
                manifestJson,
                zipOutputPath,
                cancellationToken).ConfigureAwait(false);

            var sheetMeta = new Dictionary<string, object?>
            {
                ["kitRole"] = "sheet",
                ["kitPreset"] = blueprint.Id,
                ["kitPresetName"] = blueprint.Name,
                ["kitRevision"] = 1,
                ["kitItemIds"] = itemAssets.Select(asset => asset.Id).ToList(),
                ["kitSlots"] = sheetSlotMeta,
                ["kitZipUrl"] = $"/api/assets/{sheetAssetId}/kit.zip",
                ["kitZipFileName"] = $"{Sanitize(blueprint.Id)}-ui-kit-{sheetAssetId[^6..]}.zip",
                ["prompt"] = request.Prompt,
                ["effectivePrompt"] = comfyResult.PromptFinal ?? plan.GlobalPrompt,
                ["negativePrompt"] = plan.NegativePrompt,
                ["artDirection"] = plan.ArtDirection,
                ["plannerSource"] = plan.PlannerSource,
                ["backdrop"] = backdropHex,
                ["keyColor"] = backdropHex,
                ["mode"] = "ui-kit",
                ["effectiveMode"] = useQwenFallback ? (styleRefAsset is not null ? "qwen21-edit" : "qwen21") : "moss-layout",
                ["model"] = request.Model,
                ["aspect"] = blueprint.Aspect,
                ["megapixels"] = request.Megapixels,
                ["seed"] = comfyResult.Seed ?? request.Seed,
                ["steps"] = request.Steps,
                ["jobId"] = job.Id,
            };
            if (styleRefAsset is not null)
            {
                sheetMeta["styleReferenceAssetId"] = styleRefAsset.Id;
                sheetMeta["stylePalette"] = referenceStyle!.PaletteHex.ToList();
            }

            var sheetDto = RegisterAsset(
                request.ProjectId,
                sheetOutputPath,
                "uikit",
                $"UI 套件 · {blueprint.Name} {DateTime.Now:MM-dd HH:mm}",
                sheetMeta,
                fixedId: sheetAssetId);

            var allAssets = new List<StudioAssetDto>(1 + itemAssets.Count) { sheetDto };
            allAssets.AddRange(itemAssets);
            return allAssets;
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    public Task RefreshKitZipManifestAsync(string sheetAssetId, CancellationToken cancellationToken)
        => RefreshKitSheetAndZipAsync(sheetAssetId, updatedSlotId: null, newSlotAsset: null, cancellationToken);

    private async Task RefreshKitSheetAndZipAsync(
        string sheetAssetId,
        string? updatedSlotId,
        StudioAssetDto? newSlotAsset,
        CancellationToken cancellationToken)
    {
        var sheetRecord = _store.GetAssetRecord(sheetAssetId);
        if (sheetRecord is null) return;

        var presetId = ReadMetadataString(sheetRecord.Metadata, "kitPreset") ?? "core";
        var blueprint = UiKitBlueprintCatalog.Resolve(presetId);
        var slotOrder = ReadKitSlots(sheetRecord.Metadata, blueprint);
        var nextSlots = new List<(string SlotId, string Label, string AssetId, int[] Bbox)>(slotOrder.Count);

        foreach (var entry in slotOrder)
        {
            if (!string.IsNullOrWhiteSpace(updatedSlotId)
                && newSlotAsset is not null
                && string.Equals(entry.SlotId, updatedSlotId, StringComparison.OrdinalIgnoreCase))
            {
                nextSlots.Add((entry.SlotId, entry.Label, newSlotAsset.Id, entry.Bbox));
            }
            else
            {
                nextSlots.Add(entry);
            }
        }

        if (!string.IsNullOrWhiteSpace(updatedSlotId)
            && newSlotAsset is not null
            && !nextSlots.Any(s => string.Equals(s.SlotId, updatedSlotId, StringComparison.OrdinalIgnoreCase)))
        {
            nextSlots.Add((updatedSlotId, ReadMetadataString(newSlotAsset.Metadata, "slotLabel") ?? updatedSlotId, newSlotAsset.Id, new[] { 100, 100, 900, 900 }));
        }

        var sheetItemsForCompose = new List<(string ImagePath, int[] Bbox)>();
        var zipComponents = new List<(string SlotId, string FilePath)>();
        var zipExtraEntries = new List<(string EntryPath, string FilePath)>();
        var manifestSlots = new List<object>();
        var updatedSheetSlotMeta = new List<object>();

        foreach (var slot in nextSlots)
        {
            var itemRecord = _store.GetAssetRecord(slot.AssetId);
            if (itemRecord is null || !File.Exists(itemRecord.FilePath)) continue;

            sheetItemsForCompose.Add((itemRecord.FilePath, slot.Bbox));
            zipComponents.Add((slot.SlotId, itemRecord.FilePath));
            var nineSlice = ReadNineSlice(itemRecord.Metadata);
            var stateFiles = ReadStringDictionary(itemRecord.Metadata, "buttonStateFiles");
            Dictionary<string, string>? stateManifest = null;
            if (stateFiles.Count > 0)
            {
                stateManifest = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (stateName, stateFilePath) in stateFiles)
                {
                    if (!File.Exists(stateFilePath)) continue;
                    var entryPath = $"states/{slot.SlotId}_{stateName}.png";
                    zipExtraEntries.Add((entryPath, stateFilePath));
                    stateManifest[stateName] = entryPath;
                }
            }

            updatedSheetSlotMeta.Add(new
            {
                slotId = slot.SlotId,
                label = slot.Label,
                assetId = itemRecord.Id,
                fileUrl = $"/api/assets/{itemRecord.Id}/file",
                bbox = slot.Bbox,
            });
            manifestSlots.Add(new
            {
                slotId = slot.SlotId,
                label = slot.Label,
                assetId = itemRecord.Id,
                fileName = $"components/{slot.SlotId}.png",
                bbox = slot.Bbox,
                width = itemRecord.Width,
                height = itemRecord.Height,
                nineSlice = nineSlice is null ? null : new { left = nineSlice.Left, top = nineSlice.Top, right = nineSlice.Right, bottom = nineSlice.Bottom },
                states = stateManifest,
            });
        }

        if (newSlotAsset is not null || updatedSlotId is not null)
        {
            await WorkbenchImageTools.ComposeTransparentKitSheetAsync(
                blueprint.Width,
                blueprint.Height,
                sheetItemsForCompose,
                sheetRecord.FilePath,
                cancellationToken).ConfigureAwait(false);
        }

        var manifestJson = JsonSerializer.Serialize(new
        {
            preset = blueprint.Id,
            presetName = blueprint.Name,
            aspect = blueprint.Aspect,
            width = blueprint.Width,
            height = blueprint.Height,
            prompt = ReadMetadataString(sheetRecord.Metadata, "prompt"),
            effectivePrompt = ReadMetadataString(sheetRecord.Metadata, "effectivePrompt"),
            artDirection = ReadMetadataString(sheetRecord.Metadata, "artDirection"),
            plannerSource = ReadMetadataString(sheetRecord.Metadata, "plannerSource"),
            backdrop = ReadMetadataString(sheetRecord.Metadata, "backdrop"),
            styleReferenceAssetId = ReadMetadataString(sheetRecord.Metadata, "styleReferenceAssetId"),
            stylePalette = ReadMetadataStringArray(sheetRecord.Metadata, "stylePalette"),
            effectiveMode = ReadMetadataString(sheetRecord.Metadata, "effectiveMode"),
            updatedAt = WorkbenchStore.Now(),
            components = manifestSlots,
        }, new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        });

        var zipOutputPath = Path.Combine(_store.GetAssetDirectory(sheetRecord.ProjectId), $"{sheetRecord.Id}_kit.zip");
        await WorkbenchImageTools.BuildKitZipAsync(
            sheetRecord.FilePath,
            zipComponents,
            manifestJson,
            zipOutputPath,
            cancellationToken,
            zipExtraEntries).ConfigureAwait(false);

        var nextRevision = ReadMetadataInt(sheetRecord.Metadata, "kitRevision", 1) + 1;
        var nextFileSize = File.Exists(sheetRecord.FilePath) ? new FileInfo(sheetRecord.FilePath).Length : sheetRecord.FileSize;
        _store.UpdateAsset(sheetAssetId, rec =>
        {
            rec.FileSize = nextFileSize;
            rec.Metadata["kitItemIds"] = nextSlots.Select(s => s.AssetId).ToList();
            rec.Metadata["kitSlots"] = updatedSheetSlotMeta;
            rec.Metadata["kitRevision"] = nextRevision;
        });
    }

    private static string ComputeAspectForBbox(UiKitBlueprint blueprint, int[] bbox)
    {
        if (bbox.Length < 4) return "1:1";
        var w = Math.Max(1.0, (bbox[3] - bbox[1]) / 1000.0 * blueprint.Width);
        var h = Math.Max(1.0, (bbox[2] - bbox[0]) / 1000.0 * blueprint.Height);
        var ratio = w / h;
        if (ratio >= 2.2) return "16:9";
        if (ratio >= 1.2) return "4:3";
        if (ratio <= 0.78) return "3:4";
        return "1:1";
    }

    private static string? ReadMetadataString(Dictionary<string, object?> metadata, string key)
    {
        if (!metadata.TryGetValue(key, out var raw) || raw is null) return null;
        if (raw is JsonElement je)
            return je.ValueKind == JsonValueKind.String ? je.GetString() : null;
        return raw.ToString();
    }

    private static int ReadMetadataInt(Dictionary<string, object?> metadata, string key, int fallback)
    {
        if (!metadata.TryGetValue(key, out var raw) || raw is null) return fallback;
        if (raw is JsonElement je && je.ValueKind == JsonValueKind.Number && je.TryGetInt32(out var val)) return val;
        if (raw is int i) return i;
        if (raw is long l) return (int)l;
        return fallback;
    }

    private static List<string> ReadMetadataStringArray(Dictionary<string, object?> metadata, string key)
    {
        var list = new List<string>();
        if (!metadata.TryGetValue(key, out var raw) || raw is null) return list;
        if (raw is JsonElement je && je.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in je.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                    list.Add(item.GetString()!);
            }
        }
        else if (raw is IEnumerable<string> strings)
        {
            list.AddRange(strings.Where(s => !string.IsNullOrWhiteSpace(s)));
        }
        else if (raw is System.Collections.IEnumerable seq)
        {
            foreach (var item in seq)
            {
                if (item is not null && !string.IsNullOrWhiteSpace(item.ToString()))
                    list.Add(item.ToString()!);
            }
        }
        return list;
    }

    private static int[]? ReadMetadataBbox(Dictionary<string, object?> metadata, string key)
    {
        if (!metadata.TryGetValue(key, out var raw) || raw is null) return null;
        if (raw is int[] arr && arr.Length >= 4) return arr;
        if (raw is JsonElement je && je.ValueKind == JsonValueKind.Array && je.GetArrayLength() >= 4)
            return je.EnumerateArray().Take(4).Select(x => x.GetInt32()).ToArray();
        return null;
    }

    private static NineSliceMargins? ReadNineSlice(Dictionary<string, object?> metadata)
    {
        if (!metadata.TryGetValue("nineSlice", out var raw) || raw is null) return null;
        if (raw is NineSliceMargins margins) return margins;
        try
        {
            var json = raw is JsonElement je ? je.GetRawText() : JsonSerializer.Serialize(raw);
            return JsonSerializer.Deserialize<NineSliceMargins>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch
        {
            return null;
        }
    }

    private static Dictionary<string, string> ReadStringDictionary(Dictionary<string, object?> metadata, string key)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!metadata.TryGetValue(key, out var raw) || raw is null) return dict;
        if (raw is IDictionary<string, string> clrDict)
        {
            foreach (var kv in clrDict) dict[kv.Key] = kv.Value;
            return dict;
        }
        if (raw is JsonElement je && je.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in je.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(prop.Value.GetString()))
                    dict[prop.Name] = prop.Value.GetString()!;
            }
        }
        return dict;
    }

    private static List<(string SlotId, string Label, string AssetId, int[] Bbox)> ReadKitSlots(
        Dictionary<string, object?> metadata,
        UiKitBlueprint blueprint)
    {
        var result = new List<(string SlotId, string Label, string AssetId, int[] Bbox)>();
        if (metadata.TryGetValue("kitSlots", out var raw) && raw is not null)
        {
            var json = raw is JsonElement je ? je.GetRawText() : JsonSerializer.Serialize(raw);
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        var slotId = el.TryGetProperty("slotId", out var sEl) ? sEl.GetString() : null;
                        var label = el.TryGetProperty("label", out var lEl) ? lEl.GetString() : null;
                        var assetId = el.TryGetProperty("assetId", out var aEl) ? aEl.GetString() : null;
                        if (string.IsNullOrWhiteSpace(slotId) || string.IsNullOrWhiteSpace(assetId)) continue;
                        int[] bbox = el.TryGetProperty("bbox", out var bEl) && bEl.ValueKind == JsonValueKind.Array && bEl.GetArrayLength() >= 4
                            ? bEl.EnumerateArray().Take(4).Select(x => x.GetInt32()).ToArray()
                            : blueprint.Slots.FirstOrDefault(s => s.SlotId == slotId)?.Bbox ?? new[] { 100, 100, 900, 900 };
                        result.Add((slotId!, label ?? slotId!, assetId!, bbox));
                    }
                }
            }
            catch
            {
            }
        }
        return result;
    }

    private StudioAssetDto RegisterAsset(
        string projectId,
        string filePath,
        string kind,
        string name,
        Dictionary<string, object?> metadata,
        string? fixedId = null)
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
            Id = string.IsNullOrWhiteSpace(fixedId) ? WorkbenchStore.NewId("ast") : fixedId,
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

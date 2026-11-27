using System.Collections.Concurrent;
using System.Threading.Channels;

namespace GameUIStudio.Host.Services.Workbench;

public sealed partial class GenerationRunner : IAsyncDisposable
{
    private static readonly HashSet<string> GenerationModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "page", "component", "panel", "character", "qwen21", "qwen21-edit", "reference", "layout",
        "moss", "moss-layout", "moss-edit", "ui-kit",
    };

    private static readonly HashSet<string> ToolModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "cutout", "upscale", "restyle", "text-edit", "local-edit", "crop", "outpaint", "decompose",
        "kit-refine", "kit-reroll", "kit-states",
    };

    private static readonly HashSet<string> ComponentKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "button", "panel", "card", "icon", "badge", "progress", "popup", "control", "currency", "character", "decoration", "background",
    };

    private static readonly HashSet<string> GenerationModels = new(StringComparer.OrdinalIgnoreCase)
    {
        "auto", "qwen21", "moss",
    };

    private readonly WorkbenchStore _store;
    private readonly Func<HostConfig> _configProvider;
    private readonly Channel<string> _queue = Channel.CreateUnbounded<string>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = false,
    });
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _running = new();
    private readonly ConcurrentDictionary<string, byte> _queuedJobs = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _statusGate = new(1, 1);
    private Task? _worker;
    private HealthResponse? _cachedHealth;
    private DateTime _healthCheckedAt = DateTime.MinValue;

    public GenerationRunner(WorkbenchStore store, Func<HostConfig> configProvider)
    {
        _store = store;
        _configProvider = configProvider;
    }

    public WorkbenchStore Store => _store;
    public int ActiveJobCount => _running.Count + _queuedJobs.Count;

    public Task StartAsync()
    {
        if (_worker is not null) return Task.CompletedTask;
        _store.Initialize();
        _store.RecoverInterruptedJobs();
        _worker = Task.Run(WorkerLoopAsync);
        foreach (var jobId in _store.GetResumableJobIds())
        {
            _queuedJobs[jobId] = 0;
            _queue.Writer.TryWrite(jobId);
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<StudioJob>> EnqueueGenerationAsync(GenerationRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_store.GetProject(request.ProjectId) is null)
            throw new InvalidOperationException("项目不存在。");
        var mode = (request.Mode ?? "").Trim().ToLowerInvariant();
        if (!GenerationModes.Contains(mode))
            throw new InvalidOperationException($"不支持的生成模式：{request.Mode}");
        var model = string.IsNullOrWhiteSpace(request.Model) ? "auto" : request.Model.Trim().ToLowerInvariant();
        if (!GenerationModels.Contains(model))
            throw new InvalidOperationException($"不支持的生成模型：{request.Model}");
        if (string.IsNullOrWhiteSpace(request.Prompt))
            throw new InvalidOperationException("提示词不能为空。");

        var referenceIds = (request.InputAssetIds ?? new List<string>()).Distinct().ToList();
        if (mode is "reference" or "layout" or "qwen21-edit" or "moss-edit" && referenceIds.Count == 0)
            throw new InvalidOperationException("当前模式至少需要一张参考图。");
        if (mode == "ui-kit" && referenceIds.Count > 1)
            referenceIds = referenceIds.Take(1).ToList();
        foreach (var id in referenceIds)
        {
            var asset = _store.GetAssetRecord(id);
            if (asset is null || asset.ProjectId != request.ProjectId)
                throw new InvalidOperationException("参考图不属于当前项目或已经不存在。");
        }

        var warnings = new List<string>();
        if (request.AllowText && model == "qwen21")
        {
            warnings.Add("当前所选 Qwen 2.1 不支持精确文字渲染，已忽略渲染文字开关；如需带文字 UI 请使用 MOSS-Image 或自动模型。");
        }

        var kitBlueprint = mode == "ui-kit" ? UiKitBlueprintCatalog.Resolve(request.KitPreset) : null;
        var count = mode == "ui-kit" ? 1 : Math.Clamp(request.Count, 1, 4);
        var jobs = new List<StudioJob>(count);
        for (var index = 0; index < count; index++)
        {
            var seed = request.Seed < 0 ? -1 : request.Seed + index;
            var resolvedAspect = kitBlueprint is not null
                ? kitBlueprint.Aspect
                : (string.IsNullOrWhiteSpace(request.Aspect) ? "16:9" : request.Aspect);
            var resolvedMegapixels = kitBlueprint is not null
                ? (request.Megapixels > 0.25 ? Math.Clamp(request.Megapixels, 1.0, 2.0) : 1.5)
                : Math.Clamp(request.Megapixels, 0.25, 2.0);
            var job = new StudioJob
            {
                Id = WorkbenchStore.NewId("job"),
                ProjectId = request.ProjectId,
                Tool = "generate",
                Status = "queued",
                Label = kitBlueprint is not null
                    ? $"UI 套件 · {kitBlueprint.Name}"
                    : (model == "auto" ? $"{ModeLabel(mode)} · {index + 1}" : $"{ModelLabel(model)} · {ModeLabel(mode)} · {index + 1}"),
                Progress = 0,
                Generation = new GenerationRequest
                {
                    ProjectId = request.ProjectId,
                    Mode = mode,
                    Model = model,
                    Prompt = request.Prompt.Trim(),
                    NegativePrompt = string.IsNullOrWhiteSpace(request.NegativePrompt) ? null : request.NegativePrompt.Trim(),
                    Aspect = resolvedAspect,
                    Megapixels = resolvedMegapixels,
                    Count = 1,
                    Seed = seed,
                    Steps = Math.Clamp(request.Steps, 4, 80),
                    AllowText = request.AllowText,
                    KitPreset = kitBlueprint?.Id,
                    InputAssetIds = referenceIds,
                },
                Warnings = new List<string>(warnings),
                CreatedAt = WorkbenchStore.Now(),
            };
            _store.UpsertJob(job);
            jobs.Add(_store.GetJob(job.Id)!);
            _queuedJobs[job.Id] = 0;
            _queue.Writer.TryWrite(job.Id);
        }
        return Task.FromResult<IReadOnlyList<StudioJob>>(jobs);
    }

    public Task<StudioJob> EnqueueToolAsync(ToolRunRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_store.GetProject(request.ProjectId) is null)
            throw new InvalidOperationException("项目不存在。");
        var tool = (request.Tool ?? "").Trim().ToLowerInvariant();
        if (!ToolModes.Contains(tool))
            throw new InvalidOperationException($"不支持的图像工具：{request.Tool}");
        var asset = _store.GetAssetRecord(request.AssetId);
        if (asset is null || asset.ProjectId != request.ProjectId)
            throw new InvalidOperationException("源资产不存在或不属于当前项目。");
        if ((tool is "restyle" or "text-edit" or "local-edit") && string.IsNullOrWhiteSpace(request.Prompt))
            throw new InvalidOperationException(tool == "text-edit" ? "请填写文字修改指令。" : "请填写编辑描述。");
        if (tool == "decompose" && (request.Boxes is null || request.Boxes.Count == 0))
            throw new InvalidOperationException("请先在截图上框选至少一个组件。");

        var boxes = request.Boxes is null ? null : request.Boxes.Select(box =>
        {
            var width = Math.Clamp(box.Width, 0.02, 1);
            var height = Math.Clamp(box.Height, 0.02, 1);
            var kind = (box.Kind ?? "").Trim().ToLowerInvariant();
            if (kind.Length == 0) kind = "button";
            if (!ComponentKinds.Contains(kind))
                throw new InvalidOperationException($"不支持的组件类别：{box.Kind}");
            return new ComponentBox
            {
                X = Math.Clamp(box.X, 0, 1 - width),
                Y = Math.Clamp(box.Y, 0, 1 - height),
                Width = width,
                Height = height,
                Kind = kind,
            };
        }).ToList();
        var method = (request.Method ?? "").Trim().ToLowerInvariant();
        if (method is not "quick") method = "ai";
        var warnings = new List<string>();
        if (tool == "local-edit" && LooksLikeTextEditPrompt(request.Prompt))
            warnings.Add("检测到文字修改意图。选区重绘会抑制文字生成，建议改用“文字修改”（text-edit）；本任务仍会继续执行。");

        var job = new StudioJob
        {
            Id = WorkbenchStore.NewId("job"),
            ProjectId = request.ProjectId,
            Tool = tool,
            Status = "queued",
            Label = tool == "decompose"
                ? $"{ToolLabel(tool)} · {ComponentKindLabel(boxes![0].Kind)}"
                : ToolLabel(tool),
            Progress = 0,
            ToolRequest = new ToolRunRequest
            {
                ProjectId = request.ProjectId,
                Tool = tool,
                AssetId = request.AssetId,
                Prompt = string.IsNullOrWhiteSpace(request.Prompt) ? null : request.Prompt.Trim(),
                Scale = Math.Clamp(request.Scale <= 0 ? 4 : request.Scale, 1, 8),
                OutpaintRatio = string.IsNullOrWhiteSpace(request.OutpaintRatio) ? null : request.OutpaintRatio.Trim(),
                Method = method,
                Region = request.Region is null ? null : new RegionRect
                {
                    X = Math.Clamp(request.Region.X, 0, 0.98),
                    Y = Math.Clamp(request.Region.Y, 0, 0.98),
                    Width = Math.Clamp(request.Region.Width, 0.02, 1),
                    Height = Math.Clamp(request.Region.Height, 0.02, 1),
                },
                Boxes = boxes,
            },
            Warnings = warnings,
            CreatedAt = WorkbenchStore.Now(),
        };
        _store.UpsertJob(job);
        _queuedJobs[job.Id] = 0;
        _queue.Writer.TryWrite(job.Id);
        return Task.FromResult(_store.GetJob(job.Id)!);
    }

    public Task<StudioJob?> CancelAsync(string jobId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var job = _store.GetJob(jobId);
        if (job is null) return Task.FromResult<StudioJob?>(null);
        if (job.Status == "queued")
        {
            _queuedJobs.TryRemove(jobId, out _);
            var cancelled = _store.UpdateJob(jobId, item =>
            {
                item.Status = "cancelled";
                item.FinishedAt = WorkbenchStore.Now();
                item.Error = "任务已取消。";
            });
            return Task.FromResult(cancelled);
        }
        if (job.Status == "running")
        {
            _store.UpdateJob(jobId, item => item.CancelRequested = true);
            if (_running.TryGetValue(jobId, out var cts))
            {
                try { cts.Cancel(); } catch { }
            }
        }
        return Task.FromResult(_store.GetJob(jobId));
    }

    public async Task<HealthResponse> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        if (_cachedHealth is not null && DateTime.UtcNow - _healthCheckedAt < TimeSpan.FromSeconds(8))
            return CloneHealth(_cachedHealth);

        await _statusGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_cachedHealth is not null && DateTime.UtcNow - _healthCheckedAt < TimeSpan.FromSeconds(8))
                return CloneHealth(_cachedHealth);
            var health = await QueryComfyStatusAsync(cancellationToken).ConfigureAwait(false);
            health.WorkbenchQueue = ActiveJobCount;
            _cachedHealth = health;
            _healthCheckedAt = DateTime.UtcNow;
            return CloneHealth(health);
        }
        finally
        {
            _statusGate.Release();
        }
    }

    private async Task WorkerLoopAsync()
    {
        try
        {
            await foreach (var jobId in _queue.Reader.ReadAllAsync(_cts.Token).ConfigureAwait(false))
            {
                if (_cts.IsCancellationRequested) break;
                _queuedJobs.TryRemove(jobId, out _);
                var job = _store.GetJob(jobId);
                if (job is null || job.Status != "queued") continue;
                await ExecuteJobAsync(jobId).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static string ModeLabel(string mode) => mode switch
    {
        "page" => "UI 页面",
        "component" => "组件",
        "panel" => "九宫格",
        "character" => "角色设计",
        "qwen21" => "文本生图",
        "reference" => "参考构图",
        "layout" => "布局生成",
        "qwen21-edit" => "参考改图",
        "moss" => "文本生图",
        "moss-layout" => "布局排版",
        "moss-edit" => "参考改图",
        "ui-kit" => "UI 套件",
        _ => mode,
    };

    private static string ModelLabel(string model) => model switch
    {
        "qwen21" => "Qwen 2.1",
        "moss" => "MOSS-Image",
        _ => "自动",
    };

    private static string ToolLabel(string tool) => tool switch
    {
        "cutout" => "一键抠图",
        "upscale" => "快速放大",
        "restyle" => "风格重绘",
        "text-edit" => "文字修改",
        "local-edit" => "选区重绘",
        "crop" => "裁切",
        "outpaint" => "生成式扩图",
        "decompose" => "组件拆解",
        "kit-refine" => "单件 1K 精修",
        "kit-reroll" => "重抽槽位",
        "kit-states" => "按钮四态",
        _ => tool,
    };

    private static readonly string[] ExplicitTextEditCues =
    {
        "文字", "文案", "字样", "两个字", "这几个字", "字改", "错别字",
        "标题字", "按钮文字", "标签文字", "招牌", "名字改",
    };

    private static readonly string[] ObjectEditCues =
    {
        "人物", "角色", "人体", "服装", "背景", "武器", "手部", "面部", "头发",
        "光效", "物体", "一只", "一个",
    };

    public static bool LooksLikeTextEditPrompt(string? prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt)) return false;
        var text = prompt.Trim();
        if (ExplicitTextEditCues.Any(cue => text.Contains(cue, StringComparison.OrdinalIgnoreCase)))
            return true;
        if (ObjectEditCues.Any(cue => text.Contains(cue, StringComparison.OrdinalIgnoreCase)))
            return false;
        if (text.Length > 40) return false;
        return System.Text.RegularExpressions.Regex.IsMatch(
            text,
            @"(改为|改成|替换为|换成|变成)[^。！？!?；;]{0,16}");
    }

    internal static string ComponentKindLabel(string kind) => kind switch
    {
        "button" => "按钮",
        "panel" => "面板",
        "card" => "卡片",
        "icon" => "图标",
        "badge" => "徽章",
        "progress" => "进度条",
        "popup" => "弹窗",
        "control" => "控件",
        "currency" => "货币",
        "character" => "角色头像",
        "decoration" => "装饰",
        "background" => "背景",
        _ => "组件",
    };

    private static HealthResponse CloneHealth(HealthResponse source) => new()
    {
        Ok = source.Ok,
        ComfyUrl = source.ComfyUrl,
        ComfyVersion = source.ComfyVersion,
        Gpu = source.Gpu,
        ReadyBackends = new List<string>(source.ReadyBackends),
        BirefnetReady = source.BirefnetReady,
        QueueRunning = source.QueueRunning,
        QueuePending = source.QueuePending,
        WorkbenchQueue = source.WorkbenchQueue,
        Message = source.Message,
    };

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _queue.Writer.TryComplete();
        foreach (var cts in _running.Values)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }
        _running.Clear();
        if (_worker is not null)
        {
            try { await Task.WhenAny(_worker, Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false); }
            catch { }
        }
        _statusGate.Dispose();
        _cts.Dispose();
    }
}

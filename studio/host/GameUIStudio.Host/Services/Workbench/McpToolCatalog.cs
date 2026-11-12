using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace GameUIStudio.Host.Services.Workbench;

public sealed record McpToolDefinition(
    string Name,
    string Description,
    JsonObject InputSchema,
    Func<JsonElement, CancellationToken, Task<object?>> Execute);

/// <summary>
/// MCP 工具注册表：工具定义的唯一事实源，直接调用 WorkbenchStore / GenerationRunner。
/// 由 StudioServer 的 /mcp 端点（Streamable HTTP）与客户机 stdio 薄桥共用。
/// </summary>
public sealed class McpToolCatalog
{
    private static readonly JsonSerializerOptions ArgsOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly string[] GenerationModes =
    {
        "page", "component", "panel", "character", "qwen21", "qwen21-edit", "reference", "layout",
        "moss", "moss-layout", "moss-edit",
    };
    private static readonly string[] ImageTools =
    {
        "cutout", "upscale", "restyle", "text-edit", "local-edit", "crop", "outpaint", "decompose",
    };

    private readonly WorkbenchStore _store;
    private readonly GenerationRunner _runner;
    private readonly List<McpToolDefinition> _tools;
    private readonly HttpClient _httpClient = new() { Timeout = TimeSpan.FromSeconds(90) };
    private readonly AsyncLocal<string?> _requestBaseUrl = new();

    public McpToolCatalog(WorkbenchStore store, GenerationRunner runner)
    {
        _store = store;
        _runner = runner;
        _tools = Build();
    }

    /// <summary>宿主 API 对外地址，由 StudioServer 启动后设置（capabilities/下载链接用）。</summary>
    public string? BaseUrl { get; set; }

    /// <summary>当前请求应使用的对外地址；局域网请求优先用 LanUrl，避免返回 127.0.0.1。</summary>
    public string EffectiveBaseUrl => _requestBaseUrl.Value
        ?? (string.IsNullOrWhiteSpace(BaseUrl) ? $"http://127.0.0.1:{StudioServer.PreferredPort}" : BaseUrl.TrimEnd('/'));

    public int ToolCount => _tools.Count;

    public JsonArray ToJsonArray()
    {
        var array = new JsonArray();
        foreach (var tool in _tools)
        {
            array.Add(new JsonObject
            {
                ["name"] = tool.Name,
                ["description"] = tool.Description,
                ["inputSchema"] = JsonNode.Parse(tool.InputSchema.ToJsonString())!.DeepClone(),
            });
        }
        return array;
    }

    public async Task<JsonObject?> CallAsync(string name, JsonElement arguments, string? requestBaseUrl, CancellationToken cancellationToken)
    {
        _requestBaseUrl.Value = requestBaseUrl;
        try
        {
            var tool = _tools.FirstOrDefault(item => item.Name == name)
                ?? throw new InvalidOperationException($"unknown tool: {name}");
            var result = await tool.Execute(arguments, cancellationToken);
            return ToolResult(result);
        }
        finally
        {
            _requestBaseUrl.Value = null;
        }
    }

    public Task<JsonObject?> CallAsync(string name, JsonElement arguments, CancellationToken cancellationToken)
        => CallAsync(name, arguments, null, cancellationToken);

    private static JsonObject ToolResult(object? result)
    {
        return new JsonObject
        {
            ["content"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = JsonSerializer.Serialize(result, new JsonSerializerOptions
                    {
                        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                        WriteIndented = true,
                    }),
                },
            },
        };
    }

    private McpToolDefinition Define(
        string name,
        string description,
        string schemaJson,
        Func<JsonElement, CancellationToken, Task<object?>> execute)
    {
        return new McpToolDefinition(name, description, Schema(schemaJson), execute);
    }

    private List<McpToolDefinition> Build()
    {        return
        [
            Define("studio_health",
                "Check Game UI Studio API, ComfyUI and model backend readiness.",
                "{}",
                async (_, ct) => await _runner.GetHealthAsync(ct)),
            Define("studio_capabilities",
                "List available generation modes, image tools and backend readiness.",
                "{}",
                async (_, ct) => new
                {
                    apiUrl = EffectiveBaseUrl,
                    generationModes = GenerationModes,
                    imageTools = ImageTools,
                    health = await _runner.GetHealthAsync(ct),
                }),
            Define("studio_list_projects",
                "List all local projects.",
                "{}",
                (_, _) => Task.FromResult<object?>(_store.ListProjects())),
            Define("studio_create_project",
                "Create a project.",
                """
                    { "type": "object", "additionalProperties": false, "required": ["name"],
                      "properties": { "name": { "type": "string" }, "description": { "type": "string" }, "styleNotes": { "type": "string" } } }
                    """,
                (args, _) => Task.FromResult<object?>(_store.CreateProject(
                    string.IsNullOrWhiteSpace(ReqString(args, "name")) ? "未命名项目" : ReqString(args, "name").Trim(),
                    OptString(args, "description"),
                    OptString(args, "styleNotes")))),
            Define("studio_update_project",
                "Update project name/description/style notes.",
                """
                    { "type": "object", "additionalProperties": false, "required": ["projectId"],
                      "properties": { "projectId": { "type": "string" }, "name": { "type": "string" }, "description": { "type": "string" }, "styleNotes": { "type": "string" } } }
                    """,
                (args, _) =>
                {
                    var project = _store.UpdateProject(
                        ReqString(args, "projectId"),
                        OptString(args, "name"),
                        OptString(args, "description"),
                        OptString(args, "styleNotes"));
                    return Task.FromResult<object?>(project ?? throw new InvalidOperationException("项目不存在。"));
                }),
            Define("studio_list_assets",
                "List assets of a project (include trash=true for recycle bin).",
                """
                    { "type": "object", "additionalProperties": false, "required": ["projectId"],
                      "properties": { "projectId": { "type": "string" }, "trash": { "type": "boolean", "default": false } } }
                    """,
                (args, _) => Task.FromResult<object?>(_store.ListAssets(ReqString(args, "projectId"), trashed: OptBool(args, "trash")))),
            Define("studio_get_asset",
                "Get asset metadata by id.",
                """
                    { "type": "object", "additionalProperties": false, "required": ["assetId"],
                      "properties": { "assetId": { "type": "string" } } }
                    """,
                (args, _) => Task.FromResult<object?>(_store.GetAsset(ReqString(args, "assetId"))
                    ?? throw new InvalidOperationException("资产不存在。"))),
            Define("studio_upload_asset",
                "Upload image content (base64) as a project asset. Supported: PNG/JPG/WEBP up to 50MB.",
                """
                    { "type": "object", "additionalProperties": false, "required": ["projectId", "fileName", "base64Content"],
                      "properties": {
                        "projectId": { "type": "string" },
                        "kind": { "type": "string", "default": "reference" },
                        "fileName": { "type": "string", "description": "original file name; extension decides format (png/jpg/webp)" },
                        "base64Content": { "type": "string", "description": "base64-encoded image bytes" } } }
                    """,
                (args, _) =>
                {
                    var content = ReqString(args, "base64Content");
                    var data = Convert.FromBase64String(content);
                    return Task.FromResult<object?>(WorkbenchAssetUpload.SaveFromBytes(
                        _store,
                        ReqString(args, "projectId"),
                        OptString(args, "kind") ?? "reference",
                        OptString(args, "fileName") ?? "upload.png",
                        data));
                }),
            Define("studio_download_asset",
                "Get asset file download info: absolute url and relative fileUrl, both served by the Host.",
                """
                    { "type": "object", "additionalProperties": false, "required": ["assetId"],
                      "properties": { "assetId": { "type": "string" } } }
                    """,
                (args, _) => Task.FromResult<object?>(DownloadInfo(ReqString(args, "assetId")))),
            Define("studio_delete_asset",
                "Move an asset to the recycle bin (soft delete). Requires confirm=true.",
                """
                    { "type": "object", "additionalProperties": false, "required": ["assetId", "confirm"],
                      "properties": { "assetId": { "type": "string" }, "confirm": { "type": "boolean", "const": true } } }
                    """,
                (args, _) =>
                {
                    RequireConfirm(args);
                    return Task.FromResult<object?>(new { ok = _store.DeleteAsset(ReqString(args, "assetId")) });
                }),
            Define("studio_restore_asset",
                "Restore an asset from the recycle bin.",
                """
                    { "type": "object", "additionalProperties": false, "required": ["assetId"],
                      "properties": { "assetId": { "type": "string" } } }
                    """,
                (args, _) => Task.FromResult<object?>(_store.RestoreAsset(ReqString(args, "assetId"))
                    ?? throw new InvalidOperationException("回收站中找不到该资产。"))),
            Define("studio_purge_asset",
                "Permanently delete a trashed asset and its file. Requires confirm=true.",
                """
                    { "type": "object", "additionalProperties": false, "required": ["assetId", "confirm"],
                      "properties": { "assetId": { "type": "string" }, "confirm": { "type": "boolean", "const": true } } }
                    """,
                (args, _) =>
                {
                    RequireConfirm(args);
                    return Task.FromResult<object?>(new { ok = _store.PurgeAsset(ReqString(args, "assetId")) });
                }),
            Define("studio_generate_image",
                "Queue image generation job(s). Use studio_wait_job to wait for completion.",
                """
                    { "type": "object", "additionalProperties": false, "required": ["projectId", "prompt"],
                      "properties": {
                        "projectId": { "type": "string" }, "prompt": { "type": "string" },
                        "negativePrompt": { "type": "string" },
                        "mode": { "type": "string", "description": "For modifying an existing asset's visible text, prefer studio_run_image_tool with tool='text-edit'. qwen21-edit is the underlying whole-image reference-edit workflow; moss-edit is the MOSS text-strong alternative.", "enum": ["page", "component", "panel", "character", "qwen21", "qwen21-edit", "reference", "layout", "moss", "moss-layout", "moss-edit"], "default": "qwen21" },
                        "model": { "type": "string", "enum": ["auto", "flux3", "qwen21", "moss"], "default": "auto" },
                        "aspect": { "type": "string", "default": "1:1" },
                        "megapixels": { "type": "number", "default": 1 },
                        "count": { "type": "integer", "minimum": 1, "maximum": 4, "default": 1 },
                        "seed": { "type": "integer", "default": 42 },
                        "steps": { "type": "integer", "default": 25 },
                        "inputAssetIds": { "type": "array", "items": { "type": "string" } } } }
                    """,
                async (args, ct) => await _runner.EnqueueGenerationAsync(
                    NormalizeGenerationRequest(JsonSerializer.Deserialize<GenerationRequest>(args.GetRawText(), ArgsOptions) ?? new GenerationRequest(), args),
                    ct)),
            Define("studio_run_image_tool",
                "Queue cutout, upscale, restyle, text edit, local inpaint, crop, outpaint or decompose (split a UI screenshot into standalone component assets). "
                + "TEXT ROUTING: use tool='text-edit' for adding, replacing, correcting or restyling visible text, labels, titles, button copy or signs; it runs Qwen-Image 2.1 reference edit on the whole image. "
                + "Use tool='local-edit' only for masked object, background or local design replacement; Do NOT use local-edit for exact text changes because its inpaint prompt suppresses text generation. If a text request is sent to local-edit, the job still runs but returns a warning. "
                + "DECOMPOSE BOX RULES (ai method): the box is a hard prompt boundary — anything fully enclosed is redrawn or erased, anything cross-cut stays. "
                + "For a labelled node (circular skill node, icon with a caption below), the box MUST enclose the whole text label with margin; a box that cuts through white outlined text leaves the text baked into the icon. "
                + "Practical framing: for a circular node of radius R centred at (cx,cy), box = circle expanded by L38/T9/R46/B20 px (aspect ~1.3, NOT square). "
                + "For square/hex skill frames the label already sits inside the frame — use the tight frame plus ~10px only; do not apply the circle formula. "
                + "Known failure modes: (a) cutting text → text残留; (b) pure saturated fills (coloured button plates) get erased as background because the prompt demands a pure magenta backdrop — prefer quick method or no fill for those; (c) ai output is ~1024px on the long edge and does not preserve source aspect; (d) quick keeps original pixels (often tiny) and never removes text.",
                """
                    { "type": "object", "additionalProperties": false, "required": ["projectId", "assetId", "tool"],
                      "properties": {
                        "projectId": { "type": "string" }, "assetId": { "type": "string" },
                        "tool": { "type": "string", "description": "text-edit: exact visible text changes via Qwen-Image 2.1 reference edit (no region). local-edit: masked object/background replacement only (region required by the UI). crop: region crop. outpaint/decompose retain their existing semantics.", "enum": ["cutout", "upscale", "restyle", "text-edit", "local-edit", "crop", "outpaint", "decompose"] },
                        "prompt": { "type": "string", "description": "Required for restyle, text-edit and local-edit. For text-edit, name the exact old text and the exact replacement text." }, "scale": { "type": "number" },
                        "region": { "type": "object", "description": "Only used by crop and local-edit. Ignored by text-edit, which edits the full image.", "additionalProperties": false, "properties": { "x": { "type": "number" }, "y": { "type": "number" }, "width": { "type": "number" }, "height": { "type": "number" } } },
                        "outpaintRatio": { "type": "string" },
                        "method": { "type": "string", "enum": ["ai", "quick"], "description": "ai = crop → upscale → Qwen redraw on magenta → BiRefNet cutout (removes text, output ~1024px). quick = crop → BiRefNet only (keeps original pixels and all text)." },
                        "boxes": { "type": "array", "description": "One box per call; the UI loops per box. Normalised 0-1 against the source asset. Enclose the FULL component including its text label plus margin — the box edge is a hard boundary for what gets redrawn or erased.", "items": { "type": "object", "additionalProperties": false, "required": ["x", "y", "width", "height", "kind"],
                          "properties": { "x": { "type": "number" }, "y": { "type": "number" }, "width": { "type": "number" }, "height": { "type": "number" },
                            "kind": { "type": "string", "description": "Component kind. Use panel/card (not button) for coloured container plates so the model treats them as container fill instead of background.", "enum": ["button", "panel", "card", "icon", "badge", "progress", "popup", "control", "currency", "character", "decoration", "background"] } } } } } }
                    """,
                async (args, ct) =>
                {
                    var request = JsonSerializer.Deserialize<ToolRunRequest>(args.GetRawText(), ArgsOptions)
                        ?? throw new InvalidOperationException("工具参数缺失。");
                    return await _runner.EnqueueToolAsync(request, ct);
                }),
            Define("studio_list_jobs",
                "List recent generation and tool jobs.",
                """
                    { "type": "object", "additionalProperties": false, "required": ["projectId"],
                      "properties": { "projectId": { "type": "string" }, "limit": { "type": "integer", "minimum": 1, "maximum": 500, "default": 100 } } }
                    """,
                (args, _) => Task.FromResult<object?>(_store.ListJobs(ReqString(args, "projectId"), OptInt(args, "limit") ?? 100))),
            Define("studio_get_job",
                "Get one job and its result assets.",
                """
                    { "type": "object", "additionalProperties": false, "required": ["jobId"],
                      "properties": { "jobId": { "type": "string" } } }
                    """,
                (args, _) => Task.FromResult<object?>(_store.GetJob(ReqString(args, "jobId"))
                    ?? throw new InvalidOperationException("任务不存在。"))),
            Define("studio_wait_job",
                "Poll a job until succeeded, failed or cancelled (returns the last known state on timeout).",
                """
                    { "type": "object", "additionalProperties": false, "required": ["jobId"],
                      "properties": { "jobId": { "type": "string" },
                        "timeoutSeconds": { "type": "number", "minimum": 1, "maximum": 1800, "default": 300 },
                        "pollIntervalSeconds": { "type": "number", "minimum": 0.5, "maximum": 10, "default": 1 } } }
                    """,
                async (args, ct) => await WaitJobAsync(args, ct)),
            Define("studio_cancel_job",
                "Cancel a queued or running job. Requires confirm=true.",
                """
                    { "type": "object", "additionalProperties": false, "required": ["jobId", "confirm"],
                      "properties": { "jobId": { "type": "string" }, "confirm": { "type": "boolean", "const": true } } }
                    """,
                async (args, ct) =>
                {
                    RequireConfirm(args);
                    var job = await _runner.CancelAsync(ReqString(args, "jobId"), ct);
                    return job ?? throw new InvalidOperationException("任务不存在。");
                }),
            Define("studio_list_templates",
                "List built-in game UI generation templates that can be passed to studio_generate_image.",
                "{}",
                (_, _) => Task.FromResult<object?>(new { templates = StudioTemplates })),
            Define("studio_optimize_prompt",
                "Rewrite a weak prompt into explicit preservation, change, removal and output constraints. Uses configured cloud LLM when available, otherwise a local structured rewrite.",
                """
                    { "type": "object", "additionalProperties": false, "required": ["draftPrompt"],
                      "properties": {
                        "draftPrompt": { "type": "string" },
                        "mode": { "type": "string", "enum": ["page", "component", "panel", "character", "qwen21", "qwen21-edit", "reference", "layout", "moss", "moss-layout", "moss-edit"], "default": "qwen21" },
                        "aspect": { "type": "string" },
                        "preserve": { "type": "array", "items": { "type": "string" } },
                        "changes": { "type": "array", "items": { "type": "string" } },
                        "remove": { "type": "array", "items": { "type": "string" } } } }
                    """,
                (args, ct) => OptimizePromptAsync(args, ct)),
        ];
    }

    private object? DownloadInfo(string assetId)
    {
        var asset = _store.GetAsset(assetId) ?? throw new InvalidOperationException("资产不存在。");
        var fileUrl = $"/api/assets/{assetId}/file";
        return new
        {
            assetId,
            fileName = asset.FileName,
            fileUrl,
            url = EffectiveBaseUrl + fileUrl,
            sizeBytes = asset.FileSize,
        };
    }

    private async Task<StudioJob?> WaitJobAsync(JsonElement args, CancellationToken cancellationToken)
    {
        var jobId = ReqString(args, "jobId");
        var timeoutSeconds = Math.Clamp(OptDouble(args, "timeoutSeconds") ?? 300, 1, 1800);
        var pollSeconds = Math.Clamp(OptDouble(args, "pollIntervalSeconds") ?? 1, 0.5, 10);
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (true)
        {
            var job = _store.GetJob(jobId) ?? throw new InvalidOperationException("任务不存在。");
            if (job.Status is "succeeded" or "failed" or "cancelled") return job;
            if (DateTime.UtcNow >= deadline) return job;
            await Task.Delay(TimeSpan.FromSeconds(pollSeconds), cancellationToken);
        }
    }

    private static GenerationRequest NormalizeGenerationRequest(GenerationRequest request, JsonElement args)
    {
        if (!args.TryGetProperty("mode", out _)) request.Mode = "qwen21";
        if (!args.TryGetProperty("model", out _)) request.Model = "auto";
        if (!args.TryGetProperty("aspect", out _)) request.Aspect = "1:1";
        if (!args.TryGetProperty("megapixels", out _)) request.Megapixels = 1;
        if (!args.TryGetProperty("count", out _)) request.Count = 1;
        if (!args.TryGetProperty("seed", out _)) request.Seed = 42;
        if (!args.TryGetProperty("steps", out _)) request.Steps = 25;
        request.InputAssetIds ??= new List<string>();
        return request;
    }

    private static void RequireConfirm(JsonElement args)
    {
        if (!args.TryGetProperty("confirm", out var confirm) || confirm.ValueKind != JsonValueKind.True)
            throw new InvalidOperationException("破坏性操作需要 confirm=true。");
    }

    private static string ReqString(JsonElement args, string name)
    {
        var value = OptString(args, name);
        return string.IsNullOrWhiteSpace(value)
            ? throw new InvalidOperationException($"缺少参数：{name}")
            : value;
    }

    private static string? OptString(JsonElement args, string name)
    {
        return args.ValueKind == JsonValueKind.Object
            && args.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static bool OptBool(JsonElement args, string name)
    {
        return args.ValueKind == JsonValueKind.Object
            && args.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.True;
    }

    private static int? OptInt(JsonElement args, string name)
    {
        return args.ValueKind == JsonValueKind.Object
            && args.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.Number
            ? value.GetInt32()
            : null;
    }

    private static double? OptDouble(JsonElement args, string name)
    {
        return args.ValueKind == JsonValueKind.Object
            && args.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble()
            : null;
    }

    private static string[] OptStringArray(JsonElement args, string name)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
            return [];
        return value.EnumerateArray()
            .Where(item => item.ValueKind == JsonValueKind.String)
            .Select(item => item.GetString() ?? "")
            .Where(item => item.Length > 0)
            .ToArray();
    }

    private static JsonObject Schema(string json)
    {
        var schema = JsonNode.Parse(json)!.AsObject();
        // MCP 客户端 SDK 要求 inputSchema 至少是 {"type":"object"}；空 schema 会让 tools/list 整体校验失败。
        if (!schema.ContainsKey("type")) schema["type"] = "object";
        if (schema["type"] is JsonValue typeValue && typeValue.TryGetValue<string>(out var typeName) && typeName == "object")
        {
            if (!schema.ContainsKey("properties")) schema["properties"] = new JsonObject();
            if (!schema.ContainsKey("additionalProperties")) schema["additionalProperties"] = false;
        }
        return schema;
    }

    // ---- studio_list_templates ----

    private static readonly object[] StudioTemplates =
    [
        new { id = "fantasy-home", category = "UI 页面", title = "奇幻主城界面", mode = "page", aspect = "16:9", prompt = "A polished fantasy game home screen background, ornate but readable layout, deep emerald forest materials, warm parchment panels, aged gold trim, glowing amber accents, spacious central hero stage, left navigation rail, top currency strip, bottom action dock, blank label plates, clean information hierarchy, no readable text, no letters, no words, no logo, no watermark" },
        new { id = "sci-fi-hud", category = "UI 页面", title = "科幻战术 HUD", mode = "page", aspect = "16:9", prompt = "A premium sci-fi tactical game HUD, matte gunmetal panels, precision-cut chamfers, cyan holographic accents, subtle scanlines, dark smoky glass, modular data cards, bottom skill bar, right mission tracker, blank labels, high readability, no text, no typography, no logo, no watermark" },
        new { id = "primary-button", category = "组件", title = "主按钮底座", mode = "component", aspect = "1:1", prompt = "A single primary fantasy game UI button base, wide rounded silhouette, warm ivory center plate, carved dark wood rim, restrained gold trim, subtle inner glow, soft bevel, generous padding, isolated on pure magenta background, centered, no text, no letters, no icon, no shadow crossing the edge, no watermark" },
        new { id = "icon-batch", category = "组件", title = "技能图标组件板", mode = "component", aspect = "1:1", prompt = "A clean 3 by 3 component board of nine distinct fantasy skill icons: fire burst, frost shard, wind slash, stone shield, healing leaf, shadow dagger, lightning rune, water orb, holy star. Consistent painterly game icon style, bold silhouette, ornate bronze frames, even spacing, pure magenta background, no text, no numbers, no grid lines, no watermark" },
        new { id = "nine-slice-panel", category = "九宫格", title = "九宫格弹窗底板", mode = "panel", aspect = "1:1", prompt = "A square nine-slice game UI panel background, symmetrical carved dark walnut frame, warm parchment interior, brass corner ornaments, subtle inner shadow, clean large empty center area designed for stretching, isolated on pure magenta background, no text, no labels, no icons, no watermark" },
        new { id = "item-icon", category = "道具", title = "传奇单手剑", mode = "component", aspect = "1:1", prompt = "A legendary single-handed fantasy sword game item, three-quarter view, forged steel blade with subtle micro-scratches, leather-wrapped grip, aged bronze crossguard with verdigris, small gemstone pommel, strong readable silhouette, generous padding, soft studio rim light, isolated on pure magenta background, no text, no logo, no watermark" },
        new { id = "character-portrait", category = "角色", title = "游侠角色立绘", mode = "character", aspect = "3:4", prompt = "A stylized fantasy ranger character portrait for a premium mobile game, confident expression, layered leather cloak, antler-shaped shoulder ornaments, emerald and amber palette, painterly thick brushwork, rim light, clean silhouette, centered half-body composition, detailed face, no text, no logo, no watermark" },
    ];

    // ---- studio_optimize_prompt ----

    private async Task<object?> OptimizePromptAsync(JsonElement args, CancellationToken cancellationToken)
    {
        var fallback = LocalPrompt(args);
        var baseUrl = Environment.GetEnvironmentVariable("GAME_UI_STUDIO_LLM_BASE_URL")?.Trim().TrimEnd('/');
        var model = Environment.GetEnvironmentVariable("GAME_UI_STUDIO_LLM_MODEL")?.Trim();
        var apiKey = Environment.GetEnvironmentVariable("GAME_UI_STUDIO_LLM_API_KEY")?.Trim();
        if (string.IsNullOrEmpty(baseUrl) || string.IsNullOrEmpty(model)) return fallback;

        try
        {
            var system = "You optimize prompts for local image-generation workflows in Game UI Studio. " +
                "Return strict JSON only with keys: prompt, negativePrompt. " +
                "Write the prompt in Chinese, but include concise English visual keywords when useful. " +
                "Separate identity preservation, required changes, removals, pose/composition and output constraints. " +
                "For reference edits, explicitly require requested changes and forbid copying unrequested objects or poses. " +
                "Never claim the image was generated. The result is only a prompt.";
            var body = new
            {
                model,
                temperature = 0.2,
                messages = new[]
                {
                    new { role = "system", content = system },
                    new { role = "user", content = JsonSerializer.Serialize(fallback, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }) },
                },
            };
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/chat/completions")
            {
                Content = new StringContent(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json"),
            };
            if (!string.IsNullOrEmpty(apiKey)) request.Headers.Authorization = new("Bearer", apiKey);
            using var response = await _httpClient.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            var payload = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(cancellationToken));
            var content = payload.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
            var cleaned = content.Trim().TrimStart('`');
            if (cleaned.StartsWith("json", StringComparison.OrdinalIgnoreCase)) cleaned = cleaned[4..].Trim();
            cleaned = cleaned.TrimEnd('`').Trim();
            var parsed = JsonSerializer.Deserialize<JsonObject>(cleaned);
            if (parsed is not null
                && parsed["prompt"] is not null
                && parsed["negativePrompt"] is not null)
                return parsed;
            return fallback;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return fallback;
        }
        catch
        {
            return fallback;
        }
    }

    private static object LocalPrompt(JsonElement args)
    {
        var draft = OptString(args, "draftPrompt") ?? "";
        var mode = OptString(args, "mode") ?? "qwen21";
        var aspect = OptString(args, "aspect") ?? "";
        var preserve = OptStringArray(args, "preserve");
        var changes = OptStringArray(args, "changes");
        var remove = OptStringArray(args, "remove");
        var parts = new List<string>();

        if (preserve.Length > 0) parts.Add($"保持以下特征不变：{string.Join("、", preserve)}。");
        else if (mode == "character") parts.Add("保持角色身份、发型、主色和服装识别特征一致。");
        if (changes.Length > 0) parts.Add($"必须清晰呈现以下修改：{string.Join("；", changes)}。");
        if (draft.Length > 0) parts.Add($"用户目标：{draft.TrimEnd('。', '；')}。");
        if (remove.Length > 0) parts.Add($"删除并避免出现：{string.Join("、", remove)}。");
        if (mode is "qwen21-edit" or "reference" or "layout" or "moss-edit")
        {
            parts.Add("参考图只用于明确要求的身份、风格和构图信息；未要求保留的物体、姿势和背景不得机械复制。");
        }
        if (mode == "character")
        {
            parts.Add("单体全身角色设定图，轮廓清晰，干净中性背景，不要 UI、HUD、按钮、面板、文字或水印。");
        }
        if (aspect.Length > 0) parts.Add($"输出画幅：{aspect}。");
        parts.Add("主体和关键道具必须完整可见，避免只重绘背景或纹理。");

        var negative = string.Join(", ", new[]
        {
            "未执行用户修改",
            "与原图完全相同",
            "复制未要求保留的姿势或物体",
            remove.Length > 0 ? $"残留：{string.Join("、", remove)}" : "",
        }.Where(item => item.Length > 0));

        return new { prompt = string.Join("\n", parts), negativePrompt = negative, source = "local", mode };
    }
}

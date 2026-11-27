using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GameUIStudio.Host.Services.Workbench;

public sealed class StudioServer : IAsyncDisposable
{
    public const int PreferredPort = 8191;
    private const int MaxMcpSessions = 256;
    private static readonly TimeSpan McpSessionTtl = TimeSpan.FromMinutes(30);
    private static readonly HashSet<string> SupportedMcpVersions = new(StringComparer.Ordinal)
    {
        "2024-11-05", "2025-03-26", "2025-06-18",
    };
    private readonly WorkbenchStore _store;
    private readonly GenerationRunner _runner;
    private readonly Func<bool>? _writesBlocked;
    private readonly McpToolCatalog _mcp;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _mcpSessions = new(StringComparer.Ordinal);
    private WebApplication? _app;
    private string? _lanAddress;

    public StudioServer(WorkbenchStore store, GenerationRunner runner, Func<bool>? writesBlocked = null)
    {
        _store = store;
        _runner = runner;
        _writesBlocked = writesBlocked;
        _mcp = new McpToolCatalog(store, runner);
    }

    public string Url { get; private set; } = "";
    public string? LanUrl { get; private set; }
    public bool IsRunning => _app is not null;
    /// <summary>当前存活的 MCP 会话数（initialize 一次记一个，30 分钟空闲过期）。</summary>
    public int McpSessionCount => _mcpSessions.Count;

    public int McpToolCount => _mcp.ToolCount;

    public async Task StartAsync(string? lanAddress = null, CancellationToken cancellationToken = default)
    {
        if (_app is not null) return;
        IPAddress? lan = null;
        if (!string.IsNullOrWhiteSpace(lanAddress))
        {
            if (!IPAddress.TryParse(lanAddress, out lan) ||
                lan.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork ||
                IPAddress.IsLoopback(lan))
            {
                throw new ArgumentException("局域网监听地址无效。", nameof(lanAddress));
            }
            LanAddressPolicy.ValidateUnicast(lan, nameof(lanAddress));
            if (!IsPortAvailable(lan, PreferredPort))
                throw new IOException($"局域网地址 {lanAddress} 的端口 {PreferredPort} 已被占用。");
        }

        var webRoot = Path.Combine(AppContext.BaseDirectory, "Web");
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = Array.Empty<string>(),
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            // 允许 50MB 图片以 base64 内联（JSON 膨胀约 4/3），默认 30MB 会先于工具层拒绝。
            options.Limits.MaxRequestBodySize = 96L * 1024 * 1024;
            options.Listen(IPAddress.Loopback, IsPortAvailable(IPAddress.Loopback, PreferredPort) ? PreferredPort : 0);
            if (lan is not null) options.Listen(lan, PreferredPort);
        });
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
        });

        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            if (_writesBlocked?.Invoke() == true &&
                (HttpMethods.IsPost(context.Request.Method) ||
                 HttpMethods.IsPut(context.Request.Method) ||
                 HttpMethods.IsPatch(context.Request.Method) ||
                 HttpMethods.IsDelete(context.Request.Method)))
            {
                context.Response.StatusCode = StatusCodes.Status409Conflict;
                await context.Response.WriteAsJsonAsync(new { error = "工作区正在切换输出目录，请稍后重试。" });
                return;
            }
            await next();
        });
        app.Use(async (context, next) =>
        {
            try
            {
                await next();
            }
            catch (Microsoft.AspNetCore.Http.BadHttpRequestException error)
            {
                // 请求体过大等预期错误：保留 Kestrel 的状态码（413），不要改写成 400 或记录堆栈。
                if (context.Response.HasStarted) throw;
                context.Response.Clear();
                context.Response.StatusCode = error.StatusCode;
                context.Response.ContentType = "application/json; charset=utf-8";
                await context.Response.WriteAsJsonAsync(new { error = error.Message });
            }
            catch (Exception error)
            {
                try { File.AppendAllText(Path.Combine(AppPaths.DataDirectory, "studio-server-errors.log"), $"[{DateTime.Now:O}] {context.Request.Method} {context.Request.Path}\n{error}\n\n"); } catch { }
                if (context.Response.HasStarted) throw;
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                context.Response.ContentType = "application/json; charset=utf-8";
                await context.Response.WriteAsJsonAsync(new { error = error.Message });
            }
        });

        if (Directory.Exists(webRoot))
        {
            var provider = new PhysicalFileProvider(webRoot);
            app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = provider });
            app.UseStaticFiles(new StaticFileOptions { FileProvider = provider });
        }

        MapMcpEndpoint(app);
        app.MapGet("/api/health", async (HttpContext context, CancellationToken ct) =>
        {
            var health = await _runner.GetHealthAsync(ct);
            health.ComfyUrl = ResolveClientComfyUrl(context, health.ComfyUrl);
            return Results.Ok(health);
        });

        app.MapGet("/api/templates", () => Results.Ok(StudioTemplatesCatalog.All));
        app.MapGet("/api/uikit/presets", () => Results.Ok(UiKitBlueprintCatalog.Summaries));
        app.MapGet("/api/projects", () => Results.Ok(_store.ListProjects()));
        app.MapPost("/api/projects", (CreateProjectRequest request) =>
        {
            var name = string.IsNullOrWhiteSpace(request.Name) ? "未命名项目" : request.Name.Trim();
            return Results.Ok(_store.CreateProject(name, request.Description, request.StyleNotes));
        });
        app.MapPatch("/api/projects/{id}", (string id, UpdateProjectRequest request) =>
        {
            var project = _store.UpdateProject(id, request.Name, request.Description, request.StyleNotes);
            return project is null ? Results.NotFound(new { error = "项目不存在。" }) : Results.Ok(project);
        });

        app.MapGet("/api/assets", (string projectId, bool? trash) => Results.Ok(_store.ListAssets(projectId, trashed: trash == true)));
        app.MapGet("/api/assets/{id}", (string id) =>
        {
            var asset = _store.GetAsset(id);
            return asset is null ? Results.NotFound(new { error = "资产不存在。" }) : Results.Ok(asset);
        });
        app.MapGet("/api/assets/{id}/file", (string id) =>
        {
            var asset = _store.GetAssetRecord(id);
            if (asset is null || !File.Exists(asset.FilePath))
                return Results.NotFound(new { error = "资产文件不存在。" });
            return Results.File(
                asset.FilePath,
                contentType: asset.MimeType,
                fileDownloadName: asset.FileName,
                enableRangeProcessing: true);
        });
        app.MapGet("/api/assets/{id}/kit.zip", (string id) =>
        {
            var asset = _store.GetAssetRecord(id);
            if (asset is null || string.IsNullOrWhiteSpace(asset.Id)
                || asset.Id.Contains('/') || asset.Id.Contains('\\') || asset.Id.Contains(".."))
            {
                return Results.NotFound(new { error = "套件资产不存在。" });
            }

            var zipPath = Path.Combine(_store.GetAssetDirectory(asset.ProjectId), $"{asset.Id}_kit.zip");
            if (!File.Exists(zipPath))
                return Results.NotFound(new { error = "套件打包 ZIP 不存在。" });

            var downloadName = asset.Metadata.TryGetValue("kitZipFileName", out var rawName)
                && rawName is not null
                && !string.IsNullOrWhiteSpace(rawName.ToString())
                ? Path.GetFileName(rawName.ToString()!)
                : $"{asset.Id}_kit.zip";
            return Results.File(zipPath, contentType: "application/zip", fileDownloadName: downloadName);
        });
        app.MapPatch("/api/assets/{id}/nine-slice", async (string id, NineSliceMargins margins, CancellationToken ct) =>
        {
            var existing = _store.GetAssetRecord(id);
            if (existing is null)
                return Results.NotFound(new { error = "资产不存在。" });

            var maxW = existing.Width ?? 4096;
            var maxH = existing.Height ?? 4096;
            if (margins.Left < 0 || margins.Top < 0 || margins.Right < 0 || margins.Bottom < 0
                || margins.Left + margins.Right >= maxW
                || margins.Top + margins.Bottom >= maxH)
            {
                return Results.BadRequest(new { error = "九宫格切线超出图片尺寸范围。" });
            }

            var updated = _store.UpdateAsset(id, rec =>
            {
                rec.Metadata["nineSlice"] = new
                {
                    left = margins.Left,
                    top = margins.Top,
                    right = margins.Right,
                    bottom = margins.Bottom,
                };
            });

            if (existing.Metadata.TryGetValue("kitSheetId", out var sheetRaw) && sheetRaw is not null)
            {
                var sheetId = sheetRaw is JsonElement je ? je.GetString() : sheetRaw.ToString();
                if (!string.IsNullOrWhiteSpace(sheetId))
                    await _runner.RefreshKitZipManifestAsync(sheetId, ct);
            }

            return updated is null ? Results.NotFound(new { error = "资产不存在。" }) : Results.Ok(updated);
        });
        app.MapPost("/api/assets/{id}/restore", (string id) =>
        {
            var restored = _store.RestoreAsset(id);
            return restored is null ? Results.NotFound(new { error = "回收站中找不到该资产。" }) : Results.Ok(restored);
        });
        app.MapPost("/api/assets/purge-all", (string projectId) =>
        {
            var removed = _store.PurgeAllTrashed(projectId);
            return Results.Ok(new { removed });
        });
        app.MapDelete("/api/assets/{id}", (string id, bool? purge) =>
        {
            if (purge == true)
            {
                if (!_store.PurgeAsset(id)) return Results.NotFound(new { error = "资产不存在。" });
                return Results.NoContent();
            }
            if (!_store.DeleteAsset(id)) return Results.NotFound(new { error = "资产已在回收站中。" });
            return Results.NoContent();
        });

        app.MapPost("/api/assets/upload", async (HttpRequest request, CancellationToken ct) =>
        {
            var form = await request.ReadFormAsync(ct);
            var projectId = form["projectId"].ToString();
            var kind = form["kind"].ToString();
            var metadataJson = form["metadata"].ToString();
            Dictionary<string, object?> metadata = new();
            if (!string.IsNullOrWhiteSpace(metadataJson))
            {
                metadata = JsonSerializer.Deserialize<Dictionary<string, object?>>(metadataJson) ?? new();
            }
            var file = form.Files.GetFile("file");
            if (file is null || file.Length == 0)
                return Results.BadRequest(new { error = "请选择要上传的图片。" });
            if (file.Length > WorkbenchAssetUpload.MaxBytes)
                return Results.BadRequest(new { error = "图片不能超过 50MB。" });

            using var stream = new MemoryStream();
            await file.CopyToAsync(stream, ct);
            await using var _ = stream;
            var asset = WorkbenchAssetUpload.SaveFromBytes(
                _store,
                projectId,
                kind,
                string.IsNullOrWhiteSpace(file.FileName) ? "upload.png" : file.FileName,
                stream.ToArray(),
                metadata);
            return Results.Ok(asset);
        });

        app.MapGet("/api/jobs", (string projectId, int? limit) => Results.Ok(_store.ListJobs(projectId, limit ?? 100)));
        app.MapGet("/api/jobs/{id}", (string id) =>
        {
            var job = _store.GetJob(id);
            return job is null ? Results.NotFound(new { error = "任务不存在。" }) : Results.Ok(job);
        });
        app.MapPost("/api/jobs/{id}/cancel", async (string id, CancellationToken ct) =>
        {
            var job = await _runner.CancelAsync(id, ct);
            return job is null ? Results.NotFound(new { error = "任务不存在。" }) : Results.Ok(job);
        });

        app.MapPost("/api/generate", async (GenerationRequest request, CancellationToken ct) =>
            Results.Ok(await _runner.EnqueueGenerationAsync(request, ct)));
        app.MapPost("/api/tools/run", async (ToolRunRequest request, CancellationToken ct) =>
            Results.Ok(await _runner.EnqueueToolAsync(request, ct)));
        app.MapPost("/api/open-browser", (HttpRequest request) =>
        {
            var url = $"{request.Scheme}://{request.Host}";
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return Results.NoContent();
        });

        app.MapFallback(async context =>
        {
            if (context.Request.Path.StartsWithSegments("/api"))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                await context.Response.WriteAsJsonAsync(new { error = "接口不存在。" });
                return;
            }
            var index = Path.Combine(webRoot, "index.html");
            if (!File.Exists(index))
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                context.Response.ContentType = "text/plain; charset=utf-8";
                await context.Response.WriteAsync("创作台 Web 资源缺失，请重新构建 Game UI Studio。");
                return;
            }
            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.SendFileAsync(index);
        });

        try
        {
            await app.StartAsync(cancellationToken);
            var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses;
            Url = addresses?.FirstOrDefault(address => address.StartsWith("http://127.0.0.1", StringComparison.Ordinal))
                ?.Replace("://[::]:", "://127.0.0.1:", StringComparison.Ordinal)
                ?? addresses?.FirstOrDefault()?.Replace("://[::]:", "://127.0.0.1:", StringComparison.Ordinal)
                ?? $"http://127.0.0.1:{PreferredPort}";
            LanUrl = addresses?.FirstOrDefault(address => !address.StartsWith("http://127.0.0.1", StringComparison.Ordinal));
            if (lan is not null && LanUrl is null)
                throw new IOException($"MCP 未能绑定局域网地址 {lanAddress}:{PreferredPort}。");

            _lanAddress = lanAddress;
            _mcp.BaseUrl = Url;
            _app = app;
            try
            {
                var runtimePath = Path.Combine(_store.RootDirectory, "runtime.json");
                File.WriteAllText(runtimePath, JsonSerializer.Serialize(new
                {
                    url = Url,
                    lanUrl = LanUrl,
                    pid = Environment.ProcessId,
                    startedAt = DateTimeOffset.Now,
                }, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }
        catch
        {
            try { await app.StopAsync(TimeSpan.FromSeconds(3)); } catch { }
            await app.DisposeAsync();
            Url = "";
            LanUrl = null;
            _lanAddress = null;
            throw;
        }
    }

    /// <summary>重写 runtime.json（url/lanUrl），供客户机薄桥与安装流程读取最新值。</summary>
    public void RefreshRuntimeInfo()
    {
        if (_app is null) return;
        try
        {
            var runtimePath = Path.Combine(_store.RootDirectory, "runtime.json");
            File.WriteAllText(runtimePath, JsonSerializer.Serialize(new
            {
                url = Url,
                lanUrl = LanUrl,
                pid = Environment.ProcessId,
                startedAt = DateTimeOffset.Now,
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    private void MapMcpEndpoint(WebApplication app)
    {
        app.MapPost("/mcp", async (HttpRequest request, CancellationToken ct) =>
        {
            if (!request.HasJsonContentType())
                return Results.Json(new { error = "Content-Type must be application/json." }, statusCode: StatusCodes.Status415UnsupportedMediaType);
            if (!IsAllowedOrigin(request))
                return Results.Json(new { error = "Origin is not allowed." }, statusCode: StatusCodes.Status403Forbidden);

            JsonDocument document;
            try
            {
                document = await JsonDocument.ParseAsync(request.Body, cancellationToken: ct);
            }
            catch (JsonException error)
            {
                return Results.BadRequest(new { error = $"invalid JSON: {error.Message}" });
            }

            using (document)
            {
                var root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Array)
                    return Results.BadRequest(new { error = "JSON-RPC batching is not supported." });
                if (root.ValueKind != JsonValueKind.Object)
                    return Results.BadRequest(new { error = "invalid JSON-RPC message" });
                var method = root.TryGetProperty("method", out var methodElement) && methodElement.ValueKind == JsonValueKind.String
                    ? methodElement.GetString()!
                    : null;
                if (method is null)
                    return Results.BadRequest(new { error = "invalid JSON-RPC message" });
                var hasId = root.TryGetProperty("id", out var idElement) && idElement.ValueKind is JsonValueKind.String or JsonValueKind.Number;

                if (method.StartsWith("notifications/", StringComparison.Ordinal))
                    return Results.Accepted();

                if (method == "initialize")
                {
                    var requested = root.TryGetProperty("params", out var parameters)
                        && parameters.ValueKind == JsonValueKind.Object
                        && parameters.TryGetProperty("protocolVersion", out var versionElement)
                        && versionElement.ValueKind == JsonValueKind.String
                        ? versionElement.GetString()
                        : null;
                    var version = requested is not null && SupportedMcpVersions.Contains(requested) ? requested : "2025-06-18";
                    var sessionId = RandomNumberGenerator.GetHexString(16);
                    PurgeExpiredMcpSessions();
                    _mcpSessions[sessionId] = DateTimeOffset.UtcNow;
                    var result = new JsonObject
                    {
                        ["protocolVersion"] = version,
                        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
                        ["serverInfo"] = new JsonObject { ["name"] = "game-ui-studio", ["version"] = "0.3.0" },
                        ["instructions"] = "Call studio_health first. Use explicit prompts and inputAssetIds; use studio_wait_job after submitting work. "
                            + "For visible text changes, call studio_run_image_tool with tool='text-edit'; it uses Qwen-Image 2.1 reference edit. Do not use local-edit for exact text changes; local-edit is only for masked object, background or local design replacement and returns a warning when a text request is detected. "
                            + "For decompose, frame each box around the WHOLE component including its text label with margin (circular node of radius R: expand the circle by L38/T9/R46/B20 px, aspect ~1.3); a box that cross-cuts text leaves the text baked in. "
                            + "Use quick (not ai) when you must keep original pixels or a saturated colour plate.",
                    };
                    return await WriteRpcAsync(request, idElement, hasId, result, sessionId, null, null);
                }

                var session = request.Headers["Mcp-Session-Id"].ToString();
                if (string.IsNullOrWhiteSpace(session))
                    return Results.BadRequest(new { error = "缺少 Mcp-Session-Id，请先调用 initialize。" });
                if (!_mcpSessions.TryGetValue(session, out var lastSeen) || DateTimeOffset.UtcNow - lastSeen > McpSessionTtl)
                {
                    _mcpSessions.TryRemove(session, out _);
                    // MCP 规范：服务端不认识会话时必须回 404，客户端据此重新 initialize。
                    return Results.NotFound(new { error = "unknown or expired Mcp-Session-Id; initialize again." });
                }
                _mcpSessions[session] = DateTimeOffset.UtcNow;

                switch (method)
                {
                    case "ping":
                        return await WriteRpcAsync(request, idElement, hasId, new JsonObject(), null, null, null);
                    case "tools/list":
                        return await WriteRpcAsync(request, idElement, hasId, new JsonObject { ["tools"] = _mcp.ToJsonArray() }, null, null, null);
                    case "tools/call":
                    {
                        var name = root.TryGetProperty("params", out var paramsElement)
                            && paramsElement.ValueKind == JsonValueKind.Object
                            && paramsElement.TryGetProperty("name", out var nameElement)
                            && nameElement.ValueKind == JsonValueKind.String
                            ? nameElement.GetString()!
                            : throw new InvalidOperationException("缺少参数：name");
                        var args = paramsElement.ValueKind == JsonValueKind.Object
                            && paramsElement.TryGetProperty("arguments", out var argumentsElement)
                            && argumentsElement.ValueKind == JsonValueKind.Object
                            ? argumentsElement
                            : JsonSerializer.SerializeToElement(new { });
                        try
                        {
                            var remote = request.HttpContext.Connection.RemoteIpAddress;
                            var baseUrl = remote is not null && !IPAddress.IsLoopback(remote) ? (LanUrl ?? Url) : Url;
                            var result = await _mcp.CallAsync(name, args, baseUrl, ct);
                            return await WriteRpcAsync(request, idElement, hasId, result, null, null, null);
                        }
                        catch (Exception error) when (error is not OperationCanceledException)
                        {
                            var toolError = new JsonObject
                            {
                                ["content"] = new JsonArray
                                {
                                    new JsonObject { ["type"] = "text", ["text"] = error.Message },
                                },
                                ["isError"] = true,
                            };
                            return await WriteRpcAsync(request, idElement, hasId, toolError, null, null, null);
                        }
                    }
                    default:
                        return await WriteRpcAsync(request, idElement, hasId, null, null, -32601, $"unsupported MCP method: {method}");
                }
            }
        });
        app.MapGet("/mcp", () => Results.StatusCode(StatusCodes.Status405MethodNotAllowed));
        app.MapDelete("/mcp", (HttpRequest request) =>
        {
            var session = request.Headers["Mcp-Session-Id"].ToString();
            if (string.IsNullOrWhiteSpace(session) || !_mcpSessions.TryRemove(session, out _))
                return Results.NotFound(new { error = "unknown or expired Mcp-Session-Id" });
            return Results.NoContent();
        });
    }

    private static bool IsAllowedOrigin(HttpRequest request)
    {
        var origin = request.Headers.Origin.ToString();
        if (string.IsNullOrWhiteSpace(origin)) return true;
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return false;
        if (string.Equals(uri.Host, request.Host.Host, StringComparison.OrdinalIgnoreCase)) return true;
        return uri.IsLoopback && request.Host.Host is "127.0.0.1" or "localhost" or "::1";
    }

    private void PurgeExpiredMcpSessions()
    {
        var cutoff = DateTimeOffset.UtcNow - McpSessionTtl;
        foreach (var pair in _mcpSessions)
        {
            if (pair.Value < cutoff) _mcpSessions.TryRemove(pair.Key, out _);
        }
        while (_mcpSessions.Count >= MaxMcpSessions)
        {
            var oldest = _mcpSessions.OrderBy(pair => pair.Value).FirstOrDefault();
            if (oldest.Key is null || !_mcpSessions.TryRemove(oldest.Key, out _)) break;
        }
    }

    private static async Task<IResult> WriteRpcAsync(
        HttpRequest request,
        JsonElement idElement,
        bool hasId,
        JsonObject? result,
        string? sessionId,
        int? errorCode,
        string? errorMessage)
    {
        if (!hasId)
        {
            return Results.Accepted();
        }
        var message = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = JsonNode.Parse(idElement.GetRawText())!.DeepClone(),
        };
        if (errorMessage is not null)
        {
            message["error"] = new JsonObject { ["code"] = errorCode ?? -32000, ["message"] = errorMessage };
        }
        else
        {
            message["result"] = result ?? new JsonObject();
        }
        if (sessionId is not null)
        {
            request.HttpContext.Response.Headers["Mcp-Session-Id"] = sessionId;
        }
        return Results.Json(message);
    }

    private string ResolveClientComfyUrl(HttpContext context, string currentUrl)
    {
        var remote = context.Connection.RemoteIpAddress;
        if (remote is null || IPAddress.IsLoopback(remote) || string.IsNullOrWhiteSpace(_lanAddress))
            return currentUrl;
        if (!Uri.TryCreate(currentUrl, UriKind.Absolute, out var uri))
            return currentUrl;
        return new UriBuilder(uri) { Host = _lanAddress }.Uri.GetLeftPart(UriPartial.Authority);
    }

    private static bool IsPortAvailable(IPAddress address, int port)
    {
        try
        {
            using var listener = new System.Net.Sockets.TcpListener(address, port);
            listener.Start();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is null) return;
        try { await _app.StopAsync(TimeSpan.FromSeconds(3)); } catch { }
        await _app.DisposeAsync();
        _app = null;
        Url = "";
        LanUrl = null;
        _lanAddress = null;
        _mcpSessions.Clear();
    }
}

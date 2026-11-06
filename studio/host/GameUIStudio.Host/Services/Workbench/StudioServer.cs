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
    private static readonly HashSet<string> SupportedMcpVersions = new(StringComparer.Ordinal)
    {
        "2024-11-05", "2025-03-26", "2025-06-18",
    };
    private readonly WorkbenchStore _store;
    private readonly GenerationRunner _runner;
    private readonly Func<HostConfig> _configProvider;
    private readonly McpToolCatalog _mcp;
    private readonly HashSet<string> _mcpSessions = new(StringComparer.Ordinal);
    private WebApplication? _app;

    public StudioServer(WorkbenchStore store, GenerationRunner runner, Func<HostConfig> configProvider)
    {
        _store = store;
        _runner = runner;
        _configProvider = configProvider;
        _mcp = new McpToolCatalog(store, runner);
    }

    public string Url { get; private set; } = "";
    public string? LanUrl { get; private set; }
    public bool IsRunning => _app is not null;
    /// <summary>当前累计的 MCP 会话数（initialize 一次记一个）。</summary>
    public int McpSessionCount
    {
        get { lock (_mcpSessions) return _mcpSessions.Count; }
    }

    public int McpToolCount => _mcp.ToolCount;

    public async Task StartAsync(string? lanAddress = null, CancellationToken cancellationToken = default)
    {
        if (_app is not null) return;
        var webRoot = Path.Combine(AppContext.BaseDirectory, "Web");
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = Array.Empty<string>(),
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, IsPortAvailable(IPAddress.Loopback, PreferredPort) ? PreferredPort : 0);
            if (!string.IsNullOrWhiteSpace(lanAddress) && IPAddress.TryParse(lanAddress, out var lan))
            {
                try
                {
                    if (IsPortAvailable(lan, PreferredPort)) options.Listen(lan, PreferredPort);
                }
                catch { }
            }
        });
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
        });

        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            try
            {
                await next();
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

        // 非回环请求（局域网/MCP 客户端）必须携带 Bearer Token；本机回环免鉴权以保持 Web UI 行为不变。
        app.Use(async (context, next) =>
        {
            var remote = context.Connection.RemoteIpAddress;
            if (remote is not null && !IPAddress.IsLoopback(remote) && !IsAuthorized(context.Request.Headers.Authorization.ToString(), _configProvider().McpToken))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { error = "局域网访问需要 Bearer Token（Host 配置中的 MCP Token）。" });
                return;
            }
            await next();
        });

        if (Directory.Exists(webRoot))
        {
            var provider = new PhysicalFileProvider(webRoot);
            app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = provider });
            app.UseStaticFiles(new StaticFileOptions { FileProvider = provider });
        }

        MapMcpEndpoint(app);
        app.MapGet("/api/health", async (CancellationToken ct) => Results.Ok(await _runner.GetHealthAsync(ct)));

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
                stream.ToArray());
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

        await app.StartAsync(cancellationToken);
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses;
        Url = addresses?.FirstOrDefault(address => address.StartsWith("http://127.0.0.1", StringComparison.Ordinal))
            ?.Replace("://[::]:", "://127.0.0.1:", StringComparison.Ordinal)
            ?? addresses?.FirstOrDefault()?.Replace("://[::]:", "://127.0.0.1:", StringComparison.Ordinal)
            ?? $"http://127.0.0.1:{PreferredPort}";
        LanUrl = addresses?.FirstOrDefault(address => !address.StartsWith("http://127.0.0.1", StringComparison.Ordinal));
        _mcp.BaseUrl = Url;
        _app = app;
        try
        {
            var runtimePath = Path.Combine(_store.RootDirectory, "runtime.json");
            File.WriteAllText(runtimePath, JsonSerializer.Serialize(new
            {
                url = Url,
                lanUrl = LanUrl,
                mcpToken = _configProvider().McpToken,
                pid = Environment.ProcessId,
                startedAt = DateTimeOffset.Now,
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    /// <summary>回环之外的访问必须携带 Bearer Token。</summary>
    public static bool IsAuthorized(string? authorizationHeader, string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;
        return string.Equals(authorizationHeader?.Trim(), $"Bearer {token}", StringComparison.Ordinal);
    }

    private void MapMcpEndpoint(WebApplication app)
    {
        app.MapPost("/mcp", async (HttpRequest request, CancellationToken ct) =>
        {
            using var document = await JsonDocument.ParseAsync(request.Body, cancellationToken: ct);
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
                lock (_mcpSessions) _mcpSessions.Add(sessionId);
                var result = new JsonObject
                {
                    ["protocolVersion"] = version,
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
                    ["serverInfo"] = new JsonObject { ["name"] = "game-ui-studio", ["version"] = "0.3.0" },
                    ["instructions"] = "Call studio_health first. Use explicit prompts and inputAssetIds; use studio_wait_job after submitting work.",
                };
                return await WriteRpcAsync(request, idElement, hasId, result, sessionId, null, null);
            }

            if (!request.Headers.TryGetValue("Mcp-Session-Id", out var sessionValues)
                || string.IsNullOrWhiteSpace(sessionValues)
                || !_mcpSessions.Contains(sessionValues.ToString()))
                return Results.BadRequest(new { error = "缺少或无效的 Mcp-Session-Id，请先调用 initialize。" });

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
                        var result = await _mcp.CallAsync(name, args, ct);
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
        });
        app.MapGet("/mcp", () => Results.StatusCode(StatusCodes.Status405MethodNotAllowed));
        app.MapDelete("/mcp", () => Results.StatusCode(StatusCodes.Status405MethodNotAllowed));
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
    }
}
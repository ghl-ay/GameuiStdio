using System.Diagnostics;
using System.Net;
using System.Text.Json;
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
    private readonly WorkbenchStore _store;
    private readonly GenerationRunner _runner;
    private WebApplication? _app;

    public StudioServer(WorkbenchStore store, GenerationRunner runner)
    {
        _store = store;
        _runner = runner;
    }

    public string Url { get; private set; } = "";
    public bool IsRunning => _app is not null;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_app is not null) return;
        var webRoot = Path.Combine(AppContext.BaseDirectory, "Web");
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = Array.Empty<string>(),
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, IsPortAvailable(PreferredPort) ? PreferredPort : 0));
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

        if (Directory.Exists(webRoot))
        {
            var provider = new PhysicalFileProvider(webRoot);
            app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = provider });
            app.UseStaticFiles(new StaticFileOptions { FileProvider = provider });
        }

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
            if (_store.GetProject(projectId) is null)
                return Results.BadRequest(new { error = "项目不存在。" });
            var file = form.Files.GetFile("file");
            if (file is null || file.Length == 0)
                return Results.BadRequest(new { error = "请选择要上传的图片。" });
            if (file.Length > 50 * 1024 * 1024)
                return Results.BadRequest(new { error = "图片不能超过 50MB。" });

            var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (extension is not (".png" or ".jpg" or ".jpeg" or ".webp"))
                return Results.BadRequest(new { error = "仅支持 PNG、JPG、WEBP 图片。" });

            var directory = _store.GetAssetDirectory(projectId);
            Directory.CreateDirectory(directory);
            var safeStem = SanitizeStem(Path.GetFileNameWithoutExtension(file.FileName));
            var fileName = $"upload_{DateTime.Now:yyyyMMdd-HHmmss}_{safeStem}_{Guid.NewGuid().ToString("N")[..8]}{extension}";
            var path = Path.Combine(directory, fileName);
            await using (var stream = File.Create(path))
                await file.CopyToAsync(stream, ct);

            var mime = extension switch
            {
                ".jpg" or ".jpeg" => "image/jpeg",
                ".webp" => "image/webp",
                _ => "image/png",
            };
            int? width = null;
            int? height = null;
            try
            {
                var size = WorkbenchImageTools.GetDimensions(path);
                width = size.Width;
                height = size.Height;
            }
            catch
            {
                File.Delete(path);
                return Results.BadRequest(new { error = "无法识别该图片，请换一张文件。" });
            }

            var asset = new StudioAssetRecord
            {
                Id = WorkbenchStore.NewId("ast"),
                ProjectId = projectId,
                Name = string.IsNullOrWhiteSpace(file.FileName) ? "上传参考图" : Path.GetFileNameWithoutExtension(file.FileName),
                Kind = string.IsNullOrWhiteSpace(kind) ? "reference" : kind,
                FileName = fileName,
                FilePath = path,
                MimeType = mime,
                Width = width,
                Height = height,
                FileSize = new FileInfo(path).Length,
                Metadata = new Dictionary<string, object?> { ["originalName"] = file.FileName },
                CreatedAt = WorkbenchStore.Now(),
            };
            return Results.Ok(_store.AddAsset(asset));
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
        Url = addresses?.FirstOrDefault()?.Replace("://[::]:", "://127.0.0.1:", StringComparison.Ordinal) ?? "http://127.0.0.1";
        _app = app;
        try
        {
            var runtimePath = Path.Combine(_store.RootDirectory, "runtime.json");
            File.WriteAllText(runtimePath, JsonSerializer.Serialize(new { url = Url, pid = Environment.ProcessId, startedAt = DateTimeOffset.Now }, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    private static bool IsPortAvailable(int port)
    {
        try
        {
            using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, port);
            listener.Start();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string SanitizeStem(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(value.Select(ch => invalid.Contains(ch) ? '-' : ch).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(clean) ? "image" : clean[..Math.Min(32, clean.Length)];
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is null) return;
        try { await _app.StopAsync(TimeSpan.FromSeconds(3)); } catch { }
        await _app.DisposeAsync();
        _app = null;
    }
}
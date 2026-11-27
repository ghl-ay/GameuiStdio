using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using GameUIStudio.Host;
using GameUIStudio.Host.Services.Workbench;
using Xunit;

namespace GameUIStudio.Host.Tests;

/// <summary>
/// /mcp Streamable HTTP 端点集成测试：临时目录起 StudioServer（随机端口），
/// 走 initialize → tools/list → tools/call 全链路并断言 JSON-RPC 形状。
/// </summary>
public sealed class McpEndpointTests : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly TempDirectory _temp = new();
    private readonly WorkbenchStore _store;
    private readonly GenerationRunner _runner;
    private readonly StudioServer _server;
    private readonly HttpClient _http = new();
    private string? _sessionId;
    private volatile bool _writesBlocked;

    public McpEndpointTests()
    {
        _store = new WorkbenchStore(_temp.Path);
        _store.Initialize();
        _runner = new GenerationRunner(_store, () => new HostConfig());
        _server = new StudioServer(_store, _runner, () => _writesBlocked);
        _server.StartAsync().Wait(TimeSpan.FromSeconds(15));
    }

    public void Dispose()
    {
        _http.Dispose();
        _server.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(5));
        _temp.Dispose();
    }

    private string BaseUrl => _server.Url.TrimEnd('/');

    private async Task<JsonElement> RpcAsync(string method, object? parameters = null, bool withSession = true, bool assertOk = true)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/mcp")
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { jsonrpc = "2.0", id = Random.Shared.Next(1, int.MaxValue), method, @params = parameters ?? new { } }),
                Encoding.UTF8,
                "application/json"),
        };
        if (withSession && _sessionId is not null) request.Headers.Add("Mcp-Session-Id", _sessionId);
        using var response = await _http.SendAsync(request);
        if (response.Headers.TryGetValues("Mcp-Session-Id", out var values)) _sessionId = values.First();
        var text = await response.Content.ReadAsStringAsync();
        if (assertOk) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonSerializer.Deserialize<JsonElement>(text, JsonOptions);
    }

    private static JsonElement ResultOf(JsonElement response) => response.GetProperty("result");

    private static JsonElement CallTextAsJson(JsonElement toolsCallResult)
    {
        var text = toolsCallResult.GetProperty("content")[0].GetProperty("text").GetString()!;
        return JsonSerializer.Deserialize<JsonElement>(text, JsonOptions);
    }

    private static bool IsError(JsonElement toolsCallResult)
    {
        return toolsCallResult.TryGetProperty("isError", out var flag) && flag.GetBoolean();
    }

    [Fact]
    public async Task InitializeReturnsSessionAndToolsList()
    {
        var init = await RpcAsync("initialize", new
        {
            protocolVersion = "2025-06-18",
            capabilities = new { },
            clientInfo = new { name = "mcp-tests", version = "0" },
        });
        Assert.Equal("2025-06-18", ResultOf(init).GetProperty("protocolVersion").GetString());
        Assert.False(string.IsNullOrWhiteSpace(_sessionId));
        Assert.Contains("text-edit", ResultOf(init).GetProperty("instructions").GetString());

        var list = await RpcAsync("tools/list");
        var tools = ResultOf(list).GetProperty("tools");
        Assert.Equal(20, tools.GetArrayLength());
        var names = tools.EnumerateArray().Select(tool => tool.GetProperty("name").GetString()).ToHashSet();
        Assert.Contains("studio_generate_image", names);
        Assert.Contains("studio_run_image_tool", names);
        Assert.Contains("studio_restore_asset", names);
        Assert.Contains("studio_purge_asset", names);
        Assert.Contains("studio_optimize_prompt", names);
        var runImageTool = tools.EnumerateArray().Single(tool => tool.GetProperty("name").GetString() == "studio_run_image_tool");
        Assert.Contains("Do NOT use local-edit", runImageTool.GetProperty("description").GetString());
        var toolValues = runImageTool.GetProperty("inputSchema").GetProperty("properties").GetProperty("tool").GetProperty("enum")
            .EnumerateArray().Select(item => item.GetString()).ToHashSet();
        Assert.Contains("text-edit", toolValues);

        var generateTool = tools.EnumerateArray().Single(tool => tool.GetProperty("name").GetString() == "studio_generate_image");
        var generateProps = generateTool.GetProperty("inputSchema").GetProperty("properties");
        var modelEnum = generateProps.GetProperty("model").GetProperty("enum")
            .EnumerateArray().Select(item => item.GetString()).ToArray();
        Assert.Equal(new[] { "auto", "qwen21", "moss" }, modelEnum);
        Assert.True(generateProps.TryGetProperty("allowText", out _));
    }

    [Fact]
    public async Task HttpAndMcpShareSingleTemplateCatalog()
    {
        await RpcAsync("initialize", new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "mcp-tests", version = "0" } });
        var mcpCall = await RpcAsync("tools/call", new { name = "studio_list_templates", arguments = new { } });
        var mcpTemplates = CallTextAsJson(ResultOf(mcpCall)).GetProperty("templates");

        using var httpResponse = await _http.GetAsync($"{BaseUrl}/api/templates");
        Assert.Equal(HttpStatusCode.OK, httpResponse.StatusCode);
        var httpTemplates = JsonSerializer.Deserialize<JsonElement>(await httpResponse.Content.ReadAsStringAsync(), JsonOptions);

        Assert.Equal(httpTemplates.GetArrayLength(), mcpTemplates.GetArrayLength());
        var scene = httpTemplates.EnumerateArray().Single(item => item.GetProperty("id").GetString() == "scene-concept");
        Assert.Equal("qwen21", scene.GetProperty("mode").GetString());
    }

    [Fact]
    public async Task WorkbenchSwitchingRejectsNewWritesButAllowsReads()
    {
        _sessionId = null;
        _writesBlocked = true;
        try
        {
            using var read = await _http.GetAsync($"{BaseUrl}/api/projects");
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);

            using var write = await _http.PostAsync(
                $"{BaseUrl}/api/projects",
                new StringContent("{\"name\":\"blocked\"}", Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.Conflict, write.StatusCode);
            Assert.Contains("切换输出目录", await write.Content.ReadAsStringAsync());
        }
        finally
        {
            _writesBlocked = false;
        }
    }

    [Fact]
    public async Task RequestsWithoutSessionAreRejected()
    {
        _sessionId = null;
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/mcp")
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 42, method = "tools/list", @params = new { } }),
                Encoding.UTF8,
                "application/json"),
        };
        using var response = await _http.SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync();
        Assert.Contains("Mcp-Session-Id", raw);
        // 重新握手，恢复会话供其他测试使用。
        await RpcAsync("initialize", new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "mcp-tests", version = "0" } });
    }

    [Fact]
    public async Task UnsupportedProtocolVersionFallsBack()
    {
        var init = await RpcAsync("initialize", new
        {
            protocolVersion = "1999-01-01",
            capabilities = new { },
            clientInfo = new { name = "mcp-tests", version = "0" },
        });
        Assert.Equal("2025-06-18", ResultOf(init).GetProperty("protocolVersion").GetString());
    }

    [Fact]
    public async Task CreateProjectRoundTripsThroughToolCall()
    {
        await RpcAsync("initialize", new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "mcp-tests", version = "0" } });
        var call = await RpcAsync("tools/call", new
        {
            name = "studio_create_project",
            arguments = new { name = "MCP 集成测试项目" },
        });
        var result = ResultOf(call);
        Assert.False(IsError(result));
        var project = CallTextAsJson(result);
        Assert.Equal("MCP 集成测试项目", project.GetProperty("name").GetString());

        var list = await RpcAsync("tools/call", new
        {
            name = "studio_list_assets",
            arguments = new { projectId = project.GetProperty("id").GetString() },
        });
        Assert.False(IsError(ResultOf(list)));
    }

    [Fact]
    public async Task UploadAssetViaBase64Tool()
    {
        await RpcAsync("initialize", new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "mcp-tests", version = "0" } });
        var project = CallTextAsJson(ResultOf(await RpcAsync("tools/call", new
        {
            name = "studio_create_project",
            arguments = new { name = "上传测试项目" },
        })));
        using var bitmap = new Bitmap(4, 3);
        bitmap.SetPixel(0, 0, Color.FromArgb(255, 200, 30, 40));
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        var call = await RpcAsync("tools/call", new
        {
            name = "studio_upload_asset",
            arguments = new
            {
                projectId = project.GetProperty("id").GetString(),
                kind = "reference",
                fileName = "tiny.png",
                base64Content = Convert.ToBase64String(stream.ToArray()),
            },
        });
        Assert.False(IsError(ResultOf(call)));
        var asset = CallTextAsJson(ResultOf(call));
        Assert.Equal("tiny", asset.GetProperty("name").GetString());
        Assert.Equal(4, asset.GetProperty("width").GetInt32());
    }

    [Fact]
    public async Task ToolErrorsSurfaceAsIsErrorContent()
    {
        await RpcAsync("initialize", new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "mcp-tests", version = "0" } });
        var call = await RpcAsync("tools/call", new
        {
            name = "studio_run_image_tool",
            arguments = new { projectId = "prj_missing", assetId = "ast_missing", tool = "cutout" },
        });
        var result = ResultOf(call);
        Assert.True(IsError(result));
        Assert.Contains("项目不存在。", result.GetProperty("content")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task UnsupportedMethodReturnsProtocolError()
    {
        await RpcAsync("initialize", new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "mcp-tests", version = "0" } });
        var response = await RpcAsync("resources/list");
        Assert.True(response.TryGetProperty("error", out var error));
        Assert.Equal(-32601, error.GetProperty("code").GetInt32());
        await RpcAsync("initialize", new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "mcp-tests", version = "0" } });
    }

    [Fact]
    public async Task AllToolsExposeObjectInputSchema()
    {
        await RpcAsync("initialize", new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "mcp-tests", version = "0" } });
        var list = await RpcAsync("tools/list");
        foreach (var tool in ResultOf(list).GetProperty("tools").EnumerateArray())
        {
            var schema = tool.GetProperty("inputSchema");
            Assert.Equal("object", schema.GetProperty("type").GetString());
            Assert.Equal(JsonValueKind.Object, schema.GetProperty("properties").ValueKind);
        }
    }

    [Fact]
    public async Task NonJsonContentTypeIsRejected()
    {
        using var response = await _http.PostAsync(
            $"{BaseUrl}/mcp",
            new StringContent("{}", Encoding.UTF8, "text/plain"));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    [Fact]
    public async Task ForeignOriginIsRejected()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/mcp")
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method = "initialize", @params = new { } }),
                Encoding.UTF8,
                "application/json"),
        };
        request.Headers.Add("Origin", "http://evil.example");
        using var response = await _http.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task UnknownSessionReturnsNotFound()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/mcp")
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method = "tools/list", @params = new { } }),
                Encoding.UTF8,
                "application/json"),
        };
        request.Headers.Add("Mcp-Session-Id", "deadbeefdeadbeef");
        using var response = await _http.SendAsync(request);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task DeleteSessionTerminatesIt()
    {
        await RpcAsync("initialize", new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "mcp-tests", version = "0" } });
        using var delete = new HttpRequestMessage(HttpMethod.Delete, $"{BaseUrl}/mcp");
        delete.Headers.Add("Mcp-Session-Id", _sessionId!);
        using var deleted = await _http.SendAsync(delete);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        using var list = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/mcp")
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 2, method = "tools/list", @params = new { } }),
                Encoding.UTF8,
                "application/json"),
        };
        list.Headers.Add("Mcp-Session-Id", _sessionId!);
        using var after = await _http.SendAsync(list);
        Assert.Equal(HttpStatusCode.NotFound, after.StatusCode);
    }

    [Fact]
    public async Task UiKitPresetsEndpointAndMcpSchemaAreExposed()
    {
        using var presetResponse = await _http.GetAsync($"{BaseUrl}/api/uikit/presets");
        presetResponse.EnsureSuccessStatusCode();
        var presetJson = JsonSerializer.Deserialize<JsonElement>(await presetResponse.Content.ReadAsStringAsync());
        var presetIds = presetJson.EnumerateArray().Select(item => item.GetProperty("id").GetString()).ToList();
        Assert.Contains("core", presetIds);
        Assert.Contains("hud", presetIds);
        Assert.Contains("shop", presetIds);
        Assert.Contains("icons", presetIds);

        await RpcAsync("initialize", new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "mcp-tests", version = "0" } });
        var capCall = await RpcAsync("tools/call", new { name = "studio_capabilities", arguments = new { } });
        var caps = CallTextAsJson(ResultOf(capCall));
        var modes = caps.GetProperty("generationModes").EnumerateArray().Select(x => x.GetString()).ToList();
        Assert.Contains("ui-kit", modes);
        Assert.Equal(4, caps.GetProperty("uiKitPresets").GetArrayLength());

        var toolsList = await RpcAsync("tools/list");
        var generateTool = ResultOf(toolsList).GetProperty("tools").EnumerateArray()
            .First(t => t.GetProperty("name").GetString() == "studio_generate_image");
        var props = generateTool.GetProperty("inputSchema").GetProperty("properties");
        var modeEnum = props.GetProperty("mode").GetProperty("enum").EnumerateArray().Select(x => x.GetString()).ToList();
        Assert.Contains("ui-kit", modeEnum);
        Assert.True(props.TryGetProperty("kitPreset", out _));

        var runTool = ResultOf(toolsList).GetProperty("tools").EnumerateArray()
            .First(t => t.GetProperty("name").GetString() == "studio_run_image_tool");
        var toolEnum = runTool.GetProperty("inputSchema").GetProperty("properties")
            .GetProperty("tool").GetProperty("enum").EnumerateArray().Select(x => x.GetString()).ToList();
        Assert.Contains("kit-refine", toolEnum);
        Assert.Contains("kit-reroll", toolEnum);
        Assert.Contains("kit-states", toolEnum);

        var projCall = await RpcAsync("tools/call", new { name = "studio_create_project", arguments = new { name = "slice-project" } });
        var project = CallTextAsJson(ResultOf(projCall));
        using var bmp = new System.Drawing.Bitmap(32, 32);
        using var ms = new MemoryStream();
        bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        var uploadCall = await RpcAsync("tools/call", new
        {
            name = "studio_upload_asset",
            arguments = new
            {
                projectId = project.GetProperty("id").GetString(),
                kind = "component",
                fileName = "btn.png",
                base64Content = Convert.ToBase64String(ms.ToArray()),
            },
        });
        var uploaded = CallTextAsJson(ResultOf(uploadCall));
        var assetId = uploaded.GetProperty("id").GetString()!;

        using var patchOk = await _http.PatchAsync(
            $"{BaseUrl}/api/assets/{assetId}/nine-slice",
            new StringContent("{\"left\":8,\"top\":6,\"right\":8,\"bottom\":6}", Encoding.UTF8, "application/json"));
        patchOk.EnsureSuccessStatusCode();
        var updatedJson = JsonSerializer.Deserialize<JsonElement>(await patchOk.Content.ReadAsStringAsync());
        Assert.Equal(8, updatedJson.GetProperty("metadata").GetProperty("nineSlice").GetProperty("left").GetInt32());

        using var patchInvalid = await _http.PatchAsync(
            $"{BaseUrl}/api/assets/{assetId}/nine-slice",
            new StringContent("{\"left\":20,\"top\":6,\"right\":20,\"bottom\":6}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, patchInvalid.StatusCode);
    }
}

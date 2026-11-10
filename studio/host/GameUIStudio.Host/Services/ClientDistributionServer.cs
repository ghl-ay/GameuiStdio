using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Web;

namespace GameUIStudio.Host.Services;

public sealed class ClientDistributionServer : IAsyncDisposable
{
    private readonly ClientPromptBuilder _promptBuilder = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private CatalogDocument _catalog = new();
    private string _clientDirectory = "";
    private string _publicBaseUrl = "";
    private int _comfyUiPort = 8188;
    private string _studioUrl = "http://127.0.0.1:8191";

    public bool IsRunning => _listener is not null;
    public string Token { get; private set; } = "";
    public string PageUrl => $"{_publicBaseUrl.TrimEnd('/')}/{Token}/";

    public async Task StartAsync(IPAddress bindAddress, int port, string clientDirectory, string publicHost, int comfyUiPort, string? stableToken = null, string? studioUrl = null, CancellationToken cancellationToken = default)
    {
        if (IsRunning) return;
        if (!IPAddress.IsLoopback(bindAddress))
            LanAddressPolicy.ValidateUnicast(bindAddress, nameof(bindAddress));
        _clientDirectory = Path.GetFullPath(clientDirectory);
        var catalogPath = Path.Combine(_clientDirectory, "catalog.json");
        if (!File.Exists(catalogPath))
            throw new FileNotFoundException($"客户端 catalog 不存在：{catalogPath}");
        _catalog = JsonSerializer.Deserialize<CatalogDocument>(
            await File.ReadAllTextAsync(catalogPath, cancellationToken)) ?? new CatalogDocument();
        if (_catalog.Entries.Count == 0)
            throw new InvalidOperationException("客户端 catalog 没有可用安装包。");
        Token = IsValidToken(stableToken)
            ? stableToken!.ToLowerInvariant()
            : Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        _publicBaseUrl = $"http://{publicHost}:{port}";
        _comfyUiPort = comfyUiPort;
        _studioUrl = string.IsNullOrWhiteSpace(studioUrl) ? "http://127.0.0.1:8191" : studioUrl;
        _listener = new TcpListener(bindAddress, port);
        _listener.Start();
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _acceptTask = AcceptLoopAsync(_cts.Token);
    }

    private static bool IsValidToken(string? token)
    {
        return token is { Length: 24 } && token.All(character => Uri.IsHexDigit(character));
    }

    public CatalogDocument Catalog => _catalog;

    public GeneratedPrompt BuildPrompt(string platform, string client, string comfyuiUrl)
    {
        if (!_catalog.Entries.TryGetValue(platform, out var entry))
            throw new ArgumentException($"没有适用于 {platform} 的客户端安装包。");
        return _promptBuilder.Build(entry, client, comfyuiUrl, _publicBaseUrl.TrimEnd('/') + "/" + Token, _studioUrl);
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener!.AcceptTcpClientAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            _ = HandleClientAsync(client, cancellationToken);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        await using (var stream = client.GetStream())
        {
            try
            {
                var request = await ReadRequestAsync(stream, cancellationToken);
                if (request is null) return;
                var (method, target) = request.Value;
                if (method is not ("GET" or "HEAD"))
                {
                    await WriteResponseAsync(stream, 405, "text/plain; charset=utf-8", "Method Not Allowed", method == "HEAD", cancellationToken);
                    return;
                }
                var uri = new Uri("http://localhost" + target);
                var path = Uri.UnescapeDataString(uri.AbsolutePath);
                var prefix = "/" + Token;
                if (!path.StartsWith(prefix + "/", StringComparison.Ordinal))
                {
                    await WriteResponseAsync(stream, 404, "text/plain; charset=utf-8", "Not Found", method == "HEAD", cancellationToken);
                    return;
                }
                var relative = path[(prefix.Length + 1)..];
                if (relative.Length == 0)
                {
                    await WriteResponseAsync(stream, 200, "text/html; charset=utf-8", BuildInstallPage(), method == "HEAD", cancellationToken);
                    return;
                }
                if (relative == "catalog.json")
                {
                    await WriteResponseAsync(stream, 200, "application/json; charset=utf-8",
                        JsonSerializer.Serialize(_catalog, new JsonSerializerOptions { WriteIndented = true }), method == "HEAD", cancellationToken);
                    return;
                }
                if (relative == "prompt")
                {
                    var query = HttpUtility.ParseQueryString(uri.Query);
                    var platform = query["platform"] ?? "";
                    var clientKind = query["client"] ?? "";
                    var host = query["host"] ?? "";
                    var prompt = BuildPrompt(platform, clientKind, host);
                    await WriteResponseAsync(stream, 200, "text/plain; charset=utf-8", prompt.Text, method == "HEAD", cancellationToken);
                    return;
                }
                if (relative == "sync/manifest.json")
                {
                    var manifestPath = Path.Combine(_clientDirectory, "sync", "manifest.json");
                    if (!File.Exists(manifestPath))
                    {
                        await WriteResponseAsync(stream, 404, "text/plain; charset=utf-8", "Sync manifest not found", method == "HEAD", cancellationToken);
                        return;
                    }
                    await WriteResponseAsync(stream, 200, "application/json; charset=utf-8", await File.ReadAllTextAsync(manifestPath, cancellationToken), method == "HEAD", cancellationToken);
                    return;
                }
                if (relative.StartsWith("sync/skills/", StringComparison.Ordinal))
                {
                    var fileName = relative["sync/skills/".Length..];
                    if (Path.GetFileName(fileName) != fileName || !fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        await WriteResponseAsync(stream, 400, "text/plain; charset=utf-8", "Bad path", method == "HEAD", cancellationToken);
                        return;
                    }
                    var file = Path.Combine(_clientDirectory, "sync", "skills", fileName);
                    if (!File.Exists(file))
                    {
                        await WriteResponseAsync(stream, 404, "text/plain; charset=utf-8", "File not found", method == "HEAD", cancellationToken);
                        return;
                    }
                    await WriteFileResponseAsync(stream, file, method == "HEAD", cancellationToken);
                    return;
                }
                if (relative.StartsWith("files/", StringComparison.Ordinal))
                {
                    var fileName = relative["files/".Length..];
                    if (Path.GetFileName(fileName) != fileName)
                    {
                        await WriteResponseAsync(stream, 400, "text/plain; charset=utf-8", "Bad path", method == "HEAD", cancellationToken);
                        return;
                    }
                    var entry = _catalog.Entries.Values.FirstOrDefault(item => item.Archive == fileName);
                    if (entry is null)
                    {
                        await WriteResponseAsync(stream, 404, "text/plain; charset=utf-8", "File not found", method == "HEAD", cancellationToken);
                        return;
                    }
                    var file = Path.Combine(_clientDirectory, entry.Archive);
                    if (!File.Exists(file))
                    {
                        await WriteResponseAsync(stream, 404, "text/plain; charset=utf-8", "File not found", method == "HEAD", cancellationToken);
                        return;
                    }
                    await WriteFileResponseAsync(stream, file, method == "HEAD", cancellationToken);
                    return;
                }
                await WriteResponseAsync(stream, 404, "text/plain; charset=utf-8", "Not Found", method == "HEAD", cancellationToken);
            }
            catch (Exception error)
            {
                try
                {
                    await WriteResponseAsync(stream, 500, "text/plain; charset=utf-8", error.Message, false, cancellationToken);
                }
                catch
                {
                    // Client disconnected.
                }
            }
        }
    }

    private static async Task<(string Method, string Target)?> ReadRequestAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[16384];
        var count = await stream.ReadAsync(buffer, cancellationToken);
        if (count == 0) return null;
        var text = Encoding.ASCII.GetString(buffer, 0, count);
        var firstLine = text.Split("\r\n", 2, StringSplitOptions.None)[0];
        var parts = firstLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;
        return (parts[0].ToUpperInvariant(), parts[1]);
    }

    private static async Task WriteResponseAsync(NetworkStream stream, int status, string contentType, string body, bool headOnly, CancellationToken cancellationToken)
    {
        var bodyBytes = Encoding.UTF8.GetBytes(body);
        var reason = status switch
        {
            200 => "OK",
            302 => "Found",
            400 => "Bad Request",
            404 => "Not Found",
            405 => "Method Not Allowed",
            _ => "Internal Server Error",
        };
        var header = $"HTTP/1.1 {status} {reason}\r\nContent-Type: {contentType}\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n";
        var headerBytes = Encoding.ASCII.GetBytes(header);
        await stream.WriteAsync(headerBytes, cancellationToken);
        if (!headOnly) await stream.WriteAsync(bodyBytes, cancellationToken);
    }

    private static async Task WriteFileResponseAsync(NetworkStream stream, string file, bool headOnly, CancellationToken cancellationToken)
    {
        var info = new FileInfo(file);
        var header = $"HTTP/1.1 200 OK\r\nContent-Type: application/zip\r\nContent-Length: {info.Length}\r\nContent-Disposition: attachment; filename=\"{info.Name}\"\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header), cancellationToken);
        if (headOnly) return;
        await using var fileStream = info.OpenRead();
        await fileStream.CopyToAsync(stream, cancellationToken);
    }

    private string BuildInstallPage()
    {
        var entries = JsonSerializer.Serialize(_catalog.Entries.Values);
        var html = $$$"""
<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>Game UI Studio 客户端安装</title>
<style>
:root{color-scheme:light;font-family:Inter,system-ui,-apple-system,"Segoe UI",sans-serif;background:#f4f0e8;color:#19211c}
body{margin:0;padding:32px;background:radial-gradient(circle at 10% 0%,#f4d69b55,transparent 35%),#f4f0e8}
main{max-width:980px;margin:auto;background:#fffdf7;border:1px solid #d7cdbb;border-radius:24px;padding:32px;box-shadow:0 24px 80px #3d302018}
h1{font-family:Georgia,serif;font-size:38px;margin:0 0 8px}p{color:#5c635c}.grid{display:grid;grid-template-columns:1fr 1fr;gap:14px;margin:24px 0}label{font-size:13px;font-weight:650;color:#475047}select,input,button{width:100%;box-sizing:border-box;border:1px solid #c9c0b1;border-radius:10px;padding:11px;background:white;color:inherit;font:inherit}button{cursor:pointer;background:#183f2e;color:white;border:0;font-weight:700}textarea{width:100%;height:360px;box-sizing:border-box;margin-top:16px;padding:16px;border:1px solid #c9c0b1;border-radius:12px;background:#171c18;color:#e9f1e8;font:13px/1.55 ui-monospace,SFMono-Regular,Consolas,monospace}.hint{font-size:13px;color:#756b5c}.actions{display:flex;gap:12px;align-items:center}@media(max-width:700px){body{padding:14px}main{padding:20px}.grid{grid-template-columns:1fr}h1{font-size:30px}}
</style>
</head>
<body><main>
<h1>Game UI Studio</h1>
<p>让当前电脑的 AI 自动安装 Game UI 技能、image-master App 和 MCP。默认仅安装到当前用户目录。</p>
<div class="grid">
<label>目标系统<select id="platform"></select></label>
<label>AI 客户端<select id="client"><option value="codex">Codex</option><option value="cursor">Cursor</option></select></label>
<label>ComfyUI 地址<input id="host" value="http://{{{new Uri(_publicBaseUrl).Host}}}:{{{_comfyUiPort}}}"></label>
<label>安装包 SHA256<input id="sha" readonly></label>
</div>
<div class="actions"><button id="generate">生成安装提示词</button><span class="hint" id="status"></span></div>
<textarea id="prompt" spellcheck="false" readonly></textarea>
<p class="hint">将提示词粘贴到目标电脑的 Codex 或 Cursor。安装器会校验下载文件并合并现有 MCP 配置。</p>
<p class="hint">后续 Host 更新 skill 后，客户端可直接说“更新 Game UI Studio skill”；同步器只下载变化项，完成后需新开会话或重启客户端。</p>
</main>
<script>
const entries={{{entries}}};
const platform=document.querySelector('#platform');
const client=document.querySelector('#client');
const host=document.querySelector('#host');
const sha=document.querySelector('#sha');
const prompt=document.querySelector('#prompt');
const status=document.querySelector('#status');
for(const entry of entries){const option=document.createElement('option');option.value=entry.platform;option.textContent=entry.label+' · '+entry.minimum_os+'+';platform.appendChild(option)}
function updateSha(){const entry=entries.find(item=>item.platform===platform.value);sha.value=entry?.sha256||''}
async function generate(){status.textContent='正在生成…';try{const params=new URLSearchParams({platform:platform.value,client:client.value,host:host.value});const response=await fetch('./prompt?'+params);if(!response.ok)throw new Error(await response.text());prompt.value=await response.text();status.textContent='已生成，可复制';}catch(error){status.textContent=error.message;prompt.value='';}}
platform.addEventListener('change',updateSha);updateSha();document.querySelector('#generate').addEventListener('click',generate);generate();
</script>
</body></html>
""";
        return html;
    }

    public async ValueTask DisposeAsync()
    {
        _cts?.Cancel();
        _listener?.Stop();
        if (_acceptTask is not null)
        {
            try { await _acceptTask; } catch { }
        }
        _cts?.Dispose();
        _listener = null;
    }
}



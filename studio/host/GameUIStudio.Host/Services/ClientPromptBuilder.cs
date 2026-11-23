namespace GameUIStudio.Host.Services;

public sealed class ClientPromptBuilder
{
    private static readonly Dictionary<string, string> PlatformLabels = new()
    {
        ["macos-arm64"] = "macOS Apple Silicon",
        ["macos-x64"] = "macOS Intel",
        ["windows-x64"] = "Windows x64",
    };

    private static readonly Dictionary<string, string> ClientLabels = new()
    {
        ["codex"] = "Codex",
        ["cursor"] = "Cursor",
    };

    public GeneratedPrompt BuildSkillUpdate(string platform, string client)
    {
        if (!PlatformLabels.TryGetValue(platform, out var platformLabel))
            throw new ArgumentException($"不支持的平台：{platform}");
        if (!ClientLabels.TryGetValue(client, out var clientLabel))
            throw new ArgumentException($"不支持的客户端：{client}");

        string command;
        string shell;
        if (platform.StartsWith("macos", StringComparison.Ordinal))
        {
            shell = "bash";
            command = $$"""
studio_home="${GAME_UI_STUDIO_HOME:-$HOME/.game-ui-studio}"
if [ ! -x "$studio_home/bin/game-ui-studio-sync" ]; then
  echo "客户端版本过旧，需要安装最新版 Game UI Studio Client" >&2
  exit 2
fi
"$studio_home/bin/game-ui-studio-sync" --client {{client}} --json
""";
        }
        else
        {
            shell = "PowerShell";
            command = $$"""
$studioHome = if ($env:GAME_UI_STUDIO_HOME) { $env:GAME_UI_STUDIO_HOME } else { "$env:USERPROFILE\.game-ui-studio" }
$sync = Join-Path $studioHome "bin\game-ui-studio-sync.cmd"
if (-not (Test-Path -LiteralPath $sync -PathType Leaf)) {
    Write-Error "客户端版本过旧，需要安装最新版 Game UI Studio Client"
    exit 2
}
& $sync --client {{client}} --json
""";
        }

        var text = $$"""
请使用 `game-ui-studio-maintenance` skill，更新当前机器上的 Game UI Studio skills。

目标环境：
- 平台：{{platformLabel}}
- AI 客户端：{{clientLabel}}

执行要求：
1. 只运行托管同步器，不要手工复制、删除或覆盖任何 skill 目录。
2. 先检查对应平台的同步器是否存在；不存在时立即停止，并报告“客户端版本过旧，需要安装最新版 Game UI Studio Client”，不要回退为手工复制。
3. 在 {{shell}} 中执行下面的检查与同步命令：

```text
{{command}}
```

4. 读取命令输出的 JSON，原样报告：
   - 更新了哪些 skill
   - 每个 skill 的旧版本和新版本
   - restart_required 是否为 true
5. 如果 restart_required=true，明确提醒用户：当前会话不会自动重载 skill，请新开会话或重启客户端。
6. 如果同步失败，原样报告错误阶段和完整错误，不要修改无关的 MCP、模型、代理、项目或 shell 配置。
""";

        return new GeneratedPrompt
        {
            Platform = platform,
            Client = client,
            Text = text,
        };
    }

    public GeneratedPrompt Build(
        CatalogEntry entry,
        string client,
        string comfyuiUrl,
        string serverBaseUrl,
        string studioUrl)
    {
        if (!PlatformLabels.TryGetValue(entry.Platform, out var platformLabel))
            throw new ArgumentException($"不支持的平台：{entry.Platform}");
        if (!ClientLabels.TryGetValue(client, out var clientLabel))
            throw new ArgumentException($"不支持的客户端：{client}");
        if (!Uri.TryCreate(comfyuiUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != "http" && uri.Scheme != "https"))
            throw new ArgumentException("ComfyUI 地址必须是 http:// 或 https:// URL。");
        if (string.IsNullOrWhiteSpace(entry.Archive) || string.IsNullOrWhiteSpace(entry.Sha256))
            throw new ArgumentException("客户端目录缺少安装包信息。");

        var archiveUrl = $"{serverBaseUrl.TrimEnd('/')}/files/{Uri.EscapeDataString(entry.Archive)}";
        string download;
        string unpack;
        string install;
        if (entry.Platform.StartsWith("macos", StringComparison.Ordinal))
        {
            download = $"curl -fL '{archiveUrl}' -o /tmp/{entry.Archive}\nshasum -a 256 /tmp/{entry.Archive}";
            unpack = $"mkdir -p /tmp/game-ui-studio-client && unzip -q /tmp/{entry.Archive} -d /tmp/game-ui-studio-client";
            install = "cd /tmp/game-ui-studio-client\n" +
                      "chmod +x install.sh runtime/bun/bun runtime/uv/uv\n" +
                      $"bash install.sh --client {client} --comfyui-url '{uri.GetLeftPart(UriPartial.Authority)}{uri.AbsolutePath.TrimEnd('/')}' --studio-url '{studioUrl}' --sync-url '{serverBaseUrl.TrimEnd('/')}' --non-interactive";
        }
        else
        {
            download = $"Invoke-WebRequest -Uri '{archiveUrl}' -OutFile \"$env:TEMP\\{entry.Archive}\"\n" +
                       $"Get-FileHash \"$env:TEMP\\{entry.Archive}\" -Algorithm SHA256";
            unpack = $"Expand-Archive -LiteralPath \"$env:TEMP\\{entry.Archive}\" -DestinationPath \"$env:TEMP\\game-ui-studio-client\" -Force";
            install = "Set-Location \"$env:TEMP\\game-ui-studio-client\"\n" +
                      $".\\install.ps1 --client {client} --comfyui-url '{uri.GetLeftPart(UriPartial.Authority)}{uri.AbsolutePath.TrimEnd('/')}' --studio-url '{studioUrl}' --sync-url '{serverBaseUrl.TrimEnd('/')}' --non-interactive";
        }

        var text = $"""
你正在为当前机器安装 Game UI Studio Client。请严格按下面参数和步骤执行，不要自行更换下载源或重写配置。

固定参数：
- 目标系统：{platformLabel}
- AI 客户端：{clientLabel}
- Windows ComfyUI 地址：{comfyuiUrl}
- Game UI Studio API 地址：{studioUrl}
- 客户端安装包：{archiveUrl}
- 文件名：{entry.Archive}
- 期望 SHA256：{entry.Sha256}

执行要求：
1. 下载安装包并校验 SHA256。结果不一致时立即停止，不要继续安装。
2. 解压到临时目录。
3. 执行包内固定安装器；不要手工复制 skill、不要从其他仓库重新下载、不要全局覆盖 MCP 配置。
4. 安装器需要合并 Codex/Cursor 配置时，只允许替换 `image-master` 和 `game-ui-studio` 条目并保留其他 MCP、模型、项目配置。
5. image-master 必须只监听 `127.0.0.1:3000`，不要改成 `0.0.0.0`。
6. 安装完成后，把安装器输出的 JSON 原样汇总给我；如果失败，报告失败阶段和完整错误。
7. 不要结束在“已安装”：必须确认 report.ok=true、Python 依赖检查通过、image-master 核心工具检查通过、game-ui-studio MCP 已写入配置、ComfyUI 自检通过。
8. 确认已安装 `game-ui-studio-maintenance` skill；以后用户说“更新 Game UI Studio skill”时，该 skill 会调用托管同步器。

下载与校验：
```text
{download}
```

解压：
```text
{unpack}
```

安装：
```text
{install}
```

禁止事项：
- 不要修改 ComfyUI 安装目录或模型文件。
- 不要修改无关的 skills、MCP、代理、PATH 或 shell 配置。
- 不要自动执行 image-master 的 AI 超分、AI 抠图或 Inpaint。
- 不要把 ComfyUI 或 image-master 暴露到公网。
""";
        return new GeneratedPrompt
        {
            Platform = entry.Platform,
            Client = client,
            Text = text,
            ArchiveUrl = archiveUrl,
            ArchiveName = entry.Archive,
            Sha256 = entry.Sha256,
        };
    }
}

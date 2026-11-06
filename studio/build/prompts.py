from __future__ import annotations

from typing import Any


PLATFORM_LABELS = {
    "macos-arm64": "macOS Apple Silicon",
    "macos-x64": "macOS Intel",
    "windows-x64": "Windows x64",
}

CLIENT_LABELS = {
    "codex": "Codex",
    "cursor": "Cursor",
}


def render_install_prompt(
    *,
    platform: str,
    client: str,
    comfyui_url: str,
    archive_url: str,
    archive_name: str,
    sha256: str,
    studio_url: str = "http://127.0.0.1:8191",
    mcp_token: str = "",
) -> str:
    if platform not in PLATFORM_LABELS:
        raise ValueError(f"unsupported platform: {platform}")
    if client not in CLIENT_LABELS:
        raise ValueError(f"unsupported client: {client}")
    if not comfyui_url.startswith(("http://", "https://")):
        raise ValueError("comfyui_url must use http:// or https://")
    if not studio_url.startswith(("http://", "https://")):
        raise ValueError("studio_url must use http:// or https://")
    if len(sha256) != 64:
        raise ValueError("sha256 must contain 64 hex characters")

    if platform.startswith("macos"):
        download = (
            f"curl -fL '{archive_url}' -o /tmp/{archive_name}\n"
            f"shasum -a 256 /tmp/{archive_name}"
        )
        unpack = f"mkdir -p /tmp/game-ui-studio-client && unzip -q /tmp/{archive_name} -d /tmp/game-ui-studio-client"
        install = (
            "cd /tmp/game-ui-studio-client\n"
            "chmod +x install.sh runtime/bun/bun runtime/uv/uv\n"
            f"bash install.sh --client {client} --comfyui-url '{comfyui_url}' --studio-url '{studio_url}' --mcp-token '{mcp_token}' --non-interactive"
        )
    else:
        download = (
            f"Invoke-WebRequest -Uri '{archive_url}' -OutFile \"$env:TEMP\\{archive_name}\"\n"
            f"Get-FileHash \"$env:TEMP\\{archive_name}\" -Algorithm SHA256"
        )
        unpack = (
            f"Expand-Archive -LiteralPath \"$env:TEMP\\{archive_name}\" "
            "-DestinationPath \"$env:TEMP\\game-ui-studio-client\" -Force"
        )
        install = (
            "Set-Location \"$env:TEMP\\game-ui-studio-client\"\n"
            f".\\install.ps1 --client {client} --comfyui-url '{comfyui_url}' --studio-url '{studio_url}' --non-interactive"
        )

    return f'''你正在为当前机器安装 Game UI Studio Client。请严格按下面参数和步骤执行，不要自行更换下载源或重写配置。

固定参数：
- 目标系统：{PLATFORM_LABELS[platform]}
- AI 客户端：{CLIENT_LABELS[client]}
- Windows ComfyUI 地址：{comfyui_url}
- Game UI Studio API 地址：{studio_url}
- MCP 访问 Token：{mcp_token}
- 客户端安装包：{archive_url}
- 文件名：{archive_name}
- 期望 SHA256：{sha256}

执行要求：
1. 下载安装包并校验 SHA256。结果不一致时立即停止，不要继续安装。
2. 解压到临时目录。
3. 执行包内固定安装器；不要手工复制 skill、不要从其他仓库重新下载、不要全局覆盖 MCP 配置。
4. 安装器需要合并 Codex/Cursor 配置时，只允许替换 `image-master` 和 `game-ui-studio` 条目并保留其他 MCP、模型、项目配置。
5. image-master 必须只监听 `127.0.0.1:3000`，不要改成 `0.0.0.0`。
6. 安装完成后，把安装器输出的 JSON 原样汇总给我；如果失败，报告失败阶段和完整错误。
7. 不要结束在“已安装”：必须确认 report.ok=true、Python 依赖检查通过、image-master 核心工具检查通过、game-ui-studio MCP 已写入配置、ComfyUI 自检通过。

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
'''

# Game UI Studio

Game UI Studio 由两个部分组成：

- **Windows 主机启动器**：管理已有 ComfyUI，配置本机或局域网监听，检查 Qwen-Image 2.1，并生成客户端安装提示词。
- **跨平台客户端安装器**：在每个使用者的 macOS 或 Windows 机器上安装 9 个 Game UI skills、image-master App 和 MCP。

## AI 创作台

Windows 主机新增独立的 WebView2 创作台窗口，也可在默认浏览器中打开，提供：

- UI 页面、组件、九宫格、通用生图、参考构图和参考改图。
- 项目、资产库、任务队列和历史记录。
- BiRefNet 一键抠图、本地高质量放大、Qwen 风格重绘、整图文字修改、框选选区重绘。

工作台数据保存在 `~/.game-ui-studio/workbench/`。API 默认监听 `127.0.0.1:8191`，随 Host 自动启动，并通过 `game-ui-studio` MCP 暴露给 Agent；任务默认串行执行。

## 固定版本

依赖版本记录在 `dependencies.json`：

- image-master: Gitee `02337adf4570d0738f59e4332b488bfca28c4deb`
- Bun: `1.4.2`
- uv: `0.6.13`
- Python: `3.11`

客户端首次安装需要联网下载 image-master 的 Bun 依赖，并为 Game UI 脚本安装 PyYAML/Pillow。安装器默认复用机器上已有的 Python 3.9+，不会再自动下载完整 CPython；只有显式传入 `--allow-python-download` 时才允许 uv 下载 Python。ComfyUI、CUDA 和 Qwen 模型不随包分发。

## 构建客户端安装包

```powershell
python -X utf8 studio\build\build_client_bundles.py --all
```

产物在 `studio/dist/client/`：

- `game-ui-studio-client-macos-arm64.zip`
- `game-ui-studio-client-macos-x64.zip`
- `game-ui-studio-client-windows-x64.zip`
- `catalog.json`

离线构建时可指定本地依赖：

```powershell
python -X utf8 studio\build\build_client_bundles.py `
  --platform windows-x64 `
  --image-master-source F:\path\to\material-tools `
  --bun-source F:\path\to\bun.exe `
  --uv-source F:\path\to\uv.exe
```

## 构建 Windows 主机

```powershell
powershell -ExecutionPolicy Bypass -File studio\build\build_host.ps1
```

产物：

- `studio/dist/host/GameUIStudioHost.exe`
- `studio/dist/host/client-dist/`
- `studio/dist/GameUIStudioHost-win-x64.zip`

## 使用流程

1. Windows 上运行 `GameUIStudioHost.exe`。
2. 进入「设置 > ComfyUI 服务」，选择已有 ComfyUI 根目录。
3. 在「设置 > 网络与访问」选择“仅本机”或“局域网”，再点击“保存并应用”；启动器会按需申请管理员权限、配置防火墙并重绑服务。
4. 等待局域网端点自检通过后再进行客户端安装。
5. 在客户端安装区选择目标平台和 Codex/Cursor。
6. 点击“复制安装提示词”，粘贴到目标电脑的 AI 客户端。
7. 安装完成后重启目标 AI 客户端。

以后 Host 更新 skill 后，客户端只需说“更新 Game UI Studio skill”。客户端会通过 Host 的增量清单只下载发生变化的 skill，校验 SHA256、备份旧目录并原子替换。同步后需要新开会话或重启客户端才能重新加载 skill。

## 客户端安装位置

- Studio runtime: `~/.game-ui-studio/`
- Codex skills: `~/.agents/skills/`
- Codex MCP: `~/.codex/config.toml`
- Cursor skills: `~/.cursor/skills/`
- Cursor MCP: `~/.cursor/mcp.json`
- ComfyUI host config: `~/.config/game-ui-comfyui/host.json`
- 输出目录: `~/.game-ui-studio/workspace/output`

所有配置文件在修改前备份到 `~/.game-ui-studio/backups/`。image-master 始终只监听 `127.0.0.1:3000`。

## 手动客户端安装

macOS:

```bash
chmod +x install.sh runtime/bun/bun runtime/uv/uv
bash install.sh --client codex --comfyui-url http://192.168.100.43:8188 --non-interactive
```

Windows:

```powershell
.\install.ps1 --client codex --comfyui-url http://192.168.100.43:8188 --non-interactive
```

参数：

```text
--client codex|cursor|both|auto
--comfyui-url URL
--home DIR
--force
--dry-run
--non-interactive
--browser-proxy URL
--uninstall
--allow-python-download
```

客户端依赖下载受系统 `HTTP_PROXY` / `HTTPS_PROXY` 影响。中国大陆网络下如果 `ffmpeg-static` 下载超时，先设置可用代理再重新执行安装器。

卸载会移除安装器管理的 skills、image-master MCP 条目和 runtime，但保留 `workspace/`、日志与备份：

```bash
bash install.sh --client codex --uninstall --non-interactive
```

Windows：

```powershell
.\install.ps1 --client codex --uninstall --non-interactive
```

## 限制

- 首版不支持 Claude Code。
- 不实现自动更新。
- 不随包分发 ComfyUI、CUDA 或模型。
- image-master 的 AI 超分、AI 抠图和 Inpaint 需要 Edge 或 Chrome。
- 不要在公网暴露 ComfyUI 或客户端分发端口。

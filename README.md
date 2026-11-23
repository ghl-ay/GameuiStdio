# Game UI Studio

> **介绍页与剧本**：单文件静态页 `site/index.html`（双击即可打开），介绍用的三版剧本在 `docs/intro-scripts.md`。
> 改动页面后运行 `python studio/build/build_intro_assets.py` 重新内联素材。

Game UI Studio 是一个本地优先的 AI 游戏 UI 设计与素材生产工作台，面向游戏 UI 设计师、独立开发者和 AI 创作团队。它将 ComfyUI、生成模型、工作流、项目管理、图像工具与 Agent MCP 整合到一个可安装的桌面应用中，帮助用户从一句需求快速推进到可交付的游戏界面和组件素材。

核心能力：

- **本地优先**：生成任务在本机 GPU 上运行，模型、项目和素材由用户自己掌握。
- **完整工作台**：项目、提示词、参考图、任务队列、资产库和历史记录集中管理。
- **多种生成任务**：UI 页面、组件、九宫格、角色设计、参考构图和参考改图。
- **图像精修工具**：抠图、放大、风格重绘、文字修改、选区重绘和生成式扩图。
- **组件拆解**：从参考截图中批量提取按钮、图标、面板和装饰素材。
- **Agent 集成**：通过 MCP 和技能包接入 Codex、Cursor 等 AI 工具。

项目由三部分组成：

- **Windows 主机启动器**：管理 ComfyUI，配置本机或局域网监听，检查模型后端，并生成客户端安装提示词。
- **AI 创作台**：独立 WebView2 窗口，也可直接在浏览器打开；支持项目、资产库、串行生成队列、抠图、放大、风格重绘、文字修改、选区重绘、生成式扩图和参考图拆解生成。
- **跨平台客户端安装器**：在每个使用者的 macOS 或 Windows 机器上安装 9 个 Game UI skills、image-master App，以及 image-master 与 Game UI Studio 两个 MCP。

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

构建脚本会先构建 `studio/web`，再发布 WPF 主机：

```powershell
powershell -ExecutionPolicy Bypass -File studio\build\build_host.ps1
```

产物：

- `studio/dist/host/GameUIStudioHost.exe`
- `studio/dist/host/Web/`
- `studio/dist/host/client-dist/`
- `studio/dist/GameUIStudioHost-win-x64.zip`

## 构建 Windows 安装程序

安装器包含 Host、Web 工作台、客户端包、ComfyUI 运行时和 Qwen workflows，不包含模型文件。模型目录自动使用安装目录下的 `models`，安装后自动建立 ComfyUI models junction。

前置：Inno Setup 6；如需重新打包，必须提供可用的 ComfyUI Desktop 根目录。

```powershell
powershell -ExecutionPolicy Bypass -File studio\build\build_installer.ps1 `
  -RuntimeSource "F:\path\to\ComfyUI"
```

产物：

- `studio/dist/installer/GameUIStudio-Setup-x64.exe`
- `studio/dist/installer/GameUIStudio-Setup-x64.exe.sha256`
- `studio/dist/installer/GameUIStudio-QuickStart.txt`

安装器会自动安装缺失的 WebView2 Runtime，并把用户模型目录映射到内置 ComfyUI。

## 构建模型包

```powershell
powershell -ExecutionPolicy Bypass -File studio\build\build_model_pack.ps1 `
  -ModelsRoot "F:\path\to\ComfyUI\ComfyUI\models"
```

产物位于 `studio/dist/models/`，默认按 4GB 分卷，包含 Qwen-Image 2.1 主模型、文本编码器、VAE 和 BiRefNet。云盘上传时需同时保留 `.sha256`、`.manifest.json`、`GameUIStudio-InstallModels.bat` 和 `7zr.exe`。

## 使用流程

1. Windows 上运行 `GameUIStudioHost.exe`。
2. 进入「设置 > ComfyUI 服务」，选择已有 ComfyUI 根目录。
3. 在「设置 > 网络与访问」选择“仅本机”或“局域网”，再点击“保存并应用”；启动器会按需申请管理员权限、配置防火墙并重绑服务。
4. 点击左侧「AI 创作台」打开独立创作台窗口；窗口右上角可切换到默认浏览器。
5. 在创作台中选择生成模式、填写提示词、添加参考图并提交任务。
6. 在「资产库」和「图像工具」中继续抠图、放大、重绘、扩图、拆解生成或下载；画布中双击图片可查看资产详情。
7. 局域网模式可回到「客户端安装」生成安装提示词，让目标电脑的 AI 自动部署技能与 MCP。

Host 更新 skill 后，客户端可直接说“更新 Game UI Studio skill”；客户端会按 manifest 和 SHA256 增量同步，不需要重新下载完整安装包。同步完成后新开会话或重启客户端以重新加载 skill。

## AI 创作台

当前支持：

- UI 页面、组件、九宫格面板、通用生图、参考构图、参考改图。
- 明亮 / 暗色双主题，可记忆上次选择；关键文字整体放大。
- 生成前可选择自动、Qwen-Image 2.1 或 MOSS-Image。
- 新增「角色设计」任务类型：单体全身角色立绘、默认 3:4，并自动排除 UI、HUD、按钮、面板和文字。
- 「文本生图」与「角色设计」上传参考图后会自动切换参考改图，避免参考图被纯文生图流程忽略；中文提示词会自动补充常见英文视觉关键词。
- 项目切换、资产库、生成历史、串行任务队列。
- 生成完成后不会强制切换当前预览图。
- 支持 2–4 张结果网格对比、固定种子重生成和一次生成 4 个变体。
- 支持收藏提示词/风格，数量大于 1 时自动递增种子。
- 可从任意资产直接继续裁切、抠图、放大、文字修改或选区重绘。
- 一键抠图（BiRefNet）。
- 快速放大（本地高质量重采样，最高 4×）。
- 风格重绘（Qwen-Image 2.1 参考改图）。
- 文字修改（整图 Qwen-Image 2.1 参考编辑，适合标题、按钮文案、标签与招牌文字；不保证字体像素级完全一致）。
- 选区重绘（图片上按住左键框选，Shift+拖动可在已有选区内原地重画；适合物体、背景和局部设计替换，不适合精确改字；替换类编辑提高 CFG 引导并前置用户指令，避免模型复读原图）。
- 生成式扩图（按目标比例外扩画布，底图边缘镜像填充，CFG 2.5 引导场景自然延伸，杜绝白边/黑边）。
- 拆解生成（「拆解」视图：上传参考 UI 截图拖拽框选组件并指定类别，AI 重绘去文字杂质或快速抠图，批量生成透明底独立素材并与源图保留血缘）。框选需完整包住组件与文字标签并留边距，否则文字会被烘焙进图标；详见 `skills/game-ui-component-breakdown`。

创作台 API 默认监听 `127.0.0.1:8191`；端口被占用时自动改用随机端口，可通过独立窗口右上角的「浏览器打开」获取当前地址。任务默认串行执行，避免 12GB 显存同时运行多个生成任务导致 OOM。

## Agent MCP

Game UI Studio 会随 Host 自动启动本地 API，并把实际地址写入 `~/.game-ui-studio/workbench/runtime.json`。安装器会向 Codex/Cursor 注册 `game-ui-studio` MCP，Agent 可直接调用：

**双传输架构**（工具定义只存在于 Host，升级即全端生效）：

- **Streamable HTTP（首选）**：Host 进程内建 `POST http://<host>:8191/mcp` 端点，实现 initialize（版本协商 + `Mcp-Session-Id` 会话）、`tools/list`、`tools/call`；局域网模式自动绑定 LAN 地址并在防火墙开放 8191
- **stdio 薄桥（兼容层）**：客户机仍注册本地 stdio MCP，但它是哑代理——工具列表与调用全部转发到 Host `/mcp`，仅额外实现 2 个必须访问 Agent 本地磁盘的文件工具（`studio_upload_asset_file` / `studio_download_asset_file`）
- **访问控制**：端点不做 Token 校验，仅适合可信局域网；不要把 8191 端口暴露到公网

安装提示词与安装器支持 `--studio-url` 参数（主机生成的提示词会自动带上 LAN 地址）。工具清单（20 个，经薄桥另加 2 个文件工具 = 22 个）：

- `studio_health` / `studio_capabilities`（能力清单含拆解生成）
- 项目与资产 CRUD、上传（base64 内容内联）与下载（返回取文件 URL）
- `studio_generate_image`（8 种生成模式）
- `studio_run_image_tool`：`cutout` / `upscale` / `restyle` / `text-edit` / `local-edit` / `crop` / `outpaint` / `decompose`（拆解生成，传 `boxes` 归一化坐标与 `kind` 组件类别、`method` 生成方式）

> Agent 路由：改标题、按钮文案、标签、招牌等可见文字使用 `text-edit`（Qwen-Image 2.1 参考改图）；`local-edit` 只用于蒙版内物体、背景或局部设计替换。若把明确改字请求发给 `local-edit`，任务仍会执行，但结果会带 warning，提示改用 `text-edit`。

> 拆解生成的框是**硬边界**：框内内容会被重绘或擦除，被框边横切的内容原样保留。因此必须把组件连同文字标签整块框住并留边距，圆节点按 左+38/上+9/右+46/下+20 px 外扩（宽高比约 1.3），方形技能框只外扩约 10px。饱和纯色底板不要用 `ai`（会被当洋红背景抠掉），改用 `quick` 或 `kind=panel|card`。完整规则见 `skills/game-ui-component-breakdown` 的「从参考截图拆解」。
- `studio_list_jobs` / `studio_get_job` / `studio_wait_job` / `studio_cancel_job`
- `studio_restore_asset` / `studio_purge_asset`（回收站恢复与彻底删除）
- `studio_optimize_prompt`

> 破坏性变更：`studio_upload_asset` 改为 base64 内容内联（不再收 `localPath`），`studio_download_asset` 改为返回取件 URL（不再落盘）；本地文件场景请改用 `studio_upload_asset_file` / `studio_download_asset_file`。

删除/彻底删除等破坏性操作必须显式传入 `confirm=true`；`studio_delete_asset` 是软删除（进回收站），可用 `studio_restore_asset` 恢复。局域网端点无鉴权，请只在可信网络内使用。

`studio_optimize_prompt` 默认使用本地结构化改写；配置以下环境变量后会调用 OpenAI 兼容的云端模型：

```text
GAME_UI_STUDIO_LLM_BASE_URL=https://your-endpoint/v1
GAME_UI_STUDIO_LLM_API_KEY=...
GAME_UI_STUDIO_LLM_MODEL=...
```

## 客户端安装位置

- Studio runtime: `~/.game-ui-studio/`
- Codex skills: `~/.agents/skills/`
- Codex MCP: `~/.codex/config.toml`
- Cursor skills: `~/.cursor/skills/`
- Cursor MCP: `~/.cursor/mcp.json`
- ComfyUI host config: `~/.config/game-ui-comfyui/host.json`
- 输出目录: `~/.game-ui-studio/workspace/output`

AI 创作台数据默认保存在 `~/.game-ui-studio/workbench/`：项目元数据在 `workbench.json`，任务日志在 `jobs/`，图片资产在 `projects/<project-id>/assets/`。所有配置文件在修改前备份到 `~/.game-ui-studio/backups/`。image-master 始终只监听 `127.0.0.1:3000`，Game UI Studio API 始终只监听 `127.0.0.1`。

## 手动客户端安装

macOS:

```bash
chmod +x install.sh runtime/bun/bun runtime/uv/uv
bash install.sh --client codex --comfyui-url http://192.168.1.10:8188 --non-interactive
```

Windows:

```powershell
.\install.ps1 --client codex --comfyui-url http://192.168.1.10:8188 --non-interactive
```

参数：

```text
--client codex|cursor|both|auto
--comfyui-url URL
--studio-url URL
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
- 首版「快速放大」使用本地高质量重采样，不是 Real-ESRGAN 模型超分。
- 中文文字生成不可靠，正式 UI 建议生成无文字底板后人工排版。
- 自由视角、3D 转换、模型训练、云端账号、社区和算力付费不在当前范围。
- 不要在公网暴露 ComfyUI、创作台 API 或客户端分发端口。

## Repository scope

This repository is self-contained for building the Windows launcher, local AI workbench and cross-platform client installer. Skill and workflow sources are vendored from a pinned upstream commit recorded in `UPSTREAM.md`. Models, generated images and build artifacts are not committed.

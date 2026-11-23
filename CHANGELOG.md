# Changelog

本项目遵循 [Semantic Versioning](https://semver.org/)。

## [Unreleased]

### Removed

- 移除 FLUX 3 Klein 生成后端及随包 FLUX workflow；页面、组件、九宫格、参考构图和布局模式统一改用 Qwen-Image 2.1。

### Changed

- 修复 Windows 安装包遗漏 `comfyui_workflow_templates_core/json` 导致 ComfyUI 启动时报 `/templates does not exist` 的问题。
- 页面改为 MOSS 无文字底板 + 运行时中文排版；组件改为母版 + 状态确定性派生；已完成独立 PNG 的包不再重复裁切。
- 启动器设置页整合 ComfyUI 服务、网络与访问、工作区与存储、本地数据和应用信息；移除独立 ComfyUI 导航。
- 启动器新增明亮/暗色主题与跟随系统偏好，支持标题栏快捷切换、设置页持久化管理，并实时响应 Windows 主题变化。
- “监听模式”改为项目级“网络访问范围”，切换选项只标记待应用状态，点击“保存并应用”后才提权、配置防火墙并重绑 ComfyUI、MCP 和客户端分发服务。

### Added

- 新增 Windows 安装程序构建流程：内置 ComfyUI 运行时、WebView2 引导、模型目录选择与安装后自动配置。
- 新增 Qwen-Image 2.1 离线模型包构建流程：4GB 分卷、SHA256、manifest 和双击解压脚本。
- 新增当前用户级开机自启：设置页可切换，自启时静默进入托盘并自动启动服务；托盘右键菜单新增开机自启、主题、服务启停、设置、目录和关于等常用操作。
- Game UI Fastlane 工作流：4 个批量门禁、基准页后并行推进页面与通用组件、单 GPU 串行队列和阶段交接文件。
- 新增确定性制作工具：`compose_pages.py`、`nine_slice_preview.py`、`asset_lint.py`、`release_all.py`；ComfyUI batch 新增 `--run-ledger` 运行账本。
- Skill 增量同步：Host 生成独立 skill 清单和压缩包，客户端通过 `game-ui-studio-sync` 只下载变化项，SHA256 校验后备份并原子替换；安装包新增 `game-ui-studio-maintenance` skill，用户可直接说“更新 Game UI Studio skill”触发同步。
- 网络模式事务式应用：保存后配置防火墙、按需重启 ComfyUI，并重绑 MCP 与客户端分发服务；失败时回滚原配置和服务监听，局域网 MCP 会执行本机自检并显示结果。
- 新增 `game-ui-studio` MCP Server，Agent 可调用项目、资产、生成、任务和图像工具 API。
- MCP 迁入 Host 进程：新增 Streamable HTTP 端点 `POST /mcp`（initialize 版本协商 + Mcp-Session-Id 会话 + tools/list + tools/call），工具定义唯一事实源为 C# 注册表，Host 升级即全端生效；局域网模式自动绑定 LAN 地址、防火墙开放 8191，端点不做 Token 校验（仅建议可信局域网使用）。
- 客户机 stdio MCP 重写为哑代理薄桥：工具列表与调用全部转发 Host `/mcp`，仅保留 `studio_upload_asset_file` / `studio_download_asset_file` 两个本地文件工具；`studio_upload_asset` 改为 base64 内联、`studio_download_asset` 改为返回取件 URL（破坏性变更），安装器与安装提示词移除 Token 参数。
- MCP 新增 `studio_optimize_prompt`，支持本地结构化提示词改写及可选 OpenAI 兼容云端模型。
- MCP 工具扩充至 20 个：`studio_run_image_tool` 支持 `decompose` 拆解生成（`boxes` 归一化坐标 + 组件类别 + `method` 生成方式），新增 `studio_restore_asset` / `studio_purge_asset` 回收站工具，`studio_delete_asset` 如实标注为软删除。
- 新增「拆解生成」视图：上传参考 UI 截图拖拽框选组件（12 类组件类别），AI 重绘（Qwen-Image 2.1，纯洋红底去文字）或快速抠图（BiRefNet）批量生成透明底独立素材，血缘关联源图并支持画布双击查看详情；规范见 `specs/decompose-ui/`。
- 把拆解框选规则写进 MCP 工具描述、`initialize` instructions、`game-ui-component-breakdown` 技能与 `specs/decompose-ui/`：框是硬边界，横切文字会把文字烘焙进图标；圆节点按 左+38/上+9/右+46/下+20 px 外扩（宽高比约 1.3），方形技能框仅外扩约 10px；饱和纯色底板改用 `quick` 或 `kind=panel|card`。实测依据为 1264×2780 竖屏技能树的 13 次批量拆解。
- 客户端安装器会同时注册 `image-master` 与 `game-ui-studio` MCP，并保留其他 MCP 配置。
- Host 启动时自动启动创作台 API，并写入 `~/.game-ui-studio/workbench/runtime.json`。
- `game-ui-comfyui` 执行层：真实调用本机 ComfyUI 的 FLUX 3 Klein 与 BiRefNet，支持整屏、组件、九宫格、参考图、灰模布局、抠图和批量生成。
- ComfyUI API 适配器、项目运行时 bootstrap、自包含 Codex skill bundle 与生成清单示例。
- Qwen-Image 2.1 INT8 文生图与多参考编辑后端，含官方 ComfyUI 工作流、低显存 KV cache 配置和实际生成测试。
- MOSS-Image 后端：`moss` / `moss-layout` / `moss-edit` 三个适配器模式、`--allow-text` 文字渲染开关、`--raw-prompt` 原样提示词开关、复刻 `MOSSImageLayoutPrompt` 的 bbox JSON 构造（免开前端画框节点）、`status --backend moss` 就绪检测，以及 `scripts/download_moss_models.py` 权重下载脚本。默认 SFT 检查点，采样 25 steps / CFG 2.5 / `er_sde`，SLG 单层 22，shift 5。
- MOSS-Image 能力测试集：`scripts/run_moss_suite.py` 跑 21 项用例（文字长度梯度、布局密度、风格跨度、组件、无文字基线、局部编辑），`scripts/report_moss_suite.py` 生成 HTML 报告。实测结论写进 `skills/game-ui-comfyui/references/moss-image-prompting.md`：指定文案几乎无长度上限（16 字全对），自由生成的文字必然是伪文字，准确率随文字块数而非单段长度下降。
- 统一 ComfyUI 服务地址解析（CLI、环境变量、项目配置、用户配置）和 Windows 局域网防火墙辅助脚本。
- 主案例「云阙列传」：`examples/guofeng-card-rpg`，含生成第 1 步、六页国风 UI、Atlas 与三引擎 JSON；文档主推入口由月宫列传切换至此。
- 独立技能 `game-ui-product-design`：作为**生成第 1 步**撰写并门禁游戏策划方案、PRD、UI 交互逻辑。
- 生图前门禁文档：`gdd.md`、`prd.md`、`interaction.md`。
- 总控工作流生成链路以 Product Design 为第 1 步，路由到 `game-ui-product-design`。
- 校验脚本要求策划文档存在；已有视觉资产但策划仍为 `draft` 时在 `--strict` 下失败。
- Game UI Studio Windows 主机启动器：管理已有 ComfyUI、本机/局域网监听、Qwen 检查、workflow 安装和客户端安装页。
- 启动器 UI 重构为侧边导航控制中心：概览状态卡、ComfyUI 配置、客户端安装、运行日志和设置页面。
- 跨平台客户端安装器：支持 Codex/Cursor、macOS ARM64/Intel 和 Windows x64。
- 固定版本的 image-master 客户端运行时，包含 Bun、uv、Python 3.11 环境、按需启动 MCP 和安装提示词生成。
- ComfyUI 请求绕过系统 HTTP 代理，改善 Clash 环境下连接局域网主机的稳定性。
- 客户端安装、配置合并、卸载和 Windows 主机测试。
- AI 创作台：WebView2 内嵌 React 工作台，支持项目、资产库、串行生成队列、任务恢复、PNG 上传与下载。
- 本地工作台 API：项目/资产/任务持久化到 `~/.game-ui-studio/workbench/`，接口只监听 `127.0.0.1` 随机端口。
- 图像工具：BiRefNet 一键抠图、本地高质量放大、Qwen 风格重绘和蒙版局部重绘。
- AI 创作台改为独立 WebView2 窗口，消除启动器与 Web 工作台的双侧边栏；支持一键在默认浏览器打开。
- 修复创作台在较矮窗口中生成按钮被内容挤出视口的问题，底部生成操作区现在固定可见。
- 创作台 API 优先使用固定端口 `127.0.0.1:8191`，端口冲突时自动回退随机端口。
- 生成前新增模型选择：自动、FLUX 3 Klein、Qwen-Image 2.1；任务记录会保存实际选择的模型。
- 修复新生成任务完成后强制切换当前预览图的问题；现在只刷新资产库和队列，不打断用户正在查看的图片。
- 在画布工具栏增加第二个「开始生成」入口，避免底部操作区在极端窗口尺寸下难以发现。
- 创作台新增明亮 / 暗色双主题切换并记忆用户选择；移除绿色主视觉，改为蓝银与暖金配色。
- 放大侧边栏、表单、队列、资产卡、工具页和模板页的关键字号，提升可读性。
- WPF 启动器同步切换为中性蓝灰主题，避免与创作台主题冲突。
- 新增 2–4 张结果网格对比、固定种子重生成和批量生成 4 个变体。
- 新增提示词/风格收藏；批量生成时自动递增种子。
- 资产库新增“继续处理”入口，可直接跳转裁切、抠图、放大或局部重绘。
- 图像工具新增按比例区域裁切。
- 局部重绘和裁切支持在图片上按住鼠标左键拖拽框选，数值输入保留用于精确微调。
- 框选坐标改为基于图片实际显示区域计算，避免宽高比留白导致区域偏移。
- 新增「角色设计」任务类型，自动使用单体全身角色立绘约束、默认 3:4，并排除 UI/HUD/面板/文字。
- 参考图上传后会路由到真正支持图片的参考改图工作流；中文提示词自动补充常见英文视觉关键词，提升角色与概念描述的一致性。
- 参考改图新增“大胆重设计”约束：只保留用户明确点名的特征，避免仅把参考图原样重画。
- 局部重绘改为原图 + 灰度蒙版 + Qwen-Image 2.1 Inpaint，只重建选区内像素并羽化回贴；自动提取原图主色、强调色和明暗对比写入提示词，修复白底棚拍感及风格漂移。
- 修复生成模式只改变任务标签、参考图却被文生图工作流忽略的问题；现在根据是否上传参考图自动选择参考改图或参考构图工作流。
- 修复局部重绘替换意图复读原图的问题：替换类编辑 CFG 提高到 2.5（擦除意图保持 1.0），用户指令前置并压缩「保持原样」模板，英文视觉关键词机制（斑马→zebra 等）扩展到局部重绘；真机实验验证 cfg 1.0 选区差异仅 2.8/255、cfg 2.5 可生成完整主体。
- 修复生成式扩图输出白边/黑边的问题：删除会被模型按字面执行的 "white masked border area" 措辞、扩图 CFG 提高到 2.5，扩图底图由整图拉伸填充改为边缘镜像瓦片填充，扩展区不再复现压扁复制带与黑底。

### Fixed

- 修正策划门禁读取 `asset["type"]` 而非真实清单字段 `kind` 的问题；已有视觉资产且策划文档为 `draft` 时现在会失败，除非 `quickstart.md` 记录 `跳过策划门禁: <原因>`。
- PNG 校验改为真实解码，并检查雪碧图 bbox 与 Atlas region 是否越界、尺寸是否一致、区域是否重叠。
- `split_sprite_sheet.py --force` 不再删除输出目录，而是移动到带时间戳的 `.bak-*` 目录，并禁止输出目录或 ZIP 覆盖源雪碧图。
- 随包提供 6 个 FLUX 3 Klein workflow 和 2 个 Qwen-Image 2.1 workflow；缺少 workflow 时 bundle 构建会失败。
- `comfyui_ui.py status --strict` 按 `--backend` 判断，`auto` 只需任一生成后端可用；BiRefNet 状态独立报告。
- 安装 `game-ui-comfyui` 时改为构建完整 bundle，补齐脚本、references、运行时脚本和 workflows。
- 明确 `ReferenceMultiLatent` 是 ComfyUI 0.43.0+ 内置节点，reference/layout 模式不再依赖未说明的自定义节点。
- Windows 主机优先选择 ComfyUI Desktop 的内层 `.venv`（含 torch）而不是外层 `standalone-env`，避免错误环境启动失败。
- 客户端安装提示词改为主界面实时预览，复制按钮直接调用 Win32 剪贴板 API；移除异步重试链和失败弹窗。
- Windows 主机 workflow 安装范围收窄为 Qwen-Image 2.1 的文生图和图像编辑两个工作流。
- 修复局域网防火墙脚本把 `8188,8190` 误解析成单个端口的问题，并回传管理员脚本完整错误日志。
- 客户端分发 token 持久化到用户配置目录；重启主机后旧安装提示词的下载路径不会失效。
- 修复 macOS 客户端把 Bun ZIP 和 uv tar.gz 当作可执行文件复制的问题，并在构建时校验 Windows PE / macOS Mach-O 文件头。
- 客户端默认复用机器已有 Python 3.9+，不再意外下载整套 CPython；自动下载改为显式 `--allow-python-download`。
- ComfyUI 子进程输出改为直接写入日志文件，启动器再读取日志，修复父进程退出后 tqdm 写管道导致的 `OSError 22`。
- 移除 Krea 2 后端、专用模型引用、工作流、文档和测试；保留 FLUX 3 Klein、Qwen-Image 2.1 与 BiRefNet。

## [0.3.1] - 2026-08-05

- 在 Factory v2 商店案例中加入用户提供的组件拆解板、商店页面和完整 UI 系统三张参考图片，并补充来源与版权边界。

## [0.3.0] - 2026-08-05

### Added

- Game UI Factory v2 欧美卡通生存商店完整案例。
- 语义 mapping，将自动切片序号转换为稳定组件名称。
- 组件切图方式与人工审核 9-slice 元数据。
- 确定性 Atlas PNG + JSON 打包脚本。
- Godot、Unity、Cocos JSON handoff 导出脚本。
- `game-ui-asset-pipeline` 技能、设计 Token 和语义命名规范。
- Atlas / export 可选契约、JSON Schema、配置与路线图说明。

### Changed

- 总控流程从六类视觉产物扩展到开发资产交付。
- 严格校验覆盖语义切片、9-slice、Atlas 与引擎 JSON。

## [0.2.1] - 2026-08-04

- 强制雪碧图元素去掉标题、按钮文案、数字标签、水印和文字残影；批准包必须通过 `review.text_free` 人工验收。

## [0.2.0] - 2026-08-04

### Added

- README 中独立的使用场景、30 秒使用方法和文档快速入口。
- UI 风格切换前后视觉对比与完整效果演示。
- Cursor、Python、资源格式和中文文字兼容性说明。
- 隐私、版权、生成图片审查和 GitHub 协作安全指南。
- 契约字段、Schema 版本和已批准资源的迁移指南。
- 支持项目级、个人级、强制更新和预览模式的一键安装脚本。
- 5 个安装脚本自动化测试。
- 将第三方声明替换为同一作者早期技能仓库的项目来源与演进说明。
- 新增 `game-ui-sprite-sheet-splitter`，支持透明或纯色背景雪碧图自动检测、单元素透明 PNG 导出、坐标 manifest 和 ZIP 打包。
- 新增可选 `sprite-contract.yaml`、雪碧图项目校验、完整示例和 4 个拆分测试。

## [0.1.0] - 2026-08-04

首个公开版本。

### Added

- `game-ui-workflow` 总控技能，提供原型视觉、风格切换、页面延展和组件拆解的分步指引与人工门禁。
- UI 规范、UI 延展、单页生成、组件拆解四个独立技能。
- Spec-Kit 风格项目文档和样式、页面、组件、资源四类 YAML 契约。
- 项目初始化、项目校验和技能格式校验脚本。
- PNG 实际尺寸、PNG Alpha 通道和 SVG 尺寸检查。
- 8 个初始化与验证单元测试。
- GitHub Actions 自动运行测试、技能校验和完整示例严格校验。
- “月宫列传”完整项目，以及风格切换、页面延展和组件包拆解操作示例。
- 中文技能调用指南、贡献指南、Issue 模板和 PR 模板。

[0.3.1]: https://github.com/guiguiyan930-source/game-ui-design-workflow/releases/tag/v0.3.1
[0.3.0]: https://github.com/guiguiyan930-source/game-ui-design-workflow/releases/tag/v0.3.0
[0.2.1]: https://github.com/guiguiyan930-source/game-ui-design-workflow/releases/tag/v0.2.1
[0.2.0]: https://github.com/guiguiyan930-source/game-ui-design-workflow/releases/tag/v0.2.0
[0.1.0]: https://github.com/guiguiyan930-source/game-ui-design-workflow/releases/tag/v0.1.0

---
name: game-ui-comfyui
description: Generates game UI pages and reusable game assets through local ComfyUI backends including MOSS-Image, Qwen-Image 2.1 and BiRefNet. Use for game UI prototypes, full screens, buttons, icons, panels, nine-slice assets, transparent cutouts, reference/layout refinement, sprite sheets, component batches, and an end-to-end game UI production workflow tied to GDD, PRD, style contracts, manifests and validation.
---

# Game UI ComfyUI

用本机 ComfyUI 把游戏 UI 从需求和提示词推进到可追踪的页面、组件和交付资产。它是 `game-ui-design-workflow` 的 ComfyUI 执行层，不替代策划与人工验收。

## 路径约定

本文件所在目录记为 `$SKILL_ROOT`。命令在游戏项目根目录执行（Windows 使用 `python`，macOS/Linux 使用 `python3`）。

- ComfyUI 适配器：`$SKILL_ROOT/scripts/comfyui_ui.py`
- 项目初始化运行时：`$SKILL_ROOT/scripts/bootstrap_project.py`
- 原工作流与阶段技能：`$SKILL_ROOT/references/skills/`
- 批量示例：`$SKILL_ROOT/examples/generation-plan.yaml`
- 手工 ComfyUI 工作流：`$SKILL_ROOT/workflows/`（`ui_cutout_birefnet.json`、`qwen21_t2i.json`、`qwen21_image_edit.json`）

## 0.1 跨机器服务地址

`comfyui_ui.py` 解析服务地址顺序：`--host` → `COMFYUI_HOST` → 项目根目录 `comfyui-host.json` → `~/.config/game-ui-comfyui/host.json` → `~/.game-ui-comfyui.json` → `http://127.0.0.1:8188`。

Mac 连接 Windows 时，在游戏项目根目录放 `comfyui-host.json`（如 `{"host": "http://192.168.100.43:8188"}`），测试时注意绕过代理：

```bash
export NO_PROXY=localhost,127.0.0.1,192.168.100.0/24
python3 "$SKILL_ROOT/scripts/comfyui_ui.py" status --backend auto --strict
```

## 0.2 Game UI Studio 托管客户端

如果本目录存在 `CLIENT_RUNTIME.md`，说明通过 Game UI Studio 客户端安装器部署：

- 优先使用 `CLIENT_RUNTIME.md` 记录的 `game-ui-python` 包装器执行 Python 脚本。
- image-master MCP 监听 `127.0.0.1:3000`，不要暴露到局域网。
- 如已注册 `game-ui-studio` MCP，优先用 `studio_*` 工具完成项目、资产、任务、参考图和图像工具操作；调用前先运行 `studio_health`，并用 `studio_wait_job` 等待完成。
- 修改已有图片中的可见文字时，MCP 调用 `studio_run_image_tool` 的 `text-edit`（Qwen-Image 2.1 整图参考编辑）；不要把精确改字交给 `local-edit`。
- 本 skill 的 ComfyUI HTTP 请求自动绕过系统 HTTP 代理，适合代理环境下的局域网连接。

## 0.3 Fastlane 制作模式

完整多页面项目默认采用 Fastlane：1 个基准页 + 其余页面批量处理，通用组件在基准页批准后即可启动。GPU 保持单队列串行，只有提示词、QA、文档和交付脚本并行。

- 4 个门禁：范围与策划 → 视觉基准 → 批量视觉 → 最终交付；禁止并发提交 ComfyUI 任务。
- 无文字底板优先搭配 `runtime/scripts/compose_pages.py` 确定性排版；9-slice 预览用 `nine_slice_preview.py`，预检用 `asset_lint.py`，打包发布用 `release_all.py`。
- 批处理加 `--run-ledger specs/<project-id>/runs/run-ledger.jsonl` 记录耗时、seed、prompt hash 和输出。详见 `references/skills/game-ui-workflow/FASTLANE.md`。

## 0. 生成前检查

```powershell
# auto：Qwen 2.1 或 MOSS-Image 任一就绪即通过
python "$SKILL_ROOT/scripts/comfyui_ui.py" status --backend auto --strict
python "$SKILL_ROOT/scripts/comfyui_ui.py" status --backend moss --strict
python "$SKILL_ROOT/scripts/comfyui_ui.py" status --backend qwen21 --strict
```

必须确认：ComfyUI 0.43.0+ 可访问；实际使用的后端在 `ready_backends`（`moss_ready` / `qwen21_ready`）中；抠图时确认 `birefnet_ready: true`。12GB 显存默认 1MP、batch 1、25 steps（`moss-edit` 30 steps），不要盲目先拉高分辨率。

## 1. 初始化项目

```powershell
python "$SKILL_ROOT/scripts/bootstrap_project.py" --target F:\vscode项目\codex\my-game
cd F:\vscode项目\codex\my-game
python scripts/init_project.py my-game
```

Mac 连接 Windows 时可在 `bootstrap_project.py` 追加 `--host http://192.168.100.43:8188`。完整项目仍从 GDD、PRD、交互逻辑开始；快速原型需在 `quickstart.md` 记录跳过原因且不得将探索稿标记为已批准。

## 2. 双引擎路由与生成模式

| 目标 | 模式 / 命令 | 默认后端 | 说明 |
|---|---|---|---|
| 整屏 UI 视觉稿 | `page` | MOSS-Image | 默认 16:9，无文字防空框后缀；支持 `--allow-text` |
| UI 套件一键生成 | `ui-kit`（Studio / MCP） | MOSS-Layout + BiRefNet | 4 种布局预设（`core`/`hud`/`shop`/`icons`），支持参考图锁定配色、单件 `kit-refine` / `kit-reroll`、`kit-states` 四态派生与 9-Slice 打包 `kit.zip` |
| 单按钮/图标/道具 | `component` | MOSS-Image | 默认 1:1，纯洋红背景，单组件居中 |
| 九宫格弹窗底板 | `panel` | MOSS-Image | 默认 1:1，纯洋红背景，均匀边框、无内框 |
| 角色设计 / 文本生图 | `qwen21`（Studio `character`） | Qwen 2.1 | 非 UI 请传 `--raw-prompt` 或 `--intent none` |
| 用参考图控制构图 | `reference` | Qwen 2.1 Edit | 保留参考构图并去空框（加 `--backend moss` 切 MOSS） |
| 布局精修 | `layout` | Qwen 2.1 Edit | 保持灰模分区结构，替换完整 UI 美术 |
| 多图/通用参考编辑 | `qwen21-edit` | Qwen 2.1 Edit | 匹配第一张参考图尺寸，不附加 UI 后缀 |
| MOSS 原生框控排版 | `moss-layout` | MOSS-Image | 提示词为 0–1000 归一化 bbox JSON |
| MOSS 参考改图 | `moss-edit` | MOSS-Image Edit | 30 steps / CFG 4，适合带文字参考编辑 |
| 透明背景抠图 | `cutout` | BiRefNet | 输出 RGBA PNG |

**意图与模型解耦**：`--intent {page,component,panel,reference,layout,none}` 与 `--raw-prompt` 对 **MOSS-Image 和 Qwen 2.1 全后端通用**。例如用 Qwen 2.1 画单组件时传 `qwen21 --intent component`，画非 UI 角色/场景时务必传 `--raw-prompt`（或 MCP 选 `character` / `qwen21`），彻底避免画面冒出空白 UI 框。

不要把整屏 UI 截图直接当作组件拆解源；正式交付应按“背景、面板、按钮、图标、角色、装饰”分别生成后再拼装。

## 3. 页面生成

先把页面说明和最终提示词写入 `prompts/pages/<screen-id>.md`（含 `## 图像生成提示词` 与 `## 反向限制`）。**重要**：写无文字 UI 提示词时，不要写“留出文字位置 / 空白标签框（blank labels / empty tooltip boxes）”，应描述完整材质表面、图标与装饰层级，避免模型在画面里画出空白弹窗框。

```powershell
python "$SKILL_ROOT/scripts/comfyui_ui.py" page `
  --prompt-file prompts/pages/home.md `
  --output assets/pages/home-v1.png `
  --aspect 16:9 `
  --steps 25 `
  --seed 42
```

竖屏使用 `--aspect 9:16`（自动对齐 16 的倍数如 768×1360）。生成后核对主操作、层级、比例、安全区与是否出现乱码/多余空白占位框，再更新 `asset-manifest.yaml`。

## 4. 组件、图标与九宫格面板

一个组件只生成一张图，提示词明确用途、状态、材质、光向、描边、纯洋红背景、居中留白与无文字。按钮四态应固定 seed 与材质描述分别生成，不要拼图。

```powershell
python "$SKILL_ROOT/scripts/comfyui_ui.py" component `
  --prompt "single ornate primary game button base, antique gold frame, carved dark navy surface, isolated on pure magenta background, front-facing orthographic, no text" `
  --output assets/components/primary-button-normal.png `
  --aspect 1:1 `
  --seed 42

python "$SKILL_ROOT/scripts/comfyui_ui.py" panel `
  --prompt "single square nine-slice game UI panel, dark navy stone interior, symmetric antique gold border, uniform border thickness, clean seamless surface, isolated on pure magenta" `
  --output assets/components/nine-slice-panel.png `
  --aspect 1:1 `
  --seed 42
```

九宫格面板生成后先抠图，再用 image-master `nine_slice` 与 `nine_slice_preview.py` 人工预览拉伸效果；透明或渐变边框需显式指定 margins。

## 5. 透明 PNG 抠图

```powershell
python "$SKILL_ROOT/scripts/comfyui_ui.py" cutout `
  --image assets/components/primary-button-normal.png `
  --output assets/components/primary-button-normal-transparent.png
```

检查输出是否为 RGBA、Alpha 是否同时含 0 和 255、有无洋红残留或边缘截断；配合 image-master `trim` 和 `asset_lint.py` 做技术预检。复杂完整页面不要直接抠图。

## 6. 参考图、Qwen 2.1 与 MOSS-Image

### 参考构图与布局

```powershell
python "$SKILL_ROOT/scripts/comfyui_ui.py" reference `
  --image refs/style-reference.png `
  --prompt "refine this composition into a polished dark fantasy game UI, aged brass and navy stone, finished surfaces and icon-driven controls" `
  --output assets/pages/home-style-v1.png `
  --aspect 16:9
```

强布局参考图必须是**无文字灰模/块面图**，否则参考图里的文字会被保留。

### Qwen-Image 2.1（角色 / 场景 / 多图编辑）

```powershell
python "$SKILL_ROOT/scripts/comfyui_ui.py" qwen21 `
  --raw-prompt `
  --prompt "A stylized fantasy ranger character portrait, clean neutral background, no UI" `
  --output assets/characters/ranger-v1.png `
  --aspect 3:4 `
  --steps 25

python "$SKILL_ROOT/scripts/comfyui_ui.py" qwen21-edit `
  --image refs/home-wireframe.png `
  --image refs/style-reference.png `
  --intent layout `
  --prompt "Preserve the first image's layout and apply the second image's material language. Remove all readable text." `
  --output assets/pages/home-restyled-v1.png
```

12GB 默认 `--cache-device cpu --cache-dtype int8 --steps 25 --cfg 1.0 --resolution 1024`。`qwen21-edit` 输出匹配第一张参考图（缩放到约 1MP）。

### MOSS-Image（文字渲染与原生框控排版）

MOSS-Image 默认用 SFT 权重（`moss_image_sft_int8_convrot`），支持在 UI 中精确渲染用引号写明的文案：

```powershell
# 默认无文字防空框底板
python "$SKILL_ROOT/scripts/comfyui_ui.py" page `
  --prompt "Dark fantasy inventory screen, wood and antique gold, item grid with character paper doll" `
  --output assets/pages/inventory-moss-v1.png

# 开启渲染真实文字（Studio UI / MCP 对应 allowText=true）
python "$SKILL_ROOT/scripts/comfyui_ui.py" page `
  --prompt '背包界面，顶部标题栏写着"背包"，其余区域不要出现其他文字' `
  --output assets/pages/inventory-text-v1.png `
  --allow-text
```

原生框控 `moss-layout` 使用 0–1000 归一化 `[y0,x0,y1,x1]` JSON（详见 `references/moss-image-prompting.md`）；`moss-edit` 默认 30 steps / CFG 4 / `euler` / `normal`。

**MOSS 文字三条硬规则**：① 要出现的文字必须用引号原样写出；② 显式禁止多余文字；③ 每次控制在 2–3 段短文本以内。

## 7. 批量生成与确定性工具

```powershell
python "$SKILL_ROOT/scripts/comfyui_ui.py" batch `
  specs/my-game/generation-plan.yaml `
  --continue-on-error `
  --run-ledger specs/my-game/runs/run-ledger.jsonl
```

批量必须串行执行，避免 12GB 显存 OOM。`runtime/scripts/` 提供 `compose_pages.py`、`nine_slice_preview.py`、`asset_lint.py`、`release_all.py` 完成排版、拉伸检查与交付打包。多元素同族雪碧图板需保留纯洋红背景与充足间距，用 `sprite_splitter` 切出并调用 `build_sprite_atlas.py` / `export_engine_manifest.py` / `validate_project.py --strict`（只生成 JSON handoff，不生成原生引擎工程文件）。

## 8. 常见问题与完成定义

- **画面出现多余空白 UI 框**：检查是否误用了旧提示词（如“留出文字位置”/ `blank labels` / `empty tooltip boxes`），以及非 UI 任务是否漏传 `--raw-prompt`（Studio 选 `角色设计` 或 `文本生图` 会自动传）。
- **组件边缘有洋红残留**：先 BiRefNet 抠图，再用 `trim` 与 `asset_lint.py` 检查；仍有残留重新生成纯洋红底。
- **组件被裁断**：提示词加大 padding，减少主体占比。
- **完成定义**：`status` 检查通过（MOSS / Qwen 2.1 就绪，抠图时 `birefnet_ready: true`）；实体 PNG、manifest 与契约一致；非背景组件透明且 9-slice 已预览；`validate_project.py --strict` 无错误；已批准资源有用户确认。

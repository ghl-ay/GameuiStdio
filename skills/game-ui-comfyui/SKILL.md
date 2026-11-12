---
name: game-ui-comfyui
description: Generates game UI pages and reusable game assets through local ComfyUI backends including FLUX 3 Klein, Qwen-Image 2.1, MOSS-Image and BiRefNet. Use for game UI prototypes, full screens, buttons, icons, panels, nine-slice assets, transparent cutouts, reference/layout refinement, sprite sheets, component batches, and an end-to-end game UI production workflow tied to GDD, PRD, style contracts, manifests and validation.
---

# Game UI ComfyUI

用本机 ComfyUI 把游戏 UI 从需求和提示词推进到可追踪的页面、组件和交付资产。它是 `game-ui-design-workflow` 的 ComfyUI 执行层，不替代策划与人工验收。

## 路径约定

本文件所在目录记为 `$SKILL_ROOT`。命令在游戏项目根目录执行。

- ComfyUI 适配器：`$SKILL_ROOT/scripts/comfyui_ui.py`
- 项目初始化运行时：`$SKILL_ROOT/scripts/bootstrap_project.py`
- 原工作流与阶段技能：`$SKILL_ROOT/references/skills/`
- 批量示例：`$SKILL_ROOT/examples/generation-plan.yaml`
- 手工 ComfyUI 工作流（如果随包提供）：`$SKILL_ROOT/workflows/`

Windows 使用 `python`；macOS/Linux 使用 `python3`。

## 0.1 跨机器服务地址

`comfyui_ui.py` 解析服务地址的顺序：

1. `--host`
2. `COMFYUI_HOST`
3. 项目根目录 `comfyui-host.json`
4. `~/.config/game-ui-comfyui/host.json`
5. `~/.game-ui-comfyui.json`
6. `http://127.0.0.1:8188`

Mac 连接 Windows 时，在游戏项目根目录放：

```json
{
  "host": "http://192.168.100.43:8188"
}
```

文件名为 `comfyui-host.json`。设置后，所有命令自动读取，不必每次传 `--host`。

macOS 测试：

```bash
export NO_PROXY=localhost,127.0.0.1,192.168.100.0/24
python3 "$SKILL_ROOT/scripts/comfyui_ui.py" status --backend auto --strict
```

## 0.2 Game UI Studio 托管客户端

如果本目录存在 `CLIENT_RUNTIME.md`，说明当前机器通过 Game UI Studio 客户端安装器部署：

- 优先使用该文件记录的 `game-ui-python` 包装器执行 Python 脚本。
- image-master MCP 已按需启动本地 `127.0.0.1:3000`，不要把它暴露到局域网。
- 如已注册 `game-ui-studio` MCP，优先用 `studio_*` 工具完成项目、资产、任务、参考图和图像工具操作；`comfyui_ui.py` 继续用于需要精确控制工作流参数的底层任务。
- 修改已有图片中的可见文字时，MCP 调用 `studio_run_image_tool` 的 `text-edit`（Qwen-Image 2.1 整图参考编辑）；不要把精确改字交给 `local-edit`。
- Host API 只监听 `127.0.0.1`；调用前先运行 `studio_health`，并用 `studio_wait_job` 等待异步任务结束。
- ComfyUI 地址从 `~/.config/game-ui-comfyui/host.json` 读取。
- 本 skill 的 ComfyUI HTTP 请求会绕过系统 HTTP 代理，适合 Clash 等代理环境下的局域网连接。

## 0.3 Fastlane 制作模式

完整多页面项目默认采用 Fastlane：1 个基准页 + 其余页面批量处理，通用组件在基准页批准后即可启动。GPU 仍保持单队列串行，只有提示词、QA、文档和交付脚本并行。

- 4 个门禁：范围与策划 → 视觉基准 → 批量视觉 → 最终交付。
- 不允许并发提交 ComfyUI 任务。
- 文字使用无文字底板 + `runtime/scripts/compose_pages.py` 确定性排版。
- 9-slice 使用 `runtime/scripts/nine_slice_preview.py` 生成多尺寸预览。
- 组件技术预检使用 `runtime/scripts/asset_lint.py`。
- 确定性交付使用 `runtime/scripts/release_all.py`。
- 批处理使用 `--run-ledger specs/<project-id>/runs/run-ledger.jsonl` 记录耗时、seed、prompt hash 和输出。
完整流程与角色拓扑见 `references/skills/game-ui-workflow/FASTLANE.md`。

## 0. 生成前检查

```powershell
# auto：任一生成后端可用即通过
python "$SKILL_ROOT/scripts/comfyui_ui.py" status --backend auto --strict

# 或只检查本次实际使用的后端
python "$SKILL_ROOT/scripts/comfyui_ui.py" status --backend flux3 --strict
python "$SKILL_ROOT/scripts/comfyui_ui.py" status --backend qwen21 --strict
python "$SKILL_ROOT/scripts/comfyui_ui.py" status --backend moss --strict
```

必须确认：

- ComfyUI 可访问，默认 `http://127.0.0.1:8188`
- ComfyUI 0.43.0+；`reference` / `layout` 需要内置 `ReferenceMultiLatent`，它不是自定义节点
- 本次使用的后端在 `ready_backends` 中，或对应 `flux3_ready` / `qwen21_ready` / `moss_ready` 为 true
- 抠图时额外确认 `birefnet_ready: true`；它不影响生成后端的 readiness
- 使用参考图或布局灰模时，`ReferenceMultiLatent` 不能在 `missing_nodes` 中

12GB 显存默认使用 1MP、batch 1。FLUX 用 16 steps、CFG 1；Qwen-Image 2.1 用 25 steps、CFG 1。不要为了“更精细”先盲目提高步数或分辨率。

## 1. 初始化项目

新项目先把运行时复制到游戏项目：

```powershell
python "$SKILL_ROOT/scripts/bootstrap_project.py" --target F:\vscode项目\codex\my-game
cd F:\vscode项目\codex\my-game
python scripts/init_project.py my-game
```

Mac 连接 Windows 时，在初始化时直接写入服务地址：

```bash
python3 "$SKILL_ROOT/scripts/bootstrap_project.py" \
  --target ~/my-game \
  --host http://192.168.100.43:8188
cd ~/my-game
python3 scripts/init_project.py my-game
```

复制后的 `scripts/`、`templates/`、`schemas/`、`config/` 属于当前游戏项目，后续原工作流文档里的 `python scripts/...` 命令可以直接执行。

然后按需读取并遵循：

- `references/skills/game-ui-workflow/SKILL.md`
- `references/skills/game-ui-product-design/SKILL.md`
- `references/skills/game-ui-specification/SKILL.md`
- `references/skills/game-ui-extension/SKILL.md`
- `references/skills/game-ui-page-generator/SKILL.md`
- `references/skills/game-ui-component-breakdown/SKILL.md`
- `references/skills/game-ui-sprite-sheet-splitter/SKILL.md`
- `references/skills/game-ui-asset-pipeline/SKILL.md`

完整项目仍从 GDD、PRD、交互逻辑开始；用户明确要求快速原型时，可以跳过策划门禁，但必须在 `quickstart.md` 记录跳过原因，且不得把探索稿标记为已批准。

## 2. 选择生成模式

| 目标 | 模式 | 默认输出 |
|---|---|---|
| 整屏 UI 视觉稿 | `page` | 16:9，1MP |
| 单按钮、图标、卡片、角色、道具 | `component` | 1:1，纯洋红背景 |
| 九宫格面板、弹窗底板 | `panel` | 1:1，纯洋红背景 |
| 用参考图控制构图 | `reference` | 16:9，参考潜变量 |
| 严格保留灰模布局 | `layout` | 16:9，denoise 0.55 |
| Qwen 2.1 文生图 | `qwen21` | 16:9，25 steps，CFG 1 |
| Qwen 2.1 参考图编辑 | `qwen21-edit` | 匹配第一张参考图，支持多图 |
| MOSS 文生图 | `moss` | 16:9，25 steps，CFG 2.5，`er_sde` |
| MOSS 原生布局 | `moss-layout` | 同上，提示词为 bbox JSON |
| MOSS 参考图编辑 | `moss-edit` | 30 steps，CFG 4，编辑 LoRA |
| 透明背景抠图 | `cutout` | BiRefNet RGBA PNG |

不要把整屏 UI 截图直接当作组件拆解源。正式交付应按“背景、面板、按钮、图标、角色、装饰”分别生成，再在引擎或设计工具里拼装。

## 3. 页面生成

先把页面说明和最终提示词写入 `prompts/pages/<screen-id>.md`，并包含：

```markdown
## 图像生成提示词
<英文或中文完整提示词>

## 反向限制
no readable text, no letters, no numbers, no logos, no watermarks
```

执行：

```powershell
python "$SKILL_ROOT/scripts/comfyui_ui.py" page `
  --prompt-file prompts/pages/home.md `
  --output assets/pages/home-v1.png `
  --aspect 16:9 `
  --steps 16 `
  --seed 42
```

竖屏项目使用 `--aspect 9:16`。模型内部尺寸会对齐到 16 的倍数，例如 768×1360；不要把 1080×1920 直接当作模型生成尺寸，后续再做精确尺寸重采样或裁切。

页面生成后：

1. 检查主操作、信息层级、比例和安全区。
2. 检查是否出现乱码或伪文字；出现时不得批准。
3. 更新 `asset-manifest.yaml`，记录真实路径、尺寸、seed、步骤和来源。
4. 等用户确认后才能把页面标记为 `approved: true`。

## 4. 组件与图标生成

一个组件只生成一张图。提示词必须明确：

- 单个游戏 UI 组件
- 用途、类别、目标状态
- 材质、光向、描边、圆角
- 无文字、无编号、无 Logo
- 纯洋红背景
- 完整轮廓、居中、足够留白

执行：

```powershell
python "$SKILL_ROOT/scripts/comfyui_ui.py" component `
  --prompt "single ornate primary game button base, antique gold frame, deep navy inset, blank center, isolated on pure magenta background, front-facing orthographic, no text" `
  --output assets/components/primary-button-normal.png `
  --aspect 1:1 `
  --steps 16 `
  --seed 42
```

按钮四态要分别生成，不要在一张图里拼四个状态。需要保持一致轮廓时，固定 seed、材质描述和尺寸，只改变状态关键词。

## 5. 九宫格面板

```powershell
python "$SKILL_ROOT/scripts/comfyui_ui.py" panel `
  --prompt "single square nine-slice game UI panel, dark navy center, symmetric antique gold border, uniform border thickness, blank center, isolated on pure magenta" `
  --output assets/components/nine-slice-panel.png `
  --aspect 1:1 `
  --steps 16 `
  --seed 42
```

生成后先抠图，再使用 image-master MCP 的 `nine_slice` 识别或指定边框。9-slice margins 必须人工预览，不能由模型自动声称正确。

自动识别失败时显式指定 margins，例如 `left/right/top/bottom = 40`，再根据实际边框调整。透明边缘和渐变边框会导致自动检测把整张图判成边框。

## 6. 透明 PNG 抠图

```powershell
python "$SKILL_ROOT/scripts/comfyui_ui.py" cutout `
  --image assets/components/primary-button-normal.png `
  --output assets/components/primary-button-normal-transparent.png
```

检查：

- 输出是否为 RGBA
- Alpha 是否同时包含 0 和 255
- 是否有白边、洋红残留、脏点
- 轮廓是否完整

如果 image-master 可用，继续使用其 `trim` 裁透明边、`asset_lint` 检查尺寸和透明通道。复杂完整页面不要直接抠图。

## 7. 参考图与布局约束

参考图模式用于风格构图参考：

```powershell
python "$SKILL_ROOT/scripts/comfyui_ui.py" reference `
  --image refs/style-reference.png `
  --prompt "refine this composition into a polished dark fantasy game UI, aged brass and navy stone, blank labels" `
  --output assets/pages/home-style-v1.png `
  --aspect 16:9
```

严格布局模式用于 Figma/HTML/手绘灰模：

```powershell
python "$SKILL_ROOT/scripts/comfyui_ui.py" layout `
  --image refs/home-wireframe.png `
  --prompt "preserve all panel zones, grid slots, spacing and primary action placement, replace with polished hand-painted fantasy game UI" `
  --output assets/pages/home-layout-v1.png `
  --aspect 16:9 `
  --denoise 0.55
```

强布局参考图必须是**无文字灰模/块面图**。如果参考图含文字，低 denoise 会把文字一起保留，不能验收。

## 7.1 Qwen-Image 2.1

Qwen-Image 2.1 用于中文、局部编辑、多参考图和 UI 结构保持。它比 FLUX 3 Klein 更适合“改这一块”，但速度更慢，显存/内存压力更高。

文生图：

```powershell
python "$SKILL_ROOT/scripts/comfyui_ui.py" qwen21 `
  --prompt "A polished Chinese fantasy game shop UI, dark navy and antique gold, blank labels, icon-only controls" `
  --output assets/pages/shop-qwen-v1.png `
  --aspect 16:9 `
  --steps 25 `
  --seed 42
```

单图或多图编辑：

```powershell
python "$SKILL_ROOT/scripts/comfyui_ui.py" qwen21-edit `
  --image refs/home-wireframe.png `
  --image refs/style-reference.png `
  --prompt "Preserve the first image's layout and apply the second image's material and color language. Remove all readable text and leave blank label plates." `
  --output assets/pages/home-restyled-v1.png `
  --steps 25 `
  --seed 42
```

12GB 默认参数：

- `--cache-device cpu`
- `--cache-dtype int8`
- `--steps 25`
- `--cfg 1.0`
- `--resolution 1024`
- 多图按顺序对应 `<image1>`、`<image2>` 等引用

`qwen21-edit` 输出尺寸匹配第一张参考图，并缩放到约 1MP。参考图里的文字可能被保留；正式 UI 应使用无文字灰模或明确要求移除文字。

## 7.2 MOSS-Image

MOSS-Image 是 5B DiT + Qwen3.5-9B 文本编码器 + FLUX.2 small VAE。它的核心优势是**文字渲染**和**原生布局控制**，适合高保真整屏视觉稿和带真实文案的 UI 稿。

默认用 **SFT** 权重（`moss_image_sft_int8_convrot`）。Base 没有后训练和 CFG 蒸馏，文字分组和排版明显更弱，只在挂社区 LoRA 时才用。

权重安装（约 12.4GB）：

```powershell
python scripts/download_moss_models.py --models-dir "F:/Comfy-Desktop/ComfyUI-Installs/ComfyUI/ComfyUI/models"
```

需要四个文件：`diffusion_models/moss_image_sft_int8_convrot.safetensors`、`text_encoders/qwen3.5_9b_w4a8_gptq.safetensors`、`vae/flux2-vae_small.safetensors`、`loras/moss_image_edit_lora_rank_64_bf16.safetensors`。ComfyUI 0.43.0 自带 `moss_image` 节点和 `moss_image` CLIP 类型，不需要装插件。

文生图（默认无文字，与现有资产管线一致）：

```powershell
python "$SKILL_ROOT/scripts/comfyui_ui.py" moss `
  --prompt "Dark fantasy inventory screen, wood and antique gold, item grid with character paper doll" `
  --output assets/pages/inventory-moss-v1.png `
  --aspect 16:9 `
  --seed 42
```

要真实文案时加 `--allow-text`：

```powershell
python "$SKILL_ROOT/scripts/comfyui_ui.py" moss `
  --prompt "背包界面，标题 INVENTORY，右上角显示 12/24 格已用" `
  --output assets/pages/inventory-text-v1.png `
  --allow-text
```

原生布局控制：用 0-1000 归一化坐标的 `[y0,x0,y1,x1]` 写元素，适配器会转成 MOSS 要求的中心相对像素坐标。

```powershell
python "$SKILL_ROOT/scripts/comfyui_ui.py" moss-layout `
  --prompt "Dark fantasy inventory screen" `
  --layout-file specs/inventory-layout.json `
  --output assets/pages/inventory-layout-v1.png `
  --width 1360 --height 768
```

`specs/inventory-layout.json`：

```json
[
  {"type": "text", "text": "INVENTORY", "desc": "top title bar, serif capitals", "bbox": [40, 60, 120, 940]},
  {"type": "obj", "desc": "six-column item grid", "bbox": [180, 80, 760, 920]},
  {"type": "obj", "desc": "right character paper doll panel", "bbox": [180, 700, 780, 940]}
]
```

参考图编辑：

```powershell
python "$SKILL_ROOT/scripts/comfyui_ui.py" moss-edit `
  --image refs/inventory-wireframe.png `
  --image refs/style-reference.png `
  --prompt "Keep the wireframe layout and apply the style reference's material language. Render the labels in the reference in place." `
  --output assets/pages/inventory-restyle-v1.png
```

`--raw-prompt` 会原样发送提示词，不加「无文字 UI」后缀，适合写实图或非 UI 场景；`--allow-text` 与它互斥使用。

MOSS 默认参数（12GB 显卡可用）：

- `--steps 25`、`--cfg 2.5`、`--sampler er_sde`、`--scheduler simple`（官方管线用 50 steps / CFG 3，更慢）
- `--skip-layer 22`（官方负向分支跳层；24/26 对动漫风格的细节保留更好）
- `--shift 5.0`
- 推荐负向提示词已内置：`nsfw, worst quality, bad anatomy, watermark, jpeg artifact`
- `moss-edit` 单独用 30 steps / CFG 4 / `euler` / `normal`，`--edit-format` 默认 `Moss-Image-Edit`
- 分辨率必须是 16 的倍数，推荐 1M / 1.5M / 2M 像素

### 文字规则（写提示词前必读）

MOSS 只复述你写明的字符串，没写明的文字位会自己编成伪文字。三条硬规则：

1. **要出现的文字用引号原样列出**，紧跟在它所在位置的描述后面；单段写多长都行（实测 16 个汉字全对）。
2. **不需要的文字必须显式禁止**：`No other text anywhere. Do not add any additional labels, captions, item names, numbers, watermarks or signatures.`
3. **文字块控制在 2–3 段**。准确率随段落数下降而非单段长度——实测三行英文里第三行出现了 `IBODY`（多一个字母）。

完整模板、`moss-layout` 的 `text` 字段用法、`moss-edit` 的改图指令写法，见 `references/moss-image-prompting.md`。实测数据在项目 `output/moss-suite/report.html`。

## 8. 批量生成

把整批资产写入 `specs/<project-id>/generation-plan.yaml`：

```yaml
version: 1
defaults:
  steps: 16
  seed: 42
  megapixels: 1.0
assets:
  - name: home-page
    mode: page
    prompt_file: prompts/pages/home.md
    output: assets/pages/home-v1.png
    aspect: "16:9"
  - name: primary-button
    mode: component
    prompt: "single primary game UI button base, blank center, isolated on pure magenta"
    output: assets/components/primary-button-normal.png
    aspect: "1:1"
  - name: primary-button-cutout
    mode: cutout
    image: assets/components/primary-button-normal.png
    output: assets/components/primary-button-normal-transparent.png
```

执行：

```powershell
python "$SKILL_ROOT/scripts/comfyui_ui.py" batch `
  specs/my-game/generation-plan.yaml `
  --continue-on-error `
  --run-ledger specs/my-game/runs/run-ledger.jsonl
```

批量必须串行执行；不要并发提交多个 ComfyUI 任务，12GB 显存容易 OOM。`--run-ledger` 会为每项追加资产名、模式、耗时、seed、steps、prompt hash、输出路径和失败原因，便于恢复与缓存。

## 8.1 确定性快速工具

`runtime/scripts/` 提供四个 Fastlane 工具：`compose_pages.py`（无文字底板 + 文本排版 + 预览）、`nine_slice_preview.py`（多尺寸 9-slice 预览）、`asset_lint.py`（透明/洋红/触边/边距预检）、`release_all.py`（导出→雪碧图→Atlas→引擎 JSON→ZIP→严格校验）。示例命令见 `references/skills/game-ui-workflow/FASTLANE.md`。

## 9. 雪碧图与交付

需要一次生成多个组件时，可用 `component` 模式生成规范组件板：

- 所有元素互不接触，间距充足
- 纯洋红或透明背景
- 无文字、无编号、无网格线
- 阴影和发光不跨元素

然后使用 image-master `sprite_splitter`：

- 规则网格优先 `mode=grid`
- 元素间距不规则时用 `mode=transparent`
- 切完检查裁断、粘连和背景残留

需要 Atlas 和引擎 JSON 时，继续使用项目内的：

```powershell
python scripts/build_sprite_atlas.py specs/my-game --force
python scripts/export_engine_manifest.py specs/my-game --force
python scripts/validate_project.py specs/my-game --strict
```

这些只生成 JSON handoff，不生成原生 Godot、Unity 或 Cocos 工程文件。

## 10. 验收与状态

图片生成成功后，必须把真实信息回写项目：

- `asset-manifest.yaml`：页面、组件、雪碧图、包的路径和状态
- `component-contract.yaml`：组件 ID、状态、尺寸、是否透明、slice 类型
- `sprite-contract.yaml`：源雪碧图、切片坐标、语义名称、ZIP
- `atlas-contract.yaml` / `export-contract.yaml`：Atlas、9-slice 和引擎 handoff

没有用户确认或明确验收规则时：

- 不设置 `approved: true`
- 不覆盖已批准资源
- 不把 `pending-generation` 伪造成图片
- 不把 JSON handoff 说成原生引擎工程

## 11. 常见问题

### 页面出现乱码或伪文字

重新生成无文字底板，或只保留图标和空白标签区；正式中文文案后期排版。

### 组件边缘有洋红残留

先用 BiRefNet 抠图，再用 image-master `trim` 和 `asset_lint`；仍有残留时重新生成更干净的纯色背景。

### 组件被裁断或阴影丢失

增加提示词中的 generous padding，减少主体占比；不要用 `crop=center` 处理组件。

### 布局模式保留了大量原图文字

参考图本身含文字。换成无文字灰模，或把 denoise 提高到 0.65–0.75 并接受布局漂移。

### VRAM 不足

保持 1MP、batch 1、16 steps；先降低分辨率做构图验证，再生成最终版本。不要同时跑多个任务。

## 12. 完成定义

- ComfyUI 状态检查通过，实际使用的生成后端为 ready；抠图时 `birefnet_ready` 为 true
- 页面和组件有实际 PNG，或明确为 `pending-generation`
- 使用 Qwen 2.1 时记录了 cache device/dtype、steps、seed 和参考图顺序
- 组件为独立文件，非背景组件透明或已抠图
- 9-slice margins 人工确认
- 雪碧图切片、Atlas 和引擎 JSON 可追踪
- `validate_project.py --strict` 通过
- 所有已批准资源有用户确认或明确验收记录
- 中文文字、版权、模型许可和原生工程边界已记录

# Game UI ComfyUI

这是 `game-ui-design-workflow` 的 Codex / ComfyUI 接入包。它把原来的“图片工具可用时”替换成真实的本机 ComfyUI API 调用，并保留原工作流的策划、契约、切图、Atlas 和校验能力。

## 前置

- ComfyUI 运行在 `http://127.0.0.1:8188`
- ComfyUI 0.43.0+；`reference` / `layout` 依赖内置节点 `ReferenceMultiLatent`，不是自定义节点
- 至少一个生成后端已安装：FLUX 3 Klein 或 Qwen-Image 2.1
- 抠图时安装 BiRefNet `General.safetensors`
- 使用 Qwen-Image 2.1 时安装 INT8 主模型、Qwen3-VL 8B 文本编码器和 Qwen 2.1 VAE
- 使用 MOSS-Image 时安装 SFT INT8 主模型、Qwen3.5 9B 文本编码器、FLUX.2 small VAE；编辑模式另需 MOSS-Image 编辑 LoRA
- Python 3.9+
- `pip install -r requirements.txt`

## 快速检查

```powershell
python scripts/comfyui_ui.py status --backend auto --strict

# 只检查实际使用的生成后端
python scripts/comfyui_ui.py status --backend flux3 --strict
python scripts/comfyui_ui.py status --backend qwen21 --strict
python scripts/comfyui_ui.py status --backend moss --strict
```

MOSS-Image 默认用 SFT 检查点：Base 没有后训练，文字分组和排版明显更弱，只适合挂社区 LoRA。

`auto` 只要任一生成后端可用即通过；BiRefNet 在 `birefnet_ready` 中单独报告，不影响生成后端的 readiness。`reference` / `layout` 还要求 `ReferenceMultiLatent` 存在，旧版 ComfyUI 需升级。

## 服务地址配置

`comfyui_ui.py` 按以下顺序解析 ComfyUI 地址：

1. `--host`
2. `COMFYUI_HOST`
3. 项目根目录 `comfyui-host.json`
4. `~/.config/game-ui-comfyui/host.json`
5. `~/.game-ui-comfyui.json`
6. `http://127.0.0.1:8188`

Mac / 局域网示例：

```json
{
  "host": "http://192.168.100.43:8188"
}
```

把该文件放在游戏项目根目录，后续命令不需要重复传 `--host`。

### macOS 安装

```bash
git clone https://github.com/ghl-ay/game-ui-agent-studio.git
cd game-ui-agent-studio
python3 integrations/comfyui/build_bundle.py   --output ~/.agents/skills/game-ui-comfyui
python3 -m pip install -r ~/.agents/skills/game-ui-comfyui/requirements.txt
```

```bash
export NO_PROXY=localhost,127.0.0.1,192.168.100.0/24
python3 ~/.agents/skills/game-ui-comfyui/scripts/comfyui_ui.py status --backend auto --strict
```

Windows 端需要改为 `--listen 0.0.0.0 --port 8188`，并只对可信局域网放行防火墙。辅助脚本：

```powershell
.\integrations\comfyui\setup_windows_lan.ps1 `
  -InterfaceAlias "以太网 2" `
  -RemoteAddress 192.168.100.0/24 `
  -SetPrivate
```

脚本需要在管理员 PowerShell 中运行，不会自动启动 ComfyUI。

## 初始化游戏项目

```powershell
python scripts/bootstrap_project.py --target F:\vscode项目\codex\my-game
cd F:\vscode项目\codex\my-game
python scripts/init_project.py my-game
```

## Qwen-Image 2.1

```powershell
python scripts\comfyui_ui.py qwen21 `
  --prompt "A polished Chinese fantasy game shop UI, dark navy and antique gold, blank labels" `
  --output assets\pages\shop-qwen-v1.png `
  --aspect 16:9 `
  --steps 25
```

参考图编辑：

```powershell
python scripts\comfyui_ui.py qwen21-edit `
  --image refs\home-wireframe.png `
  --image refs\style-reference.png `
  --prompt "Preserve the first image's layout, apply the second image's materials, remove all readable text" `
  --output assets\pages\home-restyled-v1.png
```

12GB 使用 `--cache-device cpu --cache-dtype int8`。`qwen21-edit` 输出尺寸匹配第一张参考图，并缩放到约 1MP。

## 生成

```powershell
python <bundle>\scripts\comfyui_ui.py page `
  --prompt-file prompts\pages\home.md `
  --output assets\pages\home-v1.png `
  --aspect 16:9

python <bundle>\scripts\comfyui_ui.py component `
  --prompt "single ornate game UI button, blank center, isolated on pure magenta" `
  --output assets\components\button-normal.png `
  --aspect 1:1

python <bundle>\scripts\comfyui_ui.py cutout `
  --image assets\components\button-normal.png `
  --output assets\components\button-normal-transparent.png
```

## 批量

```powershell
python <bundle>\scripts\comfyui_ui.py batch `
  examples\generation-plan.yaml `
  --continue-on-error
```

## 推荐顺序

```text
GDD/PRD/交互
→ 风格契约
→ 页面参考/整屏视觉
→ 独立组件
→ BiRefNet 透明 PNG
→ image-master trim/nine_slice
→ sprite splitter / Atlas
→ validate_project.py
```

## 注意

- Bundle 自带 8 个可导入 ComfyUI 的 workflow：6 个 FLUX 3 工作流和 2 个 Qwen-Image 2.1 工作流。
- 页面图是视觉稿，不是可直接交付的最终 UI 工程。
- `reference` / `layout` 依赖 ComfyUI 0.43.0+ 的内置 `ReferenceMultiLatent`；节点缺失时升级 ComfyUI，不要另装同名自定义节点。
- 参考图强布局模式必须使用无文字灰模；有文字的低 denoise 会保留文字。
- 12GB 显存建议 1MP、batch 1、16 steps、CFG 1。
- 中文正式文案不要依赖生图，生成无文字底板后在引擎或设计工具里排版。
- FLUX Community License 商用前请核对授权。

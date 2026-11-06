# 参考图 UI 拆解生成 — 设计

## 架构

沿用现有管线（web → `/api/tools/run` → GenerationRunner 队列 → `comfyui_ui.py` CLI → ComfyUI），新增 `decompose` 工具类型与「拆解生成」视图。

## Tool Surface

- `ToolRunRequest` 扩展：`tool` 增加 `"decompose"`；新增 `boxes?: ComponentBox[]`（归一化 0-1，每次请求 1 个框，数组为二期批量预留）与 `method?: "ai" | "quick"`。
- 服务端校验（`GenerationRunner.EnqueueToolAsync`）：boxes 非空、宽高 clamp [0.02, 1]、x/y clamp [0, 1-宽高]、kind 白名单；method 非 `quick` 一律按 `ai`。

## 任务执行（GenerationRunner.Execution.ExecuteToolAsync 分支）

1. `WorkbenchImageTools.CropAsync` 裁切框区域（复用现有最小 32px 保护）。
2. AI 方式：短边 <512 时 `UpscaleAsync` bicubic 放大 → `BuildComponentPrompt(kind)` 指令 + 负向词 → `BuildComponentEditArguments`（CLI `qwen21-edit`，1.0MP / 25 steps / seed 42 / int8 cache）。
3. `BuildCutoutArguments`（BiRefNet `cutout`）→ 透明 PNG。
4. `RegisterAsset(kind:"component")`，metadata：`sourceAssetId, sourceName, componentKind, method(ai-redraw|quick-cutout), region, prompt, jobId, tool`。

提示词配方：参照 `comfyui_ui.py` 既有 magenta 隔离配方（TEXT_FREE_*）：描摹参考组件、保持材质配色、纯 FF00FF 底、去文字、单组件居中。

## 前端

- 新视图 `DecomposeView.tsx`（ViewKey `decompose`，nav「拆解生成」）：源图条（复用 `source-strip`）+ 多框选舞台（复用 `tool-preview`/`selection-stage` 交互，扩展为 boxes 数组）+ 右侧组件清单（裁切缩略图用 background-position 取景公式，无 canvas）+ 生成方式切换 + 运行栏（复用 `tool-run-bar`）。
- 提交：逐框 `api.runTool({tool:"decompose", assetId, method, boxes:[box]})`，靠既有 2.2s 轮询回流结果。
- 展示：`kindLabel` 加 `component→组件`，资产库筛选加「组件」chip；血缘自动接入对比查看。

## 涉及文件

- web：`src/types.ts`、`src/components/DecomposeView.tsx`（新增）、`src/App.tsx`、`src/components/Icons.tsx`（新增 slice 图标）、`src/components/AssetCard.tsx`、`src/components/AssetLibrary.tsx`、`src/styles.css`（`decomp-*`）
- host：`Services/Workbench/WorkbenchModels.cs`、`GenerationRunner.cs`、`GenerationRunner.Execution.cs`、`GenerationRunner.Process.cs`
- python：无改动（复用 `qwen21-edit` / `cutout` 子命令，CLI 已支持 `--negative`/`--megapixels`）

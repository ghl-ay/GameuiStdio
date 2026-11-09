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

## 框选精度（实测结论，2026-11）

框是**硬边界**：完整落在框内的内容会被描摹/擦除，被框边横切的内容会原样保留。因此框边切断白色描边文字时，文字不会被识别为文字，而是烘焙进图标。

| 节点类型 | 框法 |
|---|---|
| 圆节点（半径 R，圆心 cx,cy），文字在圆下方 | `x=cx-R-38, y=cy-R-9, w=2R+84, h=2R+29`（左+38/上+9/右+46/下+20，宽高比约 1.3） |
| 方形 / 六边形技能框（标签已在框内） | 紧贴外框后四周各 +10px，不套用圆节点公式 |

基准样本：1264×2780 竖屏技能树，R≈71px，圆节点最终框 226×171px。贴住圆圈的 150×150 方框会导致文字残留（实测 5/8 个节点失败）。

## 已知失效模式

- **饱和色底板消失**：提示词要求纯洋红背景，紫色等纯色填充按钮底板会被当作背景抠掉，只余文字。缓解：改用 `quick`，或 `kind` 取 `panel`/`card` 让模型按容器处理。
- **暗色槽位方形缺口**：BiRefNet 将槽内极暗区域误判为背景。缓解：改用 `quick` 保留原始像素。
- **ai 输出不保宽高比**：统一长边约 1024px（如通栏条输出 3392×320），不能假设可对齐原布局。
- **quick 保留原始像素且不去文字**：小区域常只有 150px，铺 1080p 界面会糊。
- **文字非正下方的节点**外扩公式不成立，需按实际文字外框单独测量。


## 前端

- 新视图 `DecomposeView.tsx`（ViewKey `decompose`，nav「拆解生成」）：源图条（复用 `source-strip`）+ 多框选舞台（复用 `tool-preview`/`selection-stage` 交互，扩展为 boxes 数组）+ 右侧组件清单（裁切缩略图用 background-position 取景公式，无 canvas）+ 生成方式切换 + 运行栏（复用 `tool-run-bar`）。
- 提交：逐框 `api.runTool({tool:"decompose", assetId, method, boxes:[box]})`，靠既有 2.2s 轮询回流结果。
- 展示：`kindLabel` 加 `component→组件`，资产库筛选加「组件」chip；血缘自动接入对比查看。

## 涉及文件

- web：`src/types.ts`、`src/components/DecomposeView.tsx`（新增）、`src/App.tsx`、`src/components/Icons.tsx`（新增 slice 图标）、`src/components/AssetCard.tsx`、`src/components/AssetLibrary.tsx`、`src/styles.css`（`decomp-*`）
- host：`Services/Workbench/WorkbenchModels.cs`、`GenerationRunner.cs`、`GenerationRunner.Execution.cs`、`GenerationRunner.Process.cs`
- python：无改动（复用 `qwen21-edit` / `cutout` 子命令，CLI 已支持 `--negative`/`--megapixels`）

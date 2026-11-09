# 参考图 UI 拆解生成（decompose-ui）

## Goal

让用户上传一张参考 UI 截图，在截图上框选组件（按钮/面板/图标等），批量生成可独立使用的游戏 UI 组件素材（透明 PNG），并与源截图保留血缘关系。

## Acceptance Criteria

1. When 用户在「拆解生成」视图中选择或上传一张截图, then 工作台展示该截图并支持缩放/平移查看。
2. When 用户在截图上拖拽, then 创建一个组件框；框可移动、四角缩放、Delete 删除，并可指定组件类别（按钮/面板/卡片/图标/徽章/进度条/弹窗/控件/货币/角色头像/装饰/背景）。
3. When 用户点击「开始生成」, then 每个框按顺序入队一个 `decompose` 任务；任务完成后资产库出现 kind=`component` 的资产，metadata 携带 `sourceAssetId`/`componentKind`/`method`/`region`，可在资产库中按「组件」筛选并与源图对比。
4. When 用户选择「AI 重绘」方式, then 任务执行 裁切 → 小图放大 → Qwen-Image 2.1 参考重绘（纯洋红底、去文字）→ BiRefNet 去底，输出透明 PNG。
5. When 用户选择「快速抠图」方式, then 任务执行 裁切 → BiRefNet 去底，不调用生成模型。
6. When 请求缺少框选或组件类别不在白名单, then 服务端返回明确错误（400/InvalidOperationException）。
7. When 框边横切文字标签, then 输出保留该文字而非擦除——因此框必须完整包住组件与文字并留边距；圆节点按 左+38/上+9/右+46/下+20 px 外扩（宽高比约 1.3），方形技能框仅外扩约 10px。
8. When 组件为饱和纯色填充底板, then 不得使用 `ai` 方式（会被当作洋红背景抠掉），改用 `quick` 或 `kind=panel|card`。
9. When 输出尺寸被用于高分辨率界面, then 不得使用 `quick` 方式（保持原始像素，常见仅 150px）。

## Non-goals（二期）

- 视觉大模型自动识别组件框（预留：`ToolRunRequest.boxes` 为数组，可在「自动识别」按钮中批量填充后人工微调）。
- 组件九宫格切片、自动命名导出（沿用 skills/game-ui-asset-pipeline 既有流程，人工触发）。
- 批量请求（一次请求携带多个框）——当前前端循环逐框提交。

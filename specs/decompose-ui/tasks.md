# 参考图 UI 拆解生成 — 任务

- [x] 1. types：`ToolRunRequest` 加 `decompose`/`boxes`/`method`，新增 `ComponentKind`/`ComponentBox`，`ViewKey` 加 `decompose`。 _Requirement: 2_
- [x] 2. `DecomposeView.tsx`：多框选舞台（拖拽创建/移动/角点缩放/Delete）、组件清单（类别下拉 + 裁切缩略图）、生成方式切换、逐框提交。 _Requirement: 1, 2, 3_
- [x] 3. App/Icons/样式：nav「拆解生成」+ slice 图标 + `decomp-*` 样式。 _Requirement: 1_
- [x] 4. kindLabel 加 `component`，资产库筛选加「组件」。 _Requirement: 3_
- [x] 5. host 模型与校验：`ToolRunRequest.Boxes/Method`、`ComponentBox`，`EnqueueToolAsync` 校验与 clamp，job 标签带类别。 _Requirement: 3, 6_
- [x] 6. host 执行分支：裁切 →（AI）放大+qwen21-edit 重绘 → cutout → 注册 `component` 资产（含血缘 metadata）。 _Requirement: 3, 4, 5_
- [x] 7. 提示词：`BuildComponentPrompt`（magenta 配方）+ `BuildComponentEditArguments`。 _Requirement: 4_
- [x] 8. 测试：框选必填、clamp/方法默认、类别白名单、提示词配方。 _Requirement: 6_
- [x] 9. 构建：`tsc -b && vite build`、`dotnet test` 通过；`build_host.ps1` 打包。
- [ ] 10. 二期：视觉大模型自动识别组件框（`/api/decompose/analyze`，OpenAI 兼容 `GAME_UI_STUDIO_LLM_*`）。 _Requirement: Non-goals_

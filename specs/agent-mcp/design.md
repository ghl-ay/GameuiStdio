# Agent MCP Design

## Architecture
- **双传输**：MCP 工具面（20 个工具）的唯一实现位于 Host 进程内 `POST /mcp`（Streamable HTTP 合规子集：单消息 JSON-RPC、initialize 版本协商 + `Mcp-Session-Id` 会话、`tools/list`、`tools/call`、`ping`；GET/DELETE → 405）。
- `studio/client/mcp/game-ui-studio-mcp.ts`：stdio 哑代理薄桥——tools/list 与 tools/call 全部转发到 Host `/mcp`，另实现 2 个客户机本地文件工具（`studio_upload_asset_file`、`studio_download_asset_file`）。
- The server reads the Host URL from `GAME_UI_STUDIO_API_URL`, then `runtime.json`, then the `8191` default.
- 鉴权：非回环请求要求 `Authorization: Bearer <McpToken>`（HostConfig.McpToken，首次启动自动生成，写入 runtime.json 与安装提示词）；回环免鉴权。
- 局域网模式：StudioServer 追加绑定 LAN 地址，防火墙脚本开放 8191；`ClientPromptBuilder` 用 LAN 地址替换 `--studio-url` 并携带 `--mcp-token`。
- Cloud prompt optimization 在 Host 内执行，读取 Host 进程 env 的 OpenAI 兼容端点配置，失败回退本地结构化改写。

## Tool Surface
- `studio_health`, `studio_capabilities`（能力清单含拆解生成）
- project/asset CRUD（资产删除为软删除进回收站；`studio_restore_asset` / `studio_purge_asset` 负责恢复与彻底删除）
- job list/detail/wait/cancel
- generation（8 种模式）and image-tool submission（cutout / upscale / restyle / local-edit / crop / outpaint / decompose；decompose 需传 `boxes` 归一化坐标 + `kind` 组件类别，可选 `method: ai|quick`）
- `studio_upload_asset`（base64 内联）/ `studio_download_asset`（返回取件 URL）
- `studio_list_templates` / `studio_optimize_prompt`
- 薄桥附加：`studio_upload_asset_file`（localPath）/ `studio_download_asset_file`（落盘）

## Safety
- Destructive tools（`studio_delete_asset`、`studio_purge_asset`、`studio_cancel_job`）require `confirm=true`.
- 局域网访问必须携带 Host 签发的 Bearer Token；回环免鉴权以保持本机 Web UI 行为不变。
- The server writes diagnostics only to stderr so stdout remains valid MCP JSON-RPC.

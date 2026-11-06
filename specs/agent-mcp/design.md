# Agent MCP Design

## Architecture
- `studio/client/mcp/game-ui-studio-mcp.ts`: dependency-free stdio MCP server.
- The server reads the Host URL from `GAME_UI_STUDIO_API_URL`, then `runtime.json`, then the `8191` default.
- All content operations reuse the existing ASP.NET Core Host API.
- Cloud prompt optimization uses an optional OpenAI-compatible `/chat/completions` endpoint and never stores credentials.
- The client installer writes the new server alongside `image-master` in Codex/Cursor MCP configuration.

## Tool Surface
- `studio_health`, `studio_capabilities`
- project/asset CRUD
- job list/detail/wait/cancel
- generation and image-tool submission
- prompt optimization

## Safety
- Destructive tools require `confirm=true`.
- The server writes diagnostics only to stderr so stdout remains valid MCP JSON-RPC.

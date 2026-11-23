# Agent MCP Requirements

## Goal
Expose all current Game UI Studio content-production capabilities to AI agents through a dedicated local MCP server.

## Acceptance Criteria
- When the MCP server starts, it shall expose tools for health, projects, assets, jobs, generation and image tools.
- When a tool succeeds, it shall return machine-readable JSON containing the relevant IDs and URLs.
- When a destructive tool is called without `confirm=true`, it shall refuse the operation.
- When a generation or tool task is queued, the agent shall be able to wait for its terminal state.
- When the client installer runs, it shall register both `image-master` and `game-ui-studio` MCP servers without removing unrelated MCP configuration.
- When Game UI Studio starts, it shall start its local API automatically and publish the effective URL in `~/.game-ui-studio/workbench/runtime.json`.
- When the MCP server is configured with an OpenAI-compatible cloud endpoint, it shall offer prompt optimization; otherwise it shall provide a deterministic local structured rewrite.

## Non-goals
- Theme and visual-only UI preferences are not MCP tools.
- The API remains loopback-only in this phase.

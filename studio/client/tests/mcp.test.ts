import { afterAll, beforeAll, describe, expect, test } from "bun:test";
import { spawn, type ChildProcessWithoutNullStreams } from "node:child_process";
import { createInterface } from "node:readline";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));
let mockHost: ReturnType<typeof Bun.serve>;
let child: ChildProcessWithoutNullStreams;
let nextId = 1;
let activeSession = "test-session-1";
const pending = new Map<number, (value: any) => void>();

function request(method: string, params?: unknown): Promise<any> {
  const id = nextId++;
  return new Promise((resolvePromise, reject) => {
    const timer = setTimeout(() => {
      pending.delete(id);
      reject(new Error(`MCP request timed out: ${method}`));
    }, 5000);
    pending.set(id, (value) => {
      clearTimeout(timer);
      resolvePromise(value);
    });
    child.stdin.write(`${JSON.stringify({ jsonrpc: "2.0", id, method, params })}\n`);
  });
}

beforeAll(() => {
  mockHost = Bun.serve({
    port: 0,
    async fetch(req) {
      const url = new URL(req.url);
      if (url.pathname !== "/mcp" || req.method !== "POST") {
        return new Response("not found", { status: 404 });
      }
      const body = (await req.json()) as { id?: unknown; method?: string; params?: any };
      if (body.method === "initialize") {
        return Response.json(
          {
            jsonrpc: "2.0",
            id: body.id,
            result: {
              protocolVersion: "2025-06-18",
              capabilities: { tools: { listChanged: false } },
              serverInfo: { name: "game-ui-studio", version: "0.3.0" },
            },
          },
          { headers: { "Mcp-Session-Id": activeSession } },
        );
      }

      const session = req.headers.get("Mcp-Session-Id");
      if (session !== activeSession) {
        return Response.json({ error: "unknown or expired Mcp-Session-Id" }, { status: 404 });
      }

      if (body.method === "tools/list") {
        return Response.json({
          jsonrpc: "2.0",
          id: body.id,
          result: {
            tools: [
              { name: "studio_generate_image", inputSchema: { type: "object", properties: {} } },
              { name: "studio_run_image_tool", inputSchema: { type: "object", properties: {} } },
              { name: "studio_wait_job", inputSchema: { type: "object", properties: {} } },
              { name: "studio_optimize_prompt", inputSchema: { type: "object", properties: {} } },
              { name: "studio_list_templates", inputSchema: { type: "object", properties: {} } },
            ],
          },
        });
      }

      if (body.method === "tools/call" && body.params?.name === "studio_optimize_prompt") {
        const args = body.params.arguments ?? {};
        const remove = Array.isArray(args.remove) ? args.remove.join("、") : "";
        return Response.json({
          jsonrpc: "2.0",
          id: body.id,
          result: {
            content: [
              {
                type: "text",
                text: JSON.stringify({
                  source: "local",
                  prompt: `删除并避免出现：${remove}。`,
                  negativePrompt: `残留：${remove}`,
                }),
              },
            ],
          },
        });
      }

      return Response.json({ jsonrpc: "2.0", id: body.id, error: { code: -32601, message: "method not found" } });
    },
  });

  const apiUrl = mockHost.url.toString().replace(/\/$/, "");
  child = spawn(process.execPath, [join(here, "..", "mcp", "game-ui-studio-mcp.ts")], {
    env: { ...process.env, GAME_UI_STUDIO_API_URL: apiUrl },
    stdio: ["pipe", "pipe", "pipe"],
  });
  const lines = createInterface({ input: child.stdout, crlfDelay: Infinity });
  lines.on("line", (line) => {
    const message = JSON.parse(line);
    if (typeof message.id === "number") pending.get(message.id)?.(message);
  });
});

afterAll(() => {
  child?.kill();
  mockHost?.stop(true);
});

describe("game-ui-studio MCP", () => {
  test("initializes and exposes host and local file tools", async () => {
    const initialized = await request("initialize", {
      protocolVersion: "2024-11-05",
      capabilities: {},
      clientInfo: { name: "test", version: "1" },
    });
    expect(initialized.result.serverInfo.name).toBe("game-ui-studio");

    const listed = await request("tools/list");
    const names = listed.result.tools.map((tool: { name: string }) => tool.name);
    expect(names).toContain("studio_generate_image");
    expect(names).toContain("studio_run_image_tool");
    expect(names).toContain("studio_wait_job");
    expect(names).toContain("studio_optimize_prompt");
    expect(names).toContain("studio_list_templates");
    expect(names).toContain("studio_upload_asset_file");
    expect(names).toContain("studio_download_asset_file");
  });

  test("forwards tools/call to host and recovers expired sessions", async () => {
    activeSession = "test-session-2";
    const response = await request("tools/call", {
      name: "studio_optimize_prompt",
      arguments: {
        draftPrompt: "生成角色拿剑的图片",
        mode: "qwen21-edit",
        preserve: ["白头黄身角色", "黑色服装"],
        changes: ["双手握住银色长剑"],
        remove: ["篮球"],
      },
    });
    const payload = JSON.parse(response.result.content[0].text);
    expect(payload.source).toBe("local");
    expect(payload.prompt).toContain("删除并避免出现");
    expect(payload.prompt).toContain("篮球");
    expect(payload.negativePrompt).toContain("篮球");
  });
});

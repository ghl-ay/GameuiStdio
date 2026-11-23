import { afterAll, beforeAll, describe, expect, test } from "bun:test";
import { spawn, type ChildProcessWithoutNullStreams } from "node:child_process";
import { createInterface } from "node:readline";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));
let child: ChildProcessWithoutNullStreams;
let nextId = 1;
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
  child = spawn(process.execPath, [join(here, "..", "mcp", "game-ui-studio-mcp.ts")], {
    env: { ...process.env, GAME_UI_STUDIO_API_URL: "http://127.0.0.1:8191" },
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
});

describe("game-ui-studio MCP", () => {
  test("initializes and exposes generation tools", async () => {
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
  });

  test("optimizes prompts locally without cloud credentials", async () => {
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

#!/usr/bin/env bun
/**
 * Thin stdio↔HTTP proxy for Game UI Studio.
 *
 * The MCP tool surface lives inside the Host (`POST /mcp`, Streamable HTTP).
 * This bridge only:
 *   - translates stdio JSON-RPC 2.0 ↔ `POST {API_BASE}/mcp`
 *   - adds two client-side file tools (studio_upload_asset_file / studio_download_asset_file)
 *     that touch the agent's local disk, which a remote Host cannot see.
 *
 * Tool definitions are fetched from the Host, so Host upgrades apply without reinstalling.
 */
import { existsSync, readFileSync } from "node:fs";
import { mkdir, readFile, writeFile } from "node:fs/promises";
import { basename, dirname, join, resolve } from "node:path";
import { homedir } from "node:os";
import { createInterface } from "node:readline";

const VERSION = process.env.GAME_UI_STUDIO_MCP_VERSION ?? "0.3.0";
const DEFAULT_API_URL = "http://127.0.0.1:8191";
const STUDIO_HOME = process.env.GAME_UI_STUDIO_HOME ?? join(homedir(), ".game-ui-studio");
const RUNTIME_PATH = join(STUDIO_HOME, "workbench", "runtime.json");
const LOCAL_APP_DATA = process.env.LOCALAPPDATA?.trim();
const DATA_DIR = process.env.GAMEUI_DATA_DIR?.trim()
  || (LOCAL_APP_DATA ? join(LOCAL_APP_DATA, "GameUIStudio") : "");

function normalizeBaseUrl(value: string): string {
  const trimmed = value.trim().replace(/\/+$/, "");
  if (!/^https?:\/\//i.test(trimmed)) throw new Error(`invalid studio url: ${value}`);
  const url = new URL(trimmed);
  return `${url.protocol}//${url.host}`;
}

function configuredRuntimePath(): string | null {
  if (!DATA_DIR) return null;
  try {
    const config = JSON.parse(readFileSync(join(DATA_DIR, "config.json"), "utf8")) as {
      OutputDirectory?: string;
      outputDirectory?: string;
    };
    const workbench = (config.OutputDirectory ?? config.outputDirectory ?? "").trim();
    return workbench ? join(resolve(workbench), "runtime.json") : null;
  } catch {
    return null;
  }
}

function resolveApiBase(): string {
  const configured = process.env.GAME_UI_STUDIO_API_URL?.trim();
  if (configured) return normalizeBaseUrl(configured);

  // A custom workbench output directory writes runtime.json there, while the
  // default bridge home can still contain an older runtime file.
  const candidates = [configuredRuntimePath(), RUNTIME_PATH].filter((path): path is string => Boolean(path));
  for (const runtimePath of new Set(candidates)) {
    try {
      const runtime = JSON.parse(readFileSync(runtimePath, "utf8")) as { url?: string };
      if (runtime.url) return normalizeBaseUrl(runtime.url);
    } catch {
      // Try the next known runtime location.
    }
  }
  return DEFAULT_API_URL;
}

const API_BASE = resolveApiBase();

type JsonObject = Record<string, unknown>;

let sessionId: string | null = null;
let rpcId = 0;
let handshake: Promise<void> | null = null;
let hostInitialize: JsonObject | null = null;

class RpcError extends Error {
  status: number;
  constructor(status: number, message: string) {
    super(message);
    this.status = status;
  }
}

async function mcpRequest(method: string, params?: unknown): Promise<unknown> {
  const headers: Record<string, string> = { "Content-Type": "application/json" };
  if (sessionId) headers["Mcp-Session-Id"] = sessionId;
  let response: Response;
  try {
    response = await fetch(`${API_BASE}/mcp`, {
      method: "POST",
      headers,
      body: JSON.stringify({ jsonrpc: "2.0", id: ++rpcId, method, params }),
      signal: AbortSignal.timeout(1_900_000),
    });
  } catch (cause) {
    throw new Error(`Cannot reach Game UI Studio at ${API_BASE}. Start GameUIStudioHost.exe and retry. ${(cause as Error).message}`);
  }
  const responseSession = response.headers.get("Mcp-Session-Id");
  if (responseSession) sessionId = responseSession;
  if (response.status === 202) return null;
  const payload = (await response.json().catch(() => null)) as JsonObject | null;
  if (!payload) throw new RpcError(response.status, `Game UI Studio API ${response.status}: empty response`);
  // 宿主 REST 风格错误形如 { error: "..." }；JSON-RPC 错误形如 { error: { code, message } }。
  if (payload.error) {
    throw new RpcError(
      response.status,
      typeof payload.error === "string"
        ? payload.error
        : String((payload.error as JsonObject).message ?? `Game UI Studio API ${response.status}`),
    );
  }
  return payload.result ?? null;
}

/** 与宿主完成握手；Host 重启后会返回 404，此处在调用侧负责重建会话。 */
async function ensureSession(clientParams?: unknown): Promise<void> {
  if (sessionId) return;
  if (!handshake) {
    handshake = (async () => {
      const result = await mcpRequest("initialize", clientParams ?? {
        protocolVersion: "2025-06-18",
        capabilities: {},
        clientInfo: { name: "game-ui-studio-bridge", version: VERSION },
      });
      hostInitialize = (result ?? null) as JsonObject | null;
    })();
    try {
      await handshake;
    } catch (error) {
      handshake = null;
      throw error;
    }
  }
  await handshake;
}

/** 会话过期/未知时宿主回 404；清空会话后重新 initialize 并重试一次。 */
async function requestWithSession(method: string, params?: unknown): Promise<unknown> {
  await ensureSession();
  try {
    return await mcpRequest(method, params);
  } catch (error) {
    if (!(error instanceof RpcError) || error.status !== 404) throw error;
    sessionId = null;
    handshake = null;
    hostInitialize = null;
    await ensureSession();
    return await mcpRequest(method, params);
  }
}

function resolveOutputPath(args: JsonObject, fileName: string): string {
  const requested = typeof args.outputPath === "string" ? args.outputPath.trim() : "";
  if (requested) return resolve(requested);
  return join(STUDIO_HOME, "workspace", "downloads", fileName);
}

// ---- 客户机本地文件工具（远程 MCP 无法访问 Agent 磁盘，这两个工具由桥自己实现）----

const LOCAL_TOOLS: Array<JsonObject> = [
  {
    name: "studio_upload_asset_file",
    description: "Upload a local PNG/JPG/WEBP file (agent's disk) as a project asset via localPath. Optional metadata can store model, durationMs, prompt, jobId and generationNote.",
    inputSchema: {
      type: "object", additionalProperties: false, required: ["projectId", "localPath"],
      properties: {
        projectId: { type: "string" },
        kind: { type: "string", default: "reference" },
        localPath: { type: "string" },
        metadata: { type: "object", default: {} },
      },
    },
  },
  {
    name: "studio_download_asset_file",
    description: "Download an asset file to the agent's disk (default ~/.game-ui-studio/workspace/downloads/).",
    inputSchema: {
      type: "object", additionalProperties: false, required: ["assetId"],
      properties: {
        assetId: { type: "string" },
        outputPath: { type: "string" },
      },
    },
  },
];

async function callLocalTool(name: string, args: JsonObject): Promise<unknown> {
  if (name === "studio_upload_asset_file") {
    const projectId = requireString(args, "projectId");
    const localPath = resolve(requireString(args, "localPath"));
    if (!existsSync(localPath)) throw new Error(`file not found: ${localPath}`);
    const kind = typeof args.kind === "string" ? args.kind : "reference";
    const form = new FormData();
    form.append("projectId", projectId);
    form.append("kind", kind);
    if (args.metadata && typeof args.metadata === "object") {
      form.append("metadata", JSON.stringify(args.metadata));
    }
    form.append("file", new Blob([new Uint8Array(await readFile(localPath))]), basename(localPath));
    const response = await fetch(`${API_BASE}/api/assets/upload`, {
      method: "POST",
      body: form,
      signal: AbortSignal.timeout(120_000),
    });
    if (!response.ok) {
      const detail = await response.text().catch(() => "");
      throw new Error(`upload failed: HTTP ${response.status} ${detail.slice(0, 300)}`);
    }
    return response.json();
  }
  if (name === "studio_download_asset_file") {
    const assetId = requireString(args, "assetId");
    const asset = await (await fetch(`${API_BASE}/api/assets/${encodeURIComponent(assetId)}`, {
      signal: AbortSignal.timeout(120_000),
    })).json() as { fileName?: string };
    const response = await fetch(`${API_BASE}/api/assets/${encodeURIComponent(assetId)}/file`, {
      signal: AbortSignal.timeout(120_000),
    });
    if (!response.ok) throw new Error(`asset download failed: HTTP ${response.status}`);
    const fileName = asset.fileName || `${assetId}.png`;
    const destination = resolveOutputPath(args, fileName);
    await mkdir(dirname(destination), { recursive: true });
    await writeFile(destination, new Uint8Array(await response.arrayBuffer()));
    return { assetId, path: destination, bytes: (await readFile(destination)).length };
  }
  throw new Error(`unknown local tool: ${name}`);
}

function requireString(args: JsonObject, name: string): string {
  const value = args[name];
  if (typeof value !== "string" || value.trim() === "") {
    throw new Error(`${name} must be a non-empty string`);
  }
  return value;
}

// ---- stdio JSON-RPC ----

function send(message: JsonObject): void {
  process.stdout.write(`${JSON.stringify(message)}\n`);
}

function sendResult(id: unknown, result: unknown): void {
  send({ jsonrpc: "2.0", id, result });
}

function sendError(id: unknown, error: unknown): void {
  send({
    jsonrpc: "2.0",
    id: id ?? null,
    error: { code: -32000, message: (error as Error).message ?? String(error) },
  });
}

async function handleMessage(message: JsonObject): Promise<void> {
  const method = typeof message.method === "string" ? message.method : "";
  const id = message.id;
  if (!method) return;
  if (method.startsWith("notifications/")) return;

  if (method === "initialize") {
    try {
      await ensureSession(message.params);
    } catch {
      // 宿主暂时不可用也先完成 stdio 握手，后续 tools/list、tools/call 再报具体错误。
    }
    sendResult(id, hostInitialize ?? {
      protocolVersion: "2025-06-18",
      capabilities: { tools: { listChanged: false } },
      serverInfo: { name: "game-ui-studio", version: VERSION },
      instructions: "Call studio_health first. Use explicit prompts and inputAssetIds; use studio_wait_job after submitting work. For visible text changes, call studio_run_image_tool with tool='text-edit' (Qwen-Image 2.1 reference edit). Do not use local-edit for exact text changes; local-edit is only for masked object, background or local design replacement.",
    });
    return;
  }
  if (method === "ping") {
    sendResult(id, {});
    return;
  }
  if (method === "tools/list") {
    const host = (await requestWithSession("tools/list")) as JsonObject | null;
    const hostTools = Array.isArray(host?.tools) ? host?.tools : [];
    sendResult(id, { tools: [...hostTools, ...LOCAL_TOOLS] });
    return;
  }
  if (method === "tools/call") {
    const params = (message.params ?? {}) as JsonObject;
    const name = requireString(params, "name");
    const args = (params.arguments ?? {}) as JsonObject;
    try {
      const result = LOCAL_TOOLS.some((tool) => tool.name === name)
        ? await callLocalTool(name, args)
        : await requestWithSession("tools/call", { name, arguments: args });
      sendResult(id, result ?? { content: [{ type: "text", text: "ok" }] });
    } catch (error) {
      sendResult(id, {
        content: [{ type: "text", text: (error as Error).message ?? String(error) }],
        isError: true,
      });
    }
    return;
  }
  sendError(id, new Error(`unsupported MCP method: ${method}`));
}

process.stderr.write(`[game-ui-studio-mcp] bridge -> ${API_BASE}\n`);
const input = createInterface({ input: process.stdin, crlfDelay: Infinity });
input.on("line", (line) => {
  const trimmed = line.trim();
  if (!trimmed) return;
  let message: JsonObject;
  try {
    message = JSON.parse(trimmed) as JsonObject;
  } catch (error) {
    sendError(null, new Error(`invalid JSON-RPC message: ${(error as Error).message}`));
    return;
  }
  void handleMessage(message).catch((error) => sendError(message.id, error));
});

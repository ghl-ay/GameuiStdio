#!/usr/bin/env bun
/**
 * Dependency-free stdio MCP bridge for Game UI Studio.
 *
 * Game UI Studio remains the source of truth. This server only exposes its
 * loopback HTTP API as MCP tools for Codex/Cursor and other MCP clients.
 */
import { existsSync, readFileSync } from "node:fs";
import { mkdir, readFile, writeFile } from "node:fs/promises";
import { basename, dirname, isAbsolute, join, resolve } from "node:path";
import { homedir } from "node:os";
import { createInterface } from "node:readline";

const VERSION = process.env.GAME_UI_STUDIO_MCP_VERSION ?? "0.2.0";
const DEFAULT_API_URL = "http://127.0.0.1:8191";
const STUDIO_HOME = process.env.GAME_UI_STUDIO_HOME ?? join(homedir(), ".game-ui-studio");
const RUNTIME_PATH = join(STUDIO_HOME, "workbench", "runtime.json");

type JsonObject = Record<string, unknown>;
type ToolResult = { content: Array<{ type: "text"; text: string }>; isError?: boolean };

function normalizeBaseUrl(value: string): string {
  const url = new URL(value);
  if (!["http:", "https:"].includes(url.protocol)) {
    throw new Error("Game UI Studio API URL must use http:// or https://");
  }
  url.pathname = url.pathname.replace(/\/+$/, "");
  url.search = "";
  url.hash = "";
  return url.toString().replace(/\/$/, "");
}

function resolveApiBase(): string {
  const explicit = process.env.GAME_UI_STUDIO_API_URL?.trim();
  if (explicit) return normalizeBaseUrl(explicit);
  try {
    if (existsSync(RUNTIME_PATH)) {
      const runtime = JSON.parse(readFileSync(RUNTIME_PATH, "utf8")) as { url?: string };
      if (runtime.url) return normalizeBaseUrl(runtime.url);
    }
  } catch (error) {
    process.stderr.write(`[game-ui-studio-mcp] runtime.json ignored: ${(error as Error).message}\n`);
  }
  return DEFAULT_API_URL;
}

const API_BASE = resolveApiBase();

async function apiRequest<T>(path: string, init?: RequestInit, timeoutMs = 30_000): Promise<T> {
  let response: Response;
  try {
    response = await fetch(`${API_BASE}${path}`, {
      ...init,
      headers: {
        ...(init?.body instanceof FormData ? {} : { "Content-Type": "application/json" }),
        ...init?.headers,
      },
      signal: AbortSignal.timeout(timeoutMs),
    });
  } catch (error) {
    throw new Error(
      `Cannot reach Game UI Studio at ${API_BASE}. Start GameUIStudioHost.exe and retry. ${(error as Error).message}`,
    );
  }
  if (!response.ok) {
    const body = await response.text();
    let message = body;
    try {
      const parsed = JSON.parse(body) as { error?: string; detail?: string };
      message = parsed.error ?? parsed.detail ?? body;
    } catch {
      // Keep raw response text.
    }
    throw new Error(`Game UI Studio API ${response.status}: ${message || response.statusText}`);
  }
  if (response.status === 204) return { ok: true } as T;
  return (await response.json()) as T;
}

function requireString(args: JsonObject, name: string): string {
  const value = args[name];
  if (typeof value !== "string" || !value.trim()) throw new Error(`${name} must be a non-empty string`);
  return value.trim();
}

function optionalString(args: JsonObject, name: string): string | undefined {
  const value = args[name];
  return typeof value === "string" && value.trim() ? value.trim() : undefined;
}

function optionalNumber(args: JsonObject, name: string): number | undefined {
  const value = args[name];
  if (value === undefined || value === null || value === "") return undefined;
  const number = Number(value);
  if (!Number.isFinite(number)) throw new Error(`${name} must be a finite number`);
  return number;
}

function stringArray(args: JsonObject, name: string): string[] {
  const value = args[name];
  if (value === undefined) return [];
  if (!Array.isArray(value) || value.some((item) => typeof item !== "string")) {
    throw new Error(`${name} must be an array of strings`);
  }
  return value.map((item) => String(item).trim()).filter(Boolean);
}

function resolveOutputPath(args: JsonObject, fileName: string): string {
  const requested = optionalString(args, "outputPath");
  if (requested) return isAbsolute(requested) ? requested : resolve(process.cwd(), requested);
  return join(STUDIO_HOME, "workspace", "downloads", fileName);
}

function localPrompt(args: JsonObject): JsonObject {
  const draft = optionalString(args, "draftPrompt") ?? "";
  const mode = optionalString(args, "mode") ?? "qwen21";
  const aspect = optionalString(args, "aspect") ?? "";
  const preserve = stringArray(args, "preserve");
  const changes = stringArray(args, "changes");
  const remove = stringArray(args, "remove");
  const parts: string[] = [];

  if (preserve.length) parts.push(`保持以下特征不变：${preserve.join("、")}。`);
  else if (mode === "character") parts.push("保持角色身份、发型、主色和服装识别特征一致。");
  if (changes.length) parts.push(`必须清晰呈现以下修改：${changes.join("；")}。`);
  if (draft) parts.push(`用户目标：${draft.replace(/[。；]+$/, "")}。`);
  if (remove.length) parts.push(`删除并避免出现：${remove.join("、")}。`);
  if (mode === "qwen21-edit" || mode === "reference" || mode === "layout") {
    parts.push("参考图只用于明确要求的身份、风格和构图信息；未要求保留的物体、姿势和背景不得机械复制。");
  }
  if (mode === "character") {
    parts.push("单体全身角色设定图，轮廓清晰，干净中性背景，不要 UI、HUD、按钮、面板、文字或水印。");
  }
  if (aspect) parts.push(`输出画幅：${aspect}。`);
  parts.push("主体和关键道具必须完整可见，避免只重绘背景或纹理。");

  const negative = [
    "未执行用户修改",
    "与原图完全相同",
    "复制未要求保留的姿势或物体",
    remove.length ? `残留：${remove.join("、")}` : "",
  ].filter(Boolean).join(", ");

  return { prompt: parts.join("\n"), negativePrompt: negative, source: "local", mode };
}

function parseCloudJson(text: string): JsonObject | null {
  const cleaned = text.trim().replace(/^```(?:json)?\s*/i, "").replace(/\s*```$/, "");
  try {
    const parsed = JSON.parse(cleaned) as JsonObject;
    return parsed && typeof parsed === "object" ? parsed : null;
  } catch {
    return null;
  }
}

async function optimizePrompt(args: JsonObject): Promise<JsonObject> {
  const fallback = localPrompt(args);
  const baseUrl = process.env.GAME_UI_STUDIO_LLM_BASE_URL?.trim().replace(/\/+$/, "");
  const model = process.env.GAME_UI_STUDIO_LLM_MODEL?.trim();
  const apiKey = process.env.GAME_UI_STUDIO_LLM_API_KEY?.trim();
  if (!baseUrl || !model) return fallback;

  const system = [
    "You optimize prompts for local image-generation workflows in Game UI Studio.",
    "Return strict JSON only with keys: prompt, negativePrompt.",
    "Write the prompt in Chinese, but include concise English visual keywords when useful.",
    "Separate identity preservation, required changes, removals, pose/composition and output constraints.",
    "For reference edits, explicitly require requested changes and forbid copying unrequested objects or poses.",
    "Never claim the image was generated. The result is only a prompt.",
  ].join(" ");
  const body = {
    model,
    temperature: 0.2,
    messages: [
      { role: "system", content: system },
      { role: "user", content: JSON.stringify(args, null, 2) },
    ],
  };
  try {
    const response = await fetch(`${baseUrl}/chat/completions`, {
      method: "POST",
      headers: {
        "Content-Type": "application/json",
        ...(apiKey ? { Authorization: `Bearer ${apiKey}` } : {}),
      },
      body: JSON.stringify(body),
      signal: AbortSignal.timeout(60_000),
    });
    if (!response.ok) throw new Error(`HTTP ${response.status}: ${await response.text()}`);
    const payload = (await response.json()) as {
      choices?: Array<{ message?: { content?: string } }>;
    };
    const content = payload.choices?.[0]?.message?.content ?? "";
    const parsed = parseCloudJson(content);
    if (!parsed || typeof parsed.prompt !== "string") throw new Error("cloud model returned invalid prompt JSON");
    return {
      prompt: parsed.prompt,
      negativePrompt: typeof parsed.negativePrompt === "string" ? parsed.negativePrompt : fallback.negativePrompt,
      source: "cloud",
      model,
      mode: optionalString(args, "mode") ?? "qwen21",
    };
  } catch (error) {
    return { ...fallback, source: "local", warning: `Cloud optimization failed: ${(error as Error).message}` };
  }
}

const generationSchema: JsonObject = {
  type: "object",
  additionalProperties: false,
  required: ["projectId", "prompt"],
  properties: {
    projectId: { type: "string" },
    prompt: { type: "string", description: "Strong, explicit visual prompt" },
    negativePrompt: { type: "string" },
    mode: { type: "string", enum: ["page", "component", "panel", "character", "qwen21", "qwen21-edit", "reference", "layout"], default: "qwen21" },
    model: { type: "string", enum: ["auto", "flux3", "qwen21"], default: "auto" },
    aspect: { type: "string", default: "1:1", description: "Examples: 1:1, 4:3, 3:4, 16:9, 9:16" },
    megapixels: { type: "number", default: 1 },
    count: { type: "integer", minimum: 1, maximum: 4, default: 1 },
    seed: { type: "integer", default: 42 },
    steps: { type: "integer", minimum: 4, maximum: 80, default: 25 },
    inputAssetIds: { type: "array", items: { type: "string" }, default: [] },
  },
};

const tools = [
  {
    name: "studio_health",
    description: "Check Game UI Studio API, ComfyUI and model backend readiness.",
    inputSchema: { type: "object", additionalProperties: false, properties: {} },
  },
  {
    name: "studio_capabilities",
    description: "List available generation modes, image tools and backend readiness.",
    inputSchema: { type: "object", additionalProperties: false, properties: {} },
  },
  {
    name: "studio_list_projects",
    description: "List local Game UI Studio projects.",
    inputSchema: { type: "object", additionalProperties: false, properties: {} },
  },
  {
    name: "studio_create_project",
    description: "Create a local game art project.",
    inputSchema: {
      type: "object", additionalProperties: false, required: ["name"],
      properties: {
        name: { type: "string" },
        description: { type: "string" },
        styleNotes: { type: "string" },
      },
    },
  },
  {
    name: "studio_update_project",
    description: "Update project name, description or style notes.",
    inputSchema: {
      type: "object", additionalProperties: false, required: ["projectId"],
      properties: {
        projectId: { type: "string" },
        name: { type: "string" },
        description: { type: "string" },
        styleNotes: { type: "string" },
      },
    },
  },
  {
    name: "studio_list_assets",
    description: "List generated and uploaded assets for a project.",
    inputSchema: {
      type: "object", additionalProperties: false, required: ["projectId"],
      properties: { projectId: { type: "string" } },
    },
  },
  {
    name: "studio_get_asset",
    description: "Get asset metadata by ID.",
    inputSchema: {
      type: "object", additionalProperties: false, required: ["assetId"],
      properties: { assetId: { type: "string" } },
    },
  },
  {
    name: "studio_upload_asset",
    description: "Upload a local PNG/JPG/WEBP reference image into a project.",
    inputSchema: {
      type: "object", additionalProperties: false, required: ["projectId", "localPath"],
      properties: {
        projectId: { type: "string" },
        localPath: { type: "string", description: "Absolute path on the MCP client machine" },
        kind: { type: "string", default: "reference" },
      },
    },
  },
  {
    name: "studio_download_asset",
    description: "Download an asset file to the MCP client machine.",
    inputSchema: {
      type: "object", additionalProperties: false, required: ["assetId"],
      properties: {
        assetId: { type: "string" },
        outputPath: { type: "string", description: "Optional absolute destination path" },
      },
    },
  },
  {
    name: "studio_delete_asset",
    description: "Delete an asset permanently. Requires confirm=true.",
    inputSchema: {
      type: "object", additionalProperties: false, required: ["assetId", "confirm"],
      properties: { assetId: { type: "string" }, confirm: { type: "boolean", const: true } },
    },
  },
  {
    name: "studio_generate_image",
    description: "Queue an image-generation job. Use studio_wait_job to wait for completion.",
    inputSchema: generationSchema,
  },
  {
    name: "studio_run_image_tool",
    description: "Queue cutout, upscale, restyle, local inpaint, crop or outpaint.",
    inputSchema: {
      type: "object", additionalProperties: false, required: ["projectId", "assetId", "tool"],
      properties: {
        projectId: { type: "string" },
        assetId: { type: "string" },
        tool: { type: "string", enum: ["cutout", "upscale", "restyle", "local-edit", "crop", "outpaint"] },
        prompt: { type: "string" },
        scale: { type: "number" },
        region: {
          type: "object", additionalProperties: false,
          properties: {
            x: { type: "number" }, y: { type: "number" },
            width: { type: "number" }, height: { type: "number" },
          },
        },
        outpaintRatio: { type: "string" },
      },
    },
  },
  {
    name: "studio_list_jobs",
    description: "List recent generation and tool jobs.",
    inputSchema: {
      type: "object", additionalProperties: false, required: ["projectId"],
      properties: {
        projectId: { type: "string" },
        limit: { type: "integer", minimum: 1, maximum: 500, default: 100 },
      },
    },
  },
  {
    name: "studio_get_job",
    description: "Get one job and its result assets.",
    inputSchema: {
      type: "object", additionalProperties: false, required: ["jobId"],
      properties: { jobId: { type: "string" } },
    },
  },
  {
    name: "studio_wait_job",
    description: "Poll a job until succeeded, failed or cancelled.",
    inputSchema: {
      type: "object", additionalProperties: false, required: ["jobId"],
      properties: {
        jobId: { type: "string" },
        timeoutSeconds: { type: "number", minimum: 1, maximum: 1800, default: 300 },
        pollIntervalSeconds: { type: "number", minimum: 0.5, maximum: 10, default: 1 },
      },
    },
  },
  {
    name: "studio_cancel_job",
    description: "Cancel a queued or running job. Requires confirm=true.",
    inputSchema: {
      type: "object", additionalProperties: false, required: ["jobId", "confirm"],
      properties: { jobId: { type: "string" }, confirm: { type: "boolean", const: true } },
    },
  },
  {
    name: "studio_list_templates",
    description: "List built-in game UI generation templates that can be passed to studio_generate_image.",
    inputSchema: { type: "object", additionalProperties: false, properties: {} },
  },
  {
    name: "studio_optimize_prompt",
    description: "Rewrite a weak prompt into explicit preservation, change, removal and output constraints. Uses configured cloud LLM when available, otherwise a local structured rewrite.",
    inputSchema: {
      type: "object", additionalProperties: false, required: ["draftPrompt"],
      properties: {
        draftPrompt: { type: "string" },
        mode: { type: "string", enum: ["page", "component", "panel", "character", "qwen21", "qwen21-edit", "reference", "layout"], default: "qwen21" },
        aspect: { type: "string" },
        preserve: { type: "array", items: { type: "string" } },
        changes: { type: "array", items: { type: "string" } },
        remove: { type: "array", items: { type: "string" } },
      },
    },
  },
];

async function callTool(name: string, args: JsonObject): Promise<unknown> {
  switch (name) {
    case "studio_health":
      return apiRequest("/api/health");
    case "studio_capabilities": {
      const health = await apiRequest<JsonObject>("/api/health");
      return {
        apiUrl: API_BASE,
        generationModes: ["page", "component", "panel", "character", "qwen21", "qwen21-edit", "reference", "layout"],
        imageTools: ["cutout", "upscale", "restyle", "local-edit", "crop", "outpaint"],
        health,
      };
    }
    case "studio_list_projects":
      return apiRequest("/api/projects");
    case "studio_create_project":
      return apiRequest("/api/projects", {
        method: "POST",
        body: JSON.stringify({
          name: requireString(args, "name"),
          description: optionalString(args, "description"),
          styleNotes: optionalString(args, "styleNotes"),
        }),
      });
    case "studio_update_project": {
      const projectId = requireString(args, "projectId");
      return apiRequest(`/api/projects/${encodeURIComponent(projectId)}`, {
        method: "PATCH",
        body: JSON.stringify({
          name: optionalString(args, "name"),
          description: optionalString(args, "description"),
          styleNotes: optionalString(args, "styleNotes"),
        }),
      });
    }
    case "studio_list_assets": {
      const projectId = requireString(args, "projectId");
      return apiRequest(`/api/assets?projectId=${encodeURIComponent(projectId)}`);
    }
    case "studio_get_asset":
      return apiRequest(`/api/assets/${encodeURIComponent(requireString(args, "assetId"))}`);
    case "studio_upload_asset": {
      const projectId = requireString(args, "projectId");
      const localPath = resolve(requireString(args, "localPath"));
      if (!existsSync(localPath)) throw new Error(`file not found: ${localPath}`);
      const form = new FormData();
      form.append("projectId", projectId);
      form.append("kind", optionalString(args, "kind") ?? "reference");
      form.append("file", new Blob([new Uint8Array(await readFile(localPath))]), basename(localPath));
      return apiRequest("/api/assets/upload", { method: "POST", body: form }, 120_000);
    }
    case "studio_download_asset": {
      const assetId = requireString(args, "assetId");
      const asset = await apiRequest<{ fileName?: string; fileUrl?: string }>(`/api/assets/${encodeURIComponent(assetId)}`);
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
    case "studio_delete_asset":
      if (args.confirm !== true) throw new Error("delete requires confirm=true");
      return apiRequest(`/api/assets/${encodeURIComponent(requireString(args, "assetId"))}`, { method: "DELETE" });
    case "studio_generate_image": {
      const request = {
        projectId: requireString(args, "projectId"),
        prompt: requireString(args, "prompt"),
        negativePrompt: optionalString(args, "negativePrompt") ?? "",
        mode: optionalString(args, "mode") ?? "qwen21",
        model: optionalString(args, "model") ?? "auto",
        aspect: optionalString(args, "aspect") ?? "1:1",
        megapixels: optionalNumber(args, "megapixels") ?? 1,
        count: optionalNumber(args, "count") ?? 1,
        seed: optionalNumber(args, "seed") ?? 42,
        steps: optionalNumber(args, "steps") ?? 25,
        inputAssetIds: stringArray(args, "inputAssetIds"),
      };
      return apiRequest("/api/generate", { method: "POST", body: JSON.stringify(request) });
    }
    case "studio_run_image_tool": {
      const request = {
        projectId: requireString(args, "projectId"),
        assetId: requireString(args, "assetId"),
        tool: requireString(args, "tool"),
        prompt: optionalString(args, "prompt"),
        scale: optionalNumber(args, "scale"),
        region: args.region,
        outpaintRatio: optionalString(args, "outpaintRatio"),
      };
      return apiRequest("/api/tools/run", { method: "POST", body: JSON.stringify(request) });
    }
    case "studio_list_jobs": {
      const projectId = requireString(args, "projectId");
      const limit = optionalNumber(args, "limit") ?? 100;
      return apiRequest(`/api/jobs?projectId=${encodeURIComponent(projectId)}&limit=${limit}`);
    }
    case "studio_get_job":
      return apiRequest(`/api/jobs/${encodeURIComponent(requireString(args, "jobId"))}`);
    case "studio_wait_job": {
      const jobId = requireString(args, "jobId");
      const timeoutSeconds = optionalNumber(args, "timeoutSeconds") ?? 300;
      const pollSeconds = optionalNumber(args, "pollIntervalSeconds") ?? 1;
      const deadline = Date.now() + timeoutSeconds * 1000;
      while (true) {
        const job = await apiRequest<{ status?: string }>(`/api/jobs/${encodeURIComponent(jobId)}`);
        if (["succeeded", "failed", "cancelled"].includes(job.status ?? "")) return job;
        if (Date.now() >= deadline) return { ...job, timeout: true, waitedSeconds: timeoutSeconds };
        await new Promise((resolvePromise) => setTimeout(resolvePromise, pollSeconds * 1000));
      }
    }
    case "studio_cancel_job":
      if (args.confirm !== true) throw new Error("cancel requires confirm=true");
      return apiRequest(`/api/jobs/${encodeURIComponent(requireString(args, "jobId"))}/cancel`, { method: "POST" });
    case "studio_list_templates":
      return {
        templates: [
          { id: "fantasy-home", category: "UI 页面", title: "奇幻主城界面", mode: "page", aspect: "16:9", prompt: "A polished fantasy game home screen background, ornate but readable layout, deep emerald forest materials, warm parchment panels, aged gold trim, glowing amber accents, spacious central hero stage, left navigation rail, top currency strip, bottom action dock, blank label plates, clean information hierarchy, no readable text, no letters, no words, no logo, no watermark" },
          { id: "sci-fi-hud", category: "UI 页面", title: "科幻战术 HUD", mode: "page", aspect: "16:9", prompt: "A premium sci-fi tactical game HUD, matte gunmetal panels, precision-cut chamfers, cyan holographic accents, subtle scanlines, dark smoky glass, modular data cards, bottom skill bar, right mission tracker, blank labels, high readability, no text, no typography, no logo, no watermark" },
          { id: "primary-button", category: "组件", title: "主按钮底座", mode: "component", aspect: "1:1", prompt: "A single primary fantasy game UI button base, wide rounded silhouette, warm ivory center plate, carved dark wood rim, restrained gold trim, subtle inner glow, soft bevel, generous padding, isolated on pure magenta background, centered, no text, no letters, no icon, no shadow crossing the edge, no watermark" },
          { id: "icon-batch", category: "组件", title: "技能图标组件板", mode: "component", aspect: "1:1", prompt: "A clean 3 by 3 component board of nine distinct fantasy skill icons: fire burst, frost shard, wind slash, stone shield, healing leaf, shadow dagger, lightning rune, water orb, holy star. Consistent painterly game icon style, bold silhouette, ornate bronze frames, even spacing, pure magenta background, no text, no numbers, no grid lines, no watermark" },
          { id: "nine-slice-panel", category: "九宫格", title: "九宫格弹窗底板", mode: "panel", aspect: "1:1", prompt: "A square nine-slice game UI panel background, symmetrical carved dark walnut frame, warm parchment interior, brass corner ornaments, subtle inner shadow, clean large empty center area designed for stretching, isolated on pure magenta background, no text, no labels, no icons, no watermark" },
          { id: "item-icon", category: "道具", title: "传奇单手剑", mode: "component", aspect: "1:1", prompt: "A legendary single-handed fantasy sword game item, three-quarter view, forged steel blade with subtle micro-scratches, leather-wrapped grip, aged bronze crossguard with verdigris, small gemstone pommel, strong readable silhouette, generous padding, soft studio rim light, isolated on pure magenta background, no text, no logo, no watermark" },
          { id: "character-portrait", category: "角色", title: "游侠角色立绘", mode: "character", aspect: "3:4", prompt: "A stylized fantasy ranger character portrait for a premium mobile game, confident expression, layered leather cloak, antler-shaped shoulder ornaments, emerald and amber palette, painterly thick brushwork, rim light, clean silhouette, centered half-body composition, detailed face, no text, no logo, no watermark" },
          { id: "scene-concept", category: "场景", title: "浮空遗迹场景", mode: "page", aspect: "16:9", prompt: "A majestic floating ruin scene for a fantasy game, broken stone bridge, hanging vines, distant waterfalls, soft volumetric god rays, teal atmosphere, warm torch accents, strong depth layers, cinematic composition, concept art quality, no text, no logo, no watermark" },
        ],
      };
    case "studio_optimize_prompt":
      return optimizePrompt(args);
    default:
      throw new Error(`unknown tool: ${name}`);
  }
}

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
    sendResult(id, {
      protocolVersion: "2024-11-05",
      capabilities: { tools: { listChanged: false } },
      serverInfo: { name: "game-ui-studio", version: VERSION },
      instructions: "Call studio_health first. Use explicit prompts and inputAssetIds; use studio_wait_job after submitting work.",
    });
    return;
  }
  if (method === "ping") {
    sendResult(id, {});
    return;
  }
  if (method === "tools/list") {
    sendResult(id, { tools });
    return;
  }
  if (method === "tools/call") {
    const params = (message.params ?? {}) as JsonObject;
    const name = requireString(params, "name");
    const args = (params.arguments ?? {}) as JsonObject;
    try {
      const result = await callTool(name, args);
      sendResult(id, {
        content: [{ type: "text", text: JSON.stringify(result, null, 2) }],
      });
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

process.stderr.write(`[game-ui-studio-mcp] API: ${API_BASE}\n`);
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

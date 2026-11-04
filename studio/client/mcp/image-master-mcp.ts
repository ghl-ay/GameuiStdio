/**
 * stdio MCP wrapper for Game UI Studio.
 *
 * The upstream image-master MCP assumes `bun dev` when it needs the web app.
 * This wrapper starts the production build on 127.0.0.1:3000 first and then
 * loads the upstream stdio server unchanged.
 */
import { spawn } from "node:child_process";
import { existsSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { pathToFileURL } from "node:url";

const studioHome = resolve(dirname(import.meta.dir), "..");
const imageMasterDir = join(studioHome, "app", "image-master");
const bun = join(studioHome, "runtime", "bun", process.platform === "win32" ? "bun.exe" : "bun");
const server = join(imageMasterDir, "mcp", "server.ts");
const baseUrl = process.env.IMAGE_MASTER_BASE_URL ?? "http://127.0.0.1:3000";

if (!existsSync(bun)) throw new Error(`bundled Bun not found: ${bun}`);
if (!existsSync(server)) throw new Error(`image-master MCP not found: ${server}`);

async function reachable(): Promise<boolean> {
  try {
    const response = await fetch(baseUrl, { signal: AbortSignal.timeout(4000) });
    return response.status < 500;
  } catch {
    return false;
  }
}

async function ensureApp(): Promise<void> {
  if (await reachable()) return;
  const child = spawn(
    bun,
    ["run", "start", "--", "-H", "127.0.0.1", "-p", "3000"],
    {
      cwd: imageMasterDir,
      detached: true,
      stdio: "ignore",
      windowsHide: true,
      env: { ...process.env, PORT: "3000" },
    },
  );
  child.unref();
  const deadline = Date.now() + 120_000;
  while (Date.now() < deadline) {
    await new Promise((resolvePromise) => setTimeout(resolvePromise, 1000));
    if (await reachable()) return;
  }
  throw new Error(`image-master did not start at ${baseUrl}`);
}

await ensureApp();
await import(pathToFileURL(server).href);


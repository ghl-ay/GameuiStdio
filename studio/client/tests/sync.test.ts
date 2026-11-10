import { afterEach, describe, expect, test } from "bun:test";
import { createHash } from "node:crypto";
import { spawnSync } from "node:child_process";
import { existsSync, mkdirSync, mkdtempSync, readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { tmpdir } from "node:os";
import { syncSkills } from "../src/sync";

const servers: Array<ReturnType<typeof Bun.serve>> = [];

afterEach(() => {
  for (const server of servers.splice(0)) server.stop(true);
});

function fixture(sha256 = "a".repeat(64)) {
  const root = mkdtempSync(join(tmpdir(), "game-ui-studio-sync-test-"));
  const home = join(root, "home");
  const markerDir = join(home, ".agents", "skills", "game-ui-comfyui");
  mkdirSync(markerDir, { recursive: true });
  writeFileSync(join(markerDir, ".game-ui-studio.json"), JSON.stringify({ product_version: "0.1.0" }));
  const server = Bun.serve({
    port: 0,
    fetch(request) {
      if (new URL(request.url).pathname === "/sync/manifest.json") {
        return Response.json({
          schema_version: 1,
          product_version: "0.2.0",
          generated_at: "2026-01-01T00:00:00Z",
          restart_required: true,
          skills: {
            "game-ui-comfyui": {
              version: "0.2.0",
              sha256,
              archive: "skills/game-ui-comfyui.zip",
            },
          },
        });
      }
      return new Response("not found", { status: 404 });
    },
  });
  servers.push(server);
  mkdirSync(join(home, ".game-ui-studio"), { recursive: true });
  writeFileSync(join(home, ".game-ui-studio", "install.json"), JSON.stringify({ sync_url: server.url.toString().replace(/\/$/, "") }));
  return { home, markerDir };
}

function makeZip(sourceDir: string, archive: string): Uint8Array {
  const result = process.platform === "win32"
    ? spawnSync("powershell.exe", [
        "-NoProfile",
        "-Command",
        `Compress-Archive -Path '${sourceDir.replace(/'/g, "''")}' -DestinationPath '${archive.replace(/'/g, "''")}' -Force`,
      ], { encoding: "utf8" })
    : spawnSync("zip", ["-qr", archive, "."], { cwd: sourceDir, encoding: "utf8" });
  if (result.status !== 0) throw new Error(result.stderr || result.stdout);
  return new Uint8Array(readFileSync(archive));
}

describe("skill sync", () => {
  test("detects changed skills without mutating in dry-run mode", async () => {
    const { home } = fixture();
    const report = await syncSkills({ client: "codex", home, dryRun: true });
    expect(report.updated).toEqual([{ skill: "game-ui-comfyui", from: "0.1.0", to: "0.2.0" }]);
    expect(existsSync(join(home, ".agents", "skills", "game-ui-comfyui", "SKILL.md"))).toBe(false);
  });

  test("treats matching hashes as up to date", async () => {
    const sha256 = "b".repeat(64);
    const { home, markerDir } = fixture(sha256);
    writeFileSync(join(markerDir, ".game-ui-studio.json"), JSON.stringify({ version: "0.1.0", sha256 }));
    const report = await syncSkills({ client: "codex", home, dryRun: true });
    expect(report.updated).toHaveLength(0);
    expect(report.up_to_date).toContain("codex:game-ui-comfyui");
    expect(JSON.parse(readFileSync(join(markerDir, ".game-ui-studio.json"), "utf8")).sha256).toBe(sha256);
  });

  test("downloads, verifies, backs up and atomically replaces a changed skill", async () => {
    if (process.platform !== "win32") return;
    const root = mkdtempSync(join(tmpdir(), "game-ui-studio-sync-apply-"));
    const home = join(root, "home");
    const installed = join(home, ".agents", "skills", "game-ui-comfyui");
    mkdirSync(installed, { recursive: true });
    writeFileSync(join(installed, "SKILL.md"), "old");
    writeFileSync(join(installed, "CLIENT_RUNTIME.md"), "runtime");
    writeFileSync(join(installed, ".game-ui-studio.json"), JSON.stringify({ version: "0.1.0", sha256: "old" }));

    const source = join(root, "source", "game-ui-comfyui");
    mkdirSync(source, { recursive: true });
    writeFileSync(join(source, "SKILL.md"), "new");
    const archive = join(root, "game-ui-comfyui.zip");
    const bytes = makeZip(join(root, "source", "game-ui-comfyui"), archive);
    const sha256 = createHash("sha256").update(bytes).digest("hex");
    const server = Bun.serve({
      port: 0,
      fetch(request) {
        const path = new URL(request.url).pathname;
        if (path === "/sync/manifest.json") {
          return Response.json({
            schema_version: 1,
            product_version: "0.2.0",
            generated_at: "2026-01-01T00:00:00Z",
            restart_required: true,
            skills: { "game-ui-comfyui": { version: "0.2.0", sha256, archive: "skills/game-ui-comfyui.zip" } },
          });
        }
        if (path === "/sync/skills/game-ui-comfyui.zip") return new Response(bytes);
        return new Response("not found", { status: 404 });
      },
    });
    servers.push(server);
    mkdirSync(join(home, ".game-ui-studio"), { recursive: true });
    writeFileSync(join(home, ".game-ui-studio", "install.json"), JSON.stringify({ sync_url: server.url.toString().replace(/\/$/, "") }));

    const report = await syncSkills({ client: "codex", home });
    expect(report.updated).toHaveLength(1);
    expect(readFileSync(join(installed, "SKILL.md"), "utf8")).toBe("new");
    expect(readFileSync(join(installed, "CLIENT_RUNTIME.md"), "utf8")).toBe("runtime");
    expect(JSON.parse(readFileSync(join(installed, ".game-ui-studio.json"), "utf8")).sha256).toBe(sha256);
    expect(existsSync(report.backups[0])).toBe(true);
  });
});

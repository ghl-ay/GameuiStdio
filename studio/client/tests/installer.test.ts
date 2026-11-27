import { describe, expect, test } from "bun:test";
import { existsSync, mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { tmpdir } from "node:os";
import { mkdtempSync } from "node:fs";
import {
  buildGameUiStudioMcpConfig,
  buildMcpServerConfig,
  detectBrowserChannel,
  mergeCodexConfig,
  mergeCursorConfig,
  normalizeComfyUrl,
  removeImageMasterFromCodex,
  resolveClientTargets,
  uninstallClient,
} from "../src/installer";
import type { ArchiveManifest } from "../src/types";
import { installClient } from "../src/installer";

const mcp = {
  command: "/Users/test/.game-ui-studio/runtime/bun/bun",
  args: ["/Users/test/.game-ui-studio/bin/image-master-mcp.ts"],
  env: {
    IMAGE_MASTER_OUTPUT_DIR: "/Users/test/.game-ui-studio/workspace/output",
  },
  startup_timeout_sec: 120,
};

describe("client config merging", () => {
  test("codex merge preserves unrelated MCP servers and replaces image-master", () => {
    const existing = [
      'model = "test"',
      "",
      "[mcp_servers.other]",
      'command = "other"',
      "",
      "[mcp_servers.image-master]",
      'command = "old"',
      "",
      "[mcp_servers.image-master.env]",
      'OLD = "1"',
      "",
      "[projects.demo]",
      'trust_level = "trusted"',
    ].join("\n");
    const merged = mergeCodexConfig(existing, mcp);
    expect(merged).toContain("[mcp_servers.other]");
    expect(merged).toContain("[projects.demo]");
    expect(merged).toContain("game-ui-studio image-master");
    expect(merged).not.toContain('command = "old"');
    expect(merged).not.toContain('OLD = "1"');
    const again = mergeCodexConfig(merged, mcp);
    expect((again.match(/\[mcp_servers\.image-master\]/g) ?? []).length).toBe(1);
  });

  test("cursor merge preserves other servers", () => {
    const existing = JSON.stringify({ mcpServers: { other: { command: "other" } } });
    const merged = JSON.parse(mergeCursorConfig(existing, mcp));
    expect(merged.mcpServers.other.command).toBe("other");
    expect(merged.mcpServers["image-master"].command).toBe(mcp.command);
  });

  test("invalid cursor JSON is rejected", () => {
    expect(() => mergeCursorConfig("{", mcp)).toThrow("invalid JSON");
  });

  test("merge installs both Game UI Studio MCP servers", () => {
    const studioMcp = buildGameUiStudioMcpConfig("/tmp/studio");
    const merged = mergeCodexConfig('[mcp_servers.other]\ncommand = "other"\n', [mcp, studioMcp]);
    expect(merged).toContain("[mcp_servers.other]");
    expect(merged).toContain("[mcp_servers.image-master]");
    expect(merged).toContain("[mcp_servers.game-ui-studio]");
    expect(merged).toContain("GAME_UI_STUDIO_API_URL");
    const cursor = JSON.parse(mergeCursorConfig("{}", [mcp, studioMcp]));
    expect(cursor.mcpServers["image-master"]).toBeDefined();
    expect(cursor.mcpServers["game-ui-studio"].command).toBe(studioMcp.command);
  });
});

describe("uninstall", () => {
  test("removes managed files but preserves workspace and unrelated config", () => {
    const root = mkdtempSync(join(tmpdir(), "game-ui-studio-uninstall-"));
    const home = join(root, "home");
    const studio = join(home, ".game-ui-studio");
    const skill = join(home, ".agents", "skills", "game-ui-comfyui");
    mkdirSync(skill, { recursive: true });
    writeFileSync(join(skill, ".game-ui-studio.json"), JSON.stringify({ product_version: "0.1.0" }));
    mkdirSync(join(studio, "runtime"), { recursive: true });
    mkdirSync(join(studio, "workspace"), { recursive: true });
    writeFileSync(join(studio, "workspace", "keep.txt"), "keep");
    writeFileSync(join(studio, "install.json"), JSON.stringify({ product_version: "0.1.0" }));
    mkdirSync(join(home, ".codex"), { recursive: true });
    writeFileSync(
      join(home, ".codex", "config.toml"),
      '[mcp_servers.other]\ncommand = "other"\n\n[mcp_servers.image-master]\ncommand = "old"\n',
    );
    const manifest: ArchiveManifest = {
      schema_version: 1,
      product_version: "0.1.0",
      platform: "windows-x64",
      arch: "x64",
      built_at: "2026-11-03T00:00:00Z",
      python: "3.11",
      image_master: { repository: "test", commit: "test" },
      bun: "1.4.2",
      uv: "0.6.13",
    };
    const report = uninstallClient(
      {
        archiveRoot: root,
        client: "codex",
        comfyuiUrl: "http://127.0.0.1:8188",
        home,
        force: false,
        dryRun: false,
        nonInteractive: true,
        uninstall: true,
      },
      manifest,
    );
    expect(report.ok).toBe(true);
    expect(existsSync(skill)).toBe(false);
    expect(readFileSync(join(studio, "workspace", "keep.txt"), "utf8")).toBe("keep");
    const config = readFileSync(join(home, ".codex", "config.toml"), "utf8");
    expect(config).toContain("[mcp_servers.other]");
    expect(config).not.toContain("mcp_servers.image-master");
  });

  test("codex removal clears an orphan marker", () => {
    const text = removeImageMasterFromCodex("# >>> game-ui-studio image-master >>>\n");
    expect(text).not.toContain("game-ui-studio image-master");
  });

  test("codex removal keeps unrelated MCP tables", () => {
    const text = removeImageMasterFromCodex(
      '[mcp_servers.other]\ncommand = "other"\n\n[mcp_servers.image-master]\ncommand = "old"\n',
    );
    expect(text).toContain("[mcp_servers.other]");
    expect(text).not.toContain("mcp_servers.image-master");
  });

  test("codex removal clears a generated marker block", () => {
    const generated = mergeCodexConfig('[mcp_servers.other]\ncommand = "other"\n', mcp);
    const text = removeImageMasterFromCodex(generated);
    expect(text).toBe('[mcp_servers.other]\ncommand = "other"\n');
  });
});

describe("client paths and environment", () => {
  test("resolve codex and cursor targets", () => {
    const home = "/Users/test";
    expect(resolveClientTargets(home, "codex")[0]).toEqual({
      client: "codex",
      skillsDir: join(home, ".agents", "skills"),
      configPath: join(home, ".codex", "config.toml"),
    });
    expect(resolveClientTargets(home, "cursor")[0]).toEqual({
      client: "cursor",
      skillsDir: join(home, ".cursor", "skills"),
      configPath: join(home, ".cursor", "mcp.json"),
    });
  });

  test("normalizes ComfyUI URL", () => {
    expect(normalizeComfyUrl("http://192.168.100.43:8188/")).toBe("http://192.168.100.43:8188");
    expect(() => normalizeComfyUrl("ftp://bad")).toThrow("http");
  });

  test("builds MCP config without exposing image-master", () => {
    const config = buildMcpServerConfig("/tmp/studio", "chrome");
    expect(config.env.IMAGE_MASTER_BASE_URL).toBe("http://127.0.0.1:3000");
    expect(config.env.IMAGE_MASTER_BROWSER_CHANNEL).toBe("chrome");
    expect(config.env.IMAGE_MASTER_AUTOSTART).toBe("false");
    const studio = buildGameUiStudioMcpConfig("/tmp/studio", "http://127.0.0.1:8191/");
    expect(studio.name).toBe("game-ui-studio");
    expect(studio.env.GAME_UI_STUDIO_API_URL).toBe("http://127.0.0.1:8191");
  });

  test("detects browser channel in order", () => {
    expect(detectBrowserChannel("darwin", {}, (path) => path.includes("Microsoft Edge"))).toBe("msedge");
    expect(detectBrowserChannel("darwin", {}, (path) => path.includes("Google Chrome"))).toBe("chrome");
    expect(detectBrowserChannel("darwin", {}, () => false)).toBeUndefined();
  });
});

describe("dry run", () => {
  test("does not mutate home", () => {
    const root = mkdtempSync(join(tmpdir(), "game-ui-studio-test-"));
    const home = join(root, "home");
    const archive = join(root, "archive");
    mkdirSync(join(archive, "src"), { recursive: true });
    mkdirSync(join(archive, "mcp"), { recursive: true });
    mkdirSync(join(archive, "image-master", "mcp"), { recursive: true });
    mkdirSync(join(archive, "skills", "game-ui-comfyui"), { recursive: true });
    mkdirSync(join(archive, "fixture"), { recursive: true });
    for (const path of [
      "install.ts",
      "src/installer.ts",
      "src/types.ts",
      "mcp/image-master-mcp.ts",
      "mcp/game-ui-studio-mcp.ts",
      "image-master/mcp/server.ts",
      "skills/game-ui-comfyui/SKILL.md",
      "fixture/pixel.png",
    ]) {
      writeFileSync(join(archive, path), "fixture");
    }
    const manifest: ArchiveManifest = {
      schema_version: 1,
      product_version: "0.1.0",
      platform: "windows-x64",
      arch: "x64",
      built_at: "2026-11-03T00:00:00Z",
      python: "3.11",
      image_master: { repository: "test", commit: "test" },
      bun: "1.4.2",
      uv: "0.6.13",
    };
    const report = installClient(
      {
        archiveRoot: archive,
        client: "codex",
        comfyuiUrl: "http://127.0.0.1:8188",
        home,
        force: false,
        dryRun: true,
        nonInteractive: true,
        targetPlatform: "windows-x64",
      },
      manifest,
    );
    expect(report.ok).toBe(true);
    expect(report.checks.dry_run).toBe(true);
    expect(() => readFileSync(join(home, ".codex", "config.toml"))).toThrow();
  });

  test("rejects mismatched target platform", () => {
    const root = mkdtempSync(join(tmpdir(), "game-ui-studio-platform-test-"));
    const home = join(root, "home");
    const archive = join(root, "archive");
    mkdirSync(archive, { recursive: true });
    const manifest: ArchiveManifest = {
      schema_version: 1,
      product_version: "0.1.0",
      platform: "windows-x64",
      arch: "x64",
      built_at: "2026-11-03T00:00:00Z",
      python: "3.11",
      image_master: { repository: "test", commit: "test" },
      bun: "1.4.2",
      uv: "0.6.13",
    };
    expect(() =>
      installClient(
        {
          archiveRoot: archive,
          client: "codex",
          comfyuiUrl: "http://127.0.0.1:8188",
          home,
          force: false,
          dryRun: true,
          nonInteractive: true,
          targetPlatform: "macos-arm64",
        },
        manifest,
      ),
    ).toThrow("does not match this machine");
  });
});


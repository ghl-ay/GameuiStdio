#!/usr/bin/env bun
import { existsSync, readFileSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { homedir } from "node:os";
import { installClient, uninstallClient } from "./src/installer";
import type { ArchiveManifest, InstallOptions } from "./src/types";

export function parseArgs(argv: string[]): InstallOptions {
  const archiveRoot = dirname(fileURLToPath(import.meta.url));
  let client: InstallOptions["client"] = "auto";
  let comfyuiUrl = "";
  let home = homedir();
  let force = false;
  let dryRun = false;
  let nonInteractive = false;
  let browserProxy: string | undefined;
  let studioUrl: string | undefined;
  let syncUrl: string | undefined;
  let skipDependencies = false;
  let skipSelfCheck = false;
  let uninstall = false;
  let allowPythonDownload = false;

  for (let index = 0; index < argv.length; index += 1) {
    const arg = argv[index];
    if (arg === "--client") {
      client = argv[++index] as InstallOptions["client"];
    } else if (arg === "--comfyui-url") {
      comfyuiUrl = argv[++index] ?? "";
    } else if (arg === "--home") {
      home = resolve(argv[++index] ?? homedir());
    } else if (arg === "--browser-proxy") {
      browserProxy = argv[++index];
    } else if (arg === "--studio-url") {
      studioUrl = argv[++index];
    } else if (arg === "--sync-url") {
      syncUrl = argv[++index];
    } else if (arg === "--mcp-token") {
      // 已弃用：旧安装提示词还会带这个参数，接受但忽略，避免破坏已分发的链接。
      argv[++index];
    } else if (arg === "--force") {
      force = true;
    } else if (arg === "--dry-run") {
      dryRun = true;
    } else if (arg === "--non-interactive") {
      nonInteractive = true;
    } else if (arg === "--skip-dependencies") {
      skipDependencies = true;
    } else if (arg === "--skip-self-check") {
      skipSelfCheck = true;
    } else if (arg === "--uninstall") {
      uninstall = true;
    } else if (arg === "--allow-python-download") {
      allowPythonDownload = true;
    } else if (arg === "-h" || arg === "--help") {
      console.log("Usage: bun install.ts --client codex|cursor|both|auto --comfyui-url URL [--studio-url URL] [--sync-url URL] [--home DIR] [--force] [--dry-run] [--non-interactive] [--browser-proxy URL] [--uninstall] [--allow-python-download]");
      process.exit(0);
    } else {
      throw new Error(`unknown argument: ${arg}`);
    }
  }

  if (!["codex", "cursor", "both", "auto"].includes(client)) {
    throw new Error("--client must be codex, cursor, both, or auto");
  }
  if (!comfyuiUrl && !uninstall) throw new Error("--comfyui-url is required");
  return {
    archiveRoot,
    client,
    comfyuiUrl,
    home,
    force,
    dryRun,
    nonInteractive,
    uninstall,
    allowPythonDownload,
    browserProxy,
    studioUrl,
    syncUrl,
    skipDependencies,
    skipSelfCheck,
  };
}

export function main(argv = process.argv.slice(2)): number {
  try {
    const options = parseArgs(argv);
    const manifestPath = join(options.archiveRoot, "manifest.json");
    if (!existsSync(manifestPath)) throw new Error(`manifest not found: ${manifestPath}`);
    const manifest = JSON.parse(readFileSync(manifestPath, "utf8")) as ArchiveManifest;
    const report = options.uninstall ? uninstallClient(options, manifest) : installClient(options, manifest);
    console.log(JSON.stringify(report, null, 2));
    return 0;
  } catch (error) {
    console.error(JSON.stringify({ ok: false, stage: "install", error: (error as Error).message }, null, 2));
    return 1;
  }
}

if (import.meta.main) {
  process.exit(main());
}

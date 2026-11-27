import {
  chmodSync,
  cpSync,
  existsSync,
  mkdirSync,
  readFileSync,
  readdirSync,
  renameSync,
  rmSync,
  statSync,
  writeFileSync,
} from "node:fs";
import { basename, dirname, join, resolve } from "node:path";
import { homedir, platform as currentPlatform, arch as currentArch } from "node:os";
import { spawnSync } from "node:child_process";
import { createHash } from "node:crypto";
import type {
  ArchiveManifest,
  ClientKind,
  ClientTarget,
  InstallOptions,
  InstallReport,
  McpServerConfig,
} from "./types";

const MANAGED_MCP_SERVERS = ["image-master", "game-ui-studio"] as const;
const REQUIRED_SKILLS = [
  "game-ui-asset-pipeline",
  "game-ui-comfyui",
  "game-ui-component-breakdown",
  "game-ui-extension",
  "game-ui-page-generator",
  "game-ui-product-design",
  "game-ui-specification",
  "game-ui-sprite-sheet-splitter",
  "game-ui-studio-maintenance",
  "game-ui-workflow",
];

export function timestamp(): string {
  return new Date().toISOString().replace(/[-:.TZ]/g, "").slice(0, 17);
}

export function platformKey(platformName = currentPlatform(), archName = currentArch()): string {
  if (platformName === "darwin" && archName === "arm64") return "macos-arm64";
  if (platformName === "darwin" && archName === "x64") return "macos-x64";
  if (platformName === "win32" && archName === "x64") return "windows-x64";
  throw new Error(`unsupported client platform: ${platformName}-${archName}`);
}

export function normalizeComfyUrl(value: string): string {
  let parsed: URL;
  try {
    parsed = new URL(value);
  } catch {
    throw new Error(`invalid ComfyUI URL: ${value}`);
  }
  if (!["http:", "https:"].includes(parsed.protocol)) {
    throw new Error("ComfyUI URL must use http:// or https://");
  }
  if (!parsed.hostname) throw new Error("ComfyUI URL must include a hostname");
  parsed.pathname = parsed.pathname.replace(/\/+$/, "");
  parsed.search = "";
  parsed.hash = "";
  return parsed.toString().replace(/\/$/, "");
}

export function normalizeStudioUrl(value: string): string {
  const normalized = normalizeComfyUrl(value);
  return normalized || "http://127.0.0.1:8191";
}

function redactUrl(value: string): string {
  if (!value) return "";
  const parsed = new URL(value);
  return parsed.pathname === "/" ? parsed.origin : `${parsed.origin}/…`;
}

export function resolveClientTargets(home: string, client: InstallOptions["client"]): ClientTarget[] {
  let kinds: ClientKind[];
  if (client === "both") {
    kinds = ["codex", "cursor"];
  } else if (client === "auto") {
    kinds = [];
    if (existsSync(join(home, ".codex")) || existsSync(join(home, ".agents"))) kinds.push("codex");
    if (existsSync(join(home, ".cursor"))) kinds.push("cursor");
    if (!kinds.length) throw new Error("could not detect Codex or Cursor; pass --client explicitly");
  } else {
    kinds = [client];
  }

  return kinds.map((kind) => {
    if (kind === "codex") {
      return {
        client: kind,
        skillsDir: join(home, ".agents", "skills"),
        configPath: join(home, ".codex", "config.toml"),
      };
    }
    return {
      client: kind,
      skillsDir: join(home, ".cursor", "skills"),
      configPath: join(home, ".cursor", "mcp.json"),
    };
  });
}

export function toTomlString(value: string): string {
  return JSON.stringify(value);
}

function serverName(config: McpServerConfig): string {
  return config.name ?? "image-master";
}

function shellQuote(value: string): string {
  return `'${value.replace(/'/g, "'\\''")}'`;
}

function markerStart(name: string): string {
  return `# >>> game-ui-studio ${name} >>>`;
}

function markerEnd(name: string): string {
  return `# <<< game-ui-studio ${name} <<<`;
}

export function renderCodexMcpBlock(config: McpServerConfig): string {
  const name = serverName(config);
  const envLines = Object.entries(config.env)
    .sort(([left], [right]) => left.localeCompare(right))
    .map(([key, value]) => `${key} = ${toTomlString(value)}`);
  return [
    markerStart(name),
    `[mcp_servers.${name}]`,
    `command = ${toTomlString(config.command)}`,
    `args = [${config.args.map(toTomlString).join(", ")}]`,
    `startup_timeout_sec = ${config.startup_timeout_sec ?? 120}`,
    "",
    `[mcp_servers.${name}.env]`,
    ...envLines,
    markerEnd(name),
  ].join("\n");
}

function stripManagedTomlSections(text: string): string[] {
  const output: string[] = [];
  let skipping = false;
  for (const line of text.split(/\r?\n/)) {
    if (MANAGED_MCP_SERVERS.some((name) => line.trim() === markerStart(name) || line.trim() === markerEnd(name))) continue;
    const table = /^\s*\[([^\]]+)\]\s*$/.exec(line);
    if (table) {
      const name = table[1].trim();
      skipping = MANAGED_MCP_SERVERS.some((server) => name === `mcp_servers.${server}` || name.startsWith(`mcp_servers.${server}.`));
    }
    if (!skipping) output.push(line);
  }
  return output;
}

function withoutManagedMarkers(existing: string): string {
  let text = existing;
  for (const name of MANAGED_MCP_SERVERS) {
    const pattern = new RegExp(
      `${markerStart(name).replace(/[.*+?^${}()|[\]\\]/g, "\\$&")}[\\s\\S]*?${markerEnd(name).replace(/[.*+?^${}()|[\]\\]/g, "\\$&")}`,
      "g",
    );
    text = text.replace(pattern, "");
  }
  return text;
}

export function mergeCodexConfig(existing: string, input: McpServerConfig | McpServerConfig[]): string {
  const configs = Array.isArray(input) ? input : [input];
  const preserved = stripManagedTomlSections(withoutManagedMarkers(existing)).join("\n").trimEnd();
  const blocks = configs.map(renderCodexMcpBlock).join("\n\n");
  return `${preserved}${preserved ? "\n\n" : ""}${blocks}\n`;
}

export function mergeCursorConfig(existing: string, input: McpServerConfig | McpServerConfig[]): string {
  const configs = Array.isArray(input) ? input : [input];
  let parsed: Record<string, unknown> = {};
  if (existing.trim()) {
    try {
      parsed = JSON.parse(existing) as Record<string, unknown>;
    } catch (error) {
      throw new Error(`existing Cursor MCP config is invalid JSON: ${(error as Error).message}`);
    }
  }
  const servers = parsed.mcpServers;
  if (servers !== undefined && (servers === null || typeof servers !== "object" || Array.isArray(servers))) {
    throw new Error("Cursor config field mcpServers must be an object");
  }
  const mergedServers = { ...(servers as Record<string, unknown> | undefined) };
  for (const config of configs) mergedServers[serverName(config)] = config;
  parsed.mcpServers = mergedServers;
  return JSON.stringify(parsed, null, 2) + "\n";
}

export function removeImageMasterFromCodex(existing: string): string {
  const withoutMarked = withoutManagedMarkers(existing);
  return stripManagedTomlSections(withoutMarked).join("\n").trimEnd() + "\n";
}

export function removeImageMasterFromCursor(existing: string): string {
  if (!existing.trim()) return "";
  const parsed = JSON.parse(existing) as Record<string, unknown>;
  const servers = parsed.mcpServers;
  if (servers && typeof servers === "object" && !Array.isArray(servers)) {
    const record = servers as Record<string, unknown>;
    for (const name of MANAGED_MCP_SERVERS) delete record[name];
  }
  return JSON.stringify(parsed, null, 2) + "\n";
}

export function detectBrowserChannel(
  platformName = currentPlatform(),
  env: Record<string, string | undefined> = process.env,
  exists: (path: string) => boolean = existsSync,
): "msedge" | "chrome" | undefined {
  const candidates = {
    msedge: platformName === "darwin"
      ? ["/Applications/Microsoft Edge.app"]
      : [join(env.ProgramFiles ?? "C:\\Program Files", "Microsoft", "Edge", "Application", "msedge.exe")],
    chrome: platformName === "darwin"
      ? ["/Applications/Google Chrome.app"]
      : [
          join(env.ProgramFiles ?? "C:\\Program Files", "Google", "Chrome", "Application", "chrome.exe"),
          join(env["ProgramFiles(x86)"] ?? "C:\\Program Files (x86)", "Google", "Chrome", "Application", "chrome.exe"),
        ],
  };
  if (candidates.msedge.some(exists)) return "msedge";
  if (candidates.chrome.some(exists)) return "chrome";
  return undefined;
}

export function buildMcpServerConfig(
  studioHome: string,
  browserChannel: "msedge" | "chrome" | undefined,
  browserProxy?: string,
): McpServerConfig {
  const windows = currentPlatform() === "win32";
  const bun = join(studioHome, "runtime", "bun", windows ? "bun.exe" : "bun");
  const env: Record<string, string> = {
    IMAGE_MASTER_AUTOSTART: "false",
    IMAGE_MASTER_BASE_URL: "http://127.0.0.1:3000",
    IMAGE_MASTER_BROWSER_HEADLESS: "true",
    IMAGE_MASTER_BROWSER_PROFILE_DIR: join(studioHome, "browser-profile"),
    IMAGE_MASTER_OUTPUT_DIR: join(studioHome, "workspace", "output"),
    NO_PROXY: "localhost,127.0.0.1,::1",
  };
  if (browserChannel) env.IMAGE_MASTER_BROWSER_CHANNEL = browserChannel;
  if (browserProxy) env.IMAGE_MASTER_BROWSER_PROXY = browserProxy;
  return {
    name: "image-master",
    command: bun,
    args: [join(studioHome, "bin", "image-master-mcp.ts")],
    env,
    startup_timeout_sec: 120,
  };
}

export function buildGameUiStudioMcpConfig(studioHome: string, studioUrl = "http://127.0.0.1:8191"): McpServerConfig {
  const windows = currentPlatform() === "win32";
  const bun = join(studioHome, "runtime", "bun", windows ? "bun.exe" : "bun");
  return {
    name: "game-ui-studio",
    command: bun,
    args: [join(studioHome, "bin", "game-ui-studio-mcp.ts")],
    env: {
      GAME_UI_STUDIO_HOME: studioHome,
      GAME_UI_STUDIO_API_URL: normalizeStudioUrl(studioUrl),
      NO_PROXY: "localhost,127.0.0.1,::1",
    },
    startup_timeout_sec: 60,
  };
}

function ensureDir(path: string): void {
  mkdirSync(path, { recursive: true });
}

function isEmptyDirectory(path: string): boolean {
  return existsSync(path) && statSync(path).isDirectory() && readdirSync(path).length === 0;
}

function copyDirectory(source: string, destination: string): void {
  ensureDir(dirname(destination));
  cpSync(source, destination, {
    recursive: true,
    force: true,
    errorOnExist: false,
    filter: (path) => !path.includes(`${join(source, ".git")}`) && !path.includes(`${join(source, "node_modules")}`),
  });
}

function replaceManagedDirectory(source: string, destination: string, backupDir: string, backups: string[]): void {
  if (existsSync(destination)) {
    const backup = join(backupDir, basename(destination));
    ensureDir(dirname(backup));
    if (existsSync(backup)) rmSync(backup, { recursive: true, force: true });
    renameSync(destination, backup);
    backups.push(backup);
  }
  copyDirectory(source, destination);
}

function runLogged(
  command: string,
  args: string[],
  options: { cwd?: string; env?: Record<string, string>; stage: string; dryRun: boolean; log: string[] },
): void {
  const rendered = [command, ...args].map((part) => (part.includes(" ") ? JSON.stringify(part) : part)).join(" ");
  options.log.push(`$ ${rendered}`);
  if (options.dryRun) return;
  const result = spawnSync(command, args, {
    cwd: options.cwd,
    env: { ...process.env, ...options.env },
    encoding: "utf8",
    maxBuffer: 32 * 1024 * 1024,
  });
  if (result.stdout) options.log.push(result.stdout.trimEnd());
  if (result.stderr) options.log.push(result.stderr.trimEnd());
  if (result.status !== 0) {
    throw new Error(`${options.stage} failed (exit ${result.status}): ${rendered}\n${result.stderr || result.stdout || ""}`.trim());
  }
}

function findCompatiblePython(): string | undefined {
    const candidates = [process.env.GAME_UI_PYTHON, process.env.PYTHON, "python3", "python"]
    .filter((value): value is string => Boolean(value));
  for (const candidate of candidates) {
    const result = spawnSync(candidate, ["-c", "import sys; raise SystemExit(0 if sys.version_info >= (3, 9) else 1)"], {
      encoding: "utf8",
      timeout: 10_000,
    });
    if (result.status === 0) return candidate;
  }
  return undefined;
}

function runtimePaths(studioHome: string): { bun: string; uv: string } {
  const windows = currentPlatform() === "win32";
  return {
    bun: join(studioHome, "runtime", "bun", windows ? "bun.exe" : "bun"),
    uv: join(studioHome, "runtime", "uv", windows ? "uv.exe" : "uv"),
  };
}

function pythonPaths(studioHome: string): { venvPython: string; wrapper: string; venvDir: string } {
  const windows = currentPlatform() === "win32";
  return {
    venvDir: join(studioHome, "python", "venv"),
    venvPython: join(studioHome, "python", "venv", windows ? "Scripts" : "bin", windows ? "python.exe" : "python"),
    wrapper: join(studioHome, "bin", windows ? "game-ui-python.cmd" : "game-ui-python"),
  };
}

function writeRuntimeFiles(
  studioHome: string,
  archiveRoot: string,
  venvPython: string,
  bun: string,
  comfyuiUrl: string,
  log: string[],
): void {
  const binDir = join(studioHome, "bin");
  const imageMasterDir = join(studioHome, "app", "image-master");
  const windows = currentPlatform() === "win32";
  ensureDir(binDir);
  cpSync(join(archiveRoot, "mcp", "image-master-mcp.ts"), join(binDir, "image-master-mcp.ts"));
  cpSync(join(archiveRoot, "mcp", "game-ui-studio-mcp.ts"), join(binDir, "game-ui-studio-mcp.ts"));
  cpSync(join(archiveRoot, "sync.ts"), join(binDir, "game-ui-studio-sync.ts"));
  cpSync(join(archiveRoot, "src"), join(binDir, "src"), { recursive: true });

  if (windows) {
    writeFileSync(
      join(binDir, "game-ui-python.cmd"),
      `@echo off\r\n"${venvPython}" %*\r\n`,
      "utf8",
    );
    writeFileSync(
      join(binDir, "image-master-start.cmd"),
      `@echo off\r\ncd /d "${imageMasterDir}"\r\n"${bun}" run start -- -H 127.0.0.1 -p 3000\r\n`,
      "utf8",
    );
    writeFileSync(
      join(binDir, "game-ui-studio-sync.cmd"),
      `@echo off\r\n"${bun}" "${join(binDir, "game-ui-studio-sync.ts")}" %*\r\n`,
      "utf8",
    );
  } else {
    writeFileSync(
      join(binDir, "game-ui-python"),
      `#!/bin/sh\nexec ${JSON.stringify(venvPython)} "$@"\n`,
      "utf8",
    );
    writeFileSync(
      join(binDir, "image-master-start"),
      `#!/bin/sh\ncd ${JSON.stringify(imageMasterDir)} || exit 1\nexec ${JSON.stringify(bun)} run start -- -H 127.0.0.1 -p 3000\n`,
      "utf8",
    );
    writeFileSync(
      join(binDir, "game-ui-studio-sync"),
      `#!/bin/sh\nexec ${shellQuote(bun)} ${shellQuote(join(binDir, "game-ui-studio-sync.ts"))} "$@"\n`,
      "utf8",
    );
    chmodSync(join(binDir, "game-ui-python"), 0o755);
    chmodSync(join(binDir, "image-master-start"), 0o755);
    chmodSync(join(binDir, "game-ui-studio-sync"), 0o755);
  }

  const runtimeDoc = [
    "# Game UI Studio Client Runtime",
    "",
    `- Studio home: \`${studioHome}\``,
    `- Managed Python: \`${venvPython}\``,
    `- Python wrapper: \`${join(binDir, windows ? "game-ui-python.cmd" : "game-ui-python")}\``,
    `- image-master: \`${imageMasterDir}\``,
    `- image-master App: \`${join(binDir, windows ? "image-master-start.cmd" : "image-master-start")}\``,
    `- Skill sync command: \`${join(binDir, windows ? "game-ui-studio-sync.cmd" : "game-ui-studio-sync")}\``,
    `- Output directory: \`${join(studioHome, "workspace", "output")}\``,
    `- ComfyUI host: \`${comfyuiUrl}\``,
    "",
    "Use the managed Python wrapper for validation, sprite splitting and Atlas scripts.",
    "image-master MCP starts its local production app on 127.0.0.1:3000 on demand.",
    "Do not expose image-master to the LAN.",
  ].join("\n");
  writeFileSync(join(studioHome, "CLIENT_RUNTIME.md"), runtimeDoc + "\n", "utf8");
  log.push(`wrote runtime documentation under ${studioHome}`);
}

function writeSharedHostConfig(home: string, comfyuiUrl: string, backupDir: string, backups: string[]): string {
  const path = join(home, ".config", "game-ui-comfyui", "host.json");
  ensureDir(dirname(path));
  if (existsSync(path)) {
    const backup = join(backupDir, "config", "comfyui-host.json");
    ensureDir(dirname(backup));
    cpSync(path, backup);
    backups.push(backup);
  }
  writeFileSync(path, JSON.stringify({ host: comfyuiUrl }, null, 2) + "\n", "utf8");
  return path;
}

function installSkills(
  archiveRoot: string,
  target: ClientTarget,
  studyVersion: string,
  force: boolean,
  backupDir: string,
  backups: string[],
  runtimeDoc: string,
  dryRun: boolean,
): void {
  const sourceRoot = join(archiveRoot, "skills");
  const missing = REQUIRED_SKILLS.filter((name) => !existsSync(join(sourceRoot, name, "SKILL.md")));
  if (missing.length) throw new Error(`client bundle is missing skills: ${missing.join(", ")}`);
  if (dryRun) return;
  ensureDir(target.skillsDir);
  for (const name of REQUIRED_SKILLS) {
    const source = join(sourceRoot, name);
    const destination = join(target.skillsDir, name);
    if (existsSync(destination)) {
      const marker = join(destination, ".game-ui-studio.json");
      let sameVersion = false;
      if (existsSync(marker) && !force) {
        try {
          sameVersion = JSON.parse(readFileSync(marker, "utf8")).product_version === studyVersion;
        } catch {
          sameVersion = false;
        }
      }
      if (sameVersion) continue;
      const backup = join(backupDir, "skills", target.client, name);
      ensureDir(dirname(backup));
      if (existsSync(backup)) rmSync(backup, { recursive: true, force: true });
      renameSync(destination, backup);
      backups.push(backup);
    }
    copyDirectory(source, destination);
    writeFileSync(
      join(destination, ".game-ui-studio.json"),
      JSON.stringify({ product_version: studyVersion, client: target.client }, null, 2) + "\n",
      "utf8",
    );
  }
  writeFileSync(join(target.skillsDir, "game-ui-comfyui", "CLIENT_RUNTIME.md"), runtimeDoc, "utf8");
}

function writeConfig(
  target: ClientTarget,
  configs: McpServerConfig[],
  backupDir: string,
  backups: string[],
  dryRun: boolean,
): void {
  if (dryRun) return;
  ensureDir(dirname(target.configPath));
  const existing = existsSync(target.configPath) ? readFileSync(target.configPath, "utf8") : "";
  if (existsSync(target.configPath)) {
    const backup = join(backupDir, "config", `${target.client}-${basename(target.configPath)}`);
    ensureDir(dirname(backup));
    cpSync(target.configPath, backup);
    backups.push(backup);
  }
  const merged = target.client === "codex"
    ? mergeCodexConfig(existing, configs)
    : mergeCursorConfig(existing, configs);
  writeFileSync(target.configPath, merged, "utf8");
}

function validateArchive(archiveRoot: string, manifest: ArchiveManifest, expectedPlatform = platformKey()): void {
  if (manifest.schema_version !== 1) throw new Error(`unsupported manifest schema: ${manifest.schema_version}`);
  if (manifest.platform !== expectedPlatform) {
    throw new Error(`bundle platform ${manifest.platform} does not match this machine (${expectedPlatform})`);
  }
  for (const path of [
    join(archiveRoot, "install.ts"),
    join(archiveRoot, "src", "installer.ts"),
    join(archiveRoot, "src", "types.ts"),
    join(archiveRoot, "mcp", "image-master-mcp.ts"),
    join(archiveRoot, "mcp", "game-ui-studio-mcp.ts"),
    join(archiveRoot, "image-master", "mcp", "server.ts"),
    join(archiveRoot, "skills", "game-ui-comfyui", "SKILL.md"),
    join(archiveRoot, "fixture", "pixel.png"),
  ]) {
    if (!existsSync(path)) throw new Error(`client bundle is missing ${path}`);
  }
  for (const [relative, expected] of Object.entries(manifest.files ?? {})) {
    if (relative.includes("..") || relative.startsWith("/") || relative.startsWith("\\")) {
      throw new Error(`invalid manifest path: ${relative}`);
    }
    const path = join(archiveRoot, relative);
    if (!existsSync(path)) throw new Error(`client bundle is missing ${relative}`);
    const actual = createHash("sha256").update(readFileSync(path)).digest("hex");
    if (actual !== expected) throw new Error(`client bundle checksum mismatch: ${relative}`);
  }
}

export function uninstallClient(options: InstallOptions, manifest: ArchiveManifest): InstallReport {
  const home = resolve(options.home || homedir());
  const studioHome = join(home, ".game-ui-studio");
  const targets = resolveClientTargets(home, options.client);
  const backupDir = join(studioHome, "backups", `uninstall-${timestamp()}`);
  const backups: string[] = [];
  const warnings: string[] = [];
  const checks: Record<string, boolean> = {};

  if (!existsSync(studioHome)) {
    return {
      ok: true,
      product_version: manifest.product_version,
      platform: manifest.platform,
      arch: manifest.arch,
      studio_home: studioHome,
      comfyui_url: "",
      clients: [],
      output_dir: join(studioHome, "workspace", "output"),
      python: "",
      bun: "",
      mcp_server: "",
      studio_mcp_server: "",
      backups,
      warnings: ["Game UI Studio is not installed for this home directory"],
      checks: { installed: false },
      log_path: join(studioHome, "logs", "uninstall.log"),
    };
  }

  for (const target of targets) {
    for (const name of REQUIRED_SKILLS) {
      const skillDir = join(target.skillsDir, name);
      const marker = join(skillDir, ".game-ui-studio.json");
      if (!existsSync(marker)) continue;
      const backup = join(backupDir, "skills", target.client, name);
      ensureDir(dirname(backup));
      renameSync(skillDir, backup);
      backups.push(backup);
    }
    if (existsSync(target.configPath)) {
      const existing = readFileSync(target.configPath, "utf8");
      const backup = join(backupDir, "config", `${target.client}-${basename(target.configPath)}`);
      ensureDir(dirname(backup));
      cpSync(target.configPath, backup);
      backups.push(backup);
      const updated = target.client === "codex"
        ? removeImageMasterFromCodex(existing)
        : removeImageMasterFromCursor(existing);
      writeFileSync(target.configPath, updated, "utf8");
    }
  }

  for (const name of ["runtime", "app", "bin", "python", "browser-profile"]) {
    const source = join(studioHome, name);
    if (!existsSync(source)) continue;
    const backup = join(backupDir, name);
    ensureDir(dirname(backup));
    renameSync(source, backup);
    backups.push(backup);
  }
  const statePath = join(studioHome, "install.json");
  if (existsSync(statePath)) {
    const backup = join(backupDir, "install.json");
    ensureDir(dirname(backup));
    cpSync(statePath, backup);
    rmSync(statePath);
    backups.push(backup);
  }
  checks.workspace_preserved = existsSync(join(studioHome, "workspace"));
  checks.backups_preserved = existsSync(join(studioHome, "backups"));
  return {
    ok: true,
    product_version: manifest.product_version,
    platform: manifest.platform,
    arch: manifest.arch,
    studio_home: studioHome,
    comfyui_url: "",
    clients: targets.map((target) => ({ client: target.client, skillsDir: target.skillsDir, configPath: target.configPath })),
    output_dir: join(studioHome, "workspace", "output"),
    python: "",
    bun: "",
    mcp_server: "",
    studio_mcp_server: "",
    backups,
    warnings,
    checks,
    log_path: join(studioHome, "logs", "uninstall.log"),
  };
}

export function installClient(options: InstallOptions, manifest: ArchiveManifest): InstallReport {
  const home = resolve(options.home || homedir());
  const archiveRoot = resolve(options.archiveRoot);
  validateArchive(archiveRoot, manifest, options.targetPlatform);
  const comfyuiUrl = normalizeComfyUrl(options.comfyuiUrl);
  const targets = resolveClientTargets(home, options.client);
  const studioHome = join(home, ".game-ui-studio");
  const backupDir = join(studioHome, "backups", timestamp());
  const logsDir = join(studioHome, "logs");
  const outputDir = join(studioHome, "workspace", "output");
  const log: string[] = [];
  const backups: string[] = [];
  const warnings: string[] = [];
  const actions: string[] = [];

  if (options.dryRun) {
    actions.push(`would install clients: ${targets.map((item) => item.client).join(", ")}`);
    actions.push(`would install managed runtime under ${studioHome}`);
    actions.push(`would write ComfyUI host ${comfyuiUrl}`);
    const python = pythonPaths(studioHome);
    const runtime = runtimePaths(studioHome);
    return {
      ok: true,
      product_version: manifest.product_version,
      platform: manifest.platform,
      arch: manifest.arch,
      studio_home: studioHome,
      comfyui_url: comfyuiUrl,
      clients: targets.map((item) => ({ client: item.client, skillsDir: item.skillsDir, configPath: item.configPath })),
      output_dir: outputDir,
      python: python.venvPython,
      bun: runtime.bun,
      mcp_server: join(studioHome, "bin", "image-master-mcp.ts"),
    studio_mcp_server: join(studioHome, "bin", "game-ui-studio-mcp.ts"),
      backups,
      warnings: actions,
      checks: { dry_run: true },
      log_path: join(logsDir, "install-dry-run.log"),
    };
  }

  const previousStatePath = join(studioHome, "install.json");
  if (existsSync(studioHome) && !isEmptyDirectory(studioHome) && !existsSync(previousStatePath) && !options.force) {
    throw new Error(`${studioHome} exists but is not managed by Game UI Studio; rerun with --force to back it up and adopt it`);
  }
  ensureDir(studioHome);
  ensureDir(backupDir);
  ensureDir(logsDir);
  ensureDir(outputDir);
  ensureDir(join(studioHome, "browser-profile"));

  const previousState = existsSync(previousStatePath)
    ? (JSON.parse(readFileSync(previousStatePath, "utf8")) as { product_version?: string; sync_url?: string })
    : undefined;
  const previousVersion = previousState?.product_version;
  const sameVersion = previousVersion === manifest.product_version;
  const replaceRuntime = !sameVersion || options.force;
  const runtime = runtimePaths(studioHome);
  if (replaceRuntime) {
    replaceManagedDirectory(join(archiveRoot, "runtime"), join(studioHome, "runtime"), join(backupDir, "runtime"), backups);
    replaceManagedDirectory(join(archiveRoot, "image-master"), join(studioHome, "app", "image-master"), join(backupDir, "app"), backups);
  } else {
    actions.push("managed runtime already matches this version");
  }

  const python = pythonPaths(studioHome);
  const uv = runtime.uv;
  const pythonRoot = join(studioHome, "python");
  if (replaceRuntime && existsSync(pythonRoot)) {
    const backup = join(backupDir, "python");
    ensureDir(dirname(backup));
    if (existsSync(backup)) rmSync(backup, { recursive: true, force: true });
    renameSync(pythonRoot, backup);
    backups.push(backup);
  }
  if (replaceRuntime || !existsSync(python.venvPython)) {
    const systemPython = findCompatiblePython();
    if (!systemPython && !options.allowPythonDownload) {
      throw new Error(
        "Python 3.9+ was not found. Install Python first, set GAME_UI_PYTHON, or rerun with --allow-python-download.",
      );
    }
    const pythonTarget = systemPython ?? manifest.python;
    if (!systemPython && options.allowPythonDownload) {
      runLogged(uv, ["python", "install", manifest.python], {
        stage: "install managed Python",
        dryRun: options.dryRun,
        log,
        env: { UV_PYTHON_INSTALL_DIR: join(studioHome, "python", "interpreters") },
      });
    }
    runLogged(uv, ["venv", "--python", pythonTarget, python.venvDir], {
      stage: "create managed Python environment",
      dryRun: options.dryRun,
      log,
      env: systemPython
        ? { UV_PYTHON_DOWNLOADS: "never" }
        : { UV_PYTHON_INSTALL_DIR: join(studioHome, "python", "interpreters") },
    });
    runLogged(uv, ["pip", "install", "--python", python.venvPython, "-r", join(archiveRoot, "skills", "game-ui-comfyui", "requirements.txt")], {
      stage: "install Game UI Python dependencies",
      dryRun: options.dryRun,
      log,
    });
  }

  const appDir = join(studioHome, "app", "image-master");
  if (!options.skipDependencies && (replaceRuntime || !existsSync(join(appDir, ".next")))) {
    runLogged(runtime.bun, ["install", "--frozen-lockfile"], {
      cwd: appDir,
      stage: "install image-master dependencies",
      dryRun: options.dryRun,
      log,
    });
    runLogged(runtime.bun, ["run", "build"], {
      cwd: appDir,
      stage: "build image-master",
      dryRun: options.dryRun,
      log,
    });
  }

  const browserChannel = detectBrowserChannel();
  if (!browserChannel) {
    warnings.push("Edge/Chrome not found; the 18 core image-master tools work, but upscale/AI matting/inpaint will be unavailable");
  }
  const binDir = join(studioHome, "bin");
  if (replaceRuntime && existsSync(binDir)) {
    const backup = join(backupDir, "bin");
    ensureDir(dirname(backup));
    if (existsSync(backup)) rmSync(backup, { recursive: true, force: true });
    renameSync(binDir, backup);
    backups.push(backup);
  }
  writeRuntimeFiles(studioHome, archiveRoot, python.venvPython, runtime.bun, comfyuiUrl, log);
  const runtimeDoc = readFileSync(join(studioHome, "CLIENT_RUNTIME.md"), "utf8");
  for (const target of targets) {
    installSkills(archiveRoot, target, manifest.product_version, options.force, backupDir, backups, runtimeDoc, options.dryRun);
  }
  writeSharedHostConfig(home, comfyuiUrl, backupDir, backups);
  const studioUrl = normalizeStudioUrl(options.studioUrl ?? "http://127.0.0.1:8191");
  const syncUrl = options.syncUrl ? normalizeStudioUrl(options.syncUrl) : (previousState?.sync_url ?? "");
  if (!syncUrl)
    warnings.push("sync_url is not configured; install from the Host install page or pass --sync-url to enable skill updates");
  const mcpConfigs = [
    buildMcpServerConfig(studioHome, browserChannel, options.browserProxy),
    buildGameUiStudioMcpConfig(studioHome, studioUrl),
  ];
  for (const target of targets) writeConfig(target, mcpConfigs, backupDir, backups, options.dryRun);

  const checks: Record<string, boolean> = {};
  if (!options.skipSelfCheck) {
    runLogged(python.venvPython, ["-c", "import yaml, PIL"], {
      stage: "verify Python dependencies",
      dryRun: options.dryRun,
      log,
    });
    checks.python_dependencies = true;
    const smokeOut = join(studioHome, "logs", "smoke");
    runLogged(runtime.bun, ["cli.ts", "compress", join(archiveRoot, "fixture", "pixel.png"), "format=png", "--out", smokeOut], {
      cwd: appDir,
      stage: "smoke-test image-master core tools",
      dryRun: options.dryRun,
      log,
    });
    checks.image_master_core = true;
    const installedSkill = join(targets[0].skillsDir, "game-ui-comfyui", "scripts", "comfyui_ui.py");
    runLogged(python.venvPython, [installedSkill, "status", "--host", comfyuiUrl, "--backend", "auto", "--strict"], {
      stage: "verify remote ComfyUI",
      dryRun: options.dryRun,
      log,
    });
    checks.comfyui = true;
  }

  const state = {
    schema_version: 1,
    product_version: manifest.product_version,
    platform: manifest.platform,
    arch: manifest.arch,
    installed_at: new Date().toISOString(),
    clients: targets.map((target) => target.client),
    studio_home: studioHome,
    comfyui_url: comfyuiUrl,
    mcp_server: join(studioHome, "bin", "image-master-mcp.ts"),
    studio_mcp_server: join(studioHome, "bin", "game-ui-studio-mcp.ts"),
    sync_url: syncUrl,
    python: python.venvPython,
    bun: runtime.bun,
    output_dir: outputDir,
    backups,
    warnings,
  };
  writeFileSync(previousStatePath, JSON.stringify(state, null, 2) + "\n", "utf8");
  const logPath = join(logsDir, `install-${timestamp()}.log`);
  ensureDir(logsDir);
  writeFileSync(logPath, log.join("\n") + "\n", "utf8");
  writeFileSync(join(logsDir, "last-install.log"), log.join("\n") + "\n", "utf8");

  return {
    ok: true,
    product_version: manifest.product_version,
    platform: manifest.platform,
    arch: manifest.arch,
    studio_home: studioHome,
    comfyui_url: comfyuiUrl,
    clients: targets.map((target) => ({ client: target.client, skillsDir: target.skillsDir, configPath: target.configPath })),
    output_dir: outputDir,
    python: python.venvPython,
    bun: runtime.bun,
    mcp_server: join(studioHome, "bin", "image-master-mcp.ts"),
    studio_mcp_server: join(studioHome, "bin", "game-ui-studio-mcp.ts"),
    sync_url: redactUrl(syncUrl),
    backups,
    warnings,
    checks,
    log_path: logPath,
  };
}

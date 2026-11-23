import { createHash } from "node:crypto";
import { spawnSync } from "node:child_process";
import {
  cpSync,
  existsSync,
  mkdirSync,
  readFileSync,
  renameSync,
  rmSync,
  writeFileSync,
} from "node:fs";
import { homedir } from "node:os";
import { basename, dirname, join, resolve, sep } from "node:path";
import { resolveClientTargets } from "./installer";

export interface SkillSyncEntry {
  version: string;
  sha256: string;
  size?: number;
  archive: string;
}

export interface SkillSyncManifest {
  schema_version: number;
  product_version: string;
  generated_at: string;
  restart_required?: boolean;
  skills: Record<string, SkillSyncEntry>;
}

export interface SyncOptions {
  client: "codex" | "cursor" | "both" | "auto";
  home?: string;
  source?: string;
  force?: boolean;
  dryRun?: boolean;
}

export interface SyncReport {
  ok: boolean;
  source: string;
  product_version: string;
  restart_required: boolean;
  clients: string[];
  updated: Array<{ skill: string; from?: string; to: string }>;
  up_to_date: string[];
  skipped: Array<{ skill: string; reason: string }>;
  backups: string[];
}

function ensureDir(path: string): void {
  mkdirSync(path, { recursive: true });
}

function sha256(bytes: Uint8Array): string {
  return createHash("sha256").update(bytes).digest("hex");
}

function timestamp(): string {
  return new Date().toISOString().replace(/[:.]/g, "-");
}

function readInstalledSource(home: string): string {
  const statePath = join(home, ".game-ui-studio", "install.json");
  if (!existsSync(statePath)) throw new Error("Game UI Studio is not installed; install the client first");
  const state = JSON.parse(readFileSync(statePath, "utf8")) as { sync_url?: string };
  if (!state.sync_url) throw new Error("sync_url is missing from install.json; reinstall the client once or pass --source");
  return state.sync_url;
}

function normalizeSource(value: string): string {
  const parsed = new URL(value);
  if (!["http:", "https:"].includes(parsed.protocol)) throw new Error("sync source must use http:// or https://");
  return parsed.toString().replace(/\/+$/, "");
}

function readMarker(path: string): { version?: string; product_version?: string; sha256?: string } | undefined {
  const marker = join(path, ".game-ui-studio.json");
  if (!existsSync(marker)) return undefined;
  try {
    return JSON.parse(readFileSync(marker, "utf8")) as { version?: string; product_version?: string; sha256?: string };
  } catch {
    return undefined;
  }
}

function extractArchive(archive: string, destination: string): void {
  ensureDir(destination);
  const result = process.platform === "win32"
    ? spawnSync("powershell.exe", [
        "-NoProfile",
        "-NonInteractive",
        "-ExecutionPolicy",
        "Bypass",
        "-Command",
        `Expand-Archive -LiteralPath '${archive.replace(/'/g, "''")}' -DestinationPath '${destination.replace(/'/g, "''")}' -Force`,
      ], { encoding: "utf8" })
    : spawnSync("unzip", ["-q", archive, "-d", destination], { encoding: "utf8" });
  if (result.status !== 0) {
    throw new Error(`failed to extract ${basename(archive)}: ${(result.stderr || result.stdout || "").trim()}`);
  }
}

function restoreRuntimeDoc(source: string, destination: string): void {
  const runtimeDoc = join(source, "CLIENT_RUNTIME.md");
  if (!existsSync(runtimeDoc)) return;
  cpSync(runtimeDoc, join(destination, "CLIENT_RUNTIME.md"));
}

function replaceSkill(
  source: string,
  destination: string,
  backupRoot: string,
  skill: string,
  client: string,
  marker: Record<string, unknown>,
): string {
  const backup = join(backupRoot, client, skill);
  const staging = join(dirname(destination), `.${skill}.staging-${process.pid}-${Date.now()}`);
  ensureDir(dirname(backup));
  ensureDir(dirname(destination));
  if (existsSync(staging)) rmSync(staging, { recursive: true, force: true });
  const hadExisting = existsSync(destination);
  try {
    cpSync(source, staging, { recursive: true });
    if (hadExisting) restoreRuntimeDoc(destination, staging);
    writeFileSync(join(staging, ".game-ui-studio.json"), JSON.stringify(marker, null, 2) + "\n", "utf8");
    if (hadExisting) renameSync(destination, backup);
    renameSync(staging, destination);
  } catch (error) {
    if (existsSync(staging)) rmSync(staging, { recursive: true, force: true });
    if (hadExisting && existsSync(backup)) renameSync(backup, destination);
    throw error;
  }
  return backup;
}

export async function syncSkills(options: SyncOptions): Promise<SyncReport> {
  const home = resolve(options.home || homedir());
  const targets = resolveClientTargets(home, options.client);
  const studioHome = join(home, ".game-ui-studio");
  const source = normalizeSource(options.source || readInstalledSource(home));
  const visibleSource = new URL(source);
  if (visibleSource.pathname !== "/") visibleSource.pathname = "/…";
  const manifestResponse = await fetch(`${source}/sync/manifest.json`);
  if (!manifestResponse.ok) throw new Error(`failed to fetch sync manifest: HTTP ${manifestResponse.status}`);
  const manifest = await manifestResponse.json() as SkillSyncManifest;
  if (manifest.schema_version !== 1) throw new Error(`unsupported sync manifest schema: ${manifest.schema_version}`);

  const report: SyncReport = {
    ok: true,
    source: visibleSource.toString().replace(/\/$/, ""),
    product_version: manifest.product_version,
    restart_required: false,
    clients: targets.map((target) => target.client),
    updated: [],
    up_to_date: [],
    skipped: [],
    backups: [],
  };
  const tempRoot = join(studioHome, "sync", `tmp-${timestamp()}`);
  const backupRoot = join(studioHome, "backups", "skill-sync", timestamp());
  ensureDir(tempRoot);
  try {
    for (const target of targets) {
      for (const [skill, entry] of Object.entries(manifest.skills).sort(([left], [right]) => left.localeCompare(right))) {
        if (!/^[A-Za-z0-9._-]+$/.test(skill) || skill === "." || skill === ".." || entry.archive !== `skills/${skill}.zip`) {
          throw new Error(`invalid skill manifest entry: ${skill}`);
        }
        const skillsRoot = resolve(target.skillsDir);
        const destination = resolve(skillsRoot, skill);
        if (destination !== join(skillsRoot, skill) || !destination.startsWith(skillsRoot + sep)) {
          throw new Error(`invalid skill destination: ${skill}`);
        }
        const marker = readMarker(destination);
        if (!marker) {
          report.skipped.push({ skill, reason: `${target.client}: unmanaged or missing skill directory` });
          continue;
        }
        if (!options.force && marker.sha256 === entry.sha256) {
          report.up_to_date.push(`${target.client}:${skill}`);
          continue;
        }
        if (options.dryRun) {
          report.updated.push({ skill, from: marker.version ?? marker.product_version, to: entry.version });
          continue;
        }

        const archive = join(tempRoot, `${target.client}-${skill}.zip`);
        const response = await fetch(`${source}/sync/${entry.archive}`);
        if (!response.ok) throw new Error(`failed to download ${skill}: HTTP ${response.status}`);
        const bytes = new Uint8Array(await response.arrayBuffer());
        const actual = sha256(bytes);
        if (actual !== entry.sha256) throw new Error(`checksum mismatch for ${skill}: expected ${entry.sha256}, got ${actual}`);
        writeFileSync(archive, bytes);

        const extractDir = join(tempRoot, `${target.client}-${skill}`);
        extractArchive(archive, extractDir);
        const extractedRoot = resolve(extractDir);
        const extractedSkill = resolve(extractedRoot, skill);
        if (!extractedSkill.startsWith(extractedRoot + sep)) throw new Error(`invalid extracted skill path: ${skill}`);
        if (!existsSync(join(extractedSkill, "SKILL.md"))) throw new Error(`archive for ${skill} does not contain ${skill}/SKILL.md`);

        const backup = replaceSkill(
          extractedSkill,
          destination,
          backupRoot,
          skill,
          target.client,
          {
            product_version: manifest.product_version,
            version: entry.version,
            sha256: entry.sha256,
            client: target.client,
            synced_at: new Date().toISOString(),
          },
        );
        report.backups.push(backup);
        report.updated.push({ skill, from: marker.version ?? marker.product_version, to: entry.version });
      }
    }
    report.restart_required = report.updated.length > 0 && manifest.restart_required !== false;
    return report;
  } finally {
    rmSync(tempRoot, { recursive: true, force: true });
  }
}

export function syncUsage(): string {
  return "Usage: game-ui-studio-sync --client codex|cursor|both|auto [--source URL] [--home DIR] [--force] [--dry-run] [--json]";
}

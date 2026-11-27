export type ClientKind = "codex" | "cursor";

export interface ArchiveManifest {
  schema_version: number;
  product_version: string;
  platform: string;
  arch: string;
  built_at: string;
  python: string;
  image_master: {
    repository: string;
    commit: string;
  };
  bun: string;
  uv: string;
  files?: Record<string, string>;
}

export interface InstallOptions {
  archiveRoot: string;
  client: "codex" | "cursor" | "both" | "auto";
  comfyuiUrl: string;
  studioUrl?: string;
  syncUrl?: string;
  home: string;
  force: boolean;
  dryRun: boolean;
  nonInteractive: boolean;
  uninstall?: boolean;
  allowPythonDownload?: boolean;
  browserProxy?: string;
  targetPlatform?: string;
  skipDependencies?: boolean;
  skipSelfCheck?: boolean;
}

export interface ClientTarget {
  client: ClientKind;
  skillsDir: string;
  configPath: string;
}

export interface InstalledClient {
  client: ClientKind;
  skillsDir: string;
  configPath: string;
}

export interface InstallReport {
  ok: boolean;
  product_version: string;
  platform: string;
  arch: string;
  studio_home: string;
  comfyui_url: string;
  clients: InstalledClient[];
  output_dir: string;
  python: string;
  bun: string;
  mcp_server: string;
  studio_mcp_server: string;
  sync_url?: string;
  backups: string[];
  warnings: string[];
  checks: Record<string, boolean>;
  log_path: string;
}

export interface McpServerConfig {
  name?: string;
  command: string;
  args: string[];
  env: Record<string, string>;
  startup_timeout_sec?: number;
}

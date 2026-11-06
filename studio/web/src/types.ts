export type ViewKey = "create" | "assets" | "tools" | "templates";

export interface StudioProject {
  id: string;
  name: string;
  description: string;
  styleNotes: string;
  createdAt: string;
  updatedAt: string;
}

export interface StudioAsset {
  id: string;
  projectId: string;
  name: string;
  kind: string;
  fileName: string;
  mimeType: string;
  width?: number;
  height?: number;
  fileSize: number;
  metadata: Record<string, unknown>;
  createdAt: string;
  deletedAt?: string | null;
  fileUrl: string;
}

export type JobStatus = "queued" | "running" | "succeeded" | "failed" | "cancelled";

export interface GeneratedAssetRef {
  id: string;
  fileUrl: string;
}

export interface StudioJob {
  id: string;
  projectId: string;
  tool: string;
  status: JobStatus;
  label: string;
  progress: number;
  input: Record<string, unknown>;
  result?: {
    assets?: GeneratedAssetRef[];
    message?: string;
    [key: string]: unknown;
  };
  error?: string;
  createdAt: string;
  startedAt?: string;
  finishedAt?: string;
}

export interface HealthResponse {
  ok: boolean;
  comfyUrl: string;
  comfyVersion?: string;
  gpu?: string;
  readyBackends: string[];
  birefnetReady: boolean;
  queueRunning: number;
  queuePending: number;
  workbenchQueue: number;
  message: string;
}

export interface GenerationRequest {
  projectId: string;
  mode: "page" | "component" | "panel" | "character" | "qwen21" | "qwen21-edit" | "reference" | "layout";
  model: "auto" | "flux3" | "qwen21";
  prompt: string;
  negativePrompt?: string;
  aspect: string;
  megapixels: number;
  count: number;
  seed: number;
  steps: number;
  inputAssetIds: string[];
}

export interface ToolRunRequest {
  projectId: string;
  tool: "cutout" | "upscale" | "restyle" | "local-edit" | "crop" | "outpaint";
  assetId: string;
  prompt?: string;
  scale?: number;
  region?: { x: number; y: number; width: number; height: number };
  outpaintRatio?: string;
}

export interface StudioTemplate {
  id: string;
  category: string;
  title: string;
  subtitle: string;
  accent: string;
  mode: GenerationRequest["mode"];
  aspect: string;
  prompt: string;
}

export interface ApiError {
  error?: string;
  detail?: string;
}
export type ViewKey = "create" | "assets" | "tools" | "templates" | "decompose";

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
  generation?: {
    model?: string;
    mode?: string;
    inputAssetIds?: string[];
  };
  result?: {
    assets?: GeneratedAssetRef[];
    message?: string;
    durationMs?: number;
    [key: string]: unknown;
  };
  warnings?: string[];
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
  mode: "page" | "component" | "panel" | "character" | "qwen21" | "qwen21-edit" | "reference" | "layout" | "ui-kit";
  model: "auto" | "qwen21" | "moss";
  prompt: string;
  negativePrompt?: string;
  aspect: string;
  megapixels: number;
  count: number;
  seed: number;
  steps: number;
  allowText?: boolean;
  kitPreset?: string;
  inputAssetIds: string[];
}

export interface UiKitPresetSummary {
  id: string;
  name: string;
  description: string;
  aspect: string;
  slotCount: number;
  slotLabels: string[];
}

export type ComponentKind =
  | "button"
  | "panel"
  | "card"
  | "icon"
  | "badge"
  | "progress"
  | "popup"
  | "control"
  | "currency"
  | "character"
  | "decoration"
  | "background";

export interface ComponentBox {
  x: number;
  y: number;
  width: number;
  height: number;
  kind: ComponentKind;
}

export interface ToolRunRequest {
  projectId: string;
  tool: "cutout" | "upscale" | "restyle" | "text-edit" | "local-edit" | "crop" | "outpaint" | "decompose" | "kit-refine" | "kit-reroll" | "kit-states";
  assetId: string;
  prompt?: string;
  scale?: number;
  region?: { x: number; y: number; width: number; height: number };
  outpaintRatio?: string;
  /** decompose：组件框选区域（归一化 0-1），当前每次请求提交一个框 */
  boxes?: ComponentBox[];
  /** decompose：ai = Qwen 重绘后抠图（默认）；quick = 直接裁切抠图 */
  method?: "ai" | "quick";
}

export interface NineSliceMargins {
  left: number;
  top: number;
  right: number;
  bottom: number;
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

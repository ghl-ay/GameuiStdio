import type {
  GenerationRequest,
  HealthResponse,
  NineSliceMargins,
  StudioAsset,
  StudioJob,
  StudioProject,
  StudioTemplate,
  ToolRunRequest,
  UiKitPresetSummary,
} from "./types";

async function request<T>(url: string, init?: RequestInit): Promise<T> {
  const response = await fetch(url, {
    ...init,
    headers: {
      ...(init?.body instanceof FormData ? {} : { "Content-Type": "application/json" }),
      ...init?.headers,
    },
  });
  if (!response.ok) {
    const body = (await response.json().catch(() => ({}))) as { error?: string; detail?: string };
    throw new Error(body.error || body.detail || `请求失败 (${response.status})`);
  }
  if (response.status === 204) return undefined as T;
  return response.json() as Promise<T>;
}

export const api = {
  health: () => request<HealthResponse>("/api/health"),
  templates: () => request<StudioTemplate[]>("/api/templates"),
  uiKitPresets: () => request<UiKitPresetSummary[]>("/api/uikit/presets"),

  projects: () => request<StudioProject[]>("/api/projects"),
  createProject: (body: { name: string; description?: string; styleNotes?: string }) =>
    request<StudioProject>("/api/projects", { method: "POST", body: JSON.stringify(body) }),
  updateProject: (id: string, body: Partial<Pick<StudioProject, "name" | "description" | "styleNotes">>) =>
    request<StudioProject>(`/api/projects/${id}`, { method: "PATCH", body: JSON.stringify(body) }),

  assets: (projectId: string, trash = false) =>
    request<StudioAsset[]>(`/api/assets?projectId=${encodeURIComponent(projectId)}${trash ? "&trash=true" : ""}`),
  updateNineSlice: (id: string, margins: NineSliceMargins) =>
    request<StudioAsset>(`/api/assets/${encodeURIComponent(id)}/nine-slice`, { method: "PATCH", body: JSON.stringify(margins) }),
  uploadAsset: async (projectId: string, file: File, kind = "reference") => {
    const form = new FormData();
    form.append("projectId", projectId);
    form.append("kind", kind);
    form.append("file", file);
    return request<StudioAsset>("/api/assets/upload", { method: "POST", body: form });
  },
  deleteAsset: (id: string, purge = false) =>
    request<void>(`/api/assets/${encodeURIComponent(id)}${purge ? "?purge=1" : ""}`, { method: "DELETE" }),
  restoreAsset: (id: string) =>
    request<StudioAsset>(`/api/assets/${encodeURIComponent(id)}/restore`, { method: "POST" }),
  purgeAllTrashed: (projectId: string) =>
    request<{ removed: number }>(`/api/assets/purge-all?projectId=${encodeURIComponent(projectId)}`, { method: "POST" }),

  jobs: (projectId: string) =>
    request<StudioJob[]>(`/api/jobs?projectId=${encodeURIComponent(projectId)}`),
  job: (id: string) => request<StudioJob>(`/api/jobs/${id}`),
  generate: (body: GenerationRequest) =>
    request<StudioJob[]>("/api/generate", { method: "POST", body: JSON.stringify(body) }),
  runTool: (body: ToolRunRequest) =>
    request<StudioJob>("/api/tools/run", { method: "POST", body: JSON.stringify(body) }),
  cancelJob: (id: string) => request<StudioJob>(`/api/jobs/${id}/cancel`, { method: "POST" }),
  openInBrowser: () => request<void>("/api/open-browser", { method: "POST" }),
};
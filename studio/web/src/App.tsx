import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { api } from "./api";
import type {
  GenerationRequest,
  HealthResponse,
  StudioAsset,
  StudioJob,
  StudioProject,
  StudioTemplate,
  ToolRunRequest,
  ViewKey,
} from "./types";
import { studioTemplates } from "./templates";
import { CreateView } from "./components/CreateView";
import { JobQueue } from "./components/JobQueue";
import { AssetLibrary } from "./components/AssetLibrary";
import { ToolsView } from "./components/ToolsView";
import { TemplatesView } from "./components/TemplatesView";
import { DecomposeView } from "./components/DecomposeView";
import { ProjectSwitcher } from "./components/ProjectSwitcher";
import { Icon } from "./components/Icons";
import { Spinner } from "./components/Common";

const nav: Array<{ key: ViewKey; label: string; icon: "spark" | "grid" | "wand" | "layers" | "slice"; hint: string }> = [
  { key: "create", label: "AI 创作台", icon: "spark", hint: "生成与画布" },
  { key: "assets", label: "资产库", icon: "grid", hint: "浏览与管理" },
  { key: "decompose", label: "拆解生成", icon: "slice", hint: "截图 → 组件素材" },
  { key: "tools", label: "图像工具", icon: "wand", hint: "抠图 / 放大 / 编辑" },
  { key: "templates", label: "模板配方", icon: "layers", hint: "快速起步" },
];

type Theme = "dark" | "light";

export default function App() {
  const [view, setView] = useState<ViewKey>("create");
  const [theme, setTheme] = useState<Theme>(() => {
    const stored = window.localStorage.getItem("game-ui-studio-theme");
    return stored === "light" || stored === "dark" ? stored : "dark";
  });
  const [health, setHealth] = useState<HealthResponse | null>(null);
  const [projects, setProjects] = useState<StudioProject[]>([]);
  const [activeProject, setActiveProject] = useState<StudioProject | undefined>();
  const [assets, setAssets] = useState<StudioAsset[]>([]);
  const [trashAssets, setTrashAssets] = useState<StudioAsset[]>([]);
  const [jobs, setJobs] = useState<StudioJob[]>([]);
  const [activeAsset, setActiveAsset] = useState<StudioAsset | undefined>();
  const [templates, setTemplates] = useState<StudioTemplate[]>(studioTemplates);
  const [referencePreset, setReferencePreset] = useState<StudioAsset | undefined>();
  const [templatePreset, setTemplatePreset] = useState<StudioTemplate | undefined>();
  const [toolPreset, setToolPreset] = useState<{ assetId: string; tool: ToolRunRequest["tool"]; nonce: number } | undefined>();
  const [loading, setLoading] = useState(true);
  const [notice, setNotice] = useState("");
  const [queueOpen, setQueueOpen] = useState(true);
  const [focusAssetRequest, setFocusAssetRequest] = useState<{ assetId: string; token: number }>();
  const topProjectIdRef = useRef<string | undefined>(undefined);

  const selectAsset = useCallback((asset: StudioAsset, focus = false) => {
    setActiveAsset(asset);
    if (focus) setFocusAssetRequest({ assetId: asset.id, token: Date.now() });
  }, []);

  const serverReady = Boolean(health?.ok);
  const isWebView = Boolean((window as unknown as { chrome?: { webview?: unknown } }).chrome?.webview);
  const comfyUrl = health?.comfyUrl || `http://${window.location.hostname}:8188`;

  useEffect(() => {
    document.documentElement.dataset.theme = theme;
    document.documentElement.dataset.runtime = isWebView ? "webview" : "browser";
    window.localStorage.setItem("game-ui-studio-theme", theme);
  }, [isWebView, theme]);

  useEffect(() => {
    let cancelled = false;
    api.templates()
      .then((items) => { if (!cancelled && Array.isArray(items) && items.length > 0) setTemplates(items); })
      .catch(() => { /* Keep built-in fallback templates when offline. */ });
    return () => { cancelled = true; };
  }, []);

  useEffect(() => {
    let cancelled = false;
    async function load() {
      try {
        const [healthResult, projectList] = await Promise.all([api.health(), api.projects()]);
        if (cancelled) return;
        setHealth(healthResult);
        let nextProjects = projectList;
        if (nextProjects.length === 0) {
          const project = await api.createProject({ name: "我的游戏", description: "本地游戏美术资产项目" });
          nextProjects = [project];
        }
        setProjects(nextProjects);
        setActiveProject(nextProjects[0]);
        topProjectIdRef.current = nextProjects[0]?.id;
      } catch (error) {
        if (!cancelled) setNotice(error instanceof Error ? error.message : "无法连接本地创作服务");
      } finally {
        if (!cancelled) setLoading(false);
      }
    }
    load();
    return () => { cancelled = true; };
  }, []);

  useEffect(() => {
    let cancelled = false;
    async function syncProjects() {
      try {
        const projectList = await api.projects();
        if (cancelled || projectList.length === 0) return;
        const previousTopId = topProjectIdRef.current;
        const nextTop = projectList[0];
        topProjectIdRef.current = nextTop.id;
        setProjects(projectList);
        setActiveProject((current) => {
          if (!current) return nextTop;
          const refreshed = projectList.find((project) => project.id === current.id);
          // Follow newly active projects only when the user was already on the latest one.
          if (previousTopId === current.id && nextTop.id !== current.id) return nextTop;
          return refreshed ?? nextTop;
        });
      } catch {
        // A transient project sync failure must not replace the current workspace.
      }
    }
    const timer = window.setInterval(syncProjects, 3000);
    const syncWhenVisible = () => {
      if (document.visibilityState === "visible") void syncProjects();
    };
    window.addEventListener("focus", syncWhenVisible);
    document.addEventListener("visibilitychange", syncWhenVisible);
    return () => {
      cancelled = true;
      window.clearInterval(timer);
      window.removeEventListener("focus", syncWhenVisible);
      document.removeEventListener("visibilitychange", syncWhenVisible);
    };
  }, []);
  useEffect(() => {
    if (!activeProject) return;
    let cancelled = false;
    async function loadProject() {
      try {
      const [assetList, jobList, trashList] = await Promise.all([
        api.assets(activeProject!.id),
        api.jobs(activeProject!.id),
        api.assets(activeProject!.id, true),
      ]);
      if (cancelled) return;
      setAssets(assetList);
      setJobs(jobList);
      setTrashAssets(trashList);
        setActiveAsset((current) => current && assetList.some((asset) => asset.id === current.id) ? current : assetList[0]);
      } catch (error) {
        if (!cancelled) setNotice(error instanceof Error ? error.message : "项目加载失败");
      }
    }
    loadProject();
    return () => { cancelled = true; };
  }, [activeProject]);

  useEffect(() => {
    if (!activeProject) return;
    let disposed = false;
    const timer = window.setInterval(async () => {
      try {
        const jobList = await api.jobs(activeProject.id);
        if (disposed) return;
        setJobs(jobList);
        const succeededJobs = jobList.filter((job) => job.status === "succeeded" && (job.result?.assets?.length ?? 0) > 0);
        if (succeededJobs.length) {
          const assetList = await api.assets(activeProject.id);
          if (disposed) return;
          setAssets(assetList);
          const newestId = succeededJobs[succeededJobs.length - 1]?.result?.assets?.[0]?.id;
          const newest = assetList.find((asset) => asset.id === newestId);
          if (newest) setActiveAsset(newest);
        }
      } catch {
        // Polling failures should not interrupt the current workflow.
      }
    }, 2200);
    return () => { disposed = true; window.clearInterval(timer); };
  }, [activeProject]);

  useEffect(() => {
    const timer = window.setInterval(() => {
      api.health().then(setHealth).catch(() => setHealth((current) => current ? { ...current, ok: false, message: "ComfyUI 连接中断" } : current));
    }, 12000);
    return () => window.clearInterval(timer);
  }, []);

  useEffect(() => {
    if (!notice) return;
    const timer = window.setTimeout(() => setNotice(""), 4200);
    return () => window.clearTimeout(timer);
  }, [notice]);

  const counts = useMemo(() => ({
    assets: assets.length,
    running: jobs.filter((job) => job.status === "running" || job.status === "queued").length,
    failed: jobs.filter((job) => job.status === "failed").length,
  }), [assets, jobs]);

  const createProject = useCallback(async (name: string) => {
    const project = await api.createProject({ name });
    setProjects((current) => [project, ...current]);
    setActiveProject(project);
  }, []);

  const generate = useCallback(async (request: GenerationRequest) => {
    const created = await api.generate(request);
    setJobs((current) => [...created, ...current]);
    setNotice(`已提交 ${created.length} 个生成任务`);
    setQueueOpen(true);
  }, []);

  const uploadReference = useCallback(async (file: File) => {
    if (!activeProject) throw new Error("请先选择项目");
    const asset = await api.uploadAsset(activeProject.id, file, "reference");
    setAssets((current) => [asset, ...current]);
    return asset;
  }, [activeProject]);

  const runTool = useCallback(async (request: ToolRunRequest) => {
    const job = await api.runTool(request);
    setJobs((current) => [job, ...current]);
    setNotice(`已提交：${job.label}`);
    setQueueOpen(true);
  }, []);

  const handleAssetUpdated = useCallback((updated: StudioAsset) => {
    setAssets((current) => current.map((item) => item.id === updated.id ? updated : item));
    setActiveAsset((current) => current?.id === updated.id ? updated : current);
  }, []);

  const deleteAsset = useCallback(async (asset: StudioAsset) => {
    await api.deleteAsset(asset.id);
    setAssets((current) => current.filter((item) => item.id !== asset.id));
    setTrashAssets((current) => [asset, ...current.filter((item) => item.id !== asset.id)]);
    setActiveAsset((current) => current?.id === asset.id ? undefined : current);
    setNotice("已移入回收站，可在资产库恢复");
  }, []);

  const restoreAsset = useCallback(async (asset: StudioAsset) => {
    const restored = await api.restoreAsset(asset.id);
    setTrashAssets((current) => current.filter((item) => item.id !== asset.id));
    setAssets((current) => current.some((item) => item.id === asset.id) ? current : [restored, ...current]);
    setNotice(`已恢复「${restored.name}」`);
  }, []);

  const purgeAsset = useCallback(async (asset: StudioAsset) => {
    await api.deleteAsset(asset.id, true);
    setTrashAssets((current) => current.filter((item) => item.id !== asset.id));
    setNotice("已彻底删除");
  }, []);

  const purgeAllTrashed = useCallback(async (projectId: string) => {
    const result = await api.purgeAllTrashed(projectId);
    setTrashAssets([]);
    setNotice(result.removed > 0 ? `已彻底删除 ${result.removed} 个资产` : "回收站已是空的");
  }, []);

  const cancelJob = useCallback(async (job: StudioJob) => {
    const updated = await api.cancelJob(job.id);
    setJobs((current) => current.map((item) => item.id === updated.id ? updated : item));
  }, []);

  const useAsReference = useCallback((asset: StudioAsset) => {
    setView("create");
    setReferencePreset(undefined);
    window.setTimeout(() => setReferencePreset(asset), 0);
  }, []);

  const useTemplate = useCallback((template: StudioTemplate) => {
    setView("create");
    setTemplatePreset(template);
  }, []);

  const continueWithTool = useCallback((asset: StudioAsset, tool: "crop" | "cutout" | "upscale" | "text-edit" | "local-edit") => {
    setActiveAsset(asset);
    setToolPreset({ assetId: asset.id, tool, nonce: Date.now() });
    setView("tools");
  }, []);

  return (
    <div className="app-shell rail-mode">
      <aside className="sidebar is-rail">
        <div className="brand-block">
          <div className="brand-glyph"><span>G</span></div>
          <div><strong>GAME UI</strong><small>STUDIO / AI WORKBENCH</small></div>
        </div>

        <nav className="nav-list">
          <span className="nav-caption">工作区</span>
          {nav.map((item) => (
            <button key={item.key} className={`nav-item ${view === item.key ? "active" : ""}`} onClick={() => setView(item.key)}>
              <span className="nav-icon"><Icon name={item.icon} size={18} /></span>
              <span><strong>{item.label}</strong><small>{item.hint}</small></span>
              {item.key === "assets" && counts.assets ? <b>{counts.assets}</b> : null}
              {item.key === "create" && counts.running ? <b className="live-badge">{counts.running}</b> : null}
            </button>
          ))}
        </nav>

        <div className="sidebar-spacer" />
        <div className="rail-foot">
          <span
            className={`rail-foot-status ${serverReady ? "online" : ""}`}
            data-tip={serverReady
              ? `ComfyUI 已就绪 · ${health?.gpu || ""}`
              : health?.message || "ComfyUI 未连接"}
          >
            <i />
          </span>
          <button
            className="rail-foot-button"
            data-tip={theme === "dark" ? "切换到亮色主题" : "切换到暗色主题"}
            onClick={() => setTheme((current) => current === "dark" ? "light" : "dark")}
            aria-label="切换主题"
          >
            <Icon name={theme === "dark" ? "sun" : "moon"} size={16} />
          </button>
          <a className="rail-foot-button" data-tip="打开 ComfyUI" href={comfyUrl} target="_blank" rel="noreferrer">
            <Icon name="cpu" size={16} />
          </a>
        </div>
        <div className="sidebar-stats">          <span className="eyebrow">LOCAL RUNTIME</span>
          <div className={`runtime-card ${serverReady ? "online" : "offline"}`}>
            <span className="runtime-dot" />
            <div><strong>{serverReady ? "ComfyUI 已就绪" : "ComfyUI 未连接"}</strong><small>{health?.gpu || "等待服务状态"}</small></div>
          </div>
          <div className="side-stat-row"><span>生成后端</span><b>{health?.readyBackends?.length ? health.readyBackends.join(" + ") : "—"}</b></div>
          <div className="side-stat-row"><span>本地任务</span><b>{counts.running ? `${counts.running} 进行中` : "空闲"}</b></div>
        </div>

        <div className="sidebar-footer">
          <span>本地优先 · 不上传作品</span>
          <a href={comfyUrl} target="_blank" rel="noreferrer"><Icon name="settings" size={14} /> 打开 ComfyUI</a>
        </div>
      </aside>

      <main className="main-shell">
        <header className={`topbar ${view === "create" ? "is-overlay" : ""}`}>
          <ProjectSwitcher projects={projects} activeProject={activeProject} onSelect={setActiveProject} onCreate={createProject} />
          <div className="topbar-right">
            <button
              className="top-action theme-toggle"
              onClick={() => setTheme((current) => current === "dark" ? "light" : "dark")}
              aria-label={theme === "dark" ? "切换到明亮主题" : "切换到暗色主题"}
            >
              <Icon name={theme === "dark" ? "sun" : "moon"} size={16} />
              {theme === "dark" ? "明亮" : "暗色"}
            </button>
            <button
              className="top-action"
              onClick={async () => {
                try {
                  if (isWebView) {
                    await api.openInBrowser();
                    setNotice("已在默认浏览器打开");
                  } else {
                    await navigator.clipboard.writeText(window.location.href);
                    setNotice("创作台地址已复制");
                  }
                } catch (error) {
                  setNotice(error instanceof Error ? error.message : "操作失败");
                }
              }}
            >
              <Icon name={isWebView ? "expand" : "download"} size={16} /> {isWebView ? "浏览器打开" : "复制地址"}
            </button>
            <a className="top-action" href={comfyUrl} target="_blank" rel="noreferrer"><Icon name="cpu" size={16} /> ComfyUI</a>
            <div className={`health-chip ${serverReady ? "healthy" : "unhealthy"}`}>
              <span />
              {serverReady ? "服务正常" : "服务离线"}
            </div>
          </div>
        </header>

        {loading ? (
          <div className="loading-screen"><Spinner label="正在连接本地创作服务" /></div>
        ) : (
          <div className="viewport">
            {view === "create" && activeProject ? (
              <div className="create-with-queue">
                <CreateView
                  key={activeProject.id}
                  projectId={activeProject.id}
                  projectName={activeProject.name}
                  assets={assets}
                  jobs={jobs}
                  templates={templates}
                  activeAsset={activeAsset}
                  focusAssetRequest={focusAssetRequest}
                  referencePreset={referencePreset}
                  template={templatePreset}
                  onTemplateConsumed={() => setTemplatePreset(undefined)}
                  onGenerate={generate}
                  onUploadReference={uploadReference}
                  onRunTool={runTool}
                  onAssetUpdated={handleAssetUpdated}
                  onOpenTool={continueWithTool}
                  onDeleteAsset={deleteAsset}
                  onSelectAsset={(asset) => selectAsset(asset, false)}
                  onNotify={setNotice}
                  serverReady={serverReady}
                  readyBackends={health?.readyBackends || []}
                  queueOpen={queueOpen}
                  onToggleQueue={() => setQueueOpen((current) => !current)}
                  runningJobs={counts.running}
                />
                <JobQueue
                  jobs={jobs}
                  assets={assets}
                  activeAssetId={activeAsset?.id}
                  onSelectAsset={selectAsset}
                  onCancel={cancelJob}
                  open={queueOpen}
                  onClose={() => setQueueOpen(false)}
                />
              </div>
            ) : null}

            {view === "assets" && activeProject ? (
              <AssetLibrary
                assets={assets}
                trashAssets={trashAssets}
                jobs={jobs}
                onDelete={deleteAsset}
                onRestore={restoreAsset}
                onPurge={purgeAsset}
                onPurgeAll={purgeAllTrashed}
                projectId={activeProject.id}
                onUseAsReference={useAsReference}
                onContinue={continueWithTool}
              />
            ) : null}
            {view === "tools" && activeProject ? <ToolsView projectId={activeProject.id} assets={assets} onRun={runTool} preset={toolPreset} /> : null}
            {view === "decompose" && activeProject ? (
              <DecomposeView projectId={activeProject.id} assets={assets} onRun={runTool} onUpload={uploadReference} />
            ) : null}
            {view === "templates" ? <TemplatesView templates={templates} onUse={useTemplate} /> : null}
          </div>
        )}
      </main>

      {notice ? <div className="toast"><Icon name="check" size={15} /> {notice}</div> : null}
    </div>
  );
}

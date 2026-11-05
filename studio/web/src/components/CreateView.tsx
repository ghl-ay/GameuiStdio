import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type DragEvent as ReactDragEvent } from "react";
import {
  Background,
  BackgroundVariant,
  MiniMap,
  ReactFlow,
  ReactFlowProvider,
  useNodesState,
  useReactFlow,
  type Node,
  type NodeProps,
  type NodeTypes,
  type Viewport,
} from "@xyflow/react";
import type { GenerationRequest, StudioAsset, StudioTemplate, ToolRunRequest } from "../types";
import { kindLabel } from "./AssetCard";
import { Spinner } from "./Common";
import { Icon } from "./Icons";

const modes: Array<{ value: GenerationRequest["mode"]; label: string; note: string; needsRef?: boolean; textOnly?: boolean }> = [
  { value: "page", label: "UI 页面", note: "整屏视觉稿" },
  { value: "component", label: "组件", note: "按钮 / 图标 / 道具" },
  { value: "panel", label: "九宫格", note: "弹窗 / 面板底板" },
  { value: "character", label: "角色设计", note: "立绘 / 角色设定" },
  { value: "qwen21", label: "文本生图", note: "纯文字 / 无参考", textOnly: true },
  { value: "reference", label: "参考构图", note: "保留参考布局", needsRef: true },
  { value: "qwen21-edit", label: "参考改图", note: "多图风格与编辑", needsRef: true },
];

const aspects = [
  { value: "16:9", label: "16:9" },
  { value: "1:1", label: "1:1" },
  { value: "4:3", label: "4:3" },
  { value: "3:4", label: "3:4" },
  { value: "9:16", label: "9:16" },
  { value: "21:9", label: "21:9" },
];

const outpaintRatios = ["1:1", "4:3", "3:4", "16:9", "9:16"];

const quickPromptsByMode: Partial<Record<GenerationRequest["mode"], string[]>> = {
  page: ["深色木质 + 金色描边的奇幻 UI 页面，留出文字位置，不要生成文字"],
  component: ["一个独立技能图标，强烈轮廓，纯洋红背景，方便后续抠图"],
  panel: ["方形九宫格面板，四角装饰稳定，中间区域保持干净"],
  character: [
    "一个原创 Q 版小鸡战士，全身角色立绘，清晰轮廓，中性背景，角色设定图，不要 UI",
    "风格化角色全身立绘，正面和侧面特征一致，清晰服装结构与配色，干净背景，不要界面",
  ],
  qwen21: ["一位风格化角色站在简洁背景中，全身构图，明确服装、材质和轮廓光"],
  reference: ["严格保留参考图的布局结构，只替换主题、材质和配色"],
  "qwen21-edit": ["保留参考图角色的识别特征，将服装升级为战斗装备，保持原画风，不要 UI"],
};

const defaultAspectForMode: Partial<Record<GenerationRequest["mode"], string>> = {
  page: "16:9",
  component: "1:1",
  panel: "1:1",
  character: "3:4",
  qwen21: "1:1",
  reference: "16:9",
};

const modelOptions: Array<{ value: GenerationRequest["model"]; label: string; backend?: "flux3" | "qwen21" }> = [
  { value: "auto", label: "自动" },
  { value: "flux3", label: "FLUX 3", backend: "flux3" },
  { value: "qwen21", label: "Qwen 2.1", backend: "qwen21" },
];

const favoriteStorageKey = "game-ui-studio-prompt-favorites";
const canvasStoragePrefix = "game-ui-studio-canvas-v2";

interface PromptFavorite {
  id: string;
  name: string;
  prompt: string;
  mode: GenerationRequest["mode"];
  model: GenerationRequest["model"];
}

interface SavedCanvasNode {
  id: string;
  x: number;
  y: number;
  width?: number;
  height?: number;
  zIndex?: number;
}

interface SavedCanvasLayout {
  nodes: SavedCanvasNode[];
  viewport?: Viewport;
}

type ImageCanvasNode = Node<{ assetId: string }, "imageCard">;
type ImageAction = "reference" | "variant" | "cutout" | "upscale" | "style" | "outpaint" | "local-edit";

interface CanvasActionContextValue {
  assetMap: Map<string, StudioAsset>;
  activeAssetId?: string;
  onAction: (action: ImageAction, asset: StudioAsset) => void;
}

const CanvasActionContext = createContext<CanvasActionContextValue | null>(null);

function loadFavorites(): PromptFavorite[] {
  try {
    const raw = window.localStorage.getItem(favoriteStorageKey);
    if (!raw) return [];
    const parsed = JSON.parse(raw) as PromptFavorite[];
    return Array.isArray(parsed) ? parsed.filter((item) => typeof item?.prompt === "string").slice(0, 20) : [];
  } catch {
    return [];
  }
}

function mentionsReferenceImage(text: string) {
  return /(图中的|图中|这张图|该图|原图|参考图|保留.{0,8}(特征|形象|风格|构图)|基于这张|修改图中)/.test(text);
}

function loadCanvasLayout(projectId: string): SavedCanvasLayout | null {
  try {
    const raw = window.localStorage.getItem(`${canvasStoragePrefix}:${projectId}`);
    if (!raw) return null;
    const parsed = JSON.parse(raw) as SavedCanvasLayout;
    if (!Array.isArray(parsed?.nodes)) return null;
    return parsed;
  } catch {
    return null;
  }
}

function nodeDimensions(asset: StudioAsset) {
  const sourceWidth = asset.width || 1024;
  const sourceHeight = asset.height || 1024;
  let width = Math.min(390, Math.max(240, sourceWidth / 3));
  let height = Math.round(width * sourceHeight / sourceWidth);
  if (height > 430) {
    height = 430;
    width = Math.round(height * sourceWidth / sourceHeight);
  }
  if (height < 150) {
    height = 150;
    width = Math.round(height * sourceWidth / sourceHeight);
  }
  return { width: Math.max(180, width), height: Math.max(130, height) };
}

function makeImageNode(asset: StudioAsset, position: { x: number; y: number }, selected = false): ImageCanvasNode {
  const size = nodeDimensions(asset);
  return {
    id: asset.id,
    type: "imageCard",
    position,
    selected,
    style: { width: size.width, height: size.height },
    data: { assetId: asset.id },
  };
}

function ImageCardNode({ data, selected }: NodeProps<ImageCanvasNode>) {
  const context = useContext(CanvasActionContext);
  const asset = context?.assetMap.get(data.assetId);
  if (!context || !asset) return null;

  const action = (next: ImageAction) => (event: React.MouseEvent) => {
    event.stopPropagation();
    context.onAction(next, asset);
  };

  return (
    <div className={`canvas-image-card ${selected ? "is-selected" : ""} ${context.activeAssetId === asset.id ? "is-active" : ""}`}>
      <div className="canvas-image-head">
        <span>{kindLabel(asset.kind)}</span>
        <span>{asset.width && asset.height ? `${asset.width} × ${asset.height}` : "IMAGE"}</span>
      </div>
      <img src={asset.fileUrl} alt={asset.name} draggable={false} loading="lazy" />
      <div className="canvas-image-caption">{asset.name}</div>
      <div className="canvas-image-actions nodrag nopan" onPointerDown={(event) => event.stopPropagation()}>
        <button title="用作参考图" onClick={action("reference")}><Icon name="layers" size={14} /></button>
        <button title="生成变体" onClick={action("variant")}><Icon name="refresh" size={14} /></button>
        <button title="一键抠图" onClick={action("cutout")}><Icon name="scissors" size={14} /></button>
        <button title="高清放大" onClick={action("upscale")}><Icon name="grid" size={14} /></button>
        <button title="风格调整" onClick={action("style")}><Icon name="palette" size={14} /></button>
        <button title="生成式扩图" onClick={action("outpaint")}><Icon name="expand" size={14} /></button>
        <button title="局部重绘" onClick={action("local-edit")}><Icon name="brush" size={14} /></button>
        <a href={asset.fileUrl} download={asset.fileName} title="下载" onPointerDown={(event) => event.stopPropagation()}><Icon name="download" size={14} /></a>
      </div>
    </div>
  );
}

const nodeTypes: NodeTypes = { imageCard: ImageCardNode };

function CanvasWorkspace({
  projectId,
  projectName,
  assets,
  activeAsset,
  focusAssetRequest,
  referencePreset,
  template,
  onTemplateConsumed,
  onGenerate,
  onUploadReference,
  onRunTool,
  onOpenTool,
  onSelectAsset,
  serverReady,
  readyBackends,
  queueOpen,
  onToggleQueue,
  runningJobs,
}: {
  projectId: string;
  projectName: string;
  assets: StudioAsset[];
  activeAsset?: StudioAsset;
  focusAssetRequest?: { assetId: string; token: number };
  referencePreset?: StudioAsset;
  template?: StudioTemplate;
  onTemplateConsumed: () => void;
  onGenerate: (request: GenerationRequest) => Promise<void>;
  onUploadReference: (file: File) => Promise<StudioAsset>;
  onRunTool: (request: ToolRunRequest) => Promise<void>;
  onOpenTool: (asset: StudioAsset, tool: "local-edit" | "cutout" | "upscale" | "crop") => void;
  onSelectAsset: (asset: StudioAsset) => void;
  serverReady: boolean;
  readyBackends: string[];
  queueOpen: boolean;
  onToggleQueue: () => void;
  runningJobs: number;
}) {
  const initialLayout = useMemo(() => loadCanvasLayout(projectId), [projectId]);
  const initialNodes = useMemo<ImageCanvasNode[]>(() => {
    if (!initialLayout) return [];
    return initialLayout.nodes.map((node) => ({
      id: node.id,
      type: "imageCard" as const,
      position: { x: node.x, y: node.y },
      style: {
        width: node.width || 320,
        height: node.height || 260,
        zIndex: node.zIndex,
      },
      data: { assetId: node.id },
    }));
  }, [initialLayout]);
  const [nodes, setNodes, onNodesChange] = useNodesState<ImageCanvasNode>(initialNodes);
  const [viewport, setViewport] = useState<Viewport>(initialLayout?.viewport || { x: 0, y: 0, zoom: 1 });
  const [mode, setMode] = useState<GenerationRequest["mode"]>("page");
  const [model, setModel] = useState<GenerationRequest["model"]>("auto");
  const [prompt, setPrompt] = useState("");
  const [negativePrompt, setNegativePrompt] = useState("");
  const [aspect, setAspect] = useState("16:9");
  const [count, setCount] = useState(1);
  const [seed, setSeed] = useState(42);
  const [steps, setSteps] = useState(25);
  const [megapixels, setMegapixels] = useState(1);
  const [referenceIds, setReferenceIds] = useState<string[]>([]);
  const [advanced, setAdvanced] = useState(false);
  const [libraryOpen, setLibraryOpen] = useState(false);
  const [uploading, setUploading] = useState(false);
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState("");
  const [favorites, setFavorites] = useState<PromptFavorite[]>(loadFavorites);
  const [toolPanel, setToolPanel] = useState<{ kind: "style" | "outpaint"; assetId: string; prompt: string; ratio: string } | null>(null);
  const [toolBusy, setToolBusy] = useState(false);
  const [actionBusy, setActionBusy] = useState<string | null>(null);
  const promptRef = useRef<HTMLTextAreaElement>(null);
  const fileInputRef = useRef<HTMLInputElement>(null);
  const fitOnceRef = useRef(Boolean(initialLayout?.viewport));
  const rf = useReactFlow();

  const assetMap = useMemo(() => new Map(assets.map((asset) => [asset.id, asset])), [assets]);
  const referenceAssets = useMemo(
    () => referenceIds.map((id) => assetMap.get(id)).filter((asset): asset is StudioAsset => Boolean(asset)),
    [assetMap, referenceIds],
  );
  const activeMode = modes.find((item) => item.value === mode) || modes[0];
  const selectedModel = modelOptions.find((item) => item.value === model) || modelOptions[0];
  const modelReady = !selectedModel.backend || readyBackends.includes(selectedModel.backend);
  const needsReferenceForPrompt = Boolean(activeMode.textOnly && referenceAssets.length === 0 && mentionsReferenceImage(prompt));
  const canGenerate = prompt.trim().length > 0 && (!activeMode.needsRef || referenceAssets.length > 0) && !needsReferenceForPrompt && serverReady && modelReady && !submitting;
  useEffect(() => {
    if (!focusAssetRequest) return;
    const timer = window.setTimeout(() => {
      const node = rf.getNode(focusAssetRequest.assetId);
      if (!node) return;
      const width = node.measured?.width ?? (typeof node.style?.width === "number" ? node.style.width : 320);
      const height = node.measured?.height ?? (typeof node.style?.height === "number" ? node.style.height : 260);
      rf.setCenter(node.position.x + width / 2, node.position.y + height / 2, {
        zoom: Math.max(rf.getZoom(), 0.55),
        duration: 420,
      });
    }, 80);
    return () => window.clearTimeout(timer);
  }, [focusAssetRequest, rf]);

  const toolAsset = toolPanel ? assetMap.get(toolPanel.assetId) : undefined;

  const focusPrompt = useCallback(() => window.setTimeout(() => promptRef.current?.focus(), 30), []);

  useEffect(() => {
    setNodes((current) => {
      const validIds = new Set(assets.map((asset) => asset.id));
      const kept = current.filter((node) => validIds.has(node.id));
      const existing = new Set(kept.map((node) => node.id));
      const missing = assets.filter((asset) => !existing.has(asset.id));
      if (!missing.length) return kept;

      const canvasCenter = rf.screenToFlowPosition({ x: window.innerWidth * 0.52, y: window.innerHeight * 0.48 });
      const useGrid = kept.length === 0;
      const additions = missing.map((asset, index) => {
        const size = nodeDimensions(asset);
        const position = useGrid
          ? { x: 90 + (index % 4) * 360, y: 100 + Math.floor(index / 4) * 390 }
          : { x: canvasCenter.x - size.width / 2 + index * 34, y: canvasCenter.y - size.height / 2 + index * 28 };
        return makeImageNode(asset, position, index === missing.length - 1);
      });
      return [...kept, ...additions];
    });
  }, [assets, rf, setNodes]);

  useEffect(() => {
    const timer = window.setTimeout(() => {
      const saved: SavedCanvasLayout = {
        nodes: nodes.map((node) => ({
          id: node.id,
          x: node.position.x,
          y: node.position.y,
          width: typeof node.style?.width === "number" ? node.style.width : node.measured?.width,
          height: typeof node.style?.height === "number" ? node.style.height : node.measured?.height,
          zIndex: typeof node.style?.zIndex === "number" ? node.style.zIndex : undefined,
        })),
        viewport,
      };
      try { window.localStorage.setItem(`${canvasStoragePrefix}:${projectId}`, JSON.stringify(saved)); } catch { /* ignore */ }
    }, 450);
    return () => window.clearTimeout(timer);
  }, [nodes, projectId, viewport]);

  useEffect(() => {
    if (fitOnceRef.current || nodes.length === 0) return;
    fitOnceRef.current = true;
    window.setTimeout(() => rf.fitView({ padding: 0.22, duration: 350 }), 120);
  }, [nodes.length, rf]);

  useEffect(() => {
    if (!referencePreset) return;
    setReferenceIds((current) => current.includes(referencePreset.id) ? current : [...current, referencePreset.id]);
    setMode("qwen21-edit");
    focusPrompt();
  }, [focusPrompt, referencePreset]);

  useEffect(() => {
    if (!template) return;
    setMode(template.mode);
    setAspect(template.aspect);
    setPrompt(template.prompt);
    setError("");
    onTemplateConsumed();
    focusPrompt();
  }, [focusPrompt, onTemplateConsumed, template]);

  useEffect(() => {
    if (mode === "qwen21" && referenceAssets.length > 0) setMode("qwen21-edit");
  }, [mode, referenceAssets.length]);

  function chooseMode(next: GenerationRequest["mode"]) {
    setMode(next);
    setError("");
    const nextAspect = defaultAspectForMode[next];
    if (nextAspect) setAspect(nextAspect);
  }

  function addReference(asset: StudioAsset) {
    setReferenceIds((current) => current.includes(asset.id) ? current : [...current, asset.id]);
    chooseMode("qwen21-edit");
    focusPrompt();
  }

  async function uploadFile(file: File, dropPoint?: { x: number; y: number }) {
    setUploading(true);
    setError("");
    try {
      const asset = await onUploadReference(file);
      addReference(asset);
      const size = nodeDimensions(asset);
      const position = dropPoint || { x: window.innerWidth * 0.5 - size.width / 2, y: window.innerHeight * 0.45 - size.height / 2 };
      setNodes((current) => current.some((node) => node.id === asset.id) ? current : [...current, makeImageNode(asset, position, true)]);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "图片上传失败");
    } finally {
      setUploading(false);
    }
  }

  async function submitGeneration() {
    if (!canGenerate) return;
    setSubmitting(true);
    setError("");
    try {
      await onGenerate({
        projectId,
        mode,
        model,
        prompt: prompt.trim(),
        negativePrompt: negativePrompt.trim(),
        aspect,
        megapixels,
        count,
        seed,
        steps,
        inputAssetIds: referenceAssets.map((asset) => asset.id),
      });
      if (!queueOpen) onToggleQueue();
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "提交生成失败");
    } finally {
      setSubmitting(false);
    }
  }

  function saveFavorite() {
    const text = prompt.trim();
    if (!text) return;
    const next = [{ id: `${Date.now()}`, name: text.slice(0, 26), prompt: text, mode, model }, ...favorites.filter((item) => item.prompt !== text)].slice(0, 20);
    setFavorites(next);
    window.localStorage.setItem(favoriteStorageKey, JSON.stringify(next));
  }

  function useFavorite(favorite: PromptFavorite) {
    setPrompt(favorite.prompt);
    chooseMode(favorite.mode);
    setModel(favorite.model);
    focusPrompt();
  }

  function inspiration() {
    const options = quickPromptsByMode[mode] || quickPromptsByMode.qwen21 || [];
    setPrompt(options[Math.floor(Math.random() * options.length)] || "");
    focusPrompt();
  }

  async function generateVariation(asset: StudioAsset) {
    setActionBusy(asset.id);
    setError("");
    try {
      await onGenerate({
        projectId,
        mode: "qwen21-edit",
        model: model === "flux3" ? "flux3" : "qwen21",
        prompt: "保持参考图的主体、构图和整体风格，生成一个自然的变化版本，不要 UI、文字、水印或拼贴。",
        negativePrompt: "",
        aspect,
        megapixels,
        count: 1,
        seed: -1,
        steps,
        inputAssetIds: [asset.id],
      });
      if (!queueOpen) onToggleQueue();
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "生成变体失败");
    } finally {
      setActionBusy(null);
    }
  }

  async function runOneClickTool(tool: "cutout" | "upscale", asset: StudioAsset) {
    setActionBusy(asset.id);
    setError("");
    try {
      await onRunTool({ projectId, assetId: asset.id, tool, scale: tool === "upscale" ? 2 : undefined });
      if (!queueOpen) onToggleQueue();
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "工具任务提交失败");
    } finally {
      setActionBusy(null);
    }
  }

  function openToolPanel(kind: "style" | "outpaint", asset: StudioAsset) {
    setToolPanel({ kind, assetId: asset.id, prompt: kind === "style" ? "保持主体、构图与细节，将画面调整为：" : "自然延续原图场景，扩展画面边界。", ratio: "16:9" });
  }

  async function submitToolPanel() {
    if (!toolPanel || !toolAsset) return;
    setToolBusy(true);
    setError("");
    try {
      if (toolPanel.kind === "style") {
        await onRunTool({ projectId, assetId: toolAsset.id, tool: "restyle", prompt: toolPanel.prompt.trim() });
      } else {
        await onRunTool({ projectId, assetId: toolAsset.id, tool: "outpaint", prompt: toolPanel.prompt.trim(), outpaintRatio: toolPanel.ratio });
      }
      setToolPanel(null);
      if (!queueOpen) onToggleQueue();
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "工具任务提交失败");
    } finally {
      setToolBusy(false);
    }
  }

  const handleImageAction = useCallback((action: ImageAction, asset: StudioAsset) => {
    if (action === "reference") addReference(asset);
    if (action === "variant") void generateVariation(asset);
    if (action === "cutout" || action === "upscale") void runOneClickTool(action, asset);
    if (action === "style" || action === "outpaint") openToolPanel(action, asset);
    if (action === "local-edit") onOpenTool(asset, "local-edit");
  }, [onOpenTool, referenceIds, model, aspect, megapixels, steps, queueOpen, prompt]);

  const actionContext = useMemo(() => ({ assetMap, activeAssetId: activeAsset?.id, onAction: handleImageAction }), [activeAsset?.id, assetMap, handleImageAction]);

  function arrangeNodes() {
    const ordered = [...nodes].sort((a, b) => a.id.localeCompare(b.id));
    setNodes(ordered.map((node, index) => ({
      ...node,
      position: { x: 90 + (index % 4) * 360, y: 90 + Math.floor(index / 4) * 390 },
    })));
    window.setTimeout(() => rf.fitView({ padding: 0.2, duration: 350 }), 60);
  }

  function handleDrop(event: ReactDragEvent<HTMLDivElement>) {
    event.preventDefault();
    const assetId = event.dataTransfer.getData("application/x-game-ui-asset");
    const position = rf.screenToFlowPosition({ x: event.clientX, y: event.clientY });
    if (assetId) {
      const asset = assetMap.get(assetId);
      if (asset) {
        setNodes((current) => current.some((node) => node.id === asset.id) ? current : [...current, makeImageNode(asset, position, true)]);
        addReference(asset);
      }
      return;
    }
    const file = event.dataTransfer.files?.[0];
    if (file) void uploadFile(file, position);
  }

  return (
    <CanvasActionContext.Provider value={actionContext}>
      <section
        className="free-canvas-shell"
        onDragOver={(event) => event.preventDefault()}
        onDrop={handleDrop}
      >
        <ReactFlow
          nodes={nodes}
          nodeTypes={nodeTypes}
          onNodesChange={onNodesChange}
          elementsSelectable={false}
          onNodeClick={(_, node) => {
            const asset = assetMap.get(node.id);
            if (asset) onSelectAsset(asset);
          }}
          onMoveEnd={(_, nextViewport) => setViewport(nextViewport)}
          defaultViewport={initialLayout?.viewport || { x: 0, y: 0, zoom: 1 }}
          minZoom={0.12}
          maxZoom={2.5}
          panOnScroll
          selectionOnDrag={false}
          deleteKeyCode={["Backspace", "Delete"]}
          proOptions={{ hideAttribution: true }}
          className="studio-flow"
        >
          <Background variant={BackgroundVariant.Dots} gap={26} size={1.2} color="var(--canvas-dot)" />
          {!queueOpen ? <MiniMap pannable zoomable className="canvas-minimap" nodeColor={() => "#5879a5"} maskColor="rgba(7,10,16,0.62)" /> : null}
        </ReactFlow>

        <div className="canvas-topbar">
          <div className="canvas-topbar-group">
            <button className={`canvas-tool-button ${libraryOpen ? "active" : ""}`} onClick={() => setLibraryOpen((value) => !value)}>
              <Icon name="image" size={15} /> 素材
            </button>
            <button className="canvas-tool-button" onClick={() => fileInputRef.current?.click()} disabled={uploading}>
              <Icon name="upload" size={15} /> {uploading ? "上传中" : "添加图片"}
            </button>
            <button className="canvas-tool-button" onClick={() => rf.fitView({ padding: 0.22, duration: 300 })}>
              <Icon name="expand" size={15} /> 适配
            </button>
            <button className="canvas-tool-button" onClick={arrangeNodes}>
              <Icon name="grid" size={15} /> 整理
            </button>
          </div>
          <div className="canvas-topbar-group">
            <span className={`canvas-runtime ${serverReady ? "online" : ""}`}><i />{serverReady ? "后端就绪" : "后端离线"}</span>
            <button className={`canvas-tool-button queue-toggle ${queueOpen ? "active" : ""}`} onClick={onToggleQueue}>
              <Icon name="history" size={15} /> 任务 {runningJobs > 0 ? <b>{runningJobs}</b> : null}
            </button>
          </div>
        </div>

        <div className="canvas-zoom-stack">
          <button onClick={() => rf.zoomIn({ duration: 180 })} title="放大">+</button>
          <button onClick={() => rf.zoomOut({ duration: 180 })} title="缩小">−</button>
          <button onClick={() => rf.fitView({ padding: 0.22, duration: 300 })} title="适配画布"><Icon name="expand" size={14} /></button>
        </div>

        {libraryOpen ? (
          <aside className="canvas-library-panel">
            <header>
              <div><span className="eyebrow">ASSETS</span><strong>拖入画布</strong></div>
              <button onClick={() => setLibraryOpen(false)}><Icon name="close" size={14} /></button>
            </header>
            <div className="canvas-library-grid">
              {assets.slice(0, 40).map((asset) => (
                <button
                  key={asset.id}
                  draggable
                  onDragStart={(event) => event.dataTransfer.setData("application/x-game-ui-asset", asset.id)}
                  onClick={() => addReference(asset)}
                  title={`${asset.name} · 点击设为参考图，拖入画布`}
                >
                  <img src={asset.fileUrl} alt={asset.name} loading="lazy" />
                </button>
              ))}
            </div>
          </aside>
        ) : null}

        {toolPanel && toolAsset ? (
          <div className="canvas-tool-popover">
            <header>
              <div>
                <span className="eyebrow">{toolPanel.kind === "style" ? "STYLE EDIT" : "GENERATIVE EXPAND"}</span>
                <strong>{toolPanel.kind === "style" ? "风格调整" : "生成式扩图"}</strong>
              </div>
              <button onClick={() => setToolPanel(null)}><Icon name="close" size={14} /></button>
            </header>
            <div className="canvas-tool-target">
              <img src={toolAsset.fileUrl} alt={toolAsset.name} />
              <div><strong>{toolAsset.name}</strong><span>{toolAsset.width} × {toolAsset.height}</span></div>
            </div>
            {toolPanel.kind === "outpaint" ? (
              <div className="canvas-tool-field">
                <label>扩图比例</label>
                <div className="canvas-ratio-row">
                  {outpaintRatios.map((ratio) => (
                    <button key={ratio} className={toolPanel.ratio === ratio ? "active" : ""} onClick={() => setToolPanel((current) => current ? { ...current, ratio } : current)}>{ratio}</button>
                  ))}
                </div>
              </div>
            ) : null}
            <label className="canvas-tool-field">
              <span>{toolPanel.kind === "style" ? "风格要求" : "扩展内容"}</span>
              <textarea value={toolPanel.prompt} onChange={(event) => setToolPanel((current) => current ? { ...current, prompt: event.target.value } : current)} />
            </label>
            <button className="canvas-tool-submit" onClick={submitToolPanel} disabled={toolBusy || !toolPanel.prompt.trim()}>
              {toolBusy ? <Spinner label="提交中" /> : <><Icon name="spark" size={15} /> 提交任务</>}
            </button>
          </div>
        ) : null}

        <div className="prompt-dock-wrap">
          <form className="prompt-dock" onSubmit={(event) => { event.preventDefault(); void submitGeneration(); }}>
            {referenceAssets.length ? (
              <div className="dock-reference-row">
                <span>参考图</span>
                {referenceAssets.map((asset, index) => (
                  <div className="dock-reference" key={asset.id}>
                    <img src={asset.fileUrl} alt={asset.name} />
                    <b>{index + 1}</b>
                    <button type="button" onClick={() => setReferenceIds((current) => current.filter((id) => id !== asset.id))}><Icon name="close" size={10} /></button>
                  </div>
                ))}
                <button type="button" className="dock-add-reference" onClick={() => fileInputRef.current?.click()}><Icon name="plus" size={14} /></button>
              </div>
            ) : null}

            <div className="dock-prompt-row">
              <textarea
                ref={promptRef}
                value={prompt}
                onChange={(event) => setPrompt(event.target.value)}
                onKeyDown={(event) => {
                  if (event.key === "Enter" && (event.ctrlKey || event.metaKey)) {
                    event.preventDefault();
                    void submitGeneration();
                  }
                }}
                placeholder={mode === "character" ? "描述角色、服装、视角与画风。Ctrl + Enter 生成" : "输入画面描述。Ctrl + Enter 生成"}
                maxLength={2000}
              />
              <button type="submit" className="dock-generate" disabled={!canGenerate}>
                {submitting ? <Spinner label="提交中" /> : <><Icon name="spark" size={17} /><span>生成</span><b>{count}</b></>}
              </button>
            </div>

            <div className="dock-controls-row">
              <div className="dock-controls-left">
                <label className="dock-select-wrap">
                  <span>模式</span>
                  <select value={mode} onChange={(event) => chooseMode(event.target.value as GenerationRequest["mode"])}>
                    {modes.map((item) => <option key={item.value} value={item.value}>{item.label}</option>)}
                  </select>
                </label>
                <label className="dock-select-wrap">
                  <span>模型</span>
                  <select value={model} onChange={(event) => setModel(event.target.value as GenerationRequest["model"])}>
                    {modelOptions.map((item) => (
                      <option key={item.value} value={item.value} disabled={Boolean(item.backend && !readyBackends.includes(item.backend))}>{item.label}</option>
                    ))}
                  </select>
                </label>
                <button type="button" className="dock-mini-button" onClick={inspiration}><Icon name="wand" size={14} /> 灵感</button>
                <button type="button" className="dock-mini-button" onClick={saveFavorite} disabled={!prompt.trim()}><Icon name="spark" size={14} /> 收藏</button>
                <button type="button" className={`dock-mini-button ${advanced ? "active" : ""}`} onClick={() => setAdvanced((value) => !value)}><Icon name="settings" size={14} /> 设置</button>
              </div>
              <div className="dock-controls-right">
                <span>{aspect} · {megapixels} MP · seed {seed}</span>
                <button type="button" className="dock-mini-button" onClick={() => fileInputRef.current?.click()}><Icon name="plus" size={14} /> 参考图</button>
              </div>
            </div>

            {favorites.length ? (
              <div className="dock-favorites">
                {favorites.slice(0, 6).map((favorite) => <button type="button" key={favorite.id} onClick={() => useFavorite(favorite)} title={favorite.prompt}>{favorite.name}</button>)}
              </div>
            ) : null}

            {advanced ? (
              <div className="dock-advanced">
                <div className="dock-advanced-group">
                  <label>比例</label>
                  <div className="dock-aspects">{aspects.map((item) => <button type="button" key={item.value} className={aspect === item.value ? "active" : ""} onClick={() => setAspect(item.value)}>{item.label}</button>)}</div>
                </div>
                <label>数量<select value={count} onChange={(event) => setCount(Number(event.target.value))}><option value={1}>1</option><option value={2}>2</option><option value={3}>3</option><option value={4}>4</option></select></label>
                <label>分辨率<select value={megapixels} onChange={(event) => setMegapixels(Number(event.target.value))}><option value={0.7}>0.7 MP</option><option value={1}>1 MP</option><option value={1.2}>1.2 MP</option></select></label>
                <label>种子<input type="number" value={seed} onChange={(event) => setSeed(Number(event.target.value))} /></label>
                <label>步数<input type="number" min={4} max={80} value={steps} onChange={(event) => setSteps(Number(event.target.value))} /></label>
                <label className="dock-negative">负向提示词<textarea value={negativePrompt} onChange={(event) => setNegativePrompt(event.target.value)} /></label>
              </div>
            ) : null}

            {needsReferenceForPrompt ? <div className="dock-error"><Icon name="alert" size={13} /> 这段描述需要参考图，请上传图片或切换到参考改图。</div> : null}
            {error ? <div className="dock-error"><Icon name="alert" size={13} /> {error}</div> : null}
          </form>
        </div>

        <input ref={fileInputRef} type="file" accept="image/*" hidden multiple onChange={(event) => {
          const files = Array.from(event.target.files || []);
          files.forEach((file) => void uploadFile(file));
          event.target.value = "";
        }} />
      </section>
    </CanvasActionContext.Provider>
  );
}

export function CreateView(props: {
  projectId: string;
  projectName: string;
  assets: StudioAsset[];
  activeAsset?: StudioAsset;
  focusAssetRequest?: { assetId: string; token: number };
  referencePreset?: StudioAsset;
  template?: StudioTemplate;
  onTemplateConsumed: () => void;
  onGenerate: (request: GenerationRequest) => Promise<void>;
  onUploadReference: (file: File) => Promise<StudioAsset>;
  onRunTool: (request: ToolRunRequest) => Promise<void>;
  onOpenTool: (asset: StudioAsset, tool: "local-edit" | "cutout" | "upscale" | "crop") => void;
  onSelectAsset: (asset: StudioAsset) => void;
  serverReady: boolean;
  readyBackends: string[];
  queueOpen: boolean;
  onToggleQueue: () => void;
  runningJobs: number;
}) {
  return (
    <ReactFlowProvider>
      <CanvasWorkspace {...props} />
    </ReactFlowProvider>
  );
}

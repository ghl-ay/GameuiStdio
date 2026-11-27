import {
  createContext,
  useCallback,
  useContext,
  useEffect,
  useMemo,
  useRef,
  useState,
  type DragEvent as ReactDragEvent,
  type MouseEvent as ReactMouseEvent,
} from "react";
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
import { api } from "../api";
import type { GenerationRequest, StudioAsset, StudioJob, StudioTemplate, ToolRunRequest, UiKitPresetSummary } from "../types";
import { studioTemplates } from "../templates";
import { kindLabel } from "./AssetCard";
import { AssetDetailModal } from "./AssetDetailModal";
import { Spinner } from "./Common";
import { CanvasContextMenu, type ContextMenuEntry, type ContextMenuHeader } from "./ContextMenu";
import { Icon } from "./Icons";

const defaultUiKitPresets: UiKitPresetSummary[] = [
  {
    id: "core",
    name: "核心通用套件",
    description: "弹窗面板、信息卡片、主次按钮、进度条、开关与常用圆形图标",
    aspect: "4:3",
    slotCount: 10,
    slotLabels: ["主弹窗面板", "信息卡片框", "主确认按钮", "次级按钮", "角标横幅", "进度血条槽", "滑动开关", "资源货币条", "关闭图标钮", "设置图标钮"],
  },
  {
    id: "hud",
    name: "战斗 HUD 套件",
    description: "角色头像框、血蓝条、Buff 框、小地图框、任务卡与技能快捷槽",
    aspect: "4:3",
    slotCount: 9,
    slotLabels: ["角色头像框", "生命能量条", "Buff 状态框", "小地图框", "任务追踪卡", "战况横幅徽", "大招技能槽", "常规技能槽", "背包快捷钮"],
  },
  {
    id: "shop",
    name: "商店抽卡套件",
    description: "商店标题横幅、代币栏、主推卡、普通商品卡、角标、抽卡徽章与购买按钮",
    aspect: "4:3",
    slotCount: 8,
    slotLabels: ["商店标题栏", "代币资源栏", "精选推荐卡", "标准商品卡", "稀有度角标", "召唤徽章框", "购买主按钮", "刷新辅助钮"],
  },
  {
    id: "icons",
    name: "道具图标 3×3",
    description: "同风格 9 枚孤立游戏道具 / 技能图标（3×3 均匀网格）",
    aspect: "1:1",
    slotCount: 9,
    slotLabels: ["图标 1", "图标 2", "图标 3", "图标 4", "图标 5", "图标 6", "图标 7", "图标 8", "图标 9"],
  },
];

const modes: Array<{ value: GenerationRequest["mode"]; label: string; note: string; needsRef?: boolean }> = [
  { value: "page", label: "UI 页面", note: "整屏视觉稿" },
  { value: "ui-kit", label: "UI 套件", note: "一句想法生成整套透明组件" },
  { value: "component", label: "组件", note: "按钮 / 图标 / 道具" },
  { value: "panel", label: "九宫格", note: "弹窗 / 面板底板" },
  { value: "character", label: "角色设计", note: "立绘 / 角色设定" },
  { value: "qwen21", label: "文本生图", note: "纯文字 / 无参考" },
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
  page: ["深色木质 + 金色描边的奇幻 UI 页面，完整材质细节与图标层级，不要文字和多余空白框"],
  "ui-kit": [
    "赛博朋克霓虹玻璃质感商店与战斗弹窗套件，发光边框，简洁无文字",
    "中世纪羊皮卷与鎏金青铜 RPG 通用 UI 套件，精致浮雕边角，不要文字",
    "Q 版糖果果冻风休闲手游界面组件套组，高饱和柔光质感，无文字",
  ],
  component: ["一个独立技能图标，强烈轮廓，纯洋红背景，方便后续抠图"],
  panel: ["方形九宫格面板，四角装饰稳定，中间区域保持干净无框"],
  character: [
    "一个原创 Q 版小鸡战士，全身角色立绘，清晰轮廓，中性背景，角色设定图，不要 UI",
    "风格化角色全身立绘，正面和侧面特征一致，清晰服装结构与配色，干净背景，不要界面",
  ],
  qwen21: ["一位风格化角色站在简洁背景中，全身构图，明确服装、材质和轮廓光"],
  reference: ["严格保留参考图的布局结构，只替换主题、材质和配色，不要多余空白框"],
  "qwen21-edit": ["保留参考图角色的识别特征，将服装升级为战斗装备，保持原画风，不要 UI"],
};

const defaultAspectForMode: Partial<Record<GenerationRequest["mode"], string>> = {
  page: "16:9",
  "ui-kit": "4:3",
  component: "1:1",
  panel: "1:1",
  character: "3:4",
  qwen21: "1:1",
  reference: "16:9",
};

const modelOptions: Array<{ value: GenerationRequest["model"]; label: string; backend?: "qwen21" | "moss" }> = [
  { value: "auto", label: "自动" },
  { value: "moss", label: "MOSS-Image", backend: "moss" },
  { value: "qwen21", label: "Qwen 2.1", backend: "qwen21" },
];

function recommendedSteps(
  mode: GenerationRequest["mode"],
  model: GenerationRequest["model"],
  hasRefs: boolean,
  allowText: boolean,
) {
  if (model === "moss" && (hasRefs || mode === "reference" || mode === "layout" || mode === "qwen21-edit")) return 30;
  if (model === "auto" && allowText && (hasRefs || mode === "reference" || mode === "layout")) return 30;
  return 25;
}

const favoriteStorageKey = "game-ui-studio-prompt-favorites";
const canvasStoragePrefix = "game-ui-studio-canvas-v2";

const modeLabelMap = Object.fromEntries(modes.map((item) => [item.value, item.label])) as Record<string, string>;

interface PromptFavorite {
  id: string;
  name: string;
  prompt: string;
  mode: GenerationRequest["mode"];
  model: GenerationRequest["model"];
}

interface LegacyPromptFavorite {
  id?: string;
  name?: string;
  prompt?: string;
  mode?: string;
  model?: string;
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
  /** 用户主动从画布移除的资产，不随 assets 刷新自动回到画布。 */
  hidden?: string[];
}

type ImageCanvasNode = Node<{ assetId: string }, "imageCard">;
type ImageAction = "reference" | "variant" | "cutout" | "upscale" | "style" | "outpaint" | "text-edit" | "local-edit" | "expand-kit" | "kit-refine" | "kit-reroll" | "kit-states" | "delete";

type CanvasMenuState =
  | { id: number; kind: "node"; x: number; y: number; anchorId: string; assetIds: string[] }
  | { id: number; kind: "pane"; x: number; y: number };

interface CanvasActionContextValue {
  assetMap: Map<string, StudioAsset>;
  activeAssetId?: string;
  onAction: (action: ImageAction, asset: StudioAsset) => void;
  onOpenDetail: (asset: StudioAsset) => void;
}

const CanvasActionContext = createContext<CanvasActionContextValue | null>(null);

function normalizeFavoriteSelection(mode: string | undefined, model: string | undefined): Pick<PromptFavorite, "mode" | "model"> {
  if (mode === "moss" || mode === "moss-layout") return { mode: "page", model: "moss" };
  if (mode === "moss-edit") return { mode: "qwen21-edit", model: "moss" };
  const normalizedMode = modes.some((item) => item.value === mode)
    ? mode as GenerationRequest["mode"]
    : "qwen21";
  const normalizedModel = modelOptions.some((item) => item.value === model)
    ? model as GenerationRequest["model"]
    : "auto";
  return { mode: normalizedMode, model: normalizedModel };
}

function loadFavorites(): PromptFavorite[] {
  try {
    const raw = window.localStorage.getItem(favoriteStorageKey);
    if (!raw) return [];
    const parsed = JSON.parse(raw) as LegacyPromptFavorite[];
    if (!Array.isArray(parsed)) return [];
    const favorites: PromptFavorite[] = [];
    for (const [index, item] of parsed.entries()) {
      if (typeof item?.prompt !== "string") continue;
      favorites.push({
        id: typeof item.id === "string" ? item.id : `legacy-${index}`,
        name: typeof item.name === "string" && item.name.trim() ? item.name : item.prompt.slice(0, 26),
        prompt: item.prompt,
        ...normalizeFavoriteSelection(item.mode, item.model),
      });
      if (favorites.length === 20) break;
    }
    return favorites;
  } catch {
    return [];
  }
}

function loadCanvasLayout(projectId: string): SavedCanvasLayout | null {
  try {
    const raw = window.localStorage.getItem(`${canvasStoragePrefix}:${projectId}`);
    if (!raw) return null;
    const parsed = JSON.parse(raw) as SavedCanvasLayout;
    if (!Array.isArray(parsed?.nodes)) return null;
    return {
      ...parsed,
      hidden: Array.isArray(parsed.hidden)
        ? parsed.hidden.filter((id): id is string => typeof id === "string")
        : [],
    };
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

function ImageCardNode({ data }: NodeProps<ImageCanvasNode>) {
  const context = useContext(CanvasActionContext);
  const asset = context?.assetMap.get(data.assetId);
  if (!context || !asset) return null;

  const action = (next: ImageAction) => (event: React.MouseEvent) => {
    event.stopPropagation();
    context.onAction(next, asset);
  };
  const isKitSheet = asset.metadata?.kitRole === "sheet";
  const isKitItem = asset.metadata?.kitRole === "item";
  const kitRevision = typeof asset.metadata?.kitRevision === "number" ? asset.metadata.kitRevision : null;
  const imgSrc = kitRevision ? `${asset.fileUrl}?v=${kitRevision}` : asset.fileUrl;
  const kitZipUrl = typeof asset.metadata?.kitZipUrl === "string" ? asset.metadata.kitZipUrl : null;
  const kitZipFileName = typeof asset.metadata?.kitZipFileName === "string" ? asset.metadata.kitZipFileName : `${asset.id}_kit.zip`;

  return (
    <div className={`canvas-image-card ${context.activeAssetId === asset.id ? "is-active" : ""}`}>
      <img src={imgSrc} alt={asset.name} draggable={false} loading="lazy" />
      {context.activeAssetId === asset.id ? (
        <div
          className="canvas-detail-chip nodrag nopan"
          role="button"
          title="查看资产详情"
          onPointerDown={(event) => event.stopPropagation()}
          onClick={(event) => {
            event.stopPropagation();
            context.onOpenDetail(asset);
          }}
        >
          <Icon name="info" size={13} />
          查看详情 · {kindLabel(asset.kind)}{asset.width && asset.height ? ` · ${asset.width}×${asset.height}` : ""}
        </div>
      ) : null}
      <div className="canvas-image-actions nodrag nopan" onPointerDown={(event) => event.stopPropagation()}>
        {isKitSheet ? (
          <>
            <button title="将套件内全部独立透明组件展开到画布" onClick={action("expand-kit")}><Icon name="grid" size={14} /><small>展开单件</small></button>
            {kitZipUrl ? (
              <a href={kitZipUrl} download={kitZipFileName} title="下载完整套件 ZIP（大图 + 裁切单件 + manifest）" onPointerDown={(event) => event.stopPropagation()}><Icon name="download" size={14} /><small>套件 ZIP</small></a>
            ) : null}
          </>
        ) : null}
        {isKitItem ? (
          <>
            <button title="1K 参考精修并自动更新套件大图与 ZIP" onClick={action("kit-refine")}><Icon name="spark" size={14} /><small>1K精修</small></button>
            <button title="同风格随机重抽当前槽位并更新套件" onClick={action("kit-reroll")}><Icon name="refresh" size={14} /><small>重抽</small></button>
            <button title="一键派生 Normal / Hover / Pressed / Disabled 四态" onClick={action("kit-states")}><Icon name="layers" size={14} /><small>四态</small></button>
          </>
        ) : null}
        <button title="用作参考图" onClick={action("reference")}><Icon name="layers" size={14} /><small>参考</small></button>
        <button title="生成变体" onClick={action("variant")}><Icon name="refresh" size={14} /><small>变体</small></button>
        <button title="一键抠图" onClick={action("cutout")}><Icon name="scissors" size={14} /><small>抠图</small></button>
        <button title="高清放大" onClick={action("upscale")}><Icon name="grid" size={14} /><small>放大</small></button>
        <button title="风格调整" onClick={action("style")}><Icon name="palette" size={14} /><small>风格</small></button>
        <button title="生成式扩图" onClick={action("outpaint")}><Icon name="expand" size={14} /><small>扩图</small></button>
        <button title="文字修改" onClick={action("text-edit")}><Icon name="text" size={14} /><small>改字</small></button>
        <button title="选区重绘" onClick={action("local-edit")}><Icon name="brush" size={14} /><small>重绘</small></button>
        <button title="移入回收站" onClick={action("delete")}><Icon name="trash" size={14} /><small>删除</small></button>
        <a href={asset.fileUrl} download={asset.fileName} title="下载原图" onPointerDown={(event) => event.stopPropagation()}><Icon name="download" size={14} /><small>下载</small></a>
      </div>
    </div>
  );
}

const nodeTypes: NodeTypes = { imageCard: ImageCardNode };

function CanvasWorkspace({
  projectId,
  projectName,
  assets,
  jobs,
  templates = studioTemplates,
  activeAsset,
  focusAssetRequest,
  referencePreset,
  template,
  onTemplateConsumed,
  onGenerate,
  onUploadReference,
  onRunTool,
  onAssetUpdated,
  onOpenTool,
  onDeleteAsset,
  onSelectAsset,
  onNotify,
  serverReady,
  readyBackends,
  queueOpen,
  onToggleQueue,
  runningJobs,
}: {
  projectId: string;
  projectName: string;
  assets: StudioAsset[];
  jobs: StudioJob[];
  templates?: StudioTemplate[];
  activeAsset?: StudioAsset;
  focusAssetRequest?: { assetId: string; token: number };
  referencePreset?: StudioAsset;
  template?: StudioTemplate;
  onTemplateConsumed: () => void;
  onGenerate: (request: GenerationRequest) => Promise<void>;
  onUploadReference: (file: File) => Promise<StudioAsset>;
  onRunTool: (request: ToolRunRequest) => Promise<void>;
  onAssetUpdated?: (asset: StudioAsset) => void;
  onOpenTool: (asset: StudioAsset, tool: "text-edit" | "local-edit" | "cutout" | "upscale" | "crop") => void;
  onDeleteAsset: (asset: StudioAsset) => Promise<void>;
  onSelectAsset: (asset: StudioAsset) => void;
  onNotify: (message: string) => void;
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
  const [hiddenIds, setHiddenIds] = useState<string[]>(() => initialLayout?.hidden ?? []);
  const [mode, setMode] = useState<GenerationRequest["mode"]>("page");
  const [model, setModel] = useState<GenerationRequest["model"]>("auto");
  const [prompt, setPrompt] = useState("");
  const [negativePrompt, setNegativePrompt] = useState("");
  const [aspect, setAspect] = useState("16:9");
  const [count, setCount] = useState(1);
  const [seed, setSeed] = useState(42);
  const [steps, setSteps] = useState(25);
  const [stepsTouched, setStepsTouched] = useState(false);
  const [allowText, setAllowText] = useState(false);
  const [megapixels, setMegapixels] = useState(1);
  const [kitPresets, setKitPresets] = useState<UiKitPresetSummary[]>(defaultUiKitPresets);
  const [kitPreset, setKitPreset] = useState("core");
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
  const [menu, setMenu] = useState<CanvasMenuState | null>(null);
  const [detailAsset, setDetailAsset] = useState<StudioAsset | null>(null);
  const [dockCollapsed, setDockCollapsed] = useState(false);
  const [inspireOpen, setInspireOpen] = useState(() => typeof window === "undefined" ? false : window.innerWidth >= 1366);
  const [inspireTab, setInspireTab] = useState<"inspire" | "templates">("templates");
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
  const mossReady = readyBackends.includes("moss");
  const activeKitPreset = kitPresets.find((item) => item.id === kitPreset) || kitPresets[0];
  const supportsTextToggle = mode === "page" || mode === "reference" || mode === "layout";
  const canAllowText = supportsTextToggle && mossReady && (model === "auto" || model === "moss");
  const effectiveAllowText = allowText && canAllowText;
  const canGenerate = prompt.trim().length > 0 && (!activeMode.needsRef || referenceAssets.length > 0) && serverReady && modelReady && !submitting;

  useEffect(() => {
    let cancelled = false;
    api.uiKitPresets()
      .then((list) => {
        if (!cancelled && Array.isArray(list) && list.length) {
          setKitPresets(list);
        }
      })
      .catch(() => {
        // Keep built-in preset fallback if offline.
      });
    return () => { cancelled = true; };
  }, []);
  useEffect(() => {
    if (!focusAssetRequest) return;
    const targetId = focusAssetRequest.assetId;
    if (!rf.getNode(targetId)) {
      const targetAsset = assetMap.get(targetId);
      if (targetAsset) {
        revealOnCanvas([targetId]);
        setNodes((current) => {
          if (current.some((node) => node.id === targetId)) return current;
          const center = rf.screenToFlowPosition({ x: window.innerWidth * 0.52, y: window.innerHeight * 0.48 });
          const size = nodeDimensions(targetAsset);
          let origin = { x: center.x - size.width / 2, y: center.y - size.height / 2 };
          const overlaps = (point: { x: number; y: number }) => current.some((node) => {
            const width = (typeof node.style?.width === "number" ? node.style.width : node.measured?.width) || 320;
            const height = (typeof node.style?.height === "number" ? node.style.height : node.measured?.height) || 260;
            return point.x < node.position.x + width + 24
              && point.x + size.width > node.position.x - 24
              && point.y < node.position.y + height + 24
              && point.y + size.height > node.position.y - 24;
          });
          for (let row = 1; row <= 24 && overlaps(origin); row += 1) {
            origin = { x: center.x - size.width / 2, y: center.y - size.height / 2 + row * (size.height + 36) };
          }
          return [
            ...current.map((node) => (node.selected ? { ...node, selected: false } : node)),
            makeImageNode(targetAsset, origin, true),
          ];
        });
      }
    }
    const timer = window.setTimeout(() => {
      const node = rf.getNode(targetId);
      if (!node) return;
      const width = node.measured?.width ?? (typeof node.style?.width === "number" ? node.style.width : 320);
      const height = node.measured?.height ?? (typeof node.style?.height === "number" ? node.style.height : 260);
      rf.setCenter(node.position.x + width / 2, node.position.y + height / 2, {
        zoom: Math.max(rf.getZoom(), 0.55),
        duration: 420,
      });
    }, 100);
    return () => window.clearTimeout(timer);
  }, [assetMap, focusAssetRequest, rf, setNodes]);

  const toolAsset = toolPanel ? assetMap.get(toolPanel.assetId) : undefined;

  const focusPrompt = useCallback(() => window.setTimeout(() => promptRef.current?.focus(), 30), []);

  useEffect(() => {
    setNodes((current) => {
      const validIds = new Set(assets.map((asset) => asset.id));
      const kept = current.filter((node) => validIds.has(node.id));
      const existing = new Set(kept.map((node) => node.id));
      const hidden = new Set(hiddenIds);
      const missing = assets.filter((asset) => {
        if (existing.has(asset.id) || hidden.has(asset.id)) return false;
        const isBulkKitItem = asset.metadata?.kitRole === "item"
          && asset.metadata?.tool !== "kit-refine"
          && asset.metadata?.tool !== "kit-reroll";
        return !isBulkKitItem;
      });
      if (!missing.length) return kept;

      const canvasCenter = rf.screenToFlowPosition({ x: window.innerWidth * 0.52, y: window.innerHeight * 0.48 });
      const useGrid = kept.length === 0;
      // 新批次按网格摆放（最多 3 列），若压到已有节点则向下（再向右）平移找空位；单个精修/重抽件优先紧邻原图右侧放置
      const sizes = missing.map(nodeDimensions);
      const gap = 36;
      const cellWidth = Math.max(...sizes.map((size) => size.width)) + gap;
      const cellHeight = Math.max(...sizes.map((size) => size.height)) + gap;
      const columns = missing.length > 1 ? Math.min(3, missing.length) : 1;
      const batchWidth = columns * cellWidth - gap;
      const batchHeight = Math.ceil(missing.length / columns) * cellHeight - gap;
      const sourceId = missing.length === 1 && typeof missing[0].metadata?.sourceAssetId === "string"
        ? missing[0].metadata.sourceAssetId
        : null;
      const sourceNode = sourceId ? kept.find((node) => node.id === sourceId) : undefined;
      const sourceWidth = sourceNode
        ? ((typeof sourceNode.style?.width === "number" ? sourceNode.style.width : sourceNode.measured?.width) || 320)
        : 0;
      const preferredBase = sourceNode
        ? { x: sourceNode.position.x + sourceWidth + 32, y: sourceNode.position.y }
        : { x: canvasCenter.x - batchWidth / 2, y: canvasCenter.y - batchHeight / 2 };
      let origin = preferredBase;
      if (!useGrid) {
        const overlapsExisting = (point: { x: number; y: number }) => kept.some((node) => {
          const width = (typeof node.style?.width === "number" ? node.style.width : node.measured?.width) || 320;
          const height = (typeof node.style?.height === "number" ? node.style.height : node.measured?.height) || 260;
          return point.x < node.position.x + width + 24
            && point.x + batchWidth > node.position.x - 24
            && point.y < node.position.y + height + 24
            && point.y + batchHeight > node.position.y - 24;
        });
        for (let row = 1; row <= 24 && overlapsExisting(origin); row += 1) {
          origin = { x: preferredBase.x, y: preferredBase.y + row * (batchHeight + gap) };
        }
        for (let column = 1; column <= 24 && overlapsExisting(origin); column += 1) {
          origin = { x: preferredBase.x + column * (batchWidth + gap), y: preferredBase.y };
        }
      }
      const additions = missing.map((asset, index) => makeImageNode(
        asset,
        useGrid
          ? { x: 90 + (index % 4) * 360, y: 100 + Math.floor(index / 4) * 390 }
          : { x: origin.x + (index % columns) * cellWidth, y: origin.y + Math.floor(index / columns) * cellHeight },
        index === missing.length - 1,
      ));
      return [...kept.map((node) => (node.selected ? { ...node, selected: false } : node)), ...additions];
    });
  }, [assets, hiddenIds, rf, setNodes]);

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
        hidden: hiddenIds,
      };
      try { window.localStorage.setItem(`${canvasStoragePrefix}:${projectId}`, JSON.stringify(saved)); } catch { /* ignore */ }
    }, 450);
    return () => window.clearTimeout(timer);
  }, [hiddenIds, nodes, projectId, viewport]);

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

  useEffect(() => {
    if (!supportsTextToggle || model === "qwen21") setAllowText(false);
  }, [model, supportsTextToggle]);

  useEffect(() => {
    if (!stepsTouched) {
      setSteps(recommendedSteps(mode, model, referenceAssets.length > 0, effectiveAllowText));
    }
  }, [effectiveAllowText, mode, model, referenceAssets.length, stepsTouched]);

  function chooseMode(next: GenerationRequest["mode"]) {
    setMode(next);
    setError("");
    if (next === "ui-kit") {
      setAspect(activeKitPreset.aspect);
      setCount(1);
      if (megapixels < 1.5) setMegapixels(1.5);
      return;
    }
    const nextAspect = defaultAspectForMode[next];
    if (nextAspect) setAspect(nextAspect);
  }

  function chooseKitPreset(nextPresetId: string) {
    setKitPreset(nextPresetId);
    const matched = kitPresets.find((item) => item.id === nextPresetId);
    if (matched) setAspect(matched.aspect);
  }

  function addReference(asset: StudioAsset) {
    setReferenceIds((current) => mode === "ui-kit"
      ? [asset.id]
      : (current.includes(asset.id) ? current : [...current, asset.id]));
    // 参考图统一进入通用改图模式；在 UI 套件模式下则作为风格锁定参考图保留原模式。
    if (mode !== "reference" && mode !== "layout" && mode !== "qwen21-edit" && mode !== "ui-kit") {
      chooseMode("qwen21-edit");
    }
    focusPrompt();
  }

  function revealOnCanvas(ids: string[]) {
    if (!ids.length) return;
    const targets = new Set(ids);
    setHiddenIds((current) => {
      const next = current.filter((id) => !targets.has(id));
      return next.length === current.length ? current : next;
    });
  }

  async function uploadFile(file: File, dropPoint?: { x: number; y: number }) {
    setUploading(true);
    setError("");
    try {
      const asset = await onUploadReference(file);
      addReference(asset);
      onSelectAsset(asset);
      const size = nodeDimensions(asset);
      const position = dropPoint || { x: window.innerWidth * 0.5 - size.width / 2, y: window.innerHeight * 0.45 - size.height / 2 };
      setNodes((current) => current.some((node) => node.id === asset.id) ? current : [...current, makeImageNode(asset, position, true)]);
      revealOnCanvas([asset.id]);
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
        aspect: mode === "ui-kit" ? activeKitPreset.aspect : aspect,
        megapixels: mode === "ui-kit" ? Math.max(1.2, megapixels) : megapixels,
        count: mode === "ui-kit" ? 1 : count,
        seed,
        steps,
        allowText: effectiveAllowText,
        kitPreset: mode === "ui-kit" ? activeKitPreset.id : undefined,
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

  function clearAll() {
    setPrompt("");
    setNegativePrompt("");
    setReferenceIds([]);
    setAllowText(false);
    setStepsTouched(false);
    focusPrompt();
  }

  function applyTemplate(preset: StudioTemplate) {
    setMode(preset.mode);
    setAspect(preset.aspect);
    setPrompt(preset.prompt);
    setError("");
    focusPrompt();
  }

  async function generateVariation(asset: StudioAsset) {
    setActionBusy(asset.id);
    setError("");
    try {
      await onGenerate({
        projectId,
        mode: "qwen21-edit",
        model: model === "moss" ? "moss" : "qwen21",
        prompt: "保持参考图的主体、构图和整体风格，生成一个自然的变化版本，不要 UI、文字、水印或拼贴。",
        negativePrompt: "",
        aspect,
        megapixels,
        count: 1,
        seed: -1,
        steps: model === "moss" ? 30 : 25,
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

  const expandKitItems = useCallback((sheetAsset: StudioAsset) => {
    const idOrder = Array.isArray(sheetAsset.metadata?.kitItemIds)
      ? sheetAsset.metadata.kitItemIds.filter((id): id is string => typeof id === "string")
      : [];
    const bySheet = assets.filter((item) => item.metadata?.kitSheetId === sheetAsset.id);
    const items = idOrder.length
      ? idOrder.map((id) => assetMap.get(id)).filter((item): item is StudioAsset => Boolean(item))
      : bySheet;

    if (!items.length) {
      onNotify("未找到该套件关联的独立组件，可在资产库查看");
      return;
    }

    const itemIds = items.map((item) => item.id);
    revealOnCanvas(itemIds);
    const itemIdSet = new Set(itemIds);

    setNodes((current) => {
      const existing = new Set(current.map((node) => node.id));
      const toAdd = items.filter((item) => !existing.has(item.id));
      const cleared = current.map((node) => (node.selected ? { ...node, selected: false } : node));
      if (!toAdd.length) {
        return cleared.map((node) => (itemIdSet.has(node.id) ? { ...node, selected: true } : node));
      }

      const sheetNode = current.find((node) => node.id === sheetAsset.id);
      const sheetW = (sheetNode && typeof sheetNode.style?.width === "number" ? sheetNode.style.width : sheetNode?.measured?.width) || 390;
      const startX = sheetNode ? sheetNode.position.x + sheetW + 48 : 480;
      const startY = sheetNode ? sheetNode.position.y : 100;
      const cols = Math.min(3, Math.max(2, Math.ceil(Math.sqrt(toAdd.length))));
      const sizes = toAdd.map(nodeDimensions);
      const cellW = Math.max(...sizes.map((size) => size.width)) + 26;
      const cellH = Math.max(...sizes.map((size) => size.height)) + 26;

      const additions = toAdd.map((item, idx) => makeImageNode(
        item,
        {
          x: startX + (idx % cols) * cellW,
          y: startY + Math.floor(idx / cols) * cellH,
        },
        true,
      ));
      return [...cleared, ...additions];
    });

    onNotify(`已在画布旁展开 ${items.length} 个独立透明组件`);
    window.setTimeout(() => rf.fitView({ padding: 0.18, duration: 360 }), 60);
  }, [assetMap, assets, onNotify, rf, setNodes]);

  const runKitSlotTool = useCallback(async (tool: "kit-refine" | "kit-reroll" | "kit-states", asset: StudioAsset) => {
    setActionBusy(asset.id);
    setError("");
    try {
      await onRunTool({ projectId, assetId: asset.id, tool });
      if (!queueOpen) onToggleQueue();
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "套件工具任务提交失败");
    } finally {
      setActionBusy(null);
    }
  }, [onRunTool, onToggleQueue, projectId, queueOpen]);

  const handleImageAction = useCallback((action: ImageAction, asset: StudioAsset) => {
    if (action === "reference") addReference(asset);
    if (action === "variant") void generateVariation(asset);
    if (action === "cutout" || action === "upscale") void runOneClickTool(action, asset);
    if (action === "style" || action === "outpaint") openToolPanel(action, asset);
    if (action === "text-edit") onOpenTool(asset, "text-edit");
    if (action === "local-edit") onOpenTool(asset, "local-edit");
    if (action === "expand-kit") expandKitItems(asset);
    if (action === "kit-refine" || action === "kit-reroll" || action === "kit-states") void runKitSlotTool(action, asset);
    if (action === "delete") void onDeleteAsset(asset);
  }, [expandKitItems, onDeleteAsset, onOpenTool, runKitSlotTool, referenceIds, model, aspect, megapixels, steps, queueOpen, prompt]);

  const actionContext = useMemo(() => ({ assetMap, activeAssetId: activeAsset?.id, onAction: handleImageAction, onOpenDetail: (asset: StudioAsset) => setDetailAsset(asset) }), [activeAsset?.id, assetMap, handleImageAction]);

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
        revealOnCanvas([asset.id]);
        addReference(asset);
        onSelectAsset(asset);
      }
      return;
    }
    const file = event.dataTransfer.files?.[0];
    if (file) void uploadFile(file, position);
  }

  const closeMenu = useCallback(() => setMenu(null), []);

  const handleNodeContextMenu = useCallback((event: ReactMouseEvent, node: ImageCanvasNode) => {
    event.preventDefault();
    // React Flow 的 pane 会把节点上的 contextmenu 继续冒泡上来，这里截断以免被空白菜单覆盖。
    event.stopPropagation();
    const asset = assetMap.get(node.id);
    if (!asset) return;
    const selectedIds = nodes.filter((item) => item.selected).map((item) => item.id);
    const useSelection = Boolean(node.selected) && selectedIds.length > 1;
    const assetIds = useSelection ? selectedIds : [node.id];
    if (!useSelection) {
      setNodes((current) => current.map((item) => item.id === node.id
        ? (item.selected ? item : { ...item, selected: true })
        : (item.selected ? { ...item, selected: false } : item)));
    }
    onSelectAsset(asset);
    setMenu({ id: Date.now(), kind: "node", x: event.clientX, y: event.clientY, anchorId: node.id, assetIds });
  }, [assetMap, nodes, onSelectAsset, setNodes]);

  const handlePaneContextMenu = useCallback((event: ReactMouseEvent | MouseEvent) => {
    event.preventDefault();
    setNodes((current) => current.some((node) => node.selected)
      ? current.map((node) => ({ ...node, selected: false }))
      : current);
    setMenu({ id: Date.now(), kind: "pane", x: event.clientX, y: event.clientY });
  }, [setNodes]);

  const handleSelectionContextMenu = useCallback((event: ReactMouseEvent, selectedNodes: ImageCanvasNode[]) => {
    if (!selectedNodes.length) return;
    event.preventDefault();
    event.stopPropagation();
    const anchor = assetMap.get(selectedNodes[0].id);
    if (!anchor) return;
    onSelectAsset(anchor);
    setMenu({
      id: Date.now(),
      kind: "node",
      x: event.clientX,
      y: event.clientY,
      anchorId: selectedNodes[0].id,
      assetIds: selectedNodes.map((node) => node.id),
    });
  }, [assetMap, onSelectAsset]);

  function removeNodesFromCanvas(ids: string[]) {
    if (!ids.length) return;
    const targets = new Set(ids);
    setNodes((current) => current.filter((node) => !targets.has(node.id)));
    setHiddenIds((current) => Array.from(new Set([...current, ...ids])));
    onNotify(ids.length > 1 ? `已从画布移除 ${ids.length} 张图片` : "已从画布移除，资产仍保留在资产库");
  }

  async function trashAssets(targets: StudioAsset[]) {
    if (!targets.length) return;
    try {
      for (const asset of targets) {
        await onDeleteAsset(asset);
      }
      onNotify(targets.length > 1 ? `已将 ${targets.length} 张图片移入回收站` : "已移入回收站，可在资产库恢复");
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "移入回收站失败");
    }
  }

  function downloadAsset(asset: StudioAsset) {
    const link = document.createElement("a");
    link.href = asset.fileUrl;
    link.download = asset.fileName;
    document.body.appendChild(link);
    link.click();
    link.remove();
  }

  async function copyImageToClipboard(asset: StudioAsset) {
    try {
      if (!navigator.clipboard?.write || typeof ClipboardItem === "undefined") throw new Error("unsupported");
      const response = await fetch(asset.fileUrl);
      const blob = await response.blob();
      const type = blob.type || "image/png";
      await navigator.clipboard.write([new ClipboardItem({ [type]: blob })]);
      onNotify("已复制图片到剪贴板");
    } catch {
      onNotify("复制失败：当前环境不支持图片剪贴板");
    }
  }

  async function copyAssetPrompt(asset: StudioAsset) {
    const value = typeof asset.metadata.prompt === "string" ? asset.metadata.prompt : "";
    if (!value) return;
    try {
      await navigator.clipboard.writeText(value);
      onNotify("已复制生成提示词");
    } catch {
      onNotify("复制失败，请检查剪贴板权限");
    }
  }

  async function pasteImage(point?: { x: number; y: number }) {
    try {
      if (!navigator.clipboard?.read) throw new Error("unsupported");
      const items = await navigator.clipboard.read();
      for (const item of items) {
        const type = item.types.find((value) => value.startsWith("image/"));
        if (!type) continue;
        const blob = await item.getType(type);
        const extension = type === "image/jpeg" ? "jpg" : (type.split("/")[1] || "png");
        const file = new File([blob], `粘贴图片-${Date.now()}.${extension}`, { type });
        await uploadFile(file, point);
        return;
      }
      onNotify("剪贴板里没有图片");
    } catch {
      onNotify("读取剪贴板失败，请检查浏览器权限");
    }
  }

  function buildContextMenu(state: CanvasMenuState): { header?: ContextMenuHeader; entries: ContextMenuEntry[] } {
    if (state.kind === "pane") {
      return {
        entries: [
          { kind: "label", key: "add", text: "添加" },
          { kind: "action", action: { key: "add-image", label: "添加图片", icon: "upload", hint: "拖入文件", onSelect: () => fileInputRef.current?.click() } },
          { kind: "action", action: { key: "paste", label: "粘贴剪贴板图片", icon: "image", onSelect: () => void pasteImage(rf.screenToFlowPosition({ x: state.x, y: state.y })) } },
          { kind: "action", action: { key: "library", label: libraryOpen ? "收起素材库" : "打开素材库", icon: "grid", onSelect: () => setLibraryOpen((open) => !open) } },
          { kind: "separator", key: "sep-add" },
          { kind: "label", key: "view", text: "视图" },
          { kind: "action", action: { key: "fit", label: "适合画布", icon: "expand", onSelect: () => { void rf.fitView({ padding: 0.22, duration: 300 }); } } },
          { kind: "action", action: { key: "actual-size", label: "实际大小 100%", icon: "crop", onSelect: () => { void rf.zoomTo(1, { duration: 240 }); } } },
          { kind: "action", action: { key: "arrange", label: "整理排列", icon: "grid", onSelect: arrangeNodes } },
          { kind: "separator", key: "sep-view" },
          { kind: "action", action: { key: "clear", label: "清空画布", icon: "trash", hint: "资产保留", danger: true, disabled: nodes.length === 0, onSelect: () => {
            const ids = nodes.map((node) => node.id);
            setNodes([]);
            setHiddenIds((current) => Array.from(new Set([...current, ...ids])));
            onNotify("画布已清空，资产仍保留在资产库");
          } } },
        ],
      };
    }

    const anchor = assetMap.get(state.anchorId);
    if (!anchor) return { entries: [] };
    const targets = state.assetIds
      .map((id) => assetMap.get(id))
      .filter((asset): asset is StudioAsset => Boolean(asset));
    if (!targets.length) return { entries: [] };
    const bulk = targets.length > 1;
    const header: ContextMenuHeader = {
      title: anchor.name,
      meta: bulk
        ? `已选择 ${targets.length} 张图片`
        : [kindLabel(anchor.kind), anchor.width && anchor.height ? `${anchor.width} × ${anchor.height}` : ""].filter(Boolean).join(" · "),
      thumbnailUrl: anchor.fileUrl,
    };

    if (bulk) {
      const ids = targets.map((asset) => asset.id);
      return {
        header,
        entries: [
          { kind: "label", key: "bulk", text: `已选择 ${targets.length} 张` },
          { kind: "action", action: { key: "bulk-reference", label: "全部用作参考图", icon: "layers", onSelect: () => targets.forEach((asset) => addReference(asset)) } },
          { kind: "action", action: { key: "bulk-remove", label: "从画布移除", icon: "close", onSelect: () => removeNodesFromCanvas(ids) } },
          { kind: "action", action: { key: "bulk-deselect", label: "取消选择", icon: "check", onSelect: () => setNodes((current) => current.map((node) => node.selected ? { ...node, selected: false } : node)) } },
          { kind: "separator", key: "sep-bulk" },
          { kind: "action", action: { key: "bulk-delete", label: "移入回收站", icon: "trash", danger: true, onSelect: () => void trashAssets(targets) } },
        ],
      };
    }

    const promptText = typeof anchor.metadata.prompt === "string" ? anchor.metadata.prompt : "";
    const isAnchorKitSheet = anchor.metadata?.kitRole === "sheet";
    const isAnchorKitItem = anchor.metadata?.kitRole === "item";
    const anchorZipUrl = typeof anchor.metadata?.kitZipUrl === "string" ? anchor.metadata.kitZipUrl : null;
    const anchorZipFileName = typeof anchor.metadata?.kitZipFileName === "string" ? anchor.metadata.kitZipFileName : `${anchor.id}_kit.zip`;
    return {
      header,
      entries: [
        ...(isAnchorKitSheet ? [
          { kind: "label" as const, key: "uikit", text: "UI 套件" },
          { kind: "action" as const, action: { key: "expand-kit", label: "展开套件单件到画布", icon: "grid" as const, onSelect: () => expandKitItems(anchor) } },
          ...(anchorZipUrl ? [{ kind: "action" as const, action: { key: "download-kit-zip", label: "下载套件 ZIP 包", icon: "download" as const, onSelect: () => {
            const link = document.createElement("a");
            link.href = anchorZipUrl;
            link.download = anchorZipFileName;
            document.body.appendChild(link);
            link.click();
            link.remove();
          } } }] : []),
          { kind: "separator" as const, key: "sep-uikit" },
        ] : []),
        ...(isAnchorKitItem ? [
          { kind: "label" as const, key: "uikit-item", text: "套件单件精修" },
          { kind: "action" as const, action: { key: "kit-refine", label: "1K 精修重绘（自动更新套件）", icon: "spark" as const, onSelect: () => void runKitSlotTool("kit-refine", anchor) } },
          { kind: "action" as const, action: { key: "kit-reroll", label: "同风格重抽此槽位", icon: "refresh" as const, onSelect: () => void runKitSlotTool("kit-reroll", anchor) } },
          { kind: "action" as const, action: { key: "kit-states", label: "派生按钮四态（同步 ZIP）", icon: "layers" as const, onSelect: () => void runKitSlotTool("kit-states", anchor) } },
          { kind: "separator" as const, key: "sep-uikit-item" },
        ] : []),
        { kind: "label", key: "generate", text: "生成" },
        { kind: "action", action: { key: "reference", label: "用作参考图", icon: "layers", onSelect: () => addReference(anchor) } },
        { kind: "action", action: { key: "variant", label: "生成变体", icon: "refresh", onSelect: () => void generateVariation(anchor) } },
        { kind: "action", action: { key: "style", label: "风格调整…", icon: "palette", onSelect: () => openToolPanel("style", anchor) } },
        { kind: "action", action: { key: "outpaint", label: "生成式扩图…", icon: "expand", onSelect: () => openToolPanel("outpaint", anchor) } },
        { kind: "action", action: { key: "text-edit", label: "文字修改…", icon: "text", onSelect: () => onOpenTool(anchor, "text-edit") } },
        { kind: "action", action: { key: "local-edit", label: "选区重绘", icon: "brush", onSelect: () => onOpenTool(anchor, "local-edit") } },
        { kind: "separator", key: "sep-generate" },
        { kind: "label", key: "process", text: "处理" },
        { kind: "action", action: { key: "cutout", label: "一键抠图", icon: "scissors", onSelect: () => void runOneClickTool("cutout", anchor) } },
        { kind: "action", action: { key: "upscale", label: "高清放大 ×2", icon: "grid", onSelect: () => void runOneClickTool("upscale", anchor) } },
        { kind: "action", action: { key: "crop", label: "裁切", icon: "crop", onSelect: () => onOpenTool(anchor, "crop") } },
        { kind: "separator", key: "sep-process" },
        { kind: "label", key: "manage", text: "管理" },
        { kind: "action", action: { key: "download", label: "下载原图", icon: "download", onSelect: () => downloadAsset(anchor) } },
        { kind: "action", action: { key: "copy-image", label: "复制图片", icon: "image", onSelect: () => void copyImageToClipboard(anchor) } },
        { kind: "action", action: { key: "copy-prompt", label: "复制提示词", icon: "spark", disabled: !promptText, onSelect: () => void copyAssetPrompt(anchor) } },
        { kind: "action", action: { key: "remove", label: "从画布移除", icon: "close", hint: "Delete", onSelect: () => removeNodesFromCanvas([anchor.id]) } },
        { kind: "separator", key: "sep-manage" },
        { kind: "action", action: { key: "delete", label: "移入回收站", icon: "trash", danger: true, onSelect: () => void trashAssets([anchor]) } },
      ],
    };
  }

  const contextMenuContent = menu ? buildContextMenu(menu) : null;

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
          elementsSelectable
          onNodeClick={(_, node) => {
            const asset = assetMap.get(node.id);
            if (asset) onSelectAsset(asset);
          }}
          onNodeDoubleClick={(_, node) => {
            const asset = assetMap.get(node.id);
            if (asset) setDetailAsset(asset);
          }}
          onMoveEnd={(_, nextViewport) => setViewport(nextViewport)}
          onMoveStart={closeMenu}
          onNodeDragStart={closeMenu}
          onNodeContextMenu={handleNodeContextMenu}
          onPaneContextMenu={handlePaneContextMenu}
          onSelectionContextMenu={handleSelectionContextMenu}
          onNodesDelete={(deleted) => {
            if (!deleted.length) return;
            const ids = deleted.map((node) => node.id);
            setHiddenIds((current) => Array.from(new Set([...current, ...ids])));
            onNotify(ids.length > 1 ? `已从画布移除 ${ids.length} 张图片` : "已从画布移除，资产仍保留在资产库");
          }}
          defaultViewport={initialLayout?.viewport || { x: 0, y: 0, zoom: 1 }}
          minZoom={0.12}
          maxZoom={2.5}
          zoomOnScroll
          panOnScroll={false}
          panOnDrag
          selectionOnDrag={false}
          deleteKeyCode={["Backspace", "Delete"]}
          proOptions={{ hideAttribution: true }}
          className="studio-flow"
        >
          <Background variant={BackgroundVariant.Dots} gap={26} size={1.2} color="var(--canvas-dot)" />
          {!queueOpen ? <MiniMap pannable zoomable className="canvas-minimap" nodeColor={() => "#8b7cf8"} maskColor="rgba(9,10,14,0.66)" /> : null}
        </ReactFlow>

        <div className="canvas-rail-column">
          <div className="canvas-rail">
            <button className={`rail-button ${libraryOpen ? "active" : ""}`} data-tip="素材库 · 拖入画布" onClick={() => setLibraryOpen((value) => !value)}>
              <Icon name="image" size={17} />
            </button>
            <button className="rail-button" data-tip="添加图片" onClick={() => fileInputRef.current?.click()} disabled={uploading}>
              <Icon name="upload" size={17} />
            </button>
            <button className="rail-button" data-tip="适配画布" onClick={() => rf.fitView({ padding: 0.22, duration: 300 })}>
              <Icon name="expand" size={17} />
            </button>
            <button className="rail-button" data-tip="整理排列" onClick={arrangeNodes}>
              <Icon name="grid" size={17} />
            </button>
            <span className="rail-divider" />
            <button className={`rail-button ${queueOpen ? "active" : ""}`} data-tip="任务队列" onClick={onToggleQueue}>
              <Icon name="history" size={17} />
              {runningJobs > 0 ? <b className="rail-badge">{runningJobs}</b> : null}
            </button>
          </div>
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

        {inspireOpen ? (
          <aside className="canvas-inspire-panel">
            <header className="inspire-head">
              <div className="inspire-tabs">
                <button className={inspireTab === "inspire" ? "active" : ""} onClick={() => setInspireTab("inspire")}>灵感</button>
                <button className={inspireTab === "templates" ? "active" : ""} onClick={() => setInspireTab("templates")}>模板</button>
              </div>
              <button className="inspire-close" onClick={() => setInspireOpen(false)}><Icon name="close" size={14} /></button>
            </header>
            <div className="inspire-scroll">
              {inspireTab === "inspire" ? (
                <>
                  <button className="inspire-roll" onClick={inspiration}><Icon name="wand" size={14} />随机来一条灵感</button>
                  {favorites.length ? favorites.map((favorite) => (
                    <button key={favorite.id} className="inspire-card" onClick={() => useFavorite(favorite)} title={favorite.prompt}>
                      <strong>{favorite.name}</strong>
                      <small>{modeLabelMap[favorite.mode] || favorite.mode}</small>
                    </button>
                  )) : (
                    <div className="inspire-empty">还没有收藏的提示词。<br />在下方输入框写好描述后，点「收藏」保存到这里。</div>
                  )}
                </>
              ) : (
                templates.map((tpl) => (
                  <button key={tpl.id} className="inspire-card template" onClick={() => applyTemplate(tpl)}>
                    <span className={`inspire-accent ${tpl.accent}`} />
                    <strong>{tpl.title}</strong>
                    <small>{tpl.subtitle}</small>
                  </button>
                ))
              )}
            </div>
          </aside>
        ) : (
          <button className="canvas-inspire-toggle" onClick={() => setInspireOpen(true)}>
            <Icon name="palette" size={17} />
            <span>风格</span>
          </button>
        )}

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

        <div className="dock-stack">
          {dockCollapsed ? (
            <button
              type="button"
              className="dock-collapse collapsed"
              onClick={() => setDockCollapsed(false)}
              aria-label="展开生成面板"
            >
              <Icon name="chevron" size={15} />
            </button>
          ) : null}
          {!dockCollapsed ? (
          <form className="prompt-dock" onSubmit={(event) => { event.preventDefault(); void submitGeneration(); }}>
            <button
              type="button"
              className="dock-minimize"
              onClick={() => setDockCollapsed(true)}
              aria-label="收起生成面板"
              title="收起面板"
            >
              <Icon name="chevron" size={14} />
            </button>
            <div className="dock-tabs">
              {modes.map((item) => (
                <button type="button" key={item.value} className={mode === item.value ? "active" : ""} title={item.note} onClick={() => chooseMode(item.value)}>
                  {item.label}
                  {item.needsRef ? <i>需参考</i> : null}
                </button>
              ))}
            </div>

            {(referenceAssets.length > 0 || activeMode.needsRef || mode === "ui-kit") ? (
              <div className="dock-reference-row">
                <span>{mode === "ui-kit" ? "风格参考图（可选）" : "参考图"}</span>
                {referenceAssets.map((asset, index) => (
                  <div className="dock-reference" key={asset.id}>
                    <img src={asset.fileUrl} alt={asset.name} />
                    <b>{index + 1}</b>
                    <button type="button" onClick={() => setReferenceIds((current) => current.filter((id) => id !== asset.id))}><Icon name="close" size={10} /></button>
                  </div>
                ))}
                <button type="button" className="dock-add-reference" title="上传参考图" aria-label="上传参考图" onClick={() => fileInputRef.current?.click()}><Icon name="plus" size={14} /></button>
                {!referenceAssets.length ? (
                  <span className="dock-reference-hint">
                    {mode === "ui-kit"
                      ? "可选：上传或点选一张概念图/主界面，自动提取配色与材质锁定全套风格"
                      : "点击「+」上传参考图，或把画布/素材库里的图片点「参考」加入"}
                  </span>
                ) : null}
              </div>
            ) : null}

            <div className="dock-input-row">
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
                placeholder={mode === "ui-kit"
                  ? "描述想要的 UI 套件主题、材质与配色，例如：赛博朋克霓虹商店与战斗弹窗套件，发光边框，简洁无文字。Ctrl + Enter 生成"
                  : mode === "character"
                    ? "描述角色、服装、视角与画风。Ctrl + Enter 生成"
                    : effectiveAllowText
                      ? "用引号写明要渲染的文字，例如：顶部标题写着\"背包\"，其余区域不要出现其他文字。Ctrl + Enter 生成"
                      : "输入画面描述：风格、材质、构图与光线。Ctrl + Enter 生成"}
                maxLength={2000}
              />
            </div>

            {mode === "ui-kit" ? (
              <div className="dock-kit-summary">
                <span>{activeKitPreset.name}（{activeKitPreset.slotCount} 件）：</span>
                <small>{activeKitPreset.slotLabels.join(" · ")}</small>
              </div>
            ) : null}

            <div className="dock-chips-row">
              <div className="dock-chips-left">
                {mode === "ui-kit" ? (
                  <label className="dock-chip" title="选择 UI 套件预设蓝图">
                    <Icon name="grid" size={13} />
                    <span className="dock-chip-static">{activeKitPreset.name} · {activeKitPreset.slotCount}件</span>
                    <select value={activeKitPreset.id} onChange={(event) => chooseKitPreset(event.target.value)}>
                      {kitPresets.map((item) => (
                        <option key={item.id} value={item.id}>{item.name}（{item.slotCount} 件 · {item.aspect}）</option>
                      ))}
                    </select>
                  </label>
                ) : null}
                <label className="dock-chip" title="生成模型">
                  <Icon name="cpu" size={13} />
                  <span className="dock-chip-static">{modelReady ? selectedModel.label : `${selectedModel.label} 未就绪`}</span>
                  <select value={model} onChange={(event) => setModel(event.target.value as GenerationRequest["model"])}>
                    {modelOptions.map((item) => (
                      <option key={item.value} value={item.value} disabled={Boolean(item.backend && !readyBackends.includes(item.backend))}>
                        {item.label}{item.backend && !readyBackends.includes(item.backend) ? "（未就绪）" : ""}
                      </option>
                    ))}
                  </select>
                </label>
                {mode === "ui-kit" ? (
                  <span className="dock-chip" title="由套件蓝图决定比例与套数">
                    <span className="dock-chip-static">{activeKitPreset.aspect} · 1 套透明精抠</span>
                  </span>
                ) : (
                  <>
                    <label className="dock-chip" title="画面比例">
                      <span className="dock-chip-static">{aspect}</span>
                      <select value={aspect} onChange={(event) => setAspect(event.target.value)}>
                        {aspects.map((item) => <option key={item.value} value={item.value}>{item.label}</option>)}
                      </select>
                    </label>
                    <label className="dock-chip" title="生成数量">
                      <span className="dock-chip-static">×{count}</span>
                      <select value={count} onChange={(event) => setCount(Number(event.target.value))}>
                        <option value={1}>1</option><option value={2}>2</option><option value={3}>3</option><option value={4}>4</option>
                      </select>
                    </label>
                  </>
                )}
                {supportsTextToggle ? (
                  <button
                    type="button"
                    className={`dock-chip dock-chip-button ${effectiveAllowText ? "active" : ""}`}
                    disabled={!canAllowText}
                    onClick={() => setAllowText((value) => !value)}
                    title={!mossReady
                      ? "MOSS-Image 未就绪，无法渲染 UI 文字"
                      : model === "qwen21"
                        ? "精确渲染文字需切换为「自动」或「MOSS-Image」"
                        : effectiveAllowText
                          ? "当前由 MOSS-Image 渲染引号内的文字（点击切回无文字底板）"
                          : "当前生成无文字干净底板（点击开启 MOSS-Image 渲染文字）"}
                  >
                    <Icon name="text" size={13} />
                    {effectiveAllowText ? "渲染文字 · MOSS" : "无文字底板"}
                  </button>
                ) : null}
                <button type="button" className="dock-chip dock-chip-button" onClick={inspiration}><Icon name="wand" size={13} />灵感</button>
                <button type="button" className="dock-chip dock-chip-button" onClick={saveFavorite} disabled={!prompt.trim()}><Icon name="spark" size={13} />收藏</button>
                <button type="button" className={`dock-chip dock-chip-button ${advanced ? "active" : ""}`} onClick={() => setAdvanced((value) => !value)}><Icon name="settings" size={13} />高级</button>
              </div>
              <div className="dock-chips-right">
                <button type="button" className="dock-clear" onClick={clearAll}>全部清空</button>
                <button type="submit" className="dock-generate" disabled={!canGenerate}>
                  {submitting ? <Spinner label="提交中" /> : mode === "ui-kit" ? <><Icon name="spark" size={15} /><span>生成套件</span><b>{activeKitPreset.slotCount}件</b></> : <><Icon name="spark" size={15} /><span>生成</span><b>×{count}</b></>}
                </button>
              </div>
            </div>

            {error ? <div className="dock-error"><Icon name="alert" size={13} /> {error}</div> : null}

            {advanced ? (
              <div className="dock-advanced">
                <label>分辨率<select value={megapixels} onChange={(event) => setMegapixels(Number(event.target.value))}><option value={0.7}>0.7 MP</option><option value={1}>1 MP</option><option value={1.2}>1.2 MP</option><option value={1.5}>1.5 MP（推荐套件）</option></select></label>
                <label>种子<input type="number" value={seed} onChange={(event) => setSeed(Number(event.target.value))} /></label>
                <label>步数<input type="number" min={4} max={80} value={steps} onChange={(event) => { setStepsTouched(true); setSteps(Number(event.target.value)); }} /></label>
                <label className="dock-negative">负向提示词<textarea value={negativePrompt} onChange={(event) => setNegativePrompt(event.target.value)} /></label>
              </div>
            ) : null}
          </form>
          ) : null}
        </div>

        <input ref={fileInputRef} type="file" accept="image/*" hidden multiple onChange={(event) => {
          const files = Array.from(event.target.files || []);
          files.forEach((file) => void uploadFile(file));
          event.target.value = "";
        }} />

        {menu && contextMenuContent && contextMenuContent.entries.length ? (
          <CanvasContextMenu
            key={menu.id}
            x={menu.x}
            y={menu.y}
            header={contextMenuContent.header}
            entries={contextMenuContent.entries}
            onClose={closeMenu}
          />
        ) : null}

        {detailAsset ? (
          <AssetDetailModal
            asset={detailAsset}
            assets={assets}
            jobs={jobs}
            onClose={() => setDetailAsset(null)}
            onDelete={onDeleteAsset}
            onContinue={(asset, tool) => { setDetailAsset(null); onOpenTool(asset, tool); }}
            onUseAsReference={(asset) => { addReference(asset); setDetailAsset(null); }}
            onExpandKit={(asset) => { expandKitItems(asset); }}
            onRunTool={onRunTool}
            onAssetUpdated={(updated) => {
              onAssetUpdated?.(updated);
              setDetailAsset((current) => current?.id === updated.id ? updated : current);
            }}
          />
        ) : null}
      </section>
    </CanvasActionContext.Provider>
  );
}

export function CreateView(props: {
  projectId: string;
  projectName: string;
  assets: StudioAsset[];
  jobs: StudioJob[];
  templates?: StudioTemplate[];
  activeAsset?: StudioAsset;
  focusAssetRequest?: { assetId: string; token: number };
  referencePreset?: StudioAsset;
  template?: StudioTemplate;
  onTemplateConsumed: () => void;
  onGenerate: (request: GenerationRequest) => Promise<void>;
  onUploadReference: (file: File) => Promise<StudioAsset>;
  onRunTool: (request: ToolRunRequest) => Promise<void>;
  onAssetUpdated?: (asset: StudioAsset) => void;
  onOpenTool: (asset: StudioAsset, tool: "text-edit" | "local-edit" | "cutout" | "upscale" | "crop") => void;
  onDeleteAsset: (asset: StudioAsset) => Promise<void>;
  onSelectAsset: (asset: StudioAsset) => void;
  onNotify: (message: string) => void;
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

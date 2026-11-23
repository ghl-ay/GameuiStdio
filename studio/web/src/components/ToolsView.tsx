import { useCallback, useEffect, useMemo, useRef, useState, type PointerEvent as ReactPointerEvent } from "react";
import type { StudioAsset, ToolRunRequest } from "../types";
import { EmptyState, Spinner } from "./Common";
import { CompareViewer } from "./CompareViewer";
import { Icon } from "./Icons";

const tools: Array<{ value: ToolRunRequest["tool"]; title: string; note: string; icon: "scissors" | "expand" | "palette" | "brush" | "crop" | "text" }> = [
  { value: "crop", title: "裁切", note: "按比例区域裁切，快速得到新尺寸资产", icon: "crop" },
  { value: "cutout", title: "一键抠图", note: "BiRefNet 自动去背景，输出透明 PNG", icon: "scissors" },
  { value: "upscale", title: "快速放大", note: "本地高质量重采样 + 锐化，适合先做交付验证", icon: "expand" },
  { value: "text-edit", title: "文字修改", note: "整图参考改图，精确修改标题、按钮文案与标签文字", icon: "text" },
  { value: "restyle", title: "风格重绘", note: "用 Qwen-Image 2.1 参考改图，保留主体并转换风格", icon: "palette" },
  { value: "local-edit", title: "选区重绘", note: "替换物体、背景或局部设计；不适合精确改字", icon: "brush" },
];

const promptPresets: Partial<Record<ToolRunRequest["tool"], Array<{ label: string; prompt: string }>>> = {
  "text-edit": [
    { label: "修改按钮文案", prompt: "将右侧按钮上的“侠客”改为“大侠”，保持字体、字号、颜色、描边和排版不变。" },
    { label: "修改标题", prompt: "将页面标题中的指定文字替换为新的文案，保持原有字体、字号、位置和整体风格。" },
    { label: "修正错别字", prompt: "只修正选中的错别字，保持其他文字、排版、颜色和画面内容不变。" },
  ],
  "local-edit": [
    { label: "移除物体", prompt: "彻底移除选区内的物体，用周围背景自然补齐，保持原有光照、材质和颗粒感。" },
    { label: "替换服装", prompt: "将选区内的服装替换为更精致的战斗装束，保持人物姿态、比例和原画风。" },
    { label: "修复细节", prompt: "修复选区内的手部与边缘细节，保持原有线条、配色和光影。" },
    { label: "添加光效", prompt: "在选区内添加柔和的环境光效，融入原图光源方向与整体色调。" },
  ],
  restyle: [
    { label: "暗黑奇幻", prompt: "转换为暗黑奇幻风格，保留主体轮廓、构图和姿态，材质更厚重，光影更强烈。" },
    { label: "赛博霓虹", prompt: "转换为赛博朋克霓虹风格，保留主体结构，加入冷紫色与青色光源和轻微颗粒。" },
    { label: "手绘水彩", prompt: "转换为手绘水彩风格，保留主体轮廓，加入纸张纹理与柔和晕染。" },
  ],
};

type Region = { x: number; y: number; width: number; height: number };
type ResizeHandle = "tl" | "tr" | "bl" | "br";
type DragMode = "create" | "move" | "resize";

const MIN_REGION = 0.03;
const MIN_ZOOM = 1;
const MAX_ZOOM = 8;
const DEFAULT_REGION: Region = { x: 0.25, y: 0.25, width: 0.5, height: 0.5 };

function formatPercent(value: number) {
  return String(Math.round(value * 1000) / 10);
}

function looksLikeTextEditPrompt(prompt: string) {
  const text = prompt.trim();
  if (!text) return false;
  if (/(文字|文案|字样|两个字|这几个字|错别字|标题字|按钮文字|标签文字|招牌)/.test(text)) return true;
  if (/(人物|角色|人体|服装|背景|武器|手部|面部|头发|光效|物体|一只|一个)/.test(text)) return false;
  return text.length <= 40 && /(改为|改成|替换为|换成|变成)/.test(text);
}

function PercentInput({
  label,
  value,
  onChange,
}: {
  label: string;
  value: number;
  onChange: (percent: number) => void;
}) {
  const [text, setText] = useState(() => formatPercent(value));
  const [editing, setEditing] = useState(false);

  useEffect(() => {
    if (!editing) setText(formatPercent(value));
  }, [editing, value]);

  function commit() {
    setEditing(false);
    const parsed = Number(text.replace(/[^\d.]/g, ""));
    if (Number.isFinite(parsed) && text.trim() !== "") onChange(Math.min(100, Math.max(0, parsed)));
    else setText(formatPercent(value));
  }

  return (
    <label className="region-field">
      <span>{label}</span>
      <span className="region-input">
        <input
          inputMode="decimal"
          value={editing ? text : formatPercent(value)}
          onFocus={() => {
            setEditing(true);
            setText(formatPercent(value));
          }}
          onChange={(event) => setText(event.target.value)}
          onBlur={commit}
          onKeyDown={(event) => {
            if (event.key === "Enter") event.currentTarget.blur();
          }}
        />
        <i>%</i>
      </span>
    </label>
  );
}

export function ToolsView({
  projectId,
  assets,
  onRun,
  preset,
}: {
  projectId: string;
  assets: StudioAsset[];
  onRun: (request: ToolRunRequest) => Promise<void>;
  preset?: { assetId: string; tool: ToolRunRequest["tool"]; nonce: number };
}) {
  const [tool, setTool] = useState<ToolRunRequest["tool"]>("cutout");
  const [assetId, setAssetId] = useState(assets[0]?.id || "");
  const [prompt, setPrompt] = useState("");
  const [scale, setScale] = useState(4);
  const [region, setRegion] = useState<Region>(DEFAULT_REGION);
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState("");
  const [dragMode, setDragMode] = useState<DragMode | null>(null);
  const [zoom, setZoom] = useState(1);
  const [pan, setPan] = useState({ x: 0, y: 0 });
  const [panMode, setPanMode] = useState(false);
  const [panning, setPanning] = useState(false);
  const [compareTarget, setCompareTarget] = useState<{ before: StudioAsset; after: StudioAsset } | null>(null);
  const previewRef = useRef<HTMLDivElement>(null);
  const viewportRef = useRef<HTMLDivElement>(null);
  const stageRef = useRef<HTMLDivElement>(null);
  const previousRegion = useRef<Region>(DEFAULT_REGION);
  const dragRef = useRef<{ mode: DragMode; handle?: ResizeHandle; start: { x: number; y: number }; origin: Region } | null>(null);
  const panDragRef = useRef<{ start: { x: number; y: number }; pan: { x: number; y: number } } | null>(null);
  const zoomRef = useRef(zoom);
  const panRef = useRef(pan);
  zoomRef.current = zoom;
  panRef.current = pan;
  const selected = useMemo(() => assets.find((asset) => asset.id === assetId), [assets, assetId]);

  const sourceResults = useMemo(() => {
    if (!selected) return [];
    return assets
      .filter((asset) => asset.metadata?.sourceAssetId === selected.id)
      .sort((a, b) => String(b.createdAt).localeCompare(String(a.createdAt)));
  }, [assets, selected]);
  const latestResult = sourceResults[0];

  const clampPan = useCallback((next: { x: number; y: number }, zoomValue: number) => {
    const viewport = viewportRef.current;
    const stage = stageRef.current;
    if (!viewport || !stage) return next;
    const maxX = Math.max(0, (stage.offsetWidth * zoomValue - viewport.clientWidth) / 2);
    const maxY = Math.max(0, (stage.offsetHeight * zoomValue - viewport.clientHeight) / 2);
    return {
      x: Math.min(maxX, Math.max(-maxX, next.x)),
      y: Math.min(maxY, Math.max(-maxY, next.y)),
    };
  }, []);

  // 以光标位置为锚点缩放：视图先放大，再按光标偏移换算平移量，避免画面跳动。
  const zoomAt = useCallback((target: number, clientX: number, clientY: number) => {
    const viewport = viewportRef.current;
    if (!viewport) return;
    const currentZoom = zoomRef.current;
    const nextZoom = Math.min(MAX_ZOOM, Math.max(MIN_ZOOM, target));
    if (Math.abs(nextZoom - currentZoom) < 0.001) return;
    const rect = viewport.getBoundingClientRect();
    const cx = clientX - rect.left - rect.width / 2;
    const cy = clientY - rect.top - rect.height / 2;
    const contentX = (cx - panRef.current.x) / currentZoom;
    const contentY = (cy - panRef.current.y) / currentZoom;
    setZoom(nextZoom);
    setPan(clampPan({ x: cx - contentX * nextZoom, y: cy - contentY * nextZoom }, nextZoom));
  }, [clampPan]);

  function zoomBy(factor: number) {
    const viewport = viewportRef.current;
    if (!viewport) return;
    const rect = viewport.getBoundingClientRect();
    zoomAt(zoomRef.current * factor, rect.left + rect.width / 2, rect.top + rect.height / 2);
  }

  function resetView() {
    setZoom(1);
    setPan({ x: 0, y: 0 });
    setPanMode(false);
  }

  useEffect(() => {
    if (!assets.length) {
      if (assetId) setAssetId("");
      return;
    }
    if (!assets.some((asset) => asset.id === assetId)) setAssetId(assets[0].id);
  }, [assets, assetId]);

  useEffect(() => {
    if (!preset) return;
    setTool(preset.tool);
    setAssetId(preset.assetId);
  }, [preset]);

  useEffect(() => {
    setZoom(1);
    setPan({ x: 0, y: 0 });
    setPanMode(false);
    setCompareTarget(null);
  }, [selected?.id]);

  useEffect(() => {
    if (zoom <= MIN_ZOOM + 0.001) setPanMode(false);
  }, [zoom]);

  useEffect(() => {
    stageRef.current?.style.setProperty("--zoom", String(zoom));
  }, [selected?.id, zoom]);

  useEffect(() => {
    const preview = previewRef.current;
    if (!preview) return;
    function handleWheel(event: WheelEvent) {
      event.preventDefault();
      const factor = Math.exp(-event.deltaY * 0.0018);
      zoomAt(zoomRef.current * factor, event.clientX, event.clientY);
    }
    preview.addEventListener("wheel", handleWheel, { passive: false });
    return () => preview.removeEventListener("wheel", handleWheel);
  }, [selected?.id, zoomAt]);

  useEffect(() => {
    function handleResize() {
      setPan((current) => clampPan(current, zoomRef.current));
    }
    window.addEventListener("resize", handleResize);
    return () => window.removeEventListener("resize", handleResize);
  }, [clampPan]);

  const activeTool = tools.find((item) => item.value === tool) || tools[0];
  const needsPrompt = tool === "restyle" || tool === "text-edit" || tool === "local-edit";
  const needsRegion = tool === "crop" || tool === "local-edit";
  const presets = promptPresets[tool] || [];
  const localEditTextWarning = tool === "local-edit" && looksLikeTextEditPrompt(prompt);

  const regionPx = selected && selected.width && selected.height
    ? `约 ${Math.max(1, Math.round(region.width * selected.width))} × ${Math.max(1, Math.round(region.height * selected.height))} px`
    : `${Math.round(region.width * 100)}% × ${Math.round(region.height * 100)}%`;

  const runMeta = tool === "upscale"
    ? `${scale}× 放大 · 本地重采样`
    : tool === "cutout"
      ? "透明 PNG 输出"
      : tool === "text-edit"
        ? "整图文字修改 · Qwen 2.1 Edit"
        : tool === "restyle"
          ? "整图风格重绘 · Qwen 2.1 Edit"
          : needsRegion
            ? `选区 ${regionPx.replace("约 ", "")}`
            : "整图处理";

  const outputSize = selected && selected.width && selected.height
    ? tool === "upscale"
      ? `${selected.width * scale} × ${selected.height * scale}`
      : needsRegion
        ? `${Math.max(1, Math.round(region.width * selected.width))} × ${Math.max(1, Math.round(region.height * selected.height))}`
        : `${selected.width} × ${selected.height}`
    : "—";

  function pointerPosition(event: { clientX: number; clientY: number }) {
    const rect = stageRef.current?.getBoundingClientRect();
    if (!rect || !rect.width || !rect.height) return { x: 0, y: 0 };
    return {
      x: Math.min(1, Math.max(0, (event.clientX - rect.left) / rect.width)),
      y: Math.min(1, Math.max(0, (event.clientY - rect.top) / rect.height)),
    };
  }

  function insideRegion(point: { x: number; y: number }, target: Region) {
    return point.x >= target.x && point.x <= target.x + target.width
      && point.y >= target.y && point.y <= target.y + target.height;
  }

  function beginPointer(event: ReactPointerEvent<HTMLDivElement>) {
    const viewport = viewportRef.current;
    if (!viewport) return;
    if (event.button === 1 || panMode) {
      event.preventDefault();
      panDragRef.current = { start: { x: event.clientX, y: event.clientY }, pan: panRef.current };
      setPanning(true);
      try { viewport.setPointerCapture(event.pointerId); } catch { /* ignore */ }
      return;
    }
    if (!needsRegion || event.button !== 0) return;
    const rect = stageRef.current?.getBoundingClientRect();
    if (!rect || event.clientX < rect.left || event.clientX > rect.right || event.clientY < rect.top || event.clientY > rect.bottom) return;
    const point = pointerPosition(event);
    const origin = region;
    const handle = (event.target as HTMLElement).closest<HTMLElement>("[data-handle]")?.dataset.handle as ResizeHandle | undefined;
    previousRegion.current = origin;

    // Shift 强制重画：即使按在选区/角点上，也从当前位置开始框一个全新选区。
    const forceCreate = event.shiftKey;

    let mode: DragMode;
    if (handle && !forceCreate) mode = "resize";
    else if (!forceCreate && insideRegion(point, origin)) mode = "move";
    else mode = "create";

    if (mode === "create") setRegion({ x: point.x, y: point.y, width: 0, height: 0 });
    dragRef.current = { mode, handle, start: point, origin };
    setDragMode(mode);
    try { viewport.setPointerCapture(event.pointerId); } catch { /* ignore */ }
  }

  function movePointer(event: ReactPointerEvent<HTMLDivElement>) {
    const panDrag = panDragRef.current;
    if (panDrag) {
      setPan(clampPan({
        x: panDrag.pan.x + event.clientX - panDrag.start.x,
        y: panDrag.pan.y + event.clientY - panDrag.start.y,
      }, zoomRef.current));
      return;
    }

    const drag = dragRef.current;
    if (!drag) return;
    const point = pointerPosition(event);
    const { mode, handle, start, origin } = drag;

    if (mode === "create") {
      setRegion({
        x: Math.min(start.x, point.x),
        y: Math.min(start.y, point.y),
        width: Math.abs(point.x - start.x),
        height: Math.abs(point.y - start.y),
      });
      return;
    }

    if (mode === "move") {
      const x = Math.min(1 - origin.width, Math.max(0, origin.x + point.x - start.x));
      const y = Math.min(1 - origin.height, Math.max(0, origin.y + point.y - start.y));
      setRegion({ x, y, width: origin.width, height: origin.height });
      return;
    }

    let left = origin.x;
    let top = origin.y;
    let right = origin.x + origin.width;
    let bottom = origin.y + origin.height;
    if (handle === "tl" || handle === "bl") left = Math.min(right - MIN_REGION, Math.max(0, point.x));
    if (handle === "tr" || handle === "br") right = Math.max(left + MIN_REGION, Math.min(1, point.x));
    if (handle === "tl" || handle === "tr") top = Math.min(bottom - MIN_REGION, Math.max(0, point.y));
    if (handle === "bl" || handle === "br") bottom = Math.max(top + MIN_REGION, Math.min(1, point.y));
    setRegion({ x: left, y: top, width: right - left, height: bottom - top });
  }

  function endPointer(event: ReactPointerEvent<HTMLDivElement>) {
    if (panDragRef.current) {
      panDragRef.current = null;
      setPanning(false);
      try { event.currentTarget.releasePointerCapture(event.pointerId); } catch { /* ignore */ }
      return;
    }
    const drag = dragRef.current;
    if (!drag) return;
    dragRef.current = null;
    setDragMode(null);
    try { event.currentTarget.releasePointerCapture(event.pointerId); } catch { /* ignore */ }
    if (drag.mode === "create") {
      setRegion((current) => (
        current.width < MIN_REGION || current.height < MIN_REGION ? previousRegion.current : current
      ));
    }
  }

  function setRegionField(key: keyof Region, percent: number) {
    const next = Math.min(100, Math.max(0, percent)) / 100;
    setRegion((current) => {
      if (key === "x") return { ...current, x: Math.min(1 - current.width, next) };
      if (key === "y") return { ...current, y: Math.min(1 - current.height, next) };
      if (key === "width") return { ...current, width: Math.max(MIN_REGION, Math.min(1 - current.x, next)) };
      return { ...current, height: Math.max(MIN_REGION, Math.min(1 - current.y, next)) };
    });
  }

  function selectWholeImage() {
    setRegion({ x: 0, y: 0, width: 1, height: 1 });
  }

  function resetRegion() {
    setRegion(DEFAULT_REGION);
  }

  function switchToTextEdit() {
    setTool("text-edit");
    setError("");
  }

  async function run() {
    if (!selected) return;
    if (needsPrompt && !prompt.trim()) {
      setError(tool === "text-edit" ? "请填写文字修改指令" : "请填写编辑描述");
      return;
    }
    setSubmitting(true);
    setError("");
    try {
      await onRun({
        projectId,
        tool,
        assetId: selected.id,
        prompt: needsPrompt ? prompt.trim() : undefined,
        scale: tool === "upscale" ? scale : undefined,
        region: needsRegion ? region : undefined,
      });
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "任务提交失败");
    } finally {
      setSubmitting(false);
    }
  }

  return (
    <section className="view-stack tool-view-stack">
      <div className="view-heading tool-view-heading">
        <div>
          <span className="eyebrow">ASSET TOOLKIT</span>
          <h1>图像工具</h1>
          <p>改文字、替换物体或调整风格时，先选对编辑目标再运行；所有任务走本地队列。</p>
        </div>
      </div>

      <div className="tools-layout">
        <aside className="tool-selector" aria-label="图像工具">
          {tools.map((item) => (
            <button
              key={item.value}
              type="button"
              className={`tool-card ${tool === item.value ? "active" : ""}`}
              aria-pressed={tool === item.value}
              onClick={() => { setTool(item.value); setError(""); }}
            >
              <span className={`tool-icon ${item.value}`}><Icon name={item.icon} size={19} /></span>
              <span><strong>{item.title}</strong><small>{item.note}</small></span>
            </button>
          ))}
        </aside>

        <div className="tool-workbench">
          <header className="tool-workbench-head">
            <div>
              <span className="eyebrow">IMAGE TOOL</span>
              <h2>{activeTool.title}</h2>
              <p className="tool-workbench-desc">{activeTool.note}</p>
            </div>
            {selected ? (
              <div className="tool-source-meta" title={selected.name}>
                <strong>{selected.name}</strong>
                <span>{selected.width && selected.height ? `${selected.width} × ${selected.height}` : `${assets.length} 个资产`}</span>
              </div>
            ) : null}
          </header>

          {assets.length === 0 ? (
            <EmptyState icon="image" title="还没有可处理的资产" body="先在创作台生成图片，或从资产库上传参考图。" />
          ) : (
            <>
              <div className="tool-editor">
                <div className="tool-stage-column">
                  <div className="source-strip" role="listbox" aria-label="选择源图">
                    {assets.map((asset) => (
                      <button
                        key={asset.id}
                        type="button"
                        role="option"
                        aria-selected={asset.id === assetId}
                        className={`source-thumb ${asset.id === assetId ? "active" : ""}`}
                        onClick={() => setAssetId(asset.id)}
                        title={asset.name}
                      >
                        <img src={asset.fileUrl} alt={asset.name} loading="lazy" />
                        {asset.id === assetId ? <span className="source-check"><Icon name="check" size={9} /></span> : null}
                      </button>
                    ))}
                  </div>

                  {selected ? (
                    <div ref={previewRef} className={`tool-preview ${needsRegion ? "is-selectable" : ""} ${panMode ? "is-pan-mode" : ""} ${panning ? "is-panning" : ""} ${dragMode ? "is-dragging" : ""}`}>
                      <div
                        className="preview-viewport"
                        ref={viewportRef}
                        onPointerDown={beginPointer}
                        onPointerMove={movePointer}
                        onPointerUp={endPointer}
                        onPointerCancel={endPointer}
                        onMouseDown={(event) => { if (event.button === 1) event.preventDefault(); }}
                      >
                        <div
                          className="selection-stage"
                          ref={stageRef}
                          style={{ transform: `translate(${pan.x}px, ${pan.y}px) scale(${zoom})` }}
                        >
                          <img src={selected.fileUrl} alt={selected.name} draggable={false} />
                          {needsRegion ? (
                            <div className="region-overlay" style={{ left: `${region.x * 100}%`, top: `${region.y * 100}%`, width: `${region.width * 100}%`, height: `${region.height * 100}%` }}>
                              <span>{tool === "crop" ? "裁切区域" : "编辑区域"}</span>
                              {(["tl", "tr", "bl", "br"] as const).map((handle) => (
                                <b key={handle} className={`region-handle ${handle}`} data-handle={handle} />
                              ))}
                            </div>
                          ) : null}
                        </div>
                      </div>

                      <div className="preview-zoom">
                        <button type="button" onClick={() => zoomBy(0.8)} disabled={zoom <= MIN_ZOOM + 0.001} title="缩小" aria-label="缩小">−</button>
                        <button type="button" className="preview-zoom-value" onClick={resetView} title="重置为适应画布">{Math.round(zoom * 100)}%</button>
                        <button type="button" onClick={() => zoomBy(1.25)} disabled={zoom >= MAX_ZOOM - 0.001} title="放大" aria-label="放大">+</button>
                        <span className="preview-zoom-sep" />
                        <button
                          type="button"
                          className={panMode ? "active" : ""}
                          disabled={zoom <= MIN_ZOOM + 0.001}
                          onClick={() => setPanMode((value) => !value)}
                          title="平移模式（也可按住鼠标中键拖动）"
                          aria-label="平移模式"
                        >
                          <Icon name="move" size={13} />
                        </button>
                      </div>

                      <div className="selection-hint">
                        {needsRegion ? "滚轮缩放 · 拖动框选 · 拖选区移动 · 拖角点缩放 · Shift+拖动重画" : "滚轮缩放 · 中键拖动画布"}
                      </div>
                    </div>
                  ) : null}
                </div>

                <div className="tool-options">
                  {tool === "upscale" ? (
                    <div className="field-block">
                      <label className="field-label">放大倍率</label>
                      <div className="choice-row">
                        <button type="button" className={`choice-card ${scale === 2 ? "active" : ""}`} onClick={() => setScale(2)}><strong>2×</strong><small>快速预览</small></button>
                        <button type="button" className={`choice-card ${scale === 4 ? "active" : ""}`} onClick={() => setScale(4)}><strong>4×</strong><small>交付尺寸</small></button>
                      </div>
                    </div>
                  ) : null}

                  {tool === "local-edit" ? (
                    <div className="field-block">
                      <label className="field-label">编辑目标</label>
                      <div className="choice-row edit-target-row">
                        <button type="button" className="choice-card active" onClick={() => setError("")}>
                          <strong>物体 / 背景</strong>
                          <small>用蒙版替换选区内内容</small>
                        </button>
                        <button type="button" className="choice-card" onClick={switchToTextEdit}>
                          <strong>文字 / 文案</strong>
                          <small>改用整图参考编辑，避免文字被抑制</small>
                        </button>
                      </div>
                    </div>
                  ) : null}

                  {localEditTextWarning ? (
                    <div className="tool-intent-warning">
                      <Icon name="alert" size={17} />
                      <div>
                        <strong>这看起来是在修改文字</strong>
                        <p>选区重绘的提示词会抑制文字生成，精确改字建议改用“文字修改”。本任务仍可继续运行，但效果可能不稳定。</p>
                      </div>
                      <button type="button" onClick={switchToTextEdit}>切换到文字修改</button>
                    </div>
                  ) : null}

                  {needsRegion ? (
                    <div className="field-block">
                      <div className="field-block-head">
                        <label className="field-label">{tool === "crop" ? "裁切区域" : "编辑区域"}</label>
                        <div className="field-quick">
                          <button type="button" onClick={selectWholeImage}>全选</button>
                          <button type="button" onClick={resetRegion}>重置</button>
                        </div>
                      </div>
                      <div className="region-fields">
                        <PercentInput label="X" value={region.x} onChange={(value) => setRegionField("x", value)} />
                        <PercentInput label="Y" value={region.y} onChange={(value) => setRegionField("y", value)} />
                        <PercentInput label="宽" value={region.width} onChange={(value) => setRegionField("width", value)} />
                        <PercentInput label="高" value={region.height} onChange={(value) => setRegionField("height", value)} />
                      </div>
                      <div className="region-meta">
                        <span>{regionPx}</span>
                        <span>百分比定位</span>
                      </div>
                      <p className="help-note">也可以直接在图片上拖动框选；拖动选区内部可移动，拖四个角可缩放。</p>
                    </div>
                  ) : null}

                  {needsPrompt ? (
                    <div className="field-block">
                      <label className="field-label" htmlFor="tool-prompt">
                        {tool === "text-edit" ? "要修改哪些文字" : tool === "local-edit" ? "选区内要替换成什么" : "重绘描述"}
                      </label>
                      {presets.length ? (
                        <div className="prompt-presets">
                          {presets.map((item) => (
                            <button key={item.label} type="button" onClick={() => setPrompt(item.prompt)} title={item.prompt}>
                              {item.label}
                            </button>
                          ))}
                        </div>
                      ) : null}
                      <textarea
                        id="tool-prompt"
                        className="prompt-area compact"
                        value={prompt}
                        onChange={(event) => setPrompt(event.target.value)}
                        placeholder={tool === "text-edit"
                          ? "例如：将右侧的“侠客”改为“大侠”，保持字体、字号、颜色和排版不变"
                          : tool === "local-edit"
                            ? "例如：把选中的人物完全替换成一只小狗，并融入原图的霓虹光照、阴影和颗粒风格"
                            : "例如：转换为暗黑奇幻风格，保持轮廓、光照和材质"}
                      />
                      {tool === "text-edit" ? (
                        <p className="help-note">请明确写出原文字和替换文字。文字修改会编辑整图，不保证字体像素级完全一致，生成后需要检查。</p>
                      ) : tool === "local-edit" ? (
                        <p className="help-note">移除物体时把选区画得比物体略大一圈，可减少边缘残留；精确改字请使用“文字修改”。</p>
                      ) : null}
                    </div>
                  ) : null}

                  {tool === "cutout" ? (
                    <div className="tool-explainer">
                      <Icon name="scissors" size={18} />
                      <div><strong>透明 PNG 输出</strong><p>适合按钮、图标、角色、道具。复杂背景与发丝边缘建议人工检查。</p></div>
                    </div>
                  ) : null}

                  {selected && (!needsPrompt || tool === "text-edit") ? (
                    <div className="tool-info-card">
                      <span className="eyebrow">OUTPUT</span>
                      <dl>
                        <div><dt>输出尺寸</dt><dd>{outputSize}</dd></div>
                        <div><dt>格式</dt><dd>{tool === "cutout" ? "PNG · 透明通道" : tool === "upscale" ? "PNG · 本地重采样" : "PNG"}</dd></div>
                        <div><dt>工作流</dt><dd>{tool === "text-edit" ? "Qwen-Image 2.1 Edit" : "本地处理"}</dd></div>
                        <div><dt>来源尺寸</dt><dd>{selected.width && selected.height ? `${selected.width} × ${selected.height}` : "未知"}</dd></div>
                      </dl>
                      <p className="help-note">
                        {tool === "text-edit"
                          ? "文字修改使用整图参考编辑，适合标题、按钮、标签和招牌文案；复杂排版请生成后人工验收。"
                          : tool === "crop"
                          ? "裁切结果按选区范围输出，不会缩放原图。"
                          : tool === "upscale"
                            ? "放大使用本地高质量重采样，先处理干净背景再放大会更稳。"
                            : tool === "cutout"
                              ? "复杂背景、发丝与半透明边缘建议出图后放大检查。"
                              : "结果会写入资产库，可继续放大或再次编辑。"}
                      </p>
                    </div>
                  ) : null}
                </div>
              </div>

              <footer className="tool-run-bar">
                <div className="tool-run-summary">
                  <span className="tool-run-source">{selected?.name}</span>
                  <span className="tool-run-meta">{runMeta}</span>
                </div>
                {latestResult && selected ? (
                  <button
                    type="button"
                    className="tool-compare-button"
                    onClick={() => setCompareTarget({ before: selected, after: latestResult })}
                    title={`该源图已有 ${sourceResults.length} 个结果，打开滑动对比`}
                  >
                    <Icon name="compare" size={14} /> 对比结果{sourceResults.length > 1 ? ` · ${sourceResults.length}` : ""}
                  </button>
                ) : null}
                {error ? <div className="tool-run-error"><Icon name="alert" size={13} /> {error}</div> : null}
                <button className="tool-run-button" disabled={submitting || !selected} onClick={run}>
                  {submitting ? <Spinner label="提交中" /> : <><Icon name="play" size={15} />运行 {activeTool.title}</>}
                </button>
              </footer>
            </>
          )}
        </div>
      </div>

      {compareTarget ? (
        <CompareViewer
          before={compareTarget.before}
          after={compareTarget.after}
          onClose={() => setCompareTarget(null)}
          onContinue={(asset) => { setAssetId(asset.id); setCompareTarget(null); }}
        />
      ) : null}
    </section>
  );
}

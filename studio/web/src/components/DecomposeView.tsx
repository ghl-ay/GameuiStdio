import { useCallback, useEffect, useMemo, useRef, useState, type CSSProperties, type PointerEvent as ReactPointerEvent } from "react";
import type { ComponentBox, ComponentKind, StudioAsset, ToolRunRequest } from "../types";
import { EmptyState, Spinner } from "./Common";
import { Icon } from "./Icons";

const kindOptions: Array<{ value: ComponentKind; label: string }> = [
  { value: "button", label: "按钮" },
  { value: "panel", label: "面板" },
  { value: "card", label: "卡片" },
  { value: "icon", label: "图标" },
  { value: "badge", label: "徽章" },
  { value: "progress", label: "进度条" },
  { value: "popup", label: "弹窗" },
  { value: "control", label: "控件" },
  { value: "currency", label: "货币" },
  { value: "character", label: "角色头像" },
  { value: "decoration", label: "装饰" },
  { value: "background", label: "背景" },
];

const kindLabel = (kind: ComponentKind) => kindOptions.find((item) => item.value === kind)?.label || kind;

type BoxItem = ComponentBox & { id: string };
type ResizeHandle = "tl" | "tr" | "bl" | "br";
type DragMode = "create" | "move" | "resize";

const MIN_BOX = 0.02;
const MIN_ZOOM = 1;
const MAX_ZOOM = 8;

function formatPercent(value: number) {
  return String(Math.round(value * 1000) / 10);
}

function clampBoxPoint(value: number) {
  return Math.min(1, Math.max(0, value));
}

/** 裁切缩略图：用原图做背景，按框区域取景（百分比定位公式） */
function cropBackground(fileUrl: string, box: { x: number; y: number; width: number; height: number }): CSSProperties {
  const position = (offset: number, size: number) => (size >= 1 ? "0%" : `${(offset / (1 - size)) * 100}%`);
  return {
    backgroundImage: `url("${fileUrl}")`,
    backgroundSize: `${(1 / Math.max(box.width, MIN_BOX)) * 100}% ${(1 / Math.max(box.height, MIN_BOX)) * 100}%`,
    backgroundPosition: `${position(box.x, box.width)} ${position(box.y, box.height)}`,
  };
}

function newBoxId() {
  return `box-${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 7)}`;
}

export function DecomposeView({
  projectId,
  assets,
  onRun,
  onUpload,
}: {
  projectId: string;
  assets: StudioAsset[];
  onRun: (request: ToolRunRequest) => Promise<void>;
  onUpload: (file: File) => Promise<StudioAsset>;
}) {
  const [assetId, setAssetId] = useState(assets[0]?.id || "");
  const [boxes, setBoxes] = useState<BoxItem[]>([]);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [method, setMethod] = useState<"ai" | "quick">("ai");
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState("");
  const [zoom, setZoom] = useState(1);
  const [pan, setPan] = useState({ x: 0, y: 0 });
  const [panMode, setPanMode] = useState(false);
  const [panning, setPanning] = useState(false);
  const [dragMode, setDragMode] = useState<DragMode | null>(null);
  const fileInputRef = useRef<HTMLInputElement>(null);
  const previewRef = useRef<HTMLDivElement>(null);
  const viewportRef = useRef<HTMLDivElement>(null);
  const stageRef = useRef<HTMLDivElement>(null);
  const dragRef = useRef<{ mode: DragMode; handle?: ResizeHandle; boxId: string; start: { x: number; y: number }; origin: BoxItem } | null>(null);
  const panDragRef = useRef<{ start: { x: number; y: number }; pan: { x: number; y: number } } | null>(null);
  const zoomRef = useRef(zoom);
  const panRef = useRef(pan);
  zoomRef.current = zoom;
  panRef.current = pan;

  const selected = useMemo(() => assets.find((asset) => asset.id === assetId), [assets, assetId]);

  useEffect(() => {
    if (!assets.length) {
      if (assetId) setAssetId("");
      return;
    }
    if (!assets.some((asset) => asset.id === assetId)) setAssetId(assets[0].id);
  }, [assets, assetId]);

  // 切换源图时清空框选：框的坐标绑定在当前截图上。
  useEffect(() => {
    setBoxes([]);
    setSelectedId(null);
    setZoom(1);
    setPan({ x: 0, y: 0 });
    setPanMode(false);
    setError("");
  }, [assetId]);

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
  }, [assetId, zoomAt]);

  useEffect(() => {
    if (zoom <= MIN_ZOOM + 0.001) setPanMode(false);
  }, [zoom]);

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

  function pointerPosition(event: { clientX: number; clientY: number }) {
    const rect = stageRef.current?.getBoundingClientRect();
    if (!rect || !rect.width || !rect.height) return { x: 0, y: 0 };
    return {
      x: clampBoxPoint((event.clientX - rect.left) / rect.width),
      y: clampBoxPoint((event.clientY - rect.top) / rect.height),
    };
  }

  function beginPointer(event: ReactPointerEvent<HTMLDivElement>) {
    const viewport = viewportRef.current;
    if (!viewport || !selected) return;
    if (event.button === 1 || panMode) {
      event.preventDefault();
      panDragRef.current = { start: { x: event.clientX, y: event.clientY }, pan: panRef.current };
      setPanning(true);
      try { viewport.setPointerCapture(event.pointerId); } catch { /* ignore */ }
      return;
    }
    if (event.button !== 0) return;
    const rect = stageRef.current?.getBoundingClientRect();
    if (!rect || event.clientX < rect.left || event.clientX > rect.right || event.clientY < rect.top || event.clientY > rect.bottom) return;
    const point = pointerPosition(event);

    const handle = (event.target as HTMLElement).closest<HTMLElement>("[data-box-handle]")?.dataset.boxHandle as ResizeHandle | undefined;
    const hitNode = (event.target as HTMLElement).closest<HTMLElement>("[data-box-id]");
    const hitBox = hitNode ? boxes.find((box) => box.id === hitNode.dataset.boxId) : undefined;

    let mode: DragMode;
    let box: BoxItem;
    if (handle && hitBox) {
      mode = "resize";
      box = hitBox;
    } else if (hitBox) {
      mode = "move";
      box = hitBox;
    } else {
      mode = "create";
      box = { id: newBoxId(), x: point.x, y: point.y, width: 0, height: 0, kind: "button" };
      setBoxes((current) => [...current, box]);
      setSelectedId(box.id);
    }
    setSelectedId(box.id);
    dragRef.current = { mode, handle, boxId: box.id, start: point, origin: box };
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
      const next = {
        x: Math.min(start.x, point.x),
        y: Math.min(start.y, point.y),
        width: Math.abs(point.x - start.x),
        height: Math.abs(point.y - start.y),
      };
      setBoxes((current) => current.map((box) => (box.id === drag.boxId ? { ...box, ...next } : box)));
      return;
    }

    if (mode === "move") {
      const next = {
        x: Math.min(1 - origin.width, Math.max(0, origin.x + point.x - start.x)),
        y: Math.min(1 - origin.height, Math.max(0, origin.y + point.y - start.y)),
      };
      setBoxes((current) => current.map((box) => (box.id === drag.boxId ? { ...box, ...next } : box)));
      return;
    }

    let left = origin.x;
    let top = origin.y;
    let right = origin.x + origin.width;
    let bottom = origin.y + origin.height;
    if (handle === "tl" || handle === "bl") left = Math.min(right - MIN_BOX, Math.max(0, point.x));
    if (handle === "tr" || handle === "br") right = Math.max(left + MIN_BOX, Math.min(1, point.x));
    if (handle === "tl" || handle === "tr") top = Math.min(bottom - MIN_BOX, Math.max(0, point.y));
    if (handle === "bl" || handle === "br") bottom = Math.max(top + MIN_BOX, Math.min(1, point.y));
    const next = { x: left, y: top, width: right - left, height: bottom - top };
    setBoxes((current) => current.map((box) => (box.id === drag.boxId ? { ...box, ...next } : box)));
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
      // 拖得太小视为误触，丢弃空框。
      setBoxes((current) => current.filter((box) => box.id !== drag.boxId || (box.width >= MIN_BOX && box.height >= MIN_BOX)));
    }
  }

  function removeBox(id: string) {
    setBoxes((current) => current.filter((box) => box.id !== id));
    setSelectedId((current) => (current === id ? null : current));
  }

  function setBoxKind(id: string, kind: ComponentKind) {
    setBoxes((current) => current.map((box) => (box.id === id ? { ...box, kind } : box)));
  }

  useEffect(() => {
    function handleKeyDown(event: KeyboardEvent) {
      const target = event.target as HTMLElement | null;
      if (target && ["INPUT", "TEXTAREA", "SELECT"].includes(target.tagName)) return;
      if ((event.key === "Delete" || event.key === "Backspace") && selectedId) {
        event.preventDefault();
        removeBox(selectedId);
      }
      if (event.key === "Escape") setSelectedId(null);
    }
    window.addEventListener("keydown", handleKeyDown);
    return () => window.removeEventListener("keydown", handleKeyDown);
  }, [selectedId]);

  async function uploadScreenshot(file: File) {
    setError("");
    try {
      const asset = await onUpload(file);
      setAssetId(asset.id);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "上传失败");
    }
  }

  function boxPixelSize(box: BoxItem) {
    if (!selected?.width || !selected?.height) return `${formatPercent(box.width)}% × ${formatPercent(box.height)}%`;
    return `${Math.max(1, Math.round(box.width * selected.width))} × ${Math.max(1, Math.round(box.height * selected.height))} px`;
  }

  async function run() {
    if (!selected || !boxes.length) return;
    setSubmitting(true);
    setError("");
    try {
      for (const box of boxes) {
        const payload: ComponentBox = {
          x: Math.round(box.x * 10000) / 10000,
          y: Math.round(box.y * 10000) / 10000,
          width: Math.round(Math.max(MIN_BOX, box.width) * 10000) / 10000,
          height: Math.round(Math.max(MIN_BOX, box.height) * 10000) / 10000,
          kind: box.kind,
        };
        await onRun({
          projectId,
          tool: "decompose",
          assetId: selected.id,
          method,
          boxes: [payload],
        });
      }
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "任务提交失败");
    } finally {
      setSubmitting(false);
    }
  }

  return (
    <section className="view-stack decomp-view">
      <div className="view-heading decomp-heading">
        <div>
          <span className="eyebrow">REFERENCE DECOMPOSE</span>
          <h1>拆解生成</h1>
          <p>上传一张参考 UI 截图，框选组件后批量生成独立素材：AI 重绘去文字杂质，或快速裁切抠图。</p>
        </div>
        <button type="button" className="btn btn-primary" onClick={() => fileInputRef.current?.click()}>
          <Icon name="upload" size={15} /> 上传截图
        </button>
      </div>

      {!selected ? (
        <EmptyState
          icon="image"
          title="还没有可拆解的截图"
          body="先上传一张别人的 UI 截图或从创作台保存一张页面图，再来框选组件。"
          action={
            <button type="button" className="btn btn-primary" onClick={() => fileInputRef.current?.click()}>
              <Icon name="upload" size={15} /> 上传截图
            </button>
          }
        />
      ) : (
        <div className="decomp-workbench">
          <aside className="decomp-source-rail" aria-label="选择源截图">
            {assets.map((asset) => (
              <button
                key={asset.id}
                type="button"
                role="option"
                aria-selected={asset.id === assetId}
                className={`source-thumb decomp-source-thumb ${asset.id === assetId ? "active" : ""}`}
                onClick={() => setAssetId(asset.id)}
                title={asset.name}
              >
                <img src={asset.fileUrl} alt={asset.name} loading="lazy" />
                {asset.id === assetId ? <span className="source-check"><Icon name="check" size={9} /></span> : null}
              </button>
            ))}
            <button type="button" className="decomp-add-source" onClick={() => fileInputRef.current?.click()} title="上传新截图">
              <Icon name="plus" size={14} />
            </button>
          </aside>

          <div className="decomp-stage">
            <div
              ref={previewRef}
              className={`tool-preview decomp-stage-canvas ${panMode ? "is-pan-mode" : ""} ${panning ? "is-panning" : ""} ${dragMode ? "is-dragging" : ""}`}
            >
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
                  {boxes.map((box, index) => {
                    const active = box.id === selectedId;
                    return (
                      <div
                        key={box.id}
                        data-box-id={box.id}
                        className={`decomp-box ${active ? "active" : ""}`}
                        style={{
                          left: `${box.x * 100}%`,
                          top: `${box.y * 100}%`,
                          width: `${box.width * 100}%`,
                          height: `${box.height * 100}%`,
                        }}
                      >
                        <span className="decomp-box-tag">{index + 1} · {kindLabel(box.kind)}</span>
                        {active ? (["tl", "tr", "bl", "br"] as const).map((handle) => (
                          <b key={handle} className="region-handle decomp-box-handle" data-box-handle={handle} />
                        )) : null}
                      </div>
                    );
                  })}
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

              <div className="selection-hint">拖拽画框标记组件 · 拖框移动 · 拖角点缩放 · Delete 删除选中框</div>
            </div>
          </div>

          <aside className="decomp-panel">
            <div className="decomp-panel-list">
              <div className="field-block-head">
                <label className="field-label">组件清单{boxes.length ? `（${boxes.length}）` : ""}</label>
                {boxes.length ? (
                  <div className="field-quick">
                    <button type="button" onClick={() => { setBoxes([]); setSelectedId(null); }}>清空</button>
                  </div>
                ) : null}
              </div>
              {boxes.length === 0 ? (
                <p className="help-note">在中间截图上拖拽，框出想提取的按钮、面板、图标等组件；每个框会生成一个独立任务。</p>
              ) : (
                <ul className="decomp-list">
                  {boxes.map((box, index) => (
                    <li
                      key={box.id}
                      className={`decomp-item ${box.id === selectedId ? "active" : ""}`}
                      onClick={() => setSelectedId(box.id)}
                    >
                      <span className="decomp-item-thumb" style={cropBackground(selected.fileUrl, box)} />
                      <div className="decomp-item-body">
                        <div className="decomp-item-head">
                          <b>{index + 1} · {kindLabel(box.kind)}</b>
                          <button
                            type="button"
                            className="decomp-item-remove"
                            title="删除该组件"
                            onClick={(event) => { event.stopPropagation(); removeBox(box.id); }}
                          >
                            <Icon name="close" size={12} />
                          </button>
                        </div>
                        <select
                          value={box.kind}
                          onClick={(event) => event.stopPropagation()}
                          onChange={(event) => setBoxKind(box.id, event.target.value as ComponentKind)}
                        >
                          {kindOptions.map((option) => (
                            <option key={option.value} value={option.value}>{option.label}</option>
                          ))}
                        </select>
                        <small>{boxPixelSize(box)}</small>
                      </div>
                    </li>
                  ))}
                </ul>
              )}
            </div>

            <div className="decomp-panel-settings">
              <label className="field-label">生成方式</label>
              <div className="choice-row">
                <button type="button" className={`choice-card ${method === "ai" ? "active" : ""}`} onClick={() => setMethod("ai")}>
                  <strong>AI 重绘</strong>
                  <small>去文字杂质 · 1-2 分钟</small>
                </button>
                <button type="button" className={`choice-card ${method === "quick" ? "active" : ""}`} onClick={() => setMethod("quick")}>
                  <strong>快速抠图</strong>
                  <small>秒级 · 像素还原</small>
                </button>
              </div>
              <p className="help-note">
                {method === "ai"
                  ? "每个框：裁切 → Qwen-Image 参考重绘为干净独立组件 → BiRefNet 去底。"
                  : "每个框：裁切 → BiRefNet 直接去底，保留原画质与文字。"}
              </p>
            </div>

            <div className="decomp-panel-footer">
              {error ? <div className="tool-run-error"><Icon name="alert" size={13} /> {error}</div> : null}
              <div className="decomp-run-meta">
                <span>{boxes.length ? `${boxes.length} 个组件` : "未框选组件"}</span>
                <span>PNG · 透明输出</span>
              </div>
              <button
                type="button"
                className="tool-run-button decomp-run-button"
                disabled={submitting || !boxes.length}
                onClick={run}
              >
                {submitting ? <Spinner label="提交中" /> : <><Icon name="play" size={15} />开始生成{boxes.length ? `（${boxes.length}）` : ""}</>}
              </button>
            </div>
          </aside>
        </div>
      )}

      <input
        ref={fileInputRef}
        type="file"
        accept="image/*"
        hidden
        onChange={(event) => {
          const file = event.target.files?.[0];
          event.target.value = "";
          if (file) void uploadScreenshot(file);
        }}
      />
    </section>
  );
}

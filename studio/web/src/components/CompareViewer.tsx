import { useEffect, useRef, useState, type PointerEvent as ReactPointerEvent } from "react";
import { createPortal } from "react-dom";
import type { StudioAsset } from "../types";
import { kindLabel } from "./AssetCard";
import { Icon } from "./Icons";

/**
 * 原图 / 结果滑动对比层。
 * 左侧显示原图、右侧显示结果；拖动分割线或点击画面移动分界，按住空格（或按住按钮）临时查看完整原图。
 */
export function CompareViewer({
  before,
  after,
  onClose,
  onContinue,
}: {
  before: StudioAsset;
  after: StudioAsset;
  onClose: () => void;
  onContinue?: (asset: StudioAsset) => void;
}) {
  const [split, setSplit] = useState(50);
  const [dragging, setDragging] = useState(false);
  const [holding, setHolding] = useState(false);
  const [stageSize, setStageSize] = useState({ width: 0, height: 0 });
  const stageRef = useRef<HTMLDivElement>(null);
  const cardRef = useRef<HTMLElement>(null);
  const dragRef = useRef(false);

  const prompt = typeof after.metadata?.prompt === "string" ? after.metadata.prompt : "";
  const aspectBefore = before.width && before.height ? before.width / before.height : 0;
  const aspectAfter = after.width && after.height ? after.width / after.height : 0;
  const aspectMismatch = aspectBefore > 0 && aspectAfter > 0
    && Math.abs(aspectBefore - aspectAfter) / aspectAfter > 0.02;

  useEffect(() => {
    const stage = stageRef.current;
    if (!stage) return;
    const update = () => setStageSize({ width: stage.clientWidth, height: stage.clientHeight });
    update();
    const observer = new ResizeObserver(update);
    observer.observe(stage);
    return () => observer.disconnect();
  }, []);

  // 图片在容器内按 contain 居中显示，分割线只在图片实际范围内移动，避免落进黑边。
  const imageWidth = stageSize.width && stageSize.height && aspectAfter > 0
    ? Math.min(stageSize.width, stageSize.height * aspectAfter)
    : stageSize.width;
  const imageLeft = Math.max(0, (stageSize.width - imageWidth) / 2);
  const imageX = imageLeft + (split / 100) * imageWidth;
  const clipPercent = holding
    ? 100
    : stageSize.width
      ? Math.min(100, Math.max(0, (imageX / stageSize.width) * 100))
      : split;

  function moveSplit(clientX: number) {
    const rect = stageRef.current?.getBoundingClientRect();
    if (!rect || !imageWidth) return;
    const x = clientX - rect.left - imageLeft;
    setSplit(Math.min(100, Math.max(0, (x / imageWidth) * 100)));
  }

  useEffect(() => {
    cardRef.current?.focus({ preventScroll: true });
  }, []);

  useEffect(() => {
    function onKeyDown(event: KeyboardEvent) {
      const target = event.target as HTMLElement | null;
      const typing = Boolean(target && (
        target.tagName === "INPUT"
        || target.tagName === "TEXTAREA"
        || target.tagName === "SELECT"
        || target.isContentEditable
      ));
      if (typing) return;
      if (event.key === "Escape") {
        event.preventDefault();
        onClose();
        return;
      }
      if (event.key === " " || event.code === "Space") {
        event.preventDefault();
        event.stopPropagation();
        setHolding(true);
        return;
      }
      if (event.key === "ArrowLeft" || event.key === "ArrowRight") {
        event.preventDefault();
        const step = event.shiftKey ? 10 : 1;
        setSplit((current) => Math.min(100, Math.max(0, current + (event.key === "ArrowRight" ? step : -step))));
      }
    }
    function onKeyUp(event: KeyboardEvent) {
      if (event.key === " " || event.code === "Space") setHolding(false);
    }
    window.addEventListener("keydown", onKeyDown, true);
    window.addEventListener("keyup", onKeyUp, true);
    return () => {
      window.removeEventListener("keydown", onKeyDown, true);
      window.removeEventListener("keyup", onKeyUp, true);
    };
  }, [onClose]);

  function beginDrag(event: ReactPointerEvent<HTMLDivElement>) {
    if (event.button !== 0) return;
    event.preventDefault();
    dragRef.current = true;
    setDragging(true);
    moveSplit(event.clientX);
    try { event.currentTarget.setPointerCapture(event.pointerId); } catch { /* ignore */ }
  }

  function moveDrag(event: ReactPointerEvent<HTMLDivElement>) {
    if (!dragRef.current) return;
    moveSplit(event.clientX);
  }

  function endDrag(event: ReactPointerEvent<HTMLDivElement>) {
    if (!dragRef.current) return;
    dragRef.current = false;
    setDragging(false);
    try { event.currentTarget.releasePointerCapture(event.pointerId); } catch { /* ignore */ }
  }

  return createPortal(
    <div className="compare-overlay" onMouseDown={onClose}>
      <section
        ref={cardRef}
        className="compare-card"
        role="dialog"
        aria-modal="true"
        aria-label="原图与结果对比"
        tabIndex={-1}
        onMouseDown={(event) => event.stopPropagation()}
      >
        <header className="compare-head">
          <div>
            <span className="eyebrow">COMPARE</span>
            <h2>原图 / 结果对比</h2>
          </div>
          <button className="icon-btn" onClick={onClose} aria-label="关闭对比"><Icon name="close" size={16} /></button>
        </header>

        <div className="compare-meta">
          <span className="compare-pair">
            <b>原图</b>
            {before.width && before.height ? `${before.width} × ${before.height}` : "尺寸未知"}
            <Icon name="chevron" size={11} />
            <b>结果</b>
            {after.width && after.height ? `${after.width} × ${after.height}` : "尺寸未知"}
          </span>
          <span className="compare-note">
            {kindLabel(after.kind)}
            {aspectMismatch ? " · 尺寸不同，按适应画布居中对比" : ""}
          </span>
        </div>

        {prompt ? (
          <div className="compare-prompt" title={prompt}>
            <span>提示词</span>
            <p>{prompt}</p>
          </div>
        ) : null}

        <div
          ref={stageRef}
          className={`compare-stage ${after.kind === "cutout" ? "is-transparent" : ""} ${dragging ? "is-dragging" : ""} ${holding ? "is-holding" : ""}`}
          onPointerDown={beginDrag}
          onPointerMove={moveDrag}
          onPointerUp={endDrag}
          onPointerCancel={endDrag}
        >
          <img className="compare-layer" src={after.fileUrl} alt="结果" draggable={false} />
          <img
            className="compare-layer compare-layer-before"
            src={before.fileUrl}
            alt="原图"
            draggable={false}
            style={{ clipPath: `inset(0 ${100 - clipPercent}% 0 0)` }}
          />
          <span className="compare-tag left">原图</span>
          <span className="compare-tag right">结果</span>
          {holding ? null : (
            <div className="compare-divider" style={{ left: `${clipPercent}%` }}>
              <span><Icon name="move" size={13} /></span>
            </div>
          )}
        </div>

        <footer className="compare-foot">
          <span className="compare-hint">拖动分割线 · 按住空格看原图 · ←/→ 微调</span>
          <div className="compare-actions">
            <button
              type="button"
              className={`compare-hold ${holding ? "active" : ""}`}
              onPointerDown={() => setHolding(true)}
              onPointerUp={() => setHolding(false)}
              onPointerLeave={() => setHolding(false)}
              onPointerCancel={() => setHolding(false)}
            >
              按住看原图
            </button>
            {onContinue ? (
              <button type="button" className="btn" onClick={() => { onContinue(after); onClose(); }}>
                <Icon name="brush" size={15} /> 继续编辑结果
              </button>
            ) : null}
            <a className="btn" href={after.fileUrl} download={after.fileName}>
              <Icon name="download" size={15} /> 下载结果
            </a>
            <button type="button" className="btn compare-done" onClick={onClose}>完成</button>
          </div>
        </footer>
      </section>
    </div>,
    document.body,
  );
}

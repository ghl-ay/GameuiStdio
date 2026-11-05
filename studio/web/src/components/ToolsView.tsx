import { useEffect, useMemo, useRef, useState, type PointerEvent as ReactPointerEvent } from "react";
import type { StudioAsset, ToolRunRequest } from "../types";
import { AssetCard } from "./AssetCard";
import { EmptyState, Spinner } from "./Common";
import { Icon } from "./Icons";

const tools: Array<{ value: ToolRunRequest["tool"]; title: string; note: string; icon: "scissors" | "expand" | "palette" | "brush" | "crop"; accent: string }> = [
  { value: "crop", title: "裁切", note: "按比例区域裁切，快速得到新尺寸资产", icon: "crop", accent: "cyan" },
  { value: "cutout", title: "一键抠图", note: "BiRefNet 自动去背景，输出透明 PNG", icon: "scissors", accent: "teal" },
  { value: "upscale", title: "快速放大", note: "本地高质量重采样 + 锐化，适合先做交付验证", icon: "expand", accent: "amber" },
  { value: "restyle", title: "风格重绘", note: "用 Qwen-Image 2.1 参考改图，保留主体并转换风格", icon: "palette", accent: "violet" },
  { value: "local-edit", title: "局部重绘", note: "蒙版约束重绘，只替换选区内并保留原场景", icon: "brush", accent: "rose" },
];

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
  const [region, setRegion] = useState({ x: 0.25, y: 0.25, width: 0.5, height: 0.5 });
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState("");
  const [dragging, setDragging] = useState(false);
  const stageRef = useRef<HTMLDivElement>(null);
  const dragStart = useRef<{ x: number; y: number } | null>(null);
  const dragActive = useRef(false);
  const previousRegion = useRef(region);
  const selected = useMemo(() => assets.find((asset) => asset.id === assetId), [assets, assetId]);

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

  const activeTool = tools.find((item) => item.value === tool) || tools[0];
  const needsPrompt = tool === "restyle" || tool === "local-edit";
  const needsRegion = tool === "crop" || tool === "local-edit";

  function pointerPosition(event: ReactPointerEvent<HTMLDivElement>) {
    const rect = stageRef.current?.getBoundingClientRect();
    if (!rect) return { x: 0, y: 0 };
    return {
      x: Math.min(1, Math.max(0, (event.clientX - rect.left) / rect.width)),
      y: Math.min(1, Math.max(0, (event.clientY - rect.top) / rect.height)),
    };
  }

  function beginSelection(event: ReactPointerEvent<HTMLDivElement>) {
    if (!needsRegion || event.button !== 0) return;
    const point = pointerPosition(event);
    previousRegion.current = region;
    dragStart.current = point;
    dragActive.current = true;
    setDragging(true);
    setRegion({ x: point.x, y: point.y, width: 0, height: 0 });
    try { event.currentTarget.setPointerCapture(event.pointerId); } catch { }
  }

  function moveSelection(event: ReactPointerEvent<HTMLDivElement>) {
    if (!dragActive.current || !dragStart.current) return;
    const point = pointerPosition(event);
    const start = dragStart.current;
    setRegion({
      x: Math.min(start.x, point.x),
      y: Math.min(start.y, point.y),
      width: Math.abs(point.x - start.x),
      height: Math.abs(point.y - start.y),
    });
  }

  function endSelection(event: ReactPointerEvent<HTMLDivElement>) {
    if (!dragActive.current) return;
    const point = pointerPosition(event);
    const start = dragStart.current;
    if (start && Math.abs(point.x - start.x) < 0.015 && Math.abs(point.y - start.y) < 0.015) {
      setRegion(previousRegion.current);
    }
    dragStart.current = null;
    dragActive.current = false;
    setDragging(false);
    try { event.currentTarget.releasePointerCapture(event.pointerId); } catch { }
  }

  async function run() {
    if (!selected) return;
    if (needsPrompt && !prompt.trim()) {
      setError("请填写编辑描述");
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
    <section className="view-stack">
      <div className="view-heading">
        <div>
          <span className="eyebrow">ASSET TOOLKIT</span>
          <h1>图像工具</h1>
          <p>裁切、抠图、放大、风格重绘和局部编辑，全部走本地任务队列。</p>
        </div>
      </div>

      <div className="tools-layout">
        <div className="tool-selector">
          {tools.map((item) => (
            <button key={item.value} className={`tool-card ${tool === item.value ? "active" : ""}`} onClick={() => setTool(item.value)}>
              <span className={`tool-icon ${item.accent}`}><Icon name={item.icon} size={22} /></span>
              <span><strong>{item.title}</strong><small>{item.note}</small></span>
              <Icon name="chevron" size={15} />
            </button>
          ))}
        </div>

        <div className="tool-workbench">
          <div className="tool-workbench-head">
            <div>
              <span className="eyebrow">SELECT SOURCE</span>
              <h2>{activeTool.title}</h2>
            </div>
            {selected ? <span className="meta-chip">{selected.width && selected.height ? `${selected.width} × ${selected.height}` : selected.name}</span> : null}
          </div>

          {assets.length === 0 ? (
            <EmptyState icon="image" title="还没有可处理的资产" body="先在创作台生成图片，或从资产库上传参考图。" />
          ) : (
            <>
              <div className="source-strip">
                {assets.map((asset) => (
                  <button key={asset.id} className={`source-thumb ${asset.id === assetId ? "active" : ""}`} onClick={() => setAssetId(asset.id)}>
                    <img src={asset.fileUrl} alt={asset.name} />
                  </button>
                ))}
              </div>

              {selected ? (
                <div className="tool-editor">
                  <div className={`tool-preview ${needsRegion ? "is-selectable" : ""} ${dragging ? "is-dragging" : ""}`}>
                    <div
                      className="selection-stage"
                      ref={stageRef}
                      onPointerDown={beginSelection}
                      onPointerMove={moveSelection}
                      onPointerUp={endSelection}
                      onPointerCancel={endSelection}
                    >
                      <img src={selected.fileUrl} alt={selected.name} draggable={false} />
                      {needsRegion ? (
                        <div className="region-overlay" style={{ left: `${region.x * 100}%`, top: `${region.y * 100}%`, width: `${region.width * 100}%`, height: `${region.height * 100}%` }}>
                          <span>{tool === "crop" ? "裁切区域" : "编辑区域"}</span>
                          <b className="region-handle tl" />
                          <b className="region-handle tr" />
                          <b className="region-handle bl" />
                          <b className="region-handle br" />
                        </div>
                      ) : null}
                    </div>
                    {needsRegion ? <div className="selection-hint">按住鼠标左键在图片上拖动框选</div> : null}
                  </div>

                  <div className="tool-options">
                    {tool === "upscale" ? (
                      <div className="field-block">
                        <label className="field-label">放大倍率</label>
                        <div className="choice-row">
                          <button className={`choice-card ${scale === 2 ? "active" : ""}`} onClick={() => setScale(2)}><strong>2×</strong><small>快速预览</small></button>
                          <button className={`choice-card ${scale === 4 ? "active" : ""}`} onClick={() => setScale(4)}><strong>4×</strong><small>交付尺寸</small></button>
                        </div>
                      </div>
                    ) : null}

                    {needsRegion ? (
                      <div className="field-block">
                        <label className="field-label">{tool === "crop" ? "裁切区域" : "编辑区域"}</label>
                        <div className="region-fields">
                          {(["x", "y", "width", "height"] as const).map((key) => (
                            <label key={key}><span className="mini-label">{key === "x" ? "X" : key === "y" ? "Y" : key === "width" ? "宽" : "高"}</span><input type="number" min={0} max={1} step={0.05} value={region[key]} onChange={(event) => setRegion((current) => ({ ...current, [key]: Math.min(1, Math.max(0.02, Number(event.target.value))) }))} /></label>
                          ))}
                        </div>
                        <p className="help-note">{tool === "crop" ? "也可以直接在图片上拖动框选；字段用于精确微调。" : "也可以直接在图片上拖动框选；字段用于精确微调。"}</p>
                      </div>
                    ) : null}

                    {needsPrompt ? (
                      <div className="field-block">
                        <label className="field-label" htmlFor="tool-prompt">{tool === "local-edit" ? "要替换成什么" : "重绘描述"}</label>
                        <textarea id="tool-prompt" className="prompt-area compact" value={prompt} onChange={(event) => setPrompt(event.target.value)} placeholder={tool === "local-edit" ? "例如：把选中的人物完全替换成一只小狗，并融入原图的霓虹光照、阴影和颗粒风格" : "例如：转换为暗黑奇幻风格，保持轮廓、光照和材质"} />
                        {tool === "local-edit" ? <p className="help-note">系统会自动生成蒙版、分析原图配色与光照，只修改选区内，并让新内容融入原画风。</p> : null}
                      </div>
                    ) : null}

                    {tool === "cutout" ? (
                      <div className="tool-explainer">
                        <Icon name="scissors" size={18} />
                        <div><strong>透明 PNG 输出</strong><p>适合按钮、图标、角色、道具。复杂背景与发丝边缘建议人工检查。</p></div>
                      </div>
                    ) : null}

                    {error ? <div className="inline-error"><Icon name="alert" size={14} /> {error}</div> : null}
                    <button className="generate-button compact-btn" disabled={submitting} onClick={run}>
                      {submitting ? <Spinner label="提交中" /> : <><Icon name="play" size={16} /><span>运行 {activeTool.title}</span></>}
                    </button>
                  </div>
                </div>
              ) : null}

              <div className="asset-mini-grid">
                {assets.slice(0, 8).map((asset) => (
                  <AssetCard key={asset.id} asset={asset} compact onClick={() => setAssetId(asset.id)} />
                ))}
              </div>
            </>
          )}
        </div>
      </div>
    </section>
  );
}
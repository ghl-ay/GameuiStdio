import { useEffect, useMemo, useState } from "react";
import type { StudioAsset, ToolRunRequest } from "../types";
import { AssetCard } from "./AssetCard";
import { EmptyState, Spinner } from "./Common";
import { Icon } from "./Icons";

const tools: Array<{ value: ToolRunRequest["tool"]; title: string; note: string; icon: "scissors" | "expand" | "palette" | "brush"; accent: string }> = [
  { value: "cutout", title: "一键抠图", note: "BiRefNet 自动去背景，输出透明 PNG", icon: "scissors", accent: "teal" },
  { value: "upscale", title: "快速放大", note: "本地高质量重采样 + 锐化，适合先做交付验证", icon: "expand", accent: "amber" },
  { value: "restyle", title: "风格重绘", note: "用 Qwen-Image 2.1 参考改图，保留主体并转换风格", icon: "palette", accent: "violet" },
  { value: "local-edit", title: "局部重绘", note: "框选区域，裁切后交给 Qwen 编辑并回贴", icon: "brush", accent: "rose" },
];

export function ToolsView({
  projectId,
  assets,
  onRun,
}: {
  projectId: string;
  assets: StudioAsset[];
  onRun: (request: ToolRunRequest) => Promise<void>;
}) {
  const [tool, setTool] = useState<ToolRunRequest["tool"]>("cutout");
  const [assetId, setAssetId] = useState(assets[0]?.id || "");
  const [prompt, setPrompt] = useState("Restyle this game asset with a polished dark fantasy look, clear silhouette, consistent lighting, no text, no watermark.");
  const [scale, setScale] = useState(4);
  const [region, setRegion] = useState({ x: 0.25, y: 0.25, width: 0.5, height: 0.5 });
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState("");
  const selected = useMemo(() => assets.find((asset) => asset.id === assetId), [assets, assetId]);

  useEffect(() => {
    if (!assets.length) {
      if (assetId) setAssetId("");
      return;
    }
    if (!assets.some((asset) => asset.id === assetId)) setAssetId(assets[0].id);
  }, [assets, assetId]);
  const activeTool = tools.find((item) => item.value === tool) || tools[0];
  const needsPrompt = tool === "restyle" || tool === "local-edit";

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
        region: tool === "local-edit" ? region : undefined,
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
          <p>抠图、放大、风格重绘和局部编辑，全部走本地任务队列。</p>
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
                  <div className="tool-preview">
                    <img src={selected.fileUrl} alt={selected.name} />
                    {tool === "local-edit" ? (
                      <div className="region-overlay" style={{ left: `${region.x * 100}%`, top: `${region.y * 100}%`, width: `${region.width * 100}%`, height: `${region.height * 100}%` }}>
                        <span>编辑区域</span>
                      </div>
                    ) : null}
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

                    {tool === "local-edit" ? (
                      <div className="field-block">
                        <label className="field-label">编辑区域</label>
                        <div className="region-fields">
                          {(["x", "y", "width", "height"] as const).map((key) => (
                            <label key={key}><span className="mini-label">{key === "x" ? "X" : key === "y" ? "Y" : key === "width" ? "宽" : "高"}</span><input type="number" min={0} max={1} step={0.05} value={region[key]} onChange={(event) => setRegion((current) => ({ ...current, [key]: Math.min(1, Math.max(0.02, Number(event.target.value))) }))} /></label>
                          ))}
                        </div>
                        <p className="help-note">坐标使用 0–1 比例。区域会自动留出边缘，编辑结果回贴到原图。</p>
                      </div>
                    ) : null}

                    {needsPrompt ? (
                      <div className="field-block">
                        <label className="field-label" htmlFor="tool-prompt">编辑描述</label>
                        <textarea id="tool-prompt" className="prompt-area compact" value={prompt} onChange={(event) => setPrompt(event.target.value)} />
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
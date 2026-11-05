import { useEffect, useMemo, useRef, useState } from "react";
import type { GenerationRequest, StudioAsset, StudioTemplate } from "../types";
import { AssetDownload } from "./AssetCard";
import { EmptyState, Spinner } from "./Common";
import { Icon } from "./Icons";

const modes: Array<{ value: GenerationRequest["mode"]; label: string; note: string; needsRef?: boolean }> = [
  { value: "page", label: "UI 页面", note: "整屏视觉稿" },
  { value: "component", label: "组件", note: "按钮 / 图标 / 道具" },
  { value: "panel", label: "九宫格", note: "弹窗 / 面板底板" },
  { value: "qwen21", label: "通用生图", note: "角色 / 场景 / 概念" },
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

const quickPrompts = [
  "深色木质 + 金色描边的奇幻 UI 页面，留出文字位置，不要生成文字",
  "一个独立技能图标，强烈轮廓，纯洋红背景，方便后续抠图",
  "方形九宫格面板，四角装饰稳定，中间区域保持干净",
  "风格化角色半身像，清晰面部，电影感边缘光",
];

const modelOptions: Array<{ value: GenerationRequest["model"]; label: string; note: string; backend?: "flux3" | "qwen21" }> = [
  { value: "auto", label: "自动", note: "按模式选择" },
  { value: "flux3", label: "FLUX 3", note: "版面 / 组件", backend: "flux3" },
  { value: "qwen21", label: "Qwen 2.1", note: "角色 / 参考", backend: "qwen21" },
];

export function CreateView({
  projectId,
  projectName,
  assets,
  activeAsset,
  referencePreset,
  template,
  onTemplateConsumed,
  onGenerate,
  onUploadReference,
  onSelectAsset,
  serverReady,
  readyBackends,
}: {
  projectId: string;
  projectName: string;
  assets: StudioAsset[];
  activeAsset?: StudioAsset;
  referencePreset?: StudioAsset;
  template?: StudioTemplate;
  onTemplateConsumed: () => void;
  onGenerate: (request: GenerationRequest) => Promise<void>;
  onUploadReference: (file: File) => Promise<StudioAsset>;
  onSelectAsset: (asset: StudioAsset) => void;
  serverReady: boolean;
  readyBackends: string[];
}) {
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
  const [uploading, setUploading] = useState(false);
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState("");
  const fileInput = useRef<HTMLInputElement>(null);

  const referenceAssets = useMemo(
    () => referenceIds.map((id) => assets.find((asset) => asset.id === id)).filter((asset): asset is StudioAsset => Boolean(asset)),
    [assets, referenceIds],
  );
  const activeMode = modes.find((item) => item.value === mode) || modes[0];
  const selectedModel = modelOptions.find((item) => item.value === model) || modelOptions[0];
  const modelReady = !selectedModel.backend || readyBackends.includes(selectedModel.backend);
  const canGenerate = prompt.trim().length > 0 && (!activeMode.needsRef || referenceAssets.length > 0) && serverReady && modelReady && !submitting;

  useEffect(() => {
    if (!referencePreset) return;
    setReferenceIds((current) => current.includes(referencePreset.id) ? current : [...current, referencePreset.id]);
  }, [referencePreset]);

  useEffect(() => {
    if (!template) return;
    setMode(template.mode);
    setAspect(template.aspect);
    setPrompt(template.prompt);
    setError("");
    onTemplateConsumed();
  }, [template, onTemplateConsumed]);

  async function addFile(file: File) {
    setError("");
    setUploading(true);
    try {
      const asset = await onUploadReference(file);
      setReferenceIds((current) => current.includes(asset.id) ? current : [...current, asset.id]);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "上传失败");
    } finally {
      setUploading(false);
    }
  }

  async function generate() {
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
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "提交生成失败");
    } finally {
      setSubmitting(false);
    }
  }

  return (
    <section className="create-layout">
      <div className="control-panel">
        <div className="control-scroll">
          <div className="control-intro">
            <span className="eyebrow">CREATE / {projectName.toUpperCase()}</span>
            <h1>把想法变成游戏资产</h1>
            <p>选择模式和模板，描述你想要的画面。正式文字建议后期排版。</p>
          </div>

          <div className="field-block">
            <label className="field-label">生成模式</label>
            <div className="mode-grid">
              {modes.map((item) => (
                <button key={item.value} className={`mode-card ${mode === item.value ? "active" : ""}`} onClick={() => setMode(item.value)}>
                  <span>{item.label}</span>
                  <small>{item.note}</small>
                </button>
              ))}
            </div>
          </div>

          <div className="field-block">
            <label className="field-label">生成模型</label>
            <div className="model-row">
              {modelOptions.map((item) => {
                const available = !item.backend || readyBackends.includes(item.backend);
                return (
                  <button
                    key={item.value}
                    className={`model-chip ${model === item.value ? "active" : ""}`}
                    onClick={() => available && setModel(item.value)}
                    disabled={!available}
                    title={available ? item.note : "该模型当前未就绪"}
                  >
                    <span>{item.label}</span>
                    <small>{available ? item.note : "未就绪"}</small>
                  </button>
                );
              })}
            </div>
            <p className="model-hint">
              {model === "auto" ? "自动模式会按当前生成方式匹配后端。" : `${selectedModel.label} 将用于本次生成。`}
            </p>
          </div>

          <div className="field-block">
            <div className="field-label-row">
              <label className="field-label" htmlFor="prompt">画面描述</label>
              <button className="text-action" onClick={() => setPrompt(quickPrompts[Math.floor(Math.random() * quickPrompts.length)])}>换一个灵感</button>
            </div>
            <textarea id="prompt" className="prompt-area" value={prompt} onChange={(event) => setPrompt(event.target.value)} placeholder="描述画面内容、材质、光照、构图与风格。游戏 UI 建议明确留出文字区域。" maxLength={2000} />
            <div className="field-foot"><span>{prompt.length} / 2000</span><span>推荐英文提示词，中文也可</span></div>
          </div>

          <div className="field-block">
            <div className="field-label-row">
              <label className="field-label">参考图 {activeMode.needsRef ? "（必需）" : "（可选）"}</label>
              <button className="text-action" onClick={() => fileInput.current?.click()} disabled={uploading}>{uploading ? "上传中…" : "添加参考"}</button>
            </div>
            <input ref={fileInput} type="file" accept="image/*" hidden multiple onChange={(event) => { const files = Array.from(event.target.files || []); files.forEach(addFile); event.target.value = ""; }} />
            <div
              className={`reference-drop ${referenceAssets.length ? "has-items" : ""}`}
              onDragOver={(event) => event.preventDefault()}
              onDrop={(event) => { event.preventDefault(); Array.from(event.dataTransfer.files).forEach(addFile); }}
            >
              {referenceAssets.length === 0 ? (
                <button type="button" className="drop-empty" onClick={() => fileInput.current?.click()}>
                  <Icon name="upload" size={18} />
                  <span>拖入图片，或点击上传</span>
                </button>
              ) : (
                <div className="reference-strip">
                  {referenceAssets.map((asset, index) => (
                    <div className="reference-thumb" key={asset.id}>
                      <img src={asset.fileUrl} alt={asset.name} />
                      <span>{index + 1}</span>
                      <button onClick={() => setReferenceIds((current) => current.filter((id) => id !== asset.id))} aria-label="移除参考图"><Icon name="close" size={12} /></button>
                    </div>
                  ))}
                  <button className="reference-add" onClick={() => fileInput.current?.click()}><Icon name="plus" /></button>
                </div>
              )}
            </div>
          </div>

          <div className="field-block">
            <button className={`advanced-toggle ${advanced ? "open" : ""}`} onClick={() => setAdvanced((value) => !value)}>
              <span><Icon name="settings" size={15} /> 画面设置</span>
              <Icon name="chevron" size={14} />
            </button>
            {advanced ? (
              <div className="advanced-body">
                <div>
                  <label className="mini-label">尺寸比例</label>
                  <div className="aspect-row">
                    {aspects.map((item) => <button key={item.value} className={`aspect-chip ${aspect === item.value ? "active" : ""}`} onClick={() => setAspect(item.value)}>{item.label}</button>)}
                  </div>
                </div>
                <div className="split-fields">
                  <label><span className="mini-label">数量</span><select value={count} onChange={(event) => setCount(Number(event.target.value))}><option value={1}>1 张</option><option value={2}>2 张</option><option value={3}>3 张</option><option value={4}>4 张</option></select></label>
                  <label><span className="mini-label">分辨率</span><select value={megapixels} onChange={(event) => setMegapixels(Number(event.target.value))}><option value={0.7}>0.7 MP</option><option value={1}>1 MP</option><option value={1.2}>1.2 MP</option></select></label>
                </div>
                <div className="split-fields">
                  <label><span className="mini-label">种子</span><input type="number" value={seed} onChange={(event) => setSeed(Number(event.target.value))} /></label>
                  <label><span className="mini-label">步数</span><input type="number" min={8} max={40} value={steps} onChange={(event) => setSteps(Number(event.target.value))} /></label>
                </div>
                <label><span className="mini-label">负向提示词</span><textarea className="mini-textarea" value={negativePrompt} onChange={(event) => setNegativePrompt(event.target.value)} placeholder="可选；CFG 1.0 时影响有限" /></label>
              </div>
            ) : null}
          </div>
        </div>

        <div className="generate-dock">
          {error ? <div className="inline-error"><Icon name="alert" size={14} /> {error}</div> : null}
          <button className="generate-button" disabled={!canGenerate} onClick={generate}>
            {submitting ? <Spinner label="提交中" /> : <><Icon name="spark" size={18} /><span>开始生成</span><b>{count}</b></>}
          </button>
          {!serverReady ? <p className="dock-note">ComfyUI 未就绪，请先在启动器中启动服务。</p> : <p className="dock-note">任务会按顺序执行，完成后自动加入资产库。</p>}
        </div>
      </div>

      <div className="canvas-stage">
        <div className="canvas-toolbar">
          <div className="canvas-title">
            <span className="live-dot" />
            <strong>{activeAsset ? activeAsset.name : "生成画布"}</strong>
          </div>
          <div className="canvas-actions">
            {activeAsset ? (
              <>
                <span className="meta-chip">{activeAsset.width && activeAsset.height ? `${activeAsset.width} × ${activeAsset.height}` : "图像"}</span>
                <AssetDownload asset={activeAsset} />
              </>
            ) : null}
            <button className="canvas-generate-action" onClick={generate} disabled={!canGenerate}>
              <Icon name="spark" size={15} />
              {submitting ? "提交中" : "开始生成"}
            </button>
          </div>
        </div>
        <div className="canvas-surface">
          {activeAsset ? (
            <div className="canvas-image-wrap">
              <img src={activeAsset.fileUrl} alt={activeAsset.name} />
              <div className="canvas-corner top-left" />
              <div className="canvas-corner top-right" />
              <div className="canvas-corner bottom-left" />
              <div className="canvas-corner bottom-right" />
            </div>
          ) : (
            <EmptyState
              icon="image"
              title="画布等待第一张作品"
              body="从提示词开始，或选择一个模板作为起点。生成结果会保留在本地资产库。"
            />
          )}
        </div>
        <div className="canvas-filmstrip">
          <span className="filmstrip-label">最近结果</span>
          <div className="filmstrip-scroll">
            {assets.slice(0, 12).map((asset) => (
              <button key={asset.id} className={`filmstrip-item ${asset.id === activeAsset?.id ? "active" : ""}`} onClick={() => onSelectAsset(asset)}>
                <img src={asset.fileUrl} alt={asset.name} />
              </button>
            ))}
          </div>
        </div>
      </div>
    </section>
  );
}
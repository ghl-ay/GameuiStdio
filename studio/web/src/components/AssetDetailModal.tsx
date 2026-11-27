import { useEffect, useMemo, useState } from "react";
import { api } from "../api";
import type { StudioAsset, StudioJob } from "../types";
import { AssetDownload, kindLabel } from "./AssetCard";
import { Modal, formatBytes, formatDuration, formatTime } from "./Common";
import { CompareViewer } from "./CompareViewer";
import { Icon } from "./Icons";

export type DetailTool = "crop" | "cutout" | "upscale" | "text-edit" | "local-edit";

function modelLabelForName(model: string | undefined) {
  if (model === "moss") return "MOSS-Image";
  if (model === "qwen21") return "Qwen 2.1";
  if (model === "flux3") return "FLUX 3（历史）";
  if (model === "script") return "确定性脚本";
  if (model === "derived") return "确定性派生";
  if (model === "mixed") return "MOSS / 确定性派生";
  return null;
}

function generationModelLabel(asset: StudioAsset, job?: StudioJob) {
  const mode = (typeof asset.metadata.effectiveMode === "string" ? asset.metadata.effectiveMode : "") || job?.generation?.mode || "";
  if (mode.startsWith("moss")) return "MOSS-Image";
  if (mode.startsWith("qwen21")) return "Qwen 2.1";

  const requested =
    (typeof asset.metadata.model === "string" ? asset.metadata.model : "")
    || (typeof asset.metadata.sourceModel === "string" ? asset.metadata.sourceModel : "")
    || job?.generation?.model
    || "";
  const explicit = modelLabelForName(requested);
  if (explicit) return explicit;
  if (requested && requested !== "auto") return requested;

  const metadataInputs = Array.isArray(asset.metadata.inputAssetIds) ? asset.metadata.inputAssetIds : [];
  const hasReferences = metadataInputs.length > 0 || Boolean(job?.generation?.inputAssetIds?.length);
  if (hasReferences || mode === "character") return "Qwen 2.1";
  if (mode === "page" || mode === "component" || mode === "panel") return "MOSS-Image";
  if (mode === "reference" || mode === "layout") return "Qwen 2.1";
  return mode ? "未知" : "自动";
}

function generationDurationMs(asset: StudioAsset, job?: StudioJob) {
  const stored = asset.metadata.durationMs;
  if (typeof stored === "number" && Number.isFinite(stored) && stored > 0) return stored;
  const result = job?.result?.durationMs;
  if (typeof result === "number" && Number.isFinite(result) && result > 0) return result;
  if (!job?.startedAt || !job.finishedAt) return undefined;
  const started = Date.parse(job.startedAt);
  const finished = Date.parse(job.finishedAt);
  if (!Number.isFinite(started) || !Number.isFinite(finished) || finished <= started) return undefined;
  return finished - started;
}

/**
 * 资产详情弹层：资产库与画布共用。
 * 画布场景不传 onRestore/onPurge（回收站操作），删除/继续处理等按需提供。
 */
export function AssetDetailModal({
  asset,
  assets,
  jobs = [],
  trashMode = false,
  onClose,
  onDelete,
  onRestore,
  onPurge,
  onContinue,
  onUseAsReference,
}: {
  asset: StudioAsset;
  assets: StudioAsset[];
  jobs?: StudioJob[];
  trashMode?: boolean;
  onClose: () => void;
  onDelete?: (asset: StudioAsset) => Promise<void>;
  onRestore?: (asset: StudioAsset) => Promise<void>;
  onPurge?: (asset: StudioAsset) => Promise<void>;
  onContinue?: (asset: StudioAsset, tool: DetailTool) => void;
  onUseAsReference?: (asset: StudioAsset) => void;
}) {
  const [compareOpen, setCompareOpen] = useState(false);
  const [copied, setCopied] = useState(false);
  const [copiedEffective, setCopiedEffective] = useState(false);
  const [showEffectivePrompt, setShowEffectivePrompt] = useState(false);
  const [fetchedJob, setFetchedJob] = useState<StudioJob>();

  const compareSource = useMemo(() => {
    const sourceId = asset.metadata?.sourceAssetId;
    if (typeof sourceId !== "string") return undefined;
    return assets.find((item) => item.id === sourceId);
  }, [assets, asset]);

  useEffect(() => {
    setCompareOpen(false);
    setCopied(false);
    setCopiedEffective(false);
    setShowEffectivePrompt(false);
  }, [asset.id]);

  const prompt = typeof asset.metadata.prompt === "string" ? asset.metadata.prompt : null;
  const effectivePrompt = typeof asset.metadata.effectivePrompt === "string" && asset.metadata.effectivePrompt.trim()
    ? asset.metadata.effectivePrompt
    : null;
  const hasDistinctEffectivePrompt = Boolean(effectivePrompt && effectivePrompt.trim() !== (prompt ?? "").trim());
  const allowText = asset.metadata.allowText === true;
  const actualSeed = typeof asset.metadata.actualSeed === "number" ? asset.metadata.actualSeed
    : typeof asset.metadata.seed === "number" && asset.metadata.seed >= 0 ? asset.metadata.seed : null;
  const jobId = typeof asset.metadata.jobId === "string" ? asset.metadata.jobId : null;
  const listedJob = useMemo(() => jobId ? jobs.find((job) => job.id === jobId) : undefined, [jobId, jobs]);
  const relatedJob = listedJob || fetchedJob;

  useEffect(() => {
    let cancelled = false;
    setFetchedJob(undefined);
    if (!jobId || listedJob) return () => { cancelled = true; };
    api.job(jobId)
      .then((job) => { if (!cancelled) setFetchedJob(job); })
      .catch(() => { /* 任务记录缺失时只隐藏对应信息，不影响详情查看。 */ });
    return () => { cancelled = true; };
  }, [jobId, listedJob]);

  const modelLabel = useMemo(() => generationModelLabel(asset, relatedJob), [asset, relatedJob]);
  const duration = formatDuration(generationDurationMs(asset, relatedJob));
  const generationNote = typeof asset.metadata.generationNote === "string" ? asset.metadata.generationNote : null;
  const sourceKind = typeof asset.metadata.sourceKind === "string" ? asset.metadata.sourceKind : "";
  const durationLabel = asset.kind === "generation" || sourceKind === "generation" ? "生成耗时" : "处理耗时";

  async function copyPrompt(value = prompt, markEffective = false) {
    if (!value) return;
    try {
      await navigator.clipboard.writeText(value);
      if (markEffective) {
        setCopiedEffective(true);
        window.setTimeout(() => setCopiedEffective(false), 1600);
      } else {
        setCopied(true);
        window.setTimeout(() => setCopied(false), 1600);
      }
    } catch {
      // 剪贴板权限不足时保持原样，不打断浏览。
    }
  }

  async function remove() {
    if (!onDelete) return;
    await onDelete(asset);
    onClose();
  }

  async function restore() {
    if (!onRestore) return;
    await onRestore(asset);
    onClose();
  }

  async function purge() {
    if (!onPurge) return;
    await onPurge(asset);
    onClose();
  }

  return (
    <>
      <Modal title={asset.name} onClose={onClose} wide>
        <div className="asset-detail">
          <div className="asset-detail-image">
            <img src={asset.fileUrl} alt={asset.name} />
          </div>
          <aside className="asset-detail-side">
            <div className="detail-badge">{trashMode ? "回收站 · " : ""}{kindLabel(asset.kind)}</div>
            <dl>
              {modelLabel ? <div><dt>模型</dt><dd>{modelLabel}</dd></div> : null}
              {typeof asset.metadata.allowText === "boolean" ? <div><dt>文字策略</dt><dd>{allowText ? "MOSS 渲染文字" : "无文字底板"}</dd></div> : null}
              {actualSeed !== null ? <div><dt>种子</dt><dd>{actualSeed}</dd></div> : null}
              <div><dt>尺寸</dt><dd>{asset.width && asset.height ? `${asset.width} × ${asset.height}` : "未知"}</dd></div>
              <div><dt>文件</dt><dd>{formatBytes(asset.fileSize)}</dd></div>
              {duration ? <div><dt>{durationLabel}</dt><dd>{duration}</dd></div> : null}
              {generationNote ? <div><dt>生成说明</dt><dd>{generationNote}</dd></div> : null}
              <div><dt>{trashMode ? "删除时间" : "创建"}</dt><dd>{formatTime(trashMode ? (asset.deletedAt || asset.createdAt) : asset.createdAt)}</dd></div>
              <div><dt>格式</dt><dd>{asset.mimeType}</dd></div>
            </dl>
            {prompt !== null ? (
              <div className="prompt-preview">
                <div className="prompt-preview-head">
                  <span>生成提示词</span>
                  <div className="prompt-preview-actions">
                    {hasDistinctEffectivePrompt ? (
                      <button
                        type="button"
                        className={`prompt-copy-btn ${showEffectivePrompt ? "active" : ""}`}
                        onClick={() => setShowEffectivePrompt((value) => !value)}
                        title="查看发给 ComfyUI 的完整最终提示词"
                      >
                        {showEffectivePrompt ? "收起最终词" : "最终提交词"}
                      </button>
                    ) : null}
                    <button type="button" className={`prompt-copy-btn ${copied ? "done" : ""}`} onClick={() => void copyPrompt(prompt, false)} title="复制提示词">
                      <Icon name={copied ? "check" : "compare"} size={11} /> {copied ? "已复制" : "复制"}
                    </button>
                  </div>
                </div>
                <p>{prompt}</p>
                {showEffectivePrompt && effectivePrompt ? (
                  <div className="prompt-effective-box">
                    <div className="prompt-preview-head">
                      <span>最终提交提示词（含系统约束）</span>
                      <button type="button" className={`prompt-copy-btn ${copiedEffective ? "done" : ""}`} onClick={() => void copyPrompt(effectivePrompt, true)} title="复制最终提交提示词">
                        <Icon name={copiedEffective ? "check" : "compare"} size={11} /> {copiedEffective ? "已复制" : "复制"}
                      </button>
                    </div>
                    <p>{effectivePrompt}</p>
                  </div>
                ) : null}
              </div>
            ) : null}
            {trashMode ? (
              <div className="detail-actions">
                {onRestore ? <button className="btn btn-primary" onClick={restore}><Icon name="refresh" size={16} /> 恢复资产</button> : null}
                {onPurge ? <button className="btn btn-danger" onClick={purge}><Icon name="trash" size={16} /> 彻底删除</button> : null}
              </div>
            ) : (
              <>
                {onContinue ? (
                  <div className="continue-block">
                    <span>继续处理</span>
                    <div className="continue-grid">
                      <button className="btn" onClick={() => { onContinue(asset, "crop"); onClose(); }}><Icon name="crop" size={16} /> 裁切</button>
                      <button className="btn" onClick={() => { onContinue(asset, "cutout"); onClose(); }}><Icon name="scissors" size={16} /> 抠图</button>
                      <button className="btn" onClick={() => { onContinue(asset, "upscale"); onClose(); }}><Icon name="expand" size={16} /> 放大</button>
                      <button className="btn" onClick={() => { onContinue(asset, "text-edit"); onClose(); }}><Icon name="text" size={16} /> 文字修改</button>
                      <button className="btn" onClick={() => { onContinue(asset, "local-edit"); onClose(); }}><Icon name="brush" size={16} /> 选区重绘</button>
                    </div>
                  </div>
                ) : null}
                <div className="detail-actions">
                  {compareSource ? (
                    <button className="btn" onClick={() => setCompareOpen(true)}>
                      <Icon name="compare" size={16} /> 对比原图
                    </button>
                  ) : null}
                  <AssetDownload asset={asset} className="btn"> 下载</AssetDownload>
                  {onUseAsReference ? (
                    <button className="btn" onClick={() => { onUseAsReference(asset); onClose(); }}>
                      <Icon name="layers" size={16} /> 用作参考
                    </button>
                  ) : null}
                  {onDelete ? <button className="btn btn-danger" onClick={remove}><Icon name="trash" size={16} /> 删除</button> : null}
                </div>
              </>
            )}
          </aside>
        </div>
      </Modal>
      {compareOpen && compareSource ? (
        <CompareViewer before={compareSource} after={asset} onClose={() => setCompareOpen(false)} />
      ) : null}
    </>
  );
}

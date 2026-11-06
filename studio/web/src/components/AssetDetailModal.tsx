import { useEffect, useMemo, useState } from "react";
import type { StudioAsset } from "../types";
import { AssetDownload, kindLabel } from "./AssetCard";
import { Modal, formatBytes, formatTime } from "./Common";
import { CompareViewer } from "./CompareViewer";
import { Icon } from "./Icons";

export type DetailTool = "crop" | "cutout" | "upscale" | "local-edit";

/**
 * 资产详情弹层：资产库与画布共用。
 * 画布场景不传 onRestore/onPurge（回收站操作），删除/继续处理等按需提供。
 */
export function AssetDetailModal({
  asset,
  assets,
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

  const compareSource = useMemo(() => {
    const sourceId = asset.metadata?.sourceAssetId;
    if (typeof sourceId !== "string") return undefined;
    return assets.find((item) => item.id === sourceId);
  }, [assets, asset]);

  useEffect(() => {
    setCompareOpen(false);
    setCopied(false);
  }, [asset.id]);

  const prompt = typeof asset.metadata.prompt === "string" ? asset.metadata.prompt : null;

  async function copyPrompt() {
    if (prompt === null) return;
    try {
      await navigator.clipboard.writeText(prompt);
      setCopied(true);
      window.setTimeout(() => setCopied(false), 1600);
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
              <div><dt>尺寸</dt><dd>{asset.width && asset.height ? `${asset.width} × ${asset.height}` : "未知"}</dd></div>
              <div><dt>文件</dt><dd>{formatBytes(asset.fileSize)}</dd></div>
              <div><dt>{trashMode ? "删除时间" : "创建"}</dt><dd>{formatTime(trashMode ? (asset.deletedAt || asset.createdAt) : asset.createdAt)}</dd></div>
              <div><dt>格式</dt><dd>{asset.mimeType}</dd></div>
            </dl>
            {prompt !== null ? (
              <div className="prompt-preview">
                <div className="prompt-preview-head">
                  <span>生成提示词</span>
                  <button type="button" className={`prompt-copy-btn ${copied ? "done" : ""}`} onClick={copyPrompt} title="复制提示词">
                    <Icon name={copied ? "check" : "compare"} size={11} /> {copied ? "已复制" : "复制"}
                  </button>
                </div>
                <p>{prompt}</p>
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
                      <button className="btn" onClick={() => { onContinue(asset, "local-edit"); onClose(); }}><Icon name="brush" size={16} /> 局部重绘</button>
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

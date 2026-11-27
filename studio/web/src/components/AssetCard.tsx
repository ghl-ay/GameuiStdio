import type { ReactNode } from "react";
import type { StudioAsset } from "../types";
import { Icon } from "./Icons";
import { formatBytes, formatTime } from "./Common";

export function AssetCard({
  asset,
  onClick,
  compact = false,
}: {
  asset: StudioAsset;
  onClick?: () => void;
  compact?: boolean;
}) {
  return (
    <button className={`asset-card ${compact ? "asset-card-compact" : ""}`} onClick={onClick} type="button">
      <div className="asset-thumb">
        <img src={asset.fileUrl} alt={asset.name} loading="lazy" />
        <span className="asset-kind">{kindLabel(asset.kind)}</span>
      </div>
      <div className="asset-meta">
        <strong title={asset.name}>{asset.name}</strong>
        <span>{asset.width && asset.height ? `${asset.width} × ${asset.height}` : "图像"} · {formatBytes(asset.fileSize)}</span>
        {!compact ? <small>{formatTime(asset.createdAt)}</small> : null}
      </div>
    </button>
  );
}

export function AssetDownload({ asset, className = "icon-btn", children }: { asset: StudioAsset; className?: string; children?: ReactNode }) {
  return (
    <a className={className} href={asset.fileUrl} download={asset.fileName} title="下载">
      <Icon name="download" size={16} />
      {children}
    </a>
  );
}

export function kindLabel(kind: string) {
  const labels: Record<string, string> = {
    generation: "生成",
    reference: "参考",
    cutout: "抠图",
    upscale: "放大",
    edit: "编辑",
    crop: "裁切",
    upload: "上传",
    component: "组件",
    uikit: "UI 套件",
  };
  return labels[kind] || kind;
}
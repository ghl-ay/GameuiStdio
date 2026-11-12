import type { StudioAsset, StudioJob } from "../types";
import { Icon } from "./Icons";
import { EmptyState, StatusPill, formatTime } from "./Common";

export function JobQueue({
  jobs,
  assets,
  activeAssetId,
  onSelectAsset,
  onCancel,
  open = true,
  onClose,
}: {
  jobs: StudioJob[];
  assets: StudioAsset[];
  activeAssetId?: string;
  onSelectAsset: (asset: StudioAsset, focus?: boolean) => void;
  onCancel: (job: StudioJob) => void;
  open?: boolean;
  onClose?: () => void;
}) {
  const assetMap = new Map(assets.map((asset) => [asset.id, asset]));
  const activeJobs = jobs.filter((job) => job.status === "queued" || job.status === "running").length;

  return (
    <aside className={`queue-panel floating-queue ${open ? "is-open" : ""}`}>
      <header className="panel-heading">
        <div>
          <span className="eyebrow">QUEUE & HISTORY</span>
          <h2>任务队列</h2>
        </div>
        <div className="queue-head-actions">
          <span className={`queue-count ${activeJobs ? "live" : ""}`}>{activeJobs ? `${activeJobs} 进行中` : "空闲"}</span>
          <button className="queue-close" onClick={onClose} aria-label="关闭任务队列"><Icon name="close" size={14} /></button>
        </div>
      </header>

      {jobs.length === 0 ? (
        <EmptyState icon="history" title="等待第一次生成" body="提交生成任务后，进度和结果会出现在这里。" />
      ) : (
        <div className="queue-list">
          {jobs.map((job) => {
            const resultAssets = (job.result?.assets || [])
              .map((ref) => assetMap.get(ref.id))
              .filter((asset): asset is StudioAsset => Boolean(asset));
            return (
              <article key={job.id} className={`queue-item queue-${job.status}`}>
                <div className="queue-item-head">
                  <div className="queue-title">
                    <span className={`job-dot ${job.status}`} />
                    <strong>{job.label || job.tool}</strong>
                  </div>
                  <StatusPill status={job.status} />
                </div>
                <div className="queue-subline">
                  <span>{formatTime(job.createdAt)}</span>
                  <span>{job.status === "running" ? `${Math.max(1, Math.round(job.progress))}%` : job.status === "queued" ? "等待显存" : ""}</span>
                </div>
                {job.status === "running" || job.status === "queued" ? (
                  <>
                    <div className="progress-track"><span style={{ width: `${Math.max(3, job.progress)}%` }} /></div>
                    {job.status === "queued" ? <button className="mini-action" onClick={() => onCancel(job)}>取消排队</button> : null}
                  </>
                ) : null}
                {job.status === "failed" ? <p className="queue-error">{job.error || "生成失败"}</p> : null}
                {job.warnings?.length ? (
                  <div className="queue-warning">
                    <Icon name="alert" size={13} />
                    <span>{job.warnings.join(" ")}</span>
                  </div>
                ) : null}
                {resultAssets.length ? (
                  <div className="queue-results">
                    {resultAssets.map((asset) => (
                      <button
                        key={asset.id}
                        className={`queue-thumb ${activeAssetId === asset.id ? "active" : ""}`}
                        onClick={() => onSelectAsset(asset, true)}
                      >
                        <img src={asset.fileUrl} alt={asset.name} />
                      </button>
                    ))}
                  </div>
                ) : null}
              </article>
            );
          })}
        </div>
      )}

      <div className="queue-footer-note">
        <Icon name="cpu" size={14} />
        <span>12GB 显存模式：任务串行执行，避免爆显存。</span>
      </div>
    </aside>
  );
}

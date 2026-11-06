import { useEffect, useMemo, useState } from "react";
import type { StudioAsset } from "../types";
import { AssetCard, AssetDownload, kindLabel } from "./AssetCard";
import { EmptyState, Modal, formatBytes, formatTime } from "./Common";
import { CompareViewer } from "./CompareViewer";
import { Icon } from "./Icons";

const filters = [
  { value: "all", label: "全部" },
  { value: "generation", label: "生成" },
  { value: "component", label: "组件" },
  { value: "cutout", label: "抠图" },
  { value: "upscale", label: "放大" },
  { value: "edit", label: "编辑" },
  { value: "crop", label: "裁切" },
  { value: "reference", label: "参考" },
];

export function AssetLibrary({
  assets,
  trashAssets,
  projectId,
  onDelete,
  onRestore,
  onPurge,
  onPurgeAll,
  onUseAsReference,
  onContinue,
}: {
  assets: StudioAsset[];
  trashAssets: StudioAsset[];
  projectId: string;
  onDelete: (asset: StudioAsset) => Promise<void>;
  onRestore: (asset: StudioAsset) => Promise<void>;
  onPurge: (asset: StudioAsset) => Promise<void>;
  onPurgeAll: (projectId: string) => Promise<void>;
  onUseAsReference: (asset: StudioAsset) => void;
  onContinue: (asset: StudioAsset, tool: "crop" | "cutout" | "upscale" | "local-edit") => void;
}) {
  const [filter, setFilter] = useState("all");
  const [query, setQuery] = useState("");
  const [trashMode, setTrashMode] = useState(false);
  const [selected, setSelected] = useState<StudioAsset | null>(null);
  const [compareOpen, setCompareOpen] = useState(false);

  const compareSource = useMemo(() => {
    const sourceId = selected?.metadata?.sourceAssetId;
    if (typeof sourceId !== "string") return undefined;
    return assets.find((asset) => asset.id === sourceId);
  }, [assets, selected]);

  useEffect(() => {
    setCompareOpen(false);
  }, [selected?.id]);

  const source = trashMode ? trashAssets : assets;
  const visible = useMemo(() => {
    return source.filter((asset) => {
      if (!trashMode && filter !== "all" && asset.kind !== filter) return false;
      if (query && !asset.name.toLowerCase().includes(query.toLowerCase())) return false;
      return true;
    });
  }, [source, trashMode, filter, query]);

  async function remove() {
    if (!selected) return;
    await onDelete(selected);
    setSelected(null);
  }

  async function restore() {
    if (!selected) return;
    await onRestore(selected);
    setSelected(null);
  }

  async function purge() {
    if (!selected) return;
    await onPurge(selected);
    setSelected(null);
  }

  return (
    <section className="view-stack">
      <div className="view-heading">
        <div>
          <span className="eyebrow">{trashMode ? "RECYCLE BIN" : "ASSET LIBRARY"}</span>
          <h1>{trashMode ? "回收站" : "资产库"}</h1>
          <p>{trashMode ? "已删除的资产仍占用本地文件，恢复或彻底删除前不会被清理。" : "所有生成与工具输出都保存在本地项目目录。"}</p>
        </div>
        <div className="asset-count"><strong>{source.length}</strong><span>{trashMode ? "个待恢复" : "个资产"}</span></div>
      </div>

      <div className="library-toolbar">
        <div className="filter-row">
          {!trashMode ? filters.map((item) => (
            <button key={item.value} className={`filter-chip ${filter === item.value ? "active" : ""}`} onClick={() => { setFilter(item.value); setTrashMode(false); }}>
              {item.label}
            </button>
          )) : null}
          <button className={`filter-chip trash-chip ${trashMode ? "active" : ""}`} onClick={() => setTrashMode((value) => !value)}>
            <Icon name="trash" size={13} /> 回收站{trashAssets.length ? ` · ${trashAssets.length}` : ""}
          </button>
        </div>
        <div className="library-search-side">
          {trashMode && trashAssets.length ? (
            <button
              className="btn btn-danger btn-sm"
              onClick={async () => {
                if (window.confirm(`彻底删除回收站中的 ${trashAssets.length} 个资产？此操作不可恢复。`)) {
                  await onPurgeAll(projectId);
                  setSelected(null);
                }
              }}
            >
              <Icon name="alert" size={15} /> 清空回收站
            </button>
          ) : null}
          <label className="search-box">
            <Icon name="image" size={16} />
            <input value={query} onChange={(event) => setQuery(event.target.value)} placeholder="搜索资产名称" />
          </label>
        </div>
      </div>

      {visible.length === 0 ? (
        trashMode ? (
          <EmptyState icon="trash" title="回收站是空的" body="删除的资产会先进入这里，确认不要了再彻底删除。" />
        ) : (
          <EmptyState icon="grid" title="这里还没有资产" body="在创作台生成图片，或上传参考图后使用图像工具。" />
        )
      ) : (
        <div className="asset-grid">
          {visible.map((asset) => (
            <AssetCard
              key={asset.id}
              asset={asset}
              onClick={() => setSelected(asset)}
            />
          ))}
        </div>
      )}

      {selected ? (
        <Modal title={selected.name} onClose={() => setSelected(null)} wide>
          <div className="asset-detail">
            <div className="asset-detail-image">
              <img src={selected.fileUrl} alt={selected.name} />
            </div>
            <aside className="asset-detail-side">
              <div className="detail-badge">{trashMode ? "回收站 · " : ""}{kindLabel(selected.kind)}</div>
              <dl>
                <div><dt>尺寸</dt><dd>{selected.width && selected.height ? `${selected.width} × ${selected.height}` : "未知"}</dd></div>
                <div><dt>文件</dt><dd>{formatBytes(selected.fileSize)}</dd></div>
                <div><dt>{trashMode ? "删除时间" : "创建"}</dt><dd>{formatTime(trashMode ? (selected.deletedAt || selected.createdAt) : selected.createdAt)}</dd></div>
                <div><dt>格式</dt><dd>{selected.mimeType}</dd></div>
              </dl>
              {typeof selected.metadata.prompt === "string" ? (
                <div className="prompt-preview"><span>生成提示词</span><p>{selected.metadata.prompt}</p></div>
              ) : null}
              {trashMode ? (
                <div className="detail-actions">
                  <button className="btn btn-primary" onClick={restore}><Icon name="refresh" size={16} /> 恢复资产</button>
                  <button className="btn btn-danger" onClick={purge}><Icon name="trash" size={16} /> 彻底删除</button>
                </div>
              ) : (
                <>
                  <div className="continue-block">
                    <span>继续处理</span>
                    <div className="continue-grid">
                      <button className="btn" onClick={() => { onContinue(selected, "crop"); setSelected(null); }}><Icon name="crop" size={16} /> 裁切</button>
                      <button className="btn" onClick={() => { onContinue(selected, "cutout"); setSelected(null); }}><Icon name="scissors" size={16} /> 抠图</button>
                      <button className="btn" onClick={() => { onContinue(selected, "upscale"); setSelected(null); }}><Icon name="expand" size={16} /> 放大</button>
                      <button className="btn" onClick={() => { onContinue(selected, "local-edit"); setSelected(null); }}><Icon name="brush" size={16} /> 局部重绘</button>
                    </div>
                  </div>
                  <div className="detail-actions">
                    {compareSource ? (
                      <button className="btn" onClick={() => setCompareOpen(true)}>
                        <Icon name="compare" size={16} /> 对比原图
                      </button>
                    ) : null}
                    <AssetDownload asset={selected} className="btn"> 下载</AssetDownload>
                    <button className="btn" onClick={() => { onUseAsReference(selected); setSelected(null); }}>
                      <Icon name="layers" size={16} /> 用作参考
                    </button>
                    <button className="btn btn-danger" onClick={remove}><Icon name="trash" size={16} /> 删除</button>
                  </div>
                </>
              )}
            </aside>
          </div>
        </Modal>
      ) : null}
      {compareOpen && selected && compareSource ? (
        <CompareViewer before={compareSource} after={selected} onClose={() => setCompareOpen(false)} />
      ) : null}
    </section>
  );
}
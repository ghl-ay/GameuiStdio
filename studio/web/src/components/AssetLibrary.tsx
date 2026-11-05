import { useMemo, useState } from "react";
import type { StudioAsset } from "../types";
import { AssetCard, AssetDownload, kindLabel } from "./AssetCard";
import { EmptyState, Modal, formatBytes, formatTime } from "./Common";
import { Icon } from "./Icons";

const filters = [
  { value: "all", label: "全部" },
  { value: "generation", label: "生成" },
  { value: "cutout", label: "抠图" },
  { value: "upscale", label: "放大" },
  { value: "edit", label: "编辑" },
  { value: "crop", label: "裁切" },
  { value: "reference", label: "参考" },
];

export function AssetLibrary({
  assets,
  onDelete,
  onUseAsReference,
  onContinue,
}: {
  assets: StudioAsset[];
  onDelete: (asset: StudioAsset) => Promise<void>;
  onUseAsReference: (asset: StudioAsset) => void;
  onContinue: (asset: StudioAsset, tool: "crop" | "cutout" | "upscale" | "local-edit") => void;
}) {
  const [filter, setFilter] = useState("all");
  const [query, setQuery] = useState("");
  const [selected, setSelected] = useState<StudioAsset | null>(null);

  const visible = useMemo(() => {
    return assets.filter((asset) => {
      if (filter !== "all" && asset.kind !== filter) return false;
      if (query && !asset.name.toLowerCase().includes(query.toLowerCase())) return false;
      return true;
    });
  }, [assets, filter, query]);

  async function remove() {
    if (!selected) return;
    await onDelete(selected);
    setSelected(null);
  }

  return (
    <section className="view-stack">
      <div className="view-heading">
        <div>
          <span className="eyebrow">ASSET LIBRARY</span>
          <h1>资产库</h1>
          <p>所有生成与工具输出都保存在本地项目目录。</p>
        </div>
        <div className="asset-count"><strong>{assets.length}</strong><span>个资产</span></div>
      </div>

      <div className="library-toolbar">
        <div className="filter-row">
          {filters.map((item) => (
            <button key={item.value} className={`filter-chip ${filter === item.value ? "active" : ""}`} onClick={() => setFilter(item.value)}>
              {item.label}
            </button>
          ))}
        </div>
        <label className="search-box">
          <Icon name="image" size={16} />
          <input value={query} onChange={(event) => setQuery(event.target.value)} placeholder="搜索资产名称" />
        </label>
      </div>

      {visible.length === 0 ? (
        <EmptyState icon="grid" title="这里还没有资产" body="在创作台生成图片，或上传参考图后使用图像工具。" />
      ) : (
        <div className="asset-grid">
          {visible.map((asset) => <AssetCard key={asset.id} asset={asset} onClick={() => setSelected(asset)} />)}
        </div>
      )}

      {selected ? (
        <Modal title={selected.name} onClose={() => setSelected(null)} wide>
          <div className="asset-detail">
            <div className="asset-detail-image">
              <img src={selected.fileUrl} alt={selected.name} />
            </div>
            <aside className="asset-detail-side">
              <div className="detail-badge">{kindLabel(selected.kind)}</div>
              <dl>
                <div><dt>尺寸</dt><dd>{selected.width && selected.height ? `${selected.width} × ${selected.height}` : "未知"}</dd></div>
                <div><dt>文件</dt><dd>{formatBytes(selected.fileSize)}</dd></div>
                <div><dt>创建</dt><dd>{formatTime(selected.createdAt)}</dd></div>
                <div><dt>格式</dt><dd>{selected.mimeType}</dd></div>
              </dl>
              {typeof selected.metadata.prompt === "string" ? (
                <div className="prompt-preview"><span>生成提示词</span><p>{selected.metadata.prompt}</p></div>
              ) : null}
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
                <AssetDownload asset={selected} className="btn btn-primary" />
                <button className="btn" onClick={() => { onUseAsReference(selected); setSelected(null); }}>
                  <Icon name="layers" size={16} /> 用作参考
                </button>
                <button className="btn btn-danger" onClick={remove}><Icon name="trash" size={16} /> 删除</button>
              </div>
            </aside>
          </div>
        </Modal>
      ) : null}
    </section>
  );
}
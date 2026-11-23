import { useMemo, useState } from "react";
import type { StudioAsset, StudioJob } from "../types";
import { AssetCard } from "./AssetCard";
import { EmptyState } from "./Common";
import { AssetDetailModal } from "./AssetDetailModal";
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
  jobs,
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
  jobs: StudioJob[];
  projectId: string;
  onDelete: (asset: StudioAsset) => Promise<void>;
  onRestore: (asset: StudioAsset) => Promise<void>;
  onPurge: (asset: StudioAsset) => Promise<void>;
  onPurgeAll: (projectId: string) => Promise<void>;
  onUseAsReference: (asset: StudioAsset) => void;
  onContinue: (asset: StudioAsset, tool: "crop" | "cutout" | "upscale" | "text-edit" | "local-edit") => void;
}) {
  const [filter, setFilter] = useState("all");
  const [query, setQuery] = useState("");
  const [trashMode, setTrashMode] = useState(false);
  const [selected, setSelected] = useState<StudioAsset | null>(null);

  const source = trashMode ? trashAssets : assets;
  const visible = useMemo(() => {
    return source.filter((asset) => {
      if (!trashMode && filter !== "all" && asset.kind !== filter) return false;
      if (query && !asset.name.toLowerCase().includes(query.toLowerCase())) return false;
      return true;
    });
  }, [source, trashMode, filter, query]);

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
        <AssetDetailModal
          asset={selected}
          assets={assets}
          jobs={jobs}
          trashMode={trashMode}
          onClose={() => setSelected(null)}
          onDelete={onDelete}
          onRestore={onRestore}
          onPurge={onPurge}
          onContinue={onContinue}
          onUseAsReference={onUseAsReference}
        />
      ) : null}
    </section>
  );
}

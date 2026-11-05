import { useEffect, useRef, useState } from "react";
import type { StudioProject } from "../types";
import { Icon } from "./Icons";

export function ProjectSwitcher({
  projects,
  activeProject,
  onSelect,
  onCreate,
}: {
  projects: StudioProject[];
  activeProject?: StudioProject;
  onSelect: (project: StudioProject) => void;
  onCreate: (name: string) => Promise<void>;
}) {
  const [open, setOpen] = useState(false);
  const [creating, setCreating] = useState(false);
  const [name, setName] = useState("");
  const [busy, setBusy] = useState(false);
  const wrap = useRef<HTMLDivElement>(null);

  useEffect(() => {
    function close(event: MouseEvent) {
      if (wrap.current && !wrap.current.contains(event.target as Node)) setOpen(false);
    }
    document.addEventListener("mousedown", close);
    return () => document.removeEventListener("mousedown", close);
  }, []);

  async function create() {
    if (!name.trim()) return;
    setBusy(true);
    try {
      await onCreate(name.trim());
      setName("");
      setCreating(false);
      setOpen(false);
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="project-switcher" ref={wrap}>
      <button className="project-button" onClick={() => setOpen((value) => !value)}>
        <span className="project-mark"><Icon name="folder" size={16} /></span>
        <span><small>当前项目</small><strong>{activeProject?.name || "选择项目"}</strong></span>
        <Icon name="chevron" size={14} />
      </button>
      {open ? (
        <div className="project-menu">
          <div className="project-menu-label">项目</div>
          {projects.map((project) => (
            <button key={project.id} className={`project-row ${project.id === activeProject?.id ? "active" : ""}`} onClick={() => { onSelect(project); setOpen(false); }}>
              <span>{project.name}</span>
              {project.id === activeProject?.id ? <Icon name="check" size={14} /> : null}
            </button>
          ))}
          {creating ? (
            <div className="project-create">
              <input autoFocus value={name} onChange={(event) => setName(event.target.value)} placeholder="项目名称" onKeyDown={(event) => { if (event.key === "Enter") create(); }} />
              <button onClick={create} disabled={busy}>{busy ? "…" : "创建"}</button>
            </div>
          ) : (
            <button className="project-create-trigger" onClick={() => setCreating(true)}><Icon name="plus" size={14} /> 新建项目</button>
          )}
        </div>
      ) : null}
    </div>
  );
}
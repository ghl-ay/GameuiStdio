import type { StudioTemplate } from "../types";
import { studioTemplates } from "../templates";
import { Icon } from "./Icons";

export function TemplatesView({
  templates = studioTemplates,
  onUse,
}: {
  templates?: StudioTemplate[];
  onUse: (template: StudioTemplate) => void;
}) {
  return (
    <section className="view-stack">
      <div className="view-heading">
        <div>
          <span className="eyebrow">STARTING POINTS</span>
          <h1>模板与配方</h1>
          <p>先用成熟的构图和风格配方起步，再在创作台里微调。</p>
        </div>
        <span className="meta-chip">{templates.length} 个模板</span>
      </div>

      <div className="template-grid">
        {templates.map((template, index) => (
          <button key={template.id} className={`template-card ${template.accent}`} onClick={() => onUse(template)}>
            <div className="template-art">
              <div className="template-orbit orbit-one" />
              <div className="template-orbit orbit-two" />
              <span className="template-mark">GAME<br />UI</span>
              <span className="template-index">{String(index + 1).padStart(2, "0")}</span>
            </div>
            <div className="template-copy">
              <div className="template-topline"><span>{template.category}</span><Icon name="spark" size={15} /></div>
              <h2>{template.title}</h2>
              <p>{template.subtitle}</p>
              <div className="template-foot"><span>{template.aspect}</span><span className="template-use">使用模板<Icon name="chevron" size={14} /></span></div>
            </div>
          </button>
        ))}
      </div>
    </section>
  );
}
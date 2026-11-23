import { useEffect, useLayoutEffect, useRef, useState } from "react";
import { createPortal } from "react-dom";
import { Icon, type IconName } from "./Icons";

export interface ContextMenuAction {
  key: string;
  label: string;
  icon?: IconName;
  hint?: string;
  danger?: boolean;
  disabled?: boolean;
  onSelect: () => void;
}

export type ContextMenuEntry =
  | { kind: "action"; action: ContextMenuAction }
  | { kind: "separator"; key: string }
  | { kind: "label"; key: string; text: string };

export interface ContextMenuHeader {
  title: string;
  meta?: string;
  thumbnailUrl?: string;
}

const EDGE_GAP = 8;

/**
 * 画布右键菜单。通过 Portal 渲染到 body，避免被画布容器的 overflow / transform 裁剪；
 * 打开后会自动校正位置、接管方向键与 Esc，并在点击外部、滚轮、窗口变化时关闭。
 */
export function CanvasContextMenu({
  x,
  y,
  header,
  entries,
  onClose,
  ariaLabel = "画布操作",
}: {
  x: number;
  y: number;
  header?: ContextMenuHeader;
  entries: ContextMenuEntry[];
  onClose: () => void;
  ariaLabel?: string;
}) {
  const menuRef = useRef<HTMLDivElement>(null);
  const [position, setPosition] = useState(() => ({ left: x, top: y }));
  const [activeKey, setActiveKey] = useState<string | null>(() => {
    const first = entries.find((entry) => entry.kind === "action" && !entry.action.disabled);
    return first && first.kind === "action" ? first.action.key : null;
  });
  const latest = useRef({ entries, activeKey, onClose });
  latest.current = { entries, activeKey, onClose };

  useLayoutEffect(() => {
    const element = menuRef.current;
    if (!element) return;
    const { width, height } = element.getBoundingClientRect();
    const left = Math.min(Math.max(EDGE_GAP, x), Math.max(EDGE_GAP, window.innerWidth - width - EDGE_GAP));
    const top = Math.min(Math.max(EDGE_GAP, y), Math.max(EDGE_GAP, window.innerHeight - height - EDGE_GAP));
    setPosition({ left, top });
  }, [x, y]);

  useEffect(() => {
    menuRef.current?.focus({ preventScroll: true });
  }, []);

  useEffect(() => {
    function isInsideMenu(target: EventTarget | null) {
      return target instanceof Node && Boolean(menuRef.current?.contains(target));
    }
    function dismiss(event: Event) {
      if (event.type === "blur" || !isInsideMenu(event.target)) latest.current.onClose();
    }
    function handlePointerDown(event: PointerEvent) {
      dismiss(event);
    }
    function handleWheel(event: WheelEvent) {
      dismiss(event);
    }
    window.addEventListener("pointerdown", handlePointerDown, true);
    window.addEventListener("wheel", handleWheel, true);
    window.addEventListener("resize", dismiss);
    window.addEventListener("blur", dismiss);
    return () => {
      window.removeEventListener("pointerdown", handlePointerDown, true);
      window.removeEventListener("wheel", handleWheel, true);
      window.removeEventListener("resize", dismiss);
      window.removeEventListener("blur", dismiss);
    };
  }, []);

  useEffect(() => {
    function handleKeyDown(event: KeyboardEvent) {
      const { entries: currentEntries, activeKey: currentActive, onClose: close } = latest.current;
      const keys = currentEntries.reduce<string[]>((result, entry) => {
        if (entry.kind === "action" && !entry.action.disabled) result.push(entry.action.key);
        return result;
      }, []);

      if (event.key === "Escape") {
        event.preventDefault();
        event.stopPropagation();
        close();
        return;
      }
      if (!keys.length) return;

      if (event.key === "ArrowDown" || event.key === "ArrowUp") {
        event.preventDefault();
        event.stopPropagation();
        const index = currentActive ? keys.indexOf(currentActive) : -1;
        const step = event.key === "ArrowDown" ? 1 : -1;
        const next = index < 0
          ? (step > 0 ? 0 : keys.length - 1)
          : (index + step + keys.length) % keys.length;
        setActiveKey(keys[next]);
        return;
      }
      if (event.key === "Home" || event.key === "End") {
        event.preventDefault();
        event.stopPropagation();
        setActiveKey(event.key === "Home" ? keys[0] : keys[keys.length - 1]);
        return;
      }
      if (event.key === "Enter" || event.key === " " || event.key === "Spacebar") {
        const target = currentEntries.find(
          (entry): entry is { kind: "action"; action: ContextMenuAction } =>
            entry.kind === "action" && entry.action.key === currentActive,
        );
        if (!target || target.action.disabled) return;
        event.preventDefault();
        event.stopPropagation();
        close();
        target.action.onSelect();
      }
    }
    window.addEventListener("keydown", handleKeyDown, true);
    return () => window.removeEventListener("keydown", handleKeyDown, true);
  }, []);

  return createPortal(
    <div
      ref={menuRef}
      className="canvas-context-menu"
      role="menu"
      aria-label={ariaLabel}
      aria-activedescendant={activeKey ? `canvas-context-item-${activeKey}` : undefined}
      tabIndex={-1}
      style={{ left: position.left, top: position.top }}
      onContextMenu={(event) => event.preventDefault()}
    >
      {header ? (
        <>
          <div className="canvas-context-head">
            {header.thumbnailUrl ? <img src={header.thumbnailUrl} alt="" draggable={false} /> : null}
            <div>
              <strong title={header.title}>{header.title}</strong>
              {header.meta ? <span>{header.meta}</span> : null}
            </div>
          </div>
          <div className="canvas-context-sep" role="separator" />
        </>
      ) : null}

      {entries.map((entry) => {
        if (entry.kind === "separator") {
          return <div key={entry.key} className="canvas-context-sep" role="separator" />;
        }
        if (entry.kind === "label") {
          return <div key={entry.key} className="canvas-context-label">{entry.text}</div>;
        }
        const { action } = entry;
        return (
          <button
            key={action.key}
            id={`canvas-context-item-${action.key}`}
            type="button"
            role="menuitem"
            tabIndex={-1}
            className={`canvas-context-item${action.danger ? " is-danger" : ""}${action.key === activeKey ? " is-active" : ""}`}
            disabled={action.disabled}
            onMouseEnter={() => {
              if (!action.disabled) setActiveKey(action.key);
            }}
            onClick={() => {
              if (action.disabled) return;
              onClose();
              action.onSelect();
            }}
          >
            {action.icon ? <Icon name={action.icon} size={14} /> : <span className="canvas-context-icon-spacer" />}
            <span className="canvas-context-text">{action.label}</span>
            {action.hint ? <kbd>{action.hint}</kbd> : null}
          </button>
        );
      })}
    </div>,
    document.body,
  );
}

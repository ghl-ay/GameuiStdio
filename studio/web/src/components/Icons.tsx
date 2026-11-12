import type { SVGProps } from "react";

export type IconName =
  | "spark"
  | "grid"
  | "wand"
  | "layers"
  | "image"
  | "scissors"
  | "expand"
  | "history"
  | "download"
  | "trash"
  | "plus"
  | "refresh"
  | "close"
  | "check"
  | "alert"
  | "play"
  | "folder"
  | "upload"
  | "chevron"
  | "settings"
  | "cpu"
  | "palette"
  | "brush"
  | "text"
  | "sun"
  | "moon"
  | "crop"
  | "move"
  | "compare"
  | "info"
  | "slice";

export function Icon({
  name,
  size = 18,
  ...props
}: SVGProps<SVGSVGElement> & { name: IconName; size?: number }) {
  const common = {
    width: size,
    height: size,
    viewBox: "0 0 24 24",
    fill: "none",
    stroke: "currentColor",
    strokeWidth: 1.8,
    strokeLinecap: "round" as const,
    strokeLinejoin: "round" as const,
    ...props,
  };
  switch (name) {
    case "spark":
      return <svg {...common}><path d="M12 3l1.4 5.1L18 9.5l-4.6 1.4L12 16l-1.4-5.1L6 9.5l4.6-1.4L12 3z"/><path d="M19 15l.7 2.3L22 18l-2.3.7L19 21l-.7-2.3L16 18l2.3-.7L19 15z"/></svg>;
    case "grid":
      return <svg {...common}><rect x="3" y="3" width="7" height="7" rx="1.5"/><rect x="14" y="3" width="7" height="7" rx="1.5"/><rect x="3" y="14" width="7" height="7" rx="1.5"/><rect x="14" y="14" width="7" height="7" rx="1.5"/></svg>;
    case "wand":
      return <svg {...common}><path d="M15 4l5 5L8 21H3v-5L15 4z"/><path d="M13 6l5 5"/><path d="M4 4v3M2.5 5.5h3M18 16v3M16.5 17.5h3"/></svg>;
    case "layers":
      return <svg {...common}><path d="M12 3l9 5-9 5-9-5 9-5z"/><path d="M3 12l9 5 9-5"/><path d="M3 16l9 5 9-5"/></svg>;
    case "image":
      return <svg {...common}><rect x="3" y="4" width="18" height="16" rx="2"/><circle cx="8.5" cy="9" r="1.5"/><path d="M21 15l-5-5L5 20"/></svg>;
    case "scissors":
      return <svg {...common}><circle cx="6" cy="6" r="3"/><circle cx="6" cy="18" r="3"/><path d="M8.2 8.2L20 20M8.2 15.8L20 4"/></svg>;
    case "expand":
      return <svg {...common}><path d="M9 3H3v6M15 3h6v6M21 15v6h-6M3 15v6h6"/><path d="M9 9l-6-6M15 9l6-6M15 15l6 6M9 15l-6 6"/></svg>;
    case "history":
      return <svg {...common}><path d="M3 12a9 9 0 1 0 3-6.7L3 8"/><path d="M3 3v5h5"/><path d="M12 7v5l3 2"/></svg>;
    case "download":
      return <svg {...common}><path d="M12 3v12"/><path d="M7 10l5 5 5-5"/><path d="M5 21h14"/></svg>;
    case "trash":
      return <svg {...common}><path d="M4 7h16"/><path d="M9 7V4h6v3"/><path d="M6 7l1 14h10l1-14"/><path d="M10 11v6M14 11v6"/></svg>;
    case "plus":
      return <svg {...common}><path d="M12 5v14M5 12h14"/></svg>;
    case "refresh":
      return <svg {...common}><path d="M21 12a9 9 0 0 1-15.5 6.2L3 16"/><path d="M3 21v-5h5"/><path d="M3 12a9 9 0 0 1 15.5-6.2L21 8"/><path d="M21 3v5h-5"/></svg>;
    case "close":
      return <svg {...common}><path d="M6 6l12 12M18 6L6 18"/></svg>;
    case "check":
      return <svg {...common}><path d="M5 12l4 4L19 6"/></svg>;
    case "alert":
      return <svg {...common}><path d="M12 3l10 18H2L12 3z"/><path d="M12 9v5M12 17h.01"/></svg>;
    case "play":
      return <svg {...common}><path d="M7 4l13 8-13 8V4z"/></svg>;
    case "folder":
      return <svg {...common}><path d="M3 6h7l2 2h9v11H3V6z"/></svg>;
    case "upload":
      return <svg {...common}><path d="M12 21V9"/><path d="M7 14l5-5 5 5"/><path d="M5 3h14"/></svg>;
    case "chevron":
      return <svg {...common}><path d="M9 6l6 6-6 6"/></svg>;
    case "settings":
      return <svg {...common}><circle cx="12" cy="12" r="3"/><path d="M19.4 15a1.7 1.7 0 0 0 .3 1.9l.1.1-2.8 2.8-.1-.1a1.7 1.7 0 0 0-1.9-.3 1.7 1.7 0 0 0-1 1.6v.2h-4v-.2a1.7 1.7 0 0 0-1-1.6 1.7 1.7 0 0 0-1.9.3l-.1.1L4.2 17l.1-.1a1.7 1.7 0 0 0 .3-1.9A1.7 1.7 0 0 0 3 14H2.8v-4H3a1.7 1.7 0 0 0 1.6-1 1.7 1.7 0 0 0-.3-1.9L4.2 7 7 4.2l.1.1a1.7 1.7 0 0 0 1.9.3A1.7 1.7 0 0 0 10 3V2.8h4V3a1.7 1.7 0 0 0 1 1.6 1.7 1.7 0 0 0 1.9-.3l.1-.1L19.8 7l-.1.1a1.7 1.7 0 0 0-.3 1.9 1.7 1.7 0 0 0 1.6 1h.2v4H21a1.7 1.7 0 0 0-1.6 1z"/></svg>;
    case "cpu":
      return <svg {...common}><rect x="6" y="6" width="12" height="12" rx="2"/><rect x="9" y="9" width="6" height="6" rx="1"/><path d="M9 2v4M15 2v4M9 18v4M15 18v4M2 9h4M2 15h4M18 9h4M18 15h4"/></svg>;
    case "palette":
      return <svg {...common}><path d="M12 3a9 9 0 0 0 0 18h1.3a2.2 2.2 0 0 0 1.7-3.7 1.9 1.9 0 0 1 1.4-3.2H18a3 3 0 0 0 3-3A9 9 0 0 0 12 3z"/><circle cx="7.5" cy="9" r="1"/><circle cx="10" cy="6.5" r="1"/><circle cx="14" cy="6.5" r="1"/><circle cx="16.5" cy="9" r="1"/></svg>;
    case "brush":
      return <svg {...common}><path d="M14 4l6 6-9.5 9.5H4v-6.5L14 4z"/><path d="M12 6l6 6"/><path d="M4 20c2.2 0 3-1 3-2.5S6 15 4 15v5z"/></svg>;
    case "text":
      return <svg {...common}><path d="M5 5h14M12 5v14M8 19h8"/><path d="M5 9h2M17 9h2"/></svg>;
    case "sun":
      return <svg {...common}><circle cx="12" cy="12" r="4"/><path d="M12 2v2M12 20v2M4.9 4.9l1.4 1.4M17.7 17.7l1.4 1.4M2 12h2M20 12h2M4.9 19.1l1.4-1.4M17.7 6.3l1.4-1.4"/></svg>;
    case "moon":
      return <svg {...common}><path d="M20.5 14.2A8.5 8.5 0 0 1 9.8 3.5 8.5 8.5 0 1 0 20.5 14.2z"/></svg>;
    case "crop":
      return <svg {...common}><path d="M6 2v14a2 2 0 0 0 2 2h14"/><path d="M2 6h14a2 2 0 0 1 2 2v14"/></svg>;
    case "move":
      return <svg {...common}><path d="M12 3v18M3 12h18"/><path d="M9 6l3-3 3 3M9 18l3 3 3-3M6 9l-3 3 3 3M18 9l3 3-3 3"/></svg>;
    case "compare":
      return <svg {...common}><rect x="3" y="4" width="18" height="16" rx="2"/><path d="M12 4v16"/><path d="M7 9.5L5 12l2 2.5M17 9.5l2 2.5-2 2.5"/></svg>;
    case "info":
      return <svg {...common}><circle cx="12" cy="12" r="9"/><path d="M12 8h.01"/><path d="M12 11v5"/></svg>;
    case "slice":
      return <svg {...common}><rect x="3" y="3" width="18" height="18" rx="2" strokeDasharray="4 3"/><path d="M12 3v5M12 16v5M3 12h5M16 12h5"/><circle cx="12" cy="12" r="1.6"/></svg>;
    default:
      return null;
  }
}

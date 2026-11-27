import type { StudioTemplate } from "./types";

export const studioTemplates: StudioTemplate[] = [
  {
    id: "fantasy-home",
    category: "UI 页面",
    title: "奇幻主城界面",
    subtitle: "森林金饰 · 暖色纸张 · 无文字底板",
    accent: "emerald",
    mode: "page",
    aspect: "16:9",
    prompt:
      "A polished fantasy game home screen background, ornate but readable layout, deep emerald forest materials, warm parchment panels, aged gold trim, glowing amber accents, spacious central hero stage, left navigation rail, top currency strip, bottom action dock, clean finished surfaces, icon-driven controls, clean information hierarchy, no empty placeholder boxes, no readable text, no letters, no words, no logo, no watermark",
  },
  {
    id: "sci-fi-hud",
    category: "UI 页面",
    title: "科幻战术 HUD",
    subtitle: "冷灰装甲 · 青蓝荧光 · 高密度信息",
    accent: "cyan",
    mode: "page",
    aspect: "16:9",
    prompt:
      "A premium sci-fi tactical game HUD, matte gunmetal panels, precision-cut chamfers, cyan holographic accents, subtle scanlines, dark smoky glass, modular data cards, bottom skill bar, right mission tracker, icon-driven status indicators, clean finished surfaces, high readability, no empty placeholder boxes, no text, no typography, no logo, no watermark",
  },
  {
    id: "primary-button",
    category: "组件",
    title: "主按钮底座",
    subtitle: "单组件 · 透明边缘 · 可切图",
    accent: "amber",
    mode: "component",
    aspect: "1:1",
    prompt:
      "A single primary fantasy game UI button base, wide rounded silhouette, warm ivory center plate, carved dark wood rim, restrained gold trim, subtle inner glow, soft bevel, generous padding, isolated on pure magenta background, centered, no text, no letters, no icon, no shadow crossing the edge, no watermark",
  },
  {
    id: "icon-batch",
    category: "组件",
    title: "技能图标组件板",
    subtitle: "3×3 图标合集 · 独立间距 · 可拆分",
    accent: "violet",
    mode: "component",
    aspect: "1:1",
    prompt:
      "A clean 3 by 3 component board of nine distinct fantasy skill icons: fire burst, frost shard, wind slash, stone shield, healing leaf, shadow dagger, lightning rune, water orb, holy star. Consistent painterly game icon style, bold silhouette, ornate bronze frames, even spacing, pure magenta background, no text, no numbers, no grid lines, no watermark",
  },
  {
    id: "nine-slice-panel",
    category: "九宫格",
    title: "九宫格弹窗底板",
    subtitle: "方形底板 · 四角稳定 · 中心可拉伸",
    accent: "emerald",
    mode: "panel",
    aspect: "1:1",
    prompt:
      "A square nine-slice game UI panel background, symmetrical carved dark walnut frame, warm parchment interior, brass corner ornaments, subtle inner shadow, clean seamless interior surface designed for stretching, isolated on pure magenta background, no inner placeholder boxes, no text, no labels, no icons, no watermark",
  },
  {
    id: "item-icon",
    category: "道具",
    title: "传奇单手剑",
    subtitle: "武器资产 · 三分之四视角 · 清晰轮廓",
    accent: "amber",
    mode: "component",
    aspect: "1:1",
    prompt:
      "A legendary single-handed fantasy sword game item, three-quarter view, forged steel blade with subtle micro-scratches, leather-wrapped grip, aged bronze crossguard with verdigris, small gemstone pommel, strong readable silhouette, generous padding, soft studio rim light, isolated on pure magenta background, no text, no logo, no watermark",
  },
  {
    id: "character-portrait",
    category: "角色",
    title: "游侠角色立绘",
    subtitle: "半身构图 · 风格化厚涂 · 可作参考图",
    accent: "cyan",
    mode: "character",
    aspect: "3:4",
    prompt:
      "A stylized fantasy ranger character portrait for a premium mobile game, confident expression, layered leather cloak, antler-shaped shoulder ornaments, emerald and amber palette, painterly thick brushwork, rim light, clean silhouette, centered half-body composition, detailed face, no text, no logo, no watermark",
  },
  {
    id: "scene-concept",
    category: "场景",
    title: "浮空遗迹场景",
    subtitle: "概念场景 · 景深 · 可继续图生图",
    accent: "violet",
    mode: "qwen21",
    aspect: "16:9",
    prompt:
      "A majestic floating ruin scene for a fantasy game, broken stone bridge, hanging vines, distant waterfalls, soft volumetric god rays, teal atmosphere, warm torch accents, strong depth layers, cinematic composition, concept art quality, no UI, no interface, no text, no logo, no watermark",
  },
];

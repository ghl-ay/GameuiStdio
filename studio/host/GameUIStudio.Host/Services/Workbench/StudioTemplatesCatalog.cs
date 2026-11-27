namespace GameUIStudio.Host.Services.Workbench;

public sealed record StudioTemplateItem(
    string Id,
    string Category,
    string Title,
    string Subtitle,
    string Accent,
    string Mode,
    string Aspect,
    string Prompt);

/// <summary>
/// 内置模板的单一事实源：供创作台 HTTP 接口（/api/templates）与 MCP 工具共用。
/// </summary>
public static class StudioTemplatesCatalog
{
    public static readonly IReadOnlyList<StudioTemplateItem> All =
    [
        new(
            "fantasy-home",
            "UI 页面",
            "奇幻主城界面",
            "森林金饰 · 暖色纸张 · 无文字底板",
            "emerald",
            "page",
            "16:9",
            "A polished fantasy game home screen background, ornate but readable layout, deep emerald forest materials, warm parchment panels, aged gold trim, glowing amber accents, spacious central hero stage, left navigation rail, top currency strip, bottom action dock, clean finished surfaces, icon-driven controls, clean information hierarchy, no empty placeholder boxes, no readable text, no letters, no words, no logo, no watermark"),
        new(
            "sci-fi-hud",
            "UI 页面",
            "科幻战术 HUD",
            "冷灰装甲 · 青蓝荧光 · 高密度信息",
            "cyan",
            "page",
            "16:9",
            "A premium sci-fi tactical game HUD, matte gunmetal panels, precision-cut chamfers, cyan holographic accents, subtle scanlines, dark smoky glass, modular data cards, bottom skill bar, right mission tracker, icon-driven status indicators, clean finished surfaces, high readability, no empty placeholder boxes, no text, no typography, no logo, no watermark"),
        new(
            "primary-button",
            "组件",
            "主按钮底座",
            "单组件 · 透明边缘 · 可切图",
            "amber",
            "component",
            "1:1",
            "A single primary fantasy game UI button base, wide rounded silhouette, warm ivory center plate, carved dark wood rim, restrained gold trim, subtle inner glow, soft bevel, generous padding, isolated on pure magenta background, centered, no text, no letters, no icon, no shadow crossing the edge, no watermark"),
        new(
            "icon-batch",
            "组件",
            "技能图标组件板",
            "3×3 图标合集 · 独立间距 · 可拆分",
            "violet",
            "component",
            "1:1",
            "A clean 3 by 3 component board of nine distinct fantasy skill icons: fire burst, frost shard, wind slash, stone shield, healing leaf, shadow dagger, lightning rune, water orb, holy star. Consistent painterly game icon style, bold silhouette, ornate bronze frames, even spacing, pure magenta background, no text, no numbers, no grid lines, no watermark"),
        new(
            "nine-slice-panel",
            "九宫格",
            "九宫格弹窗底板",
            "方形底板 · 四角稳定 · 中心可拉伸",
            "emerald",
            "panel",
            "1:1",
            "A square nine-slice game UI panel background, symmetrical carved dark walnut frame, warm parchment interior, brass corner ornaments, subtle inner shadow, clean seamless interior surface designed for stretching, isolated on pure magenta background, no inner placeholder boxes, no text, no labels, no icons, no watermark"),
        new(
            "item-icon",
            "道具",
            "传奇单手剑",
            "武器资产 · 三分之四视角 · 清晰轮廓",
            "amber",
            "component",
            "1:1",
            "A legendary single-handed fantasy sword game item, three-quarter view, forged steel blade with subtle micro-scratches, leather-wrapped grip, aged bronze crossguard with verdigris, small gemstone pommel, strong readable silhouette, generous padding, soft studio rim light, isolated on pure magenta background, no text, no logo, no watermark"),
        new(
            "character-portrait",
            "角色",
            "游侠角色立绘",
            "半身构图 · 风格化厚涂 · 可作参考图",
            "cyan",
            "character",
            "3:4",
            "A stylized fantasy ranger character portrait for a premium mobile game, confident expression, layered leather cloak, antler-shaped shoulder ornaments, emerald and amber palette, painterly thick brushwork, rim light, clean silhouette, centered half-body composition, detailed face, no text, no logo, no watermark"),
        new(
            "scene-concept",
            "场景",
            "浮空遗迹场景",
            "概念场景 · 景深 · 可继续图生图",
            "violet",
            "qwen21",
            "16:9",
            "A majestic floating ruin scene for a fantasy game, broken stone bridge, hanging vines, distant waterfalls, soft volumetric god rays, teal atmosphere, warm torch accents, strong depth layers, cinematic composition, concept art quality, no UI, no interface, no text, no logo, no watermark"),
    ];
}

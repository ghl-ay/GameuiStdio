using System;
using System.Collections.Generic;
using System.Linq;

namespace GameUIStudio.Host.Services.Workbench;

public enum UiKitBackdrop
{
    LightNeutral,
    DarkNeutral,
}

public sealed record UiKitSlot(
    string SlotId,
    string Label,
    string RoleHint,
    int[] Bbox);

public sealed record UiKitBlueprint(
    string Id,
    string Name,
    string Description,
    string Aspect,
    int Width,
    int Height,
    IReadOnlyList<UiKitSlot> Slots);

public sealed record UiKitPresetSummary(
    string Id,
    string Name,
    string Description,
    string Aspect,
    int SlotCount,
    IReadOnlyList<string> SlotLabels);

public static class UiKitBlueprintCatalog
{
    private static readonly IReadOnlyList<UiKitBlueprint> Blueprints = new List<UiKitBlueprint>
    {
        new(
            Id: "core",
            Name: "核心通用套件",
            Description: "弹窗面板、信息卡片、主次按钮、进度条、开关与常用圆形图标",
            Aspect: "4:3",
            Width: 1408,
            Height: 1056,
            Slots: new List<UiKitSlot>
            {
                new("main_panel", "主弹窗面板", "solid textured dialog panel with ornate top header banner and carved corner frame", new[] { 40, 40, 360, 540 }),
                new("sub_card", "信息卡片框", "solid secondary info card plate with ornamental beveled frame and surface grain", new[] { 40, 590, 360, 960 }),
                new("primary_btn", "主确认按钮", "prominent solid primary action button pill with sculpted border and luminous center bevel", new[] { 410, 40, 570, 330 }),
                new("secondary_btn", "次级按钮", "balanced solid secondary action button pill with clean framed rim and rich inner fill", new[] { 410, 380, 570, 650 }),
                new("badge_tag", "角标横幅", "solid ornamental ribbon banner plaque with layered trim", new[] { 410, 700, 570, 960 }),
                new("progress_bar", "进度血条槽", "solid horizontal progress bar gauge with sculpted end caps and vibrant inner energy fill", new[] { 620, 40, 770, 540 }),
                new("toggle_switch", "滑动开关", "solid stylized slider toggle track bar with carved circular sliding medallion knob", new[] { 620, 590, 770, 960 }),
                new("currency_pill", "资源货币条", "solid resource counter capsule bar with left gem socket and textured inner plate", new[] { 820, 40, 960, 480 }),
                new("close_icon", "关闭图标钮", "solid circular close cross medallion button with matching ornamental rim", new[] { 820, 530, 960, 720 }),
                new("settings_icon", "设置图标钮", "solid circular emblem icon button with carved symmetrical ornament inside", new[] { 820, 770, 960, 960 }),
            }),
        new(
            Id: "hud",
            Name: "战斗 HUD 套件",
            Description: "角色头像框、血蓝条、Buff 框、小地图框、任务卡与技能快捷槽",
            Aspect: "4:3",
            Width: 1408,
            Height: 1056,
            Slots: new List<UiKitSlot>
            {
                new("portrait_frame", "角色头像框", "solid circular or shield character portrait medallion with ornate carved frame and textured inner plate", new[] { 40, 40, 330, 300 }),
                new("hp_mp_bars", "生命能量条", "solid dual layered horizontal health and mana gauge bars with vibrant full fill bars and sculpted caps", new[] { 40, 350, 180, 960 }),
                new("status_buff_bar", "Buff 状态框", "solid compact square buff emblem tile plate with illuminated rim", new[] { 230, 350, 330, 960 }),
                new("minimap_frame", "小地图框", "solid stylized octagonal minimap compass plate with textured radar surface and cardinal markers", new[] { 380, 40, 650, 300 }),
                new("quest_tracker", "任务追踪卡", "solid compact quest tracker panel card with top header ornament and textured surface", new[] { 380, 350, 650, 650 }),
                new("combo_banner", "战况横幅徽", "solid heraldic combat banner crest plaque without text", new[] { 380, 700, 650, 960 }),
                new("skill_slot_main", "大招技能槽", "solid ornate square ultimate ability medallion frame with corner filigree and luminous inner stone plate", new[] { 700, 40, 960, 290 }),
                new("skill_slot_sub", "常规技能槽", "solid square skill slot tile with subtle glowing inner plate and sculpted frame", new[] { 700, 340, 960, 560 }),
                new("bag_btn", "背包快捷钮", "solid stylized action bar pill button featuring a carved pouch emblem on textured plate", new[] { 700, 610, 960, 960 }),
            }),
        new(
            Id: "shop",
            Name: "商店抽卡套件",
            Description: "商店标题横幅、代币栏、主推卡、普通商品卡、角标、抽卡徽章与购买按钮",
            Aspect: "4:3",
            Width: 1408,
            Height: 1056,
            Slots: new List<UiKitSlot>
            {
                new("shop_header", "商店标题栏", "solid ornate horizontal storefront header plaque with sculpted end finials", new[] { 40, 40, 190, 560 }),
                new("currency_bar", "代币资源栏", "solid currency counter capsule with left gem emblem, textured plate and plus crest button", new[] { 40, 610, 190, 960 }),
                new("featured_card", "精选推荐卡", "solid vertical featured bundle card plate with crown top ornament and rich textured inner backing", new[] { 240, 40, 660, 420 }),
                new("item_card", "标准商品卡", "solid vertical merchandise slot card plate with pedestal bottom trim and textured inner surface", new[] { 240, 470, 660, 740 }),
                new("rarity_ribbon", "稀有度角标", "solid ornamental corner ribbon emblem plaque without letters", new[] { 240, 790, 420, 960 }),
                new("gacha_orb", "召唤徽章框", "solid circular summon medallion with radiating carved rim and luminous core jewel", new[] { 470, 790, 660, 960 }),
                new("buy_cta_btn", "购买主按钮", "solid prominent purchase call-to-action button pill with ornate end caps", new[] { 710, 40, 960, 470 }),
                new("refresh_btn", "刷新辅助钮", "solid secondary compact pill button plate for shop refresh action", new[] { 710, 520, 960, 960 }),
            }),
        new(
            Id: "icons",
            Name: "道具图标 3×3",
            Description: "同风格 9 枚孤立游戏道具 / 技能图标（3×3 均匀网格）",
            Aspect: "1:1",
            Width: 1280,
            Height: 1280,
            Slots: new List<UiKitSlot>
            {
                new("icon_1", "图标 1", "isolated stylized game weapon or crest badge icon in unified art style", new[] { 50, 50, 310, 310 }),
                new("icon_2", "图标 2", "isolated stylized game elixir potion vial or vessel icon in unified art style", new[] { 50, 370, 310, 630 }),
                new("icon_3", "图标 3", "isolated stylized game crown, talisman or headwear emblem icon in unified art style", new[] { 50, 690, 310, 950 }),
                new("icon_4", "图标 4", "isolated stylized game protective shield or barrier emblem icon in unified art style", new[] { 370, 50, 630, 310 }),
                new("icon_5", "图标 5", "isolated stylized hero core artifact or glowing relic icon in unified art style", new[] { 370, 370, 630, 630 }),
                new("icon_6", "图标 6", "isolated stylized game crystal gem or energy core icon in unified art style", new[] { 370, 690, 630, 950 }),
                new("icon_7", "图标 7", "isolated stylized game ancient scroll or spell tome icon in unified art style", new[] { 690, 50, 950, 310 }),
                new("icon_8", "图标 8", "isolated stylized game compass, seal or mechanism icon in unified art style", new[] { 690, 370, 950, 630 }),
                new("icon_9", "图标 9", "isolated stylized game treasure chest or coffer badge icon in unified art style", new[] { 690, 690, 950, 950 }),
            }),
    };

    private static readonly Dictionary<string, UiKitBlueprint> ById = Blueprints.ToDictionary(
        item => item.Id,
        StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<UiKitBlueprint> All => Blueprints;

    public static IReadOnlyList<UiKitPresetSummary> Summaries => Blueprints
        .Select(item => new UiKitPresetSummary(
            item.Id,
            item.Name,
            item.Description,
            item.Aspect,
            item.Slots.Count,
            item.Slots.Select(slot => slot.Label).ToList()))
        .ToList();

    public static UiKitBlueprint Resolve(string? presetId)
    {
        if (!string.IsNullOrWhiteSpace(presetId) && ById.TryGetValue(presetId.Trim(), out var found))
            return found;
        return ById["core"];
    }
}

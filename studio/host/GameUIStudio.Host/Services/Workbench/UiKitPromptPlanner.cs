using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace GameUIStudio.Host.Services.Workbench;

public sealed record UiKitPlan(
    string PresetId,
    UiKitBackdrop Backdrop,
    string ArtDirection,
    string GlobalPrompt,
    string NegativePrompt,
    IReadOnlyDictionary<string, string> SlotDescriptions,
    string PlannerSource);

public static class UiKitPromptPlanner
{
    private static readonly string[] DarkBackdropKeywords =
    {
        "white", "snow", "ivory", "frost", "ice", "pearl", "light theme", "pastel",
        "neon", "glow", "cyber", "hologram",
        "白", "雪", "冰", "银白", "浅色", "圣洁", "霓虹", "赛博", "发光", "全息", "荧光",
    };

    private static readonly string[] LightBackdropKeywords =
    {
        "浅底", "白底", "亮底", "light backdrop", "off-white backdrop",
    };

    private static readonly string[] ForbiddenSlotTokens =
    {
        "#ff00ff", "#00ff00", "#f5f5f5", "#181a20",
        "magenta", "chroma", "background", "backdrop", "empty center",
    };

    private sealed record ArtDirectionProfile(
        string ArtDirection,
        string MaterialCue,
        IReadOnlyDictionary<string, string> SlotOverrides);

    private static readonly HttpClient SharedHttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(15),
    };

    public static UiKitBackdrop ChooseBackdrop(string? idea, UiKitReferenceStyle? referenceStyle = null)
    {
        if (!string.IsNullOrWhiteSpace(idea))
        {
            var normalized = idea.ToLowerInvariant();
            foreach (var keyword in DarkBackdropKeywords)
            {
                if (normalized.Contains(keyword, StringComparison.Ordinal))
                    return UiKitBackdrop.DarkNeutral;
            }
            foreach (var keyword in LightBackdropKeywords)
            {
                if (normalized.Contains(keyword, StringComparison.Ordinal))
                    return UiKitBackdrop.LightNeutral;
            }
        }

        if (referenceStyle is not null)
            return referenceStyle.RecommendedBackdrop;

        return UiKitBackdrop.LightNeutral;
    }

    private static ArtDirectionProfile ResolveArtDirection(string idea)
    {
        var clean = (idea ?? string.Empty).Trim();
        var lower = clean.ToLowerInvariant();

        if (ContainsAny(lower, "修仙", "仙侠", "国风", "武侠", "古风", "水墨", "江湖", "修真", "道", "xianxia", "wuxia", "chinese"))
        {
            return new ArtDirectionProfile(
                ArtDirection: "Oriental Xianxia cultivation RPG UI style, dark carved sandalwood and celadon jade, brushed antique gold cloud filigree, warm parchment-toned solid inner backing, restrained spiritual jade cyan trim, hand-painted 2D commercial game art",
                MaterialCue: "dark sandalwood, celadon jade, brushed antique gold cloud filigree, warm solid parchment inner surface",
                SlotOverrides: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["main_panel"] = "solid rectangular Xianxia scroll dialog panel with carved dark sandalwood border, antique gold cloud scroll corners, and warm textured parchment center plate",
                    ["sub_card"] = "solid jade and antique gold Xianxia status card plate with carved cloud border and warm cream-gold center fill",
                    ["primary_btn"] = "solid gilded celadon jade pill button with subtle gold cloud finial caps and crisp beveled rim",
                    ["secondary_btn"] = "solid dark rosewood action button with antique bronze trim and warm jade inlay",
                    ["badge_tag"] = "solid carved antique bronze and cinnabar silk ribbon plaque with cloud corner ornament",
                    ["progress_bar"] = "solid spiritual qi cultivation progress bar with dragon-cloud bronze end caps and glowing jade-cyan elixir fill",
                    ["toggle_switch"] = "solid carved wooden track switch with polished round celadon jade sliding bead",
                    ["currency_pill"] = "solid spirit stone resource counter bar with glowing cyan jade gem socket on left and carved wood frame",
                    ["close_icon"] = "solid circular antique bronze close button with carved cross emblem",
                    ["settings_icon"] = "solid circular carved bronze medallion button featuring an ornate lotus and auspicious cloud seal",
                    ["portrait_frame"] = "solid circular celadon jade and gold Xianxia portrait medallion frame with warm textured inner scroll plate",
                    ["hp_mp_bars"] = "solid dual Xianxia vitality and spirit qi bars featuring cinnabar crimson and cyan jade fills inside carved bronze frames",
                    ["bag_btn"] = "solid Xianxia pill action button featuring a carved brocade Qiankun pouch emblem",
                    ["gacha_orb"] = "solid circular bronze astrolabe talisman medallion with luminous celadon spirit core",
                    ["icon_1"] = "isolated Xianxia flying spirit sword crest icon, carved jade hilt and gold guard",
                    ["icon_2"] = "isolated Xianxia ceramic elixir gourd bottle icon with red tassel",
                    ["icon_8"] = "isolated Xianxia bronze bagua compass seal icon",
                });
        }

        if (ContainsAny(lower, "赛博", "科幻", "机甲", "霓虹", "未来", "太空", "星际", "cyber", "sci-fi", "scifi", "mecha", "neon", "futuristic"))
        {
            return new ArtDirectionProfile(
                ArtDirection: "Sleek cyberpunk sci-fi tactical game UI style, brushed dark titanium alloy, frosted slate glass solid panels, chamfered geometric bevels, crisp cyan and amber emissive hairline accents",
                MaterialCue: "brushed dark titanium, frosted tactical slate glass, chamfered geometric corners, crisp cyan and amber accent lines",
                SlotOverrides: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["main_panel"] = "solid chamfered cyberpunk titanium dialog panel with frosted dark slate center plate and cyan technical corner brackets",
                    ["sub_card"] = "solid dark tactical sci-fi card module with angled bevel corners and subtle scanline glass fill",
                    ["progress_bar"] = "solid futuristic segmented cyber energy bar with glowing cyan core strip and titanium housings",
                    ["settings_icon"] = "solid circular dark titanium tactical icon button with crisp hexagonal sci-fi emblem",
                });
        }

        if (ContainsAny(lower, "暗黑", "奇幻", "中世纪", "魔幻", "地牢", "西幻", "骑士", "fantasy", "dark", "medieval", "gothic", "dungeon"))
        {
            return new ArtDirectionProfile(
                ArtDirection: "Dark medieval fantasy RPG UI style, hammered wrought iron and aged oak, tarnished bronze rivets, carved slate stone solid panel fill, deep ruby and emerald jewel accents",
                MaterialCue: "hammered wrought iron, tarnished bronze filigree, dark carved slate stone solid fill, jewel accents",
                SlotOverrides: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["main_panel"] = "solid medieval wrought-iron and oak RPG dialog panel with tarnished gold corner plates and textured dark slate fill",
                    ["primary_btn"] = "solid heavy forged bronze and ruby-accented action button with riveted side plates",
                    ["settings_icon"] = "solid circular forged iron shield medallion button with engraved cross-gear filigree",
                });
        }

        if (ContainsAny(lower, "休闲", "q版", "卡通", "糖果", "果冻", "萌", "治愈", "甜点", "casual", "cartoon", "candy", "cute", "cozy", "chibi"))
        {
            return new ArtDirectionProfile(
                ArtDirection: "Cheerful casual mobile game UI style, rounded glossy cream enamel and warm honey wood, chunky soft bevels, playful pastel candy accents, solid crisp vector-clean shading",
                MaterialCue: "rounded warm cream enamel, honey gold trim, chunky soft bevels, cheerful pastel accents",
                SlotOverrides: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["main_panel"] = "solid chunky rounded casual cream-and-honey wooden dialog board with cute leaf or star corner trim and solid warm ivory center",
                    ["primary_btn"] = "solid plump candy-emerald rounded pill button with creamy top specular highlight",
                    ["secondary_btn"] = "solid soft sky-blue rounded button pill with clean warm border",
                });
        }

        if (ContainsAny(lower, "二次元", "动漫", "学院", "清新", "日系", "抽卡", "anime", "gacha", "jrpg"))
        {
            return new ArtDirectionProfile(
                ArtDirection: "Polished anime JRPG mobile game UI style, crisp pearlescent ivory and deep navy trim, champagne gold geometric framing, clean flat-cel layered shading, refined modern fantasy elegance",
                MaterialCue: "pearlescent ivory solid backing, deep navy framing, refined champagne gold hairline geometric trim",
                SlotOverrides: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["main_panel"] = "solid sleek anime JRPG dialog card with pearlescent ivory backing, deep navy top header and champagne gold geometric corner motif",
                    ["gacha_orb"] = "solid ornate golden star-compass summon crest medallion with radiant azure crystal core",
                });
        }

        if (ContainsAny(lower, "像素", "复古", "8bit", "16bit", "pixel", "retro"))
        {
            return new ArtDirectionProfile(
                ArtDirection: "Crisp 16-bit pixel art game UI style, clean stepped wooden and stone pixel borders, restrained retro RPG palette, solid dithered panel fill, sharp pixel silhouettes",
                MaterialCue: "clean 16-bit pixel art oak and stone framing, solid shaded pixel fill, sharp stepped corners",
                SlotOverrides: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
        }

        if (ContainsAny(lower, "末日", "废土", "生存", "军事", "战术", "射击", "wasteland", "military", "tactical", "survival"))
        {
            return new ArtDirectionProfile(
                ArtDirection: "Rugged military survival tactical UI style, weathered olive drab and gunmetal steel plates, bolted corner brackets, brushed matte dark slate inner backing, amber hazard accents",
                MaterialCue: "weathered gunmetal steel plates, olive tactical trim, bolted corners, matte dark slate solid fill",
                SlotOverrides: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
        }

        var englishHint = AppendBasicEnglishCues(clean);
        return new ArtDirectionProfile(
            ArtDirection: $"Cohesive stylized 2D commercial game UI kit inspired by: {englishHint}. Unified solid material surface, crisp carved borders, solid opaque panel fills, balanced highlight and shadow hierarchy",
            MaterialCue: $"unified stylized 2D game UI materials matching '{englishHint}', solid opaque textured panel surface",
            SlotOverrides: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
    }

    public static UiKitPlan BuildLocalPlan(
        string idea,
        UiKitBlueprint blueprint,
        UiKitReferenceStyle? referenceStyle = null)
    {
        var cleanIdea = (idea ?? string.Empty).Trim();
        var backdrop = ChooseBackdrop(cleanIdea, referenceStyle);
        var profile = ResolveArtDirection(cleanIdea);

        var artDirection = referenceStyle is null
            ? profile.ArtDirection
            : $"{profile.ArtDirection}. {referenceStyle.StylePromptCue}";
        var materialCue = referenceStyle is null
            ? profile.MaterialCue
            : $"{profile.MaterialCue}, harmonious palette {string.Join("/", referenceStyle.PaletteHex.Take(4))}, {referenceStyle.ToneDescription}";

        var backdropPhrase = backdrop == UiKitBackdrop.DarkNeutral
            ? "clean uniform flat dark charcoal (#181A20) studio backdrop, completely unlit flat backdrop across all empty margins"
            : "clean uniform flat soft off-white (#F5F5F5) studio backdrop, completely unlit flat backdrop across all empty margins";

        var globalPrompt =
            $"Complete cohesive 2D game UI component kit sheet. {artDirection}. " +
            $"{backdropPhrase}. " +
            "Each UI component is a separate solid self-contained asset arranged cleanly in its own region with generous empty margin spacing, crisp edges, unified palette and lighting, zero cast shadows onto the flat backdrop, no grid lines, no text, no letters, no numbers.";

        var negativePrompt =
            "magenta tint, neon pink glow, hot pink wireframe, hollow cutout center, transparent hole inside panel, " +
            "text, letters, numbers, words, watermark, signature, cast shadow on background, gradient background, " +
            "checkerboard, grid lines, divider lines, overlapping frames, touching components, cropped edges, collage, photo";

        var slots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var slot in blueprint.Slots)
        {
            var baseDesc = profile.SlotOverrides.TryGetValue(slot.SlotId, out var custom)
                ? custom
                : slot.RoleHint;
            slots[slot.SlotId] = SanitizeSlotDescription(
                $"{baseDesc}, {materialCue}, solid opaque asset, text-free");
        }

        return new UiKitPlan(
            PresetId: blueprint.Id,
            Backdrop: backdrop,
            ArtDirection: artDirection,
            GlobalPrompt: globalPrompt,
            NegativePrompt: negativePrompt,
            SlotDescriptions: slots,
            PlannerSource: referenceStyle is null ? "local" : "local+reference");
    }

    public static async Task<UiKitPlan> BuildPlanAsync(
        string idea,
        UiKitBlueprint blueprint,
        UiKitReferenceStyle? referenceStyle = null,
        HttpClient? httpClient = null,
        CancellationToken cancellationToken = default)
    {
        var local = BuildLocalPlan(idea, blueprint, referenceStyle);

        var baseUrl = Environment.GetEnvironmentVariable("GAME_UI_STUDIO_LLM_BASE_URL")?.Trim();
        var model = Environment.GetEnvironmentVariable("GAME_UI_STUDIO_LLM_MODEL")?.Trim();
        var apiKey = Environment.GetEnvironmentVariable("GAME_UI_STUDIO_LLM_API_KEY")?.Trim();

        if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(model))
            return local;

        try
        {
            var client = httpClient ?? SharedHttpClient;
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));

            var backdropDesc = local.Backdrop == UiKitBackdrop.DarkNeutral
                ? "clean uniform flat dark charcoal (#181A20) studio backdrop"
                : "clean uniform flat soft off-white (#F5F5F5) studio backdrop";

            var slotListText = string.Join(
                "\n",
                blueprint.Slots.Select(slot => $"- {slot.SlotId} ({slot.Label}): {local.SlotDescriptions[slot.SlotId]}"));

            var refLine = referenceStyle is null
                ? ""
                : $"\nReference UI image palette & tone: {string.Join(", ", referenceStyle.PaletteHex)} | {referenceStyle.ToneDescription}.";

            var systemPrompt =
                "You are a senior Game UI art director writing English layout-guided prompts for MOSS-Image UI component kits. " +
                "Respond ONLY with valid JSON: {\"globalPrompt\": \"...\", \"slotDescriptions\": {\"<slotId>\": \"...\"}}. " +
                "CRITICAL RULES: " +
                "1) Specify concrete traditional/genre materials, silhouettes, trims and palette fitting the theme and reference style if given. " +
                "2) NEVER use magenta (#FF00FF), neon pink, or green chroma-key terms anywhere. " +
                "3) Put the neutral studio backdrop ONLY once inside globalPrompt; NEVER mention background/backdrop colors inside slotDescriptions. " +
                "4) Every panel/card/button must have a SOLID textured interior backing (never hollow or empty transparent center), and stay strictly text-free.";

            var userPrompt =
                $"User theme idea: {idea}\n" +
                $"Preset: {blueprint.Id} ({blueprint.Name})\n" +
                $"Local baseline art direction: {local.ArtDirection}{refLine}\n" +
                $"Required backdrop ONLY for globalPrompt: {backdropDesc} with zero cast shadows.\n" +
                $"Slots (adapt details to match theme, keep solid filled interiors, never mention backdrop):\n{slotListText}";

            var payload = JsonSerializer.Serialize(new
            {
                model,
                temperature = 0.35,
                messages = new[]
                {
                    new { role = "system", content = systemPrompt },
                    new { role = "user", content = userPrompt },
                },
            });

            var endpoint = baseUrl.TrimEnd('/') + "/chat/completions";
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            };
            if (!string.IsNullOrWhiteSpace(apiKey))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            using var response = await client.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return local;

            var body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
                return local;

            var content = choices[0].GetProperty("message").GetProperty("content").GetString();
            if (string.IsNullOrWhiteSpace(content))
                return local;

            var trimmed = StripJsonFence(content);
            using var parsed = JsonDocument.Parse(trimmed);
            var root = parsed.RootElement;

            var mergedGlobal = local.GlobalPrompt;
            if (root.TryGetProperty("globalPrompt", out var gpEl) && gpEl.ValueKind == JsonValueKind.String)
            {
                var candidate = gpEl.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(candidate) && !ContainsChromaKeyTerm(candidate))
                {
                    var keyToken = local.Backdrop == UiKitBackdrop.DarkNeutral ? "#181A20" : "#F5F5F5";
                    mergedGlobal = candidate.Contains(keyToken, StringComparison.OrdinalIgnoreCase)
                        ? candidate
                        : $"{candidate}, {backdropDesc}, zero cast shadows, text-free";
                }
            }

            var mergedSlots = new Dictionary<string, string>(local.SlotDescriptions, StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty("slotDescriptions", out var slotsEl) && slotsEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in slotsEl.EnumerateObject())
                {
                    if (mergedSlots.ContainsKey(prop.Name) && prop.Value.ValueKind == JsonValueKind.String)
                    {
                        var val = prop.Value.GetString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(val) && !ContainsForbiddenSlotToken(val))
                            mergedSlots[prop.Name] = SanitizeSlotDescription(val);
                    }
                }
            }

            return local with
            {
                GlobalPrompt = mergedGlobal,
                SlotDescriptions = mergedSlots,
                PlannerSource = referenceStyle is null ? "llm" : "llm+reference",
            };
        }
        catch
        {
            return local;
        }
    }

    private static bool ContainsAny(string text, params string[] terms) =>
        terms.Any(term => text.Contains(term, StringComparison.OrdinalIgnoreCase));

    private static bool ContainsChromaKeyTerm(string text)
    {
        var lower = text.ToLowerInvariant();
        return lower.Contains("#ff00ff", StringComparison.Ordinal)
            || lower.Contains("magenta", StringComparison.Ordinal)
            || lower.Contains("chroma", StringComparison.Ordinal);
    }

    private static bool ContainsForbiddenSlotToken(string text)
    {
        var lower = text.ToLowerInvariant();
        return ForbiddenSlotTokens.Any(token => lower.Contains(token, StringComparison.Ordinal));
    }

    private static string SanitizeSlotDescription(string text)
    {
        var result = Regex.Replace(text, @"\b(on|against|with)\s+(a\s+)?[^,.]*(background|backdrop)\b", "", RegexOptions.IgnoreCase);
        result = Regex.Replace(result, @"#(FF00FF|00FF00|F5F5F5|181A20)\b", "", RegexOptions.IgnoreCase);
        result = Regex.Replace(result, @"\b(magenta|chroma[- ]?key|empty center)\b", "solid textured center", RegexOptions.IgnoreCase);
        result = Regex.Replace(result, @"\s{2,}", " ").Trim().Trim(',', ' ');
        return result;
    }

    private static string AppendBasicEnglishCues(string text)
    {
        var hints = new List<string>();
        var pairs = new (string Term, string Hint)[]
        {
            ("卡通", "cartoon"), ("像素", "pixel art"), ("手绘", "hand-painted"),
            ("奇幻", "fantasy"), ("国风", "Chinese fantasy"), ("科幻", "sci-fi"),
            ("极简", "minimalist"), ("扁平", "flat stylized"), ("暗黑", "dark fantasy"),
        };
        foreach (var (term, hint) in pairs)
        {
            if (text.Contains(term, StringComparison.OrdinalIgnoreCase))
                hints.Add(hint);
        }
        return hints.Count > 0 ? $"{text} ({string.Join(", ", hints)})" : text;
    }

    private static string StripJsonFence(string text)
    {
        var trimmed = text.Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal))
            return trimmed;

        var firstNewline = trimmed.IndexOf('\n');
        var lastFence = trimmed.LastIndexOf("```", StringComparison.Ordinal);
        if (firstNewline >= 0 && lastFence > firstNewline)
            return trimmed.Substring(firstNewline + 1, lastFence - firstNewline - 1).Trim();

        return trimmed;
    }
}

using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace GameUIStudio.Host.Services.Workbench;

public sealed partial class GenerationRunner
{
    private static readonly (string Term, string Hint)[] PromptKeywordHints =
    {
        ("角色设计", "character design"), ("角色立绘", "full-body character illustration"), ("立绘", "full-body character illustration"),
        ("角色", "character"), ("人物", "character"), ("主角", "main character"), ("NPC", "NPC"),
        ("小鸡", "chick"), ("小鸭", "duckling"), ("猫", "cat"), ("狗", "dog"), ("龙", "dragon"),
        ("斑马", "zebra, black-and-white striped animal"), ("长颈鹿", "giraffe"), ("大象", "elephant"),
        ("狮子", "lion"), ("老虎", "tiger"), ("熊猫", "panda"), ("兔子", "rabbit"), ("恐龙", "dinosaur"),
        ("独角兽", "unicorn"), ("凤凰", "phoenix"), ("鲨鱼", "shark"), ("鲸鱼", "whale"),
        ("机器人", "robot"), ("机甲", "mecha"), ("战斗机", "fighter jet"), ("飞机", "aircraft"),
        ("战士", "warrior"), ("骑士", "knight"), ("法师", "mage"), ("弓箭手", "archer"), ("忍者", "ninja"), ("海盗", "pirate"),
        ("篮球", "basketball"), ("足球", "soccer ball"), ("剑", "sword"), ("盾牌", "shield"),
        ("俯视图", "top-down view"), ("俯视", "top-down view"), ("正面", "front view"), ("侧面", "side view"), ("背面", "back view"),
        ("四分之三视角", "three-quarter view"), ("全身", "full body"), ("半身", "half-body"),
        ("中分发型", "center-parted hairstyle"), ("中分", "center-parted hairstyle"), ("白发", "white hair"), ("长发", "long hair"), ("短发", "short hair"), ("双马尾", "twin tails"),
        ("背带裤", "overalls"), ("盔甲", "armor"), ("披风", "cape"), ("帽子", "hat"),
        ("卡通", "cartoon"), ("像素", "pixel art"), ("手绘", "hand-drawn"), ("厚涂", "painterly"), ("扁平", "flat illustration"),
        ("赛博朋克", "cyberpunk"), ("奇幻", "fantasy"), ("国风", "Chinese fantasy"), ("科幻", "sci-fi"),
        ("中性背景", "neutral background"), ("透明背景", "transparent background"), ("纯色背景", "solid-color background"),
        ("不要UI", "no UI"), ("不要界面", "no interface"), ("不要文字", "no text"),
    };

    public sealed record ComfyCommandResult(string? PromptFinal, int? Seed);

    public static string ResolvePromptIntent(string generationMode) => (generationMode ?? "").Trim().ToLowerInvariant() switch
    {
        "page" or "moss" or "moss-layout" => "page",
        "component" => "component",
        "panel" => "panel",
        "reference" => "reference",
        "layout" => "layout",
        _ => "none",
    };

    public static List<string> BuildGenerationArguments(
        GenerationRequest request,
        IEnumerable<string> inputPaths,
        string outputPath,
        string host,
        IReadOnlyCollection<string>? readyBackends = null)
    {
        var paths = inputPaths.ToList();
        var generationMode = (request.Mode ?? "page").Trim().ToLowerInvariant();
        var model = (request.Model ?? "auto").Trim().ToLowerInvariant();
        var hasReferences = paths.Count > 0;
        var mode = ResolveWorkflowMode(generationMode, model, hasReferences, request.AllowText, readyBackends);
        var intent = ResolvePromptIntent(generationMode);
        var prompt = BuildModePrompt(generationMode, request.Prompt, hasReferences);
        var negative = BuildModeNegativePrompt(generationMode, request.NegativePrompt, request.Prompt, hasReferences, request.AllowText);
        var isEditWorkflow = mode is "qwen21-edit" or "moss-edit";
        var allowTextOnWorkflow = request.AllowText && mode is "moss" or "moss-layout" or "moss-edit" && intent is not "component" and not "panel";
        var args = new List<string>
        {
            mode,
            "--host", host,
            "--prompt", prompt,
            "--output", outputPath,
            "--aspect", string.IsNullOrWhiteSpace(request.Aspect) ? "16:9" : request.Aspect,
            "--megapixels", request.Megapixels.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
            "--seed", request.Seed.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--steps", request.Steps.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--timeout", "1200",
            "--force",
        };
        if (!string.IsNullOrWhiteSpace(negative))
        {
            args.Add("--negative");
            args.Add(negative);
        }
        foreach (var inputPath in paths)
        {
            if (!File.Exists(inputPath)) throw new FileNotFoundException("参考图不存在。", inputPath);
            args.Add("--image");
            args.Add(inputPath);
        }
        // 任务意图与模型后端彻底解耦：非 UI 模式对所有后端一律传 --raw-prompt；
        // UI 模式显式传 --intent，确保切换任意模型都不丢失组件/九宫格/页面约束。
        if (intent == "none")
        {
            if (!isEditWorkflow)
                args.Add("--raw-prompt");
        }
        else
        {
            args.Add("--intent");
            args.Add(intent);
        }
        if (allowTextOnWorkflow)
            args.Add("--allow-text");
        if (mode.StartsWith("qwen21", StringComparison.OrdinalIgnoreCase))
        {
            args.Add("--cache-device");
            args.Add("cpu");
            args.Add("--cache-dtype");
            args.Add("int8");
        }
        return args;
    }

    public static string ResolveWorkflowMode(
        string generationMode,
        string model,
        bool hasReferences = false,
        bool allowText = false,
        IReadOnlyCollection<string>? readyBackends = null)
    {
        var mode = string.IsNullOrWhiteSpace(generationMode) ? "page" : generationMode.Trim().ToLowerInvariant();
        var selected = string.IsNullOrWhiteSpace(model) ? "auto" : model.Trim().ToLowerInvariant();
        var probeKnown = readyBackends is not null && readyBackends.Count > 0;
        var mossReady = !probeKnown || readyBackends!.Contains("moss", StringComparer.OrdinalIgnoreCase);
        var qwenReady = !probeKnown || readyBackends!.Contains("qwen21", StringComparer.OrdinalIgnoreCase);

        if (selected == "moss")
        {
            if (hasReferences || mode is "reference" or "layout" or "qwen21-edit" or "moss-edit")
                return "moss-edit";
            return mode == "moss-layout" ? "moss-layout" : "moss";
        }
        if (selected == "qwen21")
        {
            if (hasReferences || mode is "reference" or "layout" or "qwen21-edit" or "moss-edit")
                return "qwen21-edit";
            return "qwen21";
        }

        // auto 路由：有参考图或参考类模式默认 Qwen 2.1 Edit（开文字或显式 moss-edit 且 MOSS 就绪则走 moss-edit）；
        // 无参考图时 UI 语义模式（page/component/panel/moss）默认 MOSS，非 UI 模式（qwen21/character）默认 Qwen 2.1，
        // 若首选后端缺失则自动降级到另一可用后端。
        if (hasReferences || mode is "reference" or "layout" or "qwen21-edit" or "moss-edit")
        {
            if (mode == "moss-edit" || (allowText && mossReady) || (!qwenReady && mossReady))
                return "moss-edit";
            return "qwen21-edit";
        }

        if (mode is "page" or "component" or "panel" or "moss" or "moss-layout")
        {
            if (mossReady) return mode == "moss-layout" ? "moss-layout" : "moss";
            if (qwenReady) return "qwen21";
            return mode == "moss-layout" ? "moss-layout" : "moss";
        }

        if (qwenReady) return "qwen21";
        if (mossReady) return "moss";
        return "qwen21";
    }

    public static string BuildModePrompt(string mode, string prompt, bool hasReferences)
    {
        var normalizedMode = (mode ?? "").Trim().ToLowerInvariant();
        var text = AppendEnglishPromptHints((prompt ?? "").Trim());
        if (normalizedMode == "character")
        {
            var referenceRule = hasReferences
                ? "Use the provided character image(s) for identity cues only. This is a reference-guided redesign, not a simple redraw. The requested concept must be clearly visible in the character body, silhouette, outfit and equipment, not merely in the background. Follow the requested camera angle, framing and pose. Preserve only the specific traits explicitly named by the user; redesign everything else boldly. "
                : "Create an original character from the description below. ";
            return "Single-character design illustration, full-body character sheet, centered composition, clear silhouette, professional 2D game character concept art. " +
                "This is character design, not a game UI: no interface, no HUD, no menu, no buttons, no panels, no game screen, no card frame, no text, no logo, no watermark. " +
                referenceRule +
                "User request: " + text + ". Keep the complete character inside the frame with a clean neutral background.";
        }
        if (hasReferences && normalizedMode is not "reference" and not "layout")
        {
            return "Use the provided reference image(s) for identity and explicitly named features only. This is a bold reference-guided redesign, not a redraw. Follow the requested camera angle, framing, pose and design transformation instead of copying the reference composition. " +
                "Reimagine the subject according to this requested concept: " + text + ". The requested concept must be clearly visible in the body, silhouette, outfit and equipment, not merely in the background. " +
                "Preserve only the traits the user explicitly asks to keep; redesign everything else boldly. Do not keep the identical pose or unchanged outfit. " +
                "Do not replace the reference with an unrelated UI screen or scene.";
        }
        return text;
    }

    private static bool IsNegatedPromptTerm(string prompt, int termIndex)
    {
        var start = Math.Max(0, termIndex - 12);
        var prefix = prompt[start..termIndex];
        return System.Text.RegularExpressions.Regex.IsMatch(
            prefix,
            @"(?:无|没有|不含|不要|禁止|避免|去除|移除|不出现|不能出现|不得出现|无需|不需要)[^。！？!?；;，,\n]{0,8}$");
    }

    private static bool ContainsAffirmedTerm(string prompt, string term)
    {
        var start = 0;
        while (start < prompt.Length)
        {
            var index = prompt.IndexOf(term, start, StringComparison.OrdinalIgnoreCase);
            if (index < 0) return false;
            if (!IsNegatedPromptTerm(prompt, index)) return true;
            start = index + term.Length;
        }
        return false;
    }

    public static string AppendEnglishPromptHints(string prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt)) return "";
        var hints = new List<string>();
        foreach (var (term, hint) in PromptKeywordHints)
        {
            if (ContainsAffirmedTerm(prompt, term) && !hints.Contains(hint, StringComparer.OrdinalIgnoreCase))
                hints.Add(hint);
        }
        return hints.Count == 0 ? prompt : prompt + " English visual keywords: " + string.Join(", ", hints);
    }

    public static string BuildModeNegativePrompt(
        string mode,
        string? requestedNegative,
        string? prompt = null,
        bool hasReferences = false,
        bool allowText = false)
    {
        var normalizedMode = (mode ?? "").Trim().ToLowerInvariant();
        var parts = new List<string>();
        if (normalizedMode == "character")
            parts.Add("game UI, interface, HUD, menu, button, panel, card frame, screen layout, empty UI box, blank tooltip frame, text, letters, logo, watermark, cropped character, multiple characters");
        if (normalizedMode is "page" or "reference" or "layout" && !allowText)
            parts.Add("empty tooltip box, blank placeholder frame, hollow empty label plate, gibberish text, pseudo-writing, watermark");
        if (hasReferences && RequestsTransformation(prompt))
            parts.Add("unchanged reference, exact copy, identical pose, identical outfit, ignored transformation request");
        if (!string.IsNullOrWhiteSpace(requestedNegative)) parts.Add(requestedNegative.Trim());
        return string.Join(", ", parts);
    }

    public static bool RequestsTransformation(string? prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt)) return false;
        return System.Text.RegularExpressions.Regex.IsMatch(
            prompt,
            @"(改成|修改为|变成|转换为|换成|改造|重设计|redesign|transform|convert|change .* into)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    private static List<string> BuildCutoutArguments(string inputPath, string outputPath, string host) => new()
    {
        "cutout",
        "--host", host,
        "--image", inputPath,
        "--output", outputPath,
        "--timeout", "1200",
        "--force",
    };

    public static List<string> BuildMossLayoutArguments(
        UiKitBlueprint blueprint,
        UiKitPlan plan,
        string layoutJsonPath,
        string outputPath,
        string host,
        int seed,
        int steps)
    {
        var args = new List<string>
        {
            "moss-layout",
            "--host", host,
            "--prompt", plan.GlobalPrompt,
            "--layout-file", layoutJsonPath,
            "--output", outputPath,
            "--width", blueprint.Width.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--height", blueprint.Height.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--seed", seed.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--steps", Math.Clamp(steps, 10, 60).ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--timeout", "1200",
            "--force",
        };
        if (!string.IsNullOrWhiteSpace(plan.NegativePrompt))
        {
            args.Add("--negative");
            args.Add(plan.NegativePrompt);
        }
        return args;
    }

    public static List<string> BuildUiKitReferenceQwenEditArguments(
        UiKitBlueprint blueprint,
        UiKitPlan plan,
        string referencePath,
        string outputPath,
        string host,
        int seed,
        int steps)
    {
        var slotSummary = string.Join("; ", blueprint.Slots.Select(slot =>
            $"{slot.Label}: {plan.SlotDescriptions.GetValueOrDefault(slot.SlotId, slot.RoleHint)}"));
        var prompt =
            $"Use the provided reference UI image strictly for palette, surface materials, border craftsmanship, and rendering style. " +
            $"{plan.GlobalPrompt} Generate a complete separated component kit sheet arranged neatly in non-overlapping regions: {slotSummary}";
        var args = new List<string>
        {
            "qwen21-edit",
            "--host", host,
            "--image", referencePath,
            "--prompt", prompt,
            "--output", outputPath,
            "--megapixels", "1.5",
            "--seed", seed.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--steps", Math.Clamp(steps, 10, 60).ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--cache-device", "cpu",
            "--cache-dtype", "int8",
            "--timeout", "1200",
            "--force",
        };
        if (!string.IsNullOrWhiteSpace(plan.NegativePrompt))
        {
            args.Add("--negative");
            args.Add(plan.NegativePrompt);
        }
        return args;
    }

    public static List<string> BuildSingleSlotGenerationArguments(
        string slotPrompt,
        string negativePrompt,
        string aspect,
        string outputPath,
        string host,
        int seed,
        bool useQwen)
    {
        var args = new List<string>
        {
            useQwen ? "qwen21" : "moss",
            "--host", host,
            "--prompt", slotPrompt,
            "--output", outputPath,
            "--aspect", string.IsNullOrWhiteSpace(aspect) ? "1:1" : aspect,
            "--megapixels", "1.0",
            "--seed", seed.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--steps", "25",
            "--timeout", "1200",
            "--force",
        };
        if (useQwen)
        {
            args.Add("--raw-prompt");
            args.Add("--cache-device");
            args.Add("cpu");
            args.Add("--cache-dtype");
            args.Add("int8");
        }
        else
        {
            args.Add("--intent");
            args.Add("none");
        }
        if (!string.IsNullOrWhiteSpace(negativePrompt))
        {
            args.Add("--negative");
            args.Add(negativePrompt);
        }
        return args;
    }

    public static List<string> BuildSingleSlotRefineArguments(
        string preparedInputPath,
        string refinePrompt,
        string negativePrompt,
        string outputPath,
        string host,
        bool useMossEdit)
    {
        var args = new List<string>
        {
            useMossEdit ? "moss-edit" : "qwen21-edit",
            "--host", host,
            "--image", preparedInputPath,
            "--prompt", refinePrompt,
            "--output", outputPath,
            "--megapixels", "1.0",
            "--steps", useMossEdit ? "30" : "25",
            "--seed", "42",
            "--timeout", "1200",
            "--force",
        };
        if (!useMossEdit)
        {
            args.Add("--cache-device");
            args.Add("cpu");
            args.Add("--cache-dtype");
            args.Add("int8");
        }
        if (!string.IsNullOrWhiteSpace(negativePrompt))
        {
            args.Add("--negative");
            args.Add(negativePrompt);
        }
        return args;
    }

    public static List<string> BuildUiKitFallbackQwenArguments(
        UiKitBlueprint blueprint,
        UiKitPlan plan,
        string outputPath,
        string host,
        int seed,
        int steps)
    {
        var megapixels = Math.Clamp((blueprint.Width * blueprint.Height) / 1_000_000.0, 1.0, 2.0);
        var slotSummary = string.Join("; ", blueprint.Slots.Select(slot =>
            $"{slot.Label}: {plan.SlotDescriptions.GetValueOrDefault(slot.SlotId, slot.RoleHint)}"));
        var prompt = $"{plan.GlobalPrompt} Arranged neatly in separated non-overlapping grid regions: {slotSummary}";
        var args = new List<string>
        {
            "qwen21",
            "--host", host,
            "--prompt", prompt,
            "--output", outputPath,
            "--aspect", blueprint.Aspect,
            "--megapixels", megapixels.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
            "--seed", seed.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--steps", Math.Clamp(steps, 10, 60).ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--raw-prompt",
            "--cache-device", "cpu",
            "--cache-dtype", "int8",
            "--timeout", "1200",
            "--force",
        };
        if (!string.IsNullOrWhiteSpace(plan.NegativePrompt))
        {
            args.Add("--negative");
            args.Add(plan.NegativePrompt);
        }
        return args;
    }

    private static List<string> BuildInpaintArguments(string inputPath, string maskPath, string prompt, string negative, string outputPath, string host, double cfg = 1.0) => new()
    {
        "qwen21-inpaint",
        "--host", host,
        "--image", inputPath,
        "--mask", maskPath,
        "--prompt", prompt,
        "--negative", negative,
        "--output", outputPath,
        "--steps", "30",
        "--seed", "7",
        "--cfg", cfg.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
        "--cache-device", "cpu",
        "--cache-dtype", "int8",
        "--timeout", "1200",
        "--force",
    };

    /// <summary>
    /// 扩图提示词：原来的 "white masked border area" 会被图像条件模型按字面理解成
    /// 「把边框涂白」（真机复现：左右扩展带 83% 纯白像素），改为描述场景延伸意图。
    /// </summary>
    public static string BuildOutpaintPrompt(string userPrompt, string styleHint)
    {
        var text = (userPrompt ?? "").Trim();
        return "Outpainting task: fill the masked border region around the original image with a natural continuation of the scene. " +
            "Keep the original central image exactly unchanged. " +
            "Continue the existing scene outward with coherent perspective, architecture, lighting, shadows, reflections, texture and art style, as if the camera captured a wider view of the same moment. " +
            "Requested direction: " + text + ". " + styleHint + " " +
            "The masked border must become a seamless part of the scene, never plain, white, black or letterboxed. " +
            "Do not add borders, frames, panels, text, logos, UI or unrelated objects.";
    }

    /// <summary>
    /// 局部重绘「替换」意图的提示词：用户指令前置、要求选区明显变化，
    /// 压缩「保持原样」类描述。原模板把指令埋在长段落里且 CFG=1.0，
    /// 模型会复读原图（真机实验：cfg1.0 差异 2.8/255，cfg2.5 出完整主体）。
    /// </summary>
    public static string BuildInpaintReplacementPrompt(string userPrompt)
    {
        var text = AppendEnglishPromptHints((userPrompt ?? "").Trim());
        return "Inpainting task: replace the content of the masked area with the requested subject. " +
            "The masked area must clearly change: the requested subject must be prominent, complete and unmistakable. " +
            "User request: " + text + ". " +
            "Blend the new subject into the scene: match the original artwork medium, linework, lighting direction, shadows and grain. " +
            "Keep pixels outside the mask exactly unchanged. " +
            "Do not restyle or brighten the whole image. Do not add text, watermark, logo, border, frame, panel, UI or unrelated objects.";
    }

    private static List<string> BuildEditArguments(string inputPath, string prompt, string outputPath, string host) => new()
    {
        "qwen21-edit",
        "--host", host,
        "--image", inputPath,
        "--prompt", prompt,
        "--output", outputPath,
        "--megapixels", "1.0",
        "--steps", "25",
        "--seed", "42",
        "--cache-device", "cpu",
        "--cache-dtype", "int8",
        "--timeout", "1200",
        "--force",
    };

    /// <summary>组件拆解：把截图中裁出的区域重绘为干净、无文字、纯洋红底的独立 UI 组件。</summary>
    public static string BuildComponentPrompt(string kind)
    {
        var subject = kind switch
        {
            "button" => "game UI button",
            "panel" => "game UI panel frame",
            "card" => "game UI item card",
            "icon" => "game UI icon",
            "badge" => "game UI badge emblem",
            "progress" => "game UI progress bar",
            "popup" => "game UI popup dialog frame",
            "control" => "game UI control (slider, checkbox or toggle)",
            "currency" => "game currency icon",
            "character" => "game character portrait avatar",
            "decoration" => "game UI decoration ornament",
            "background" => "game UI background plate",
            _ => "game UI component",
        };
        return "Use the provided reference image as the component to trace. Redraw this " + subject + " as a single complete isolated game UI component, centered with a small even margin. " +
            "Keep its original shape, proportions, materials, colors, gradients, borders, bevels and lighting exactly consistent with the reference. " +
            "Fill the entire background with pure magenta color (hex FF00FF), nothing else. " +
            "Remove any text, letters and numbers from the component; keep decorative glyphs and emblems that are part of the component design itself. " +
            "Clean crisp edges, polished 2D game asset quality, no scene, no screenshot artifacts, no watermark, no extra components.";
    }

    private static List<string> BuildComponentEditArguments(string inputPath, string prompt, string negative, string outputPath, string host) => new()
    {
        "qwen21-edit",
        "--host", host,
        "--image", inputPath,
        "--prompt", prompt,
        "--negative", negative,
        "--output", outputPath,
        "--megapixels", "1.0",
        "--steps", "25",
        "--seed", "42",
        "--cache-device", "cpu",
        "--cache-dtype", "int8",
        "--timeout", "1200",
        "--force",
    };

    private async Task<ComfyCommandResult> RunComfyCommandAsync(
        string jobId,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken,
        Action<double> reportProgress)
    {
        var config = _configProvider();
        var python = ResolvePython(config);
        var script = ResolveComfyScript();
        var logPath = _store.GetJobLogPath(jobId);
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);

        var startInfo = new ProcessStartInfo
        {
            FileName = python,
            WorkingDirectory = _store.RootDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        startInfo.Environment["PYTHONUTF8"] = "1";
        startInfo.Environment["PYTHONIOENCODING"] = "utf-8";
        startInfo.ArgumentList.Add(script);
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = startInfo };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        var logLock = new object();
        await using var logStream = new FileStream(logPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
        await using var logWriter = new StreamWriter(logStream, new UTF8Encoding(false)) { AutoFlush = true };
        await logWriter.WriteLineAsync($"$ {python} {script} {string.Join(' ', arguments.Select(QuoteForDisplay))}");
        await logWriter.WriteLineAsync($"cwd: {_store.RootDirectory}");
        await logWriter.WriteLineAsync();

        if (!process.Start()) throw new InvalidOperationException("无法启动 ComfyUI 生成进程。");
        var startedAt = DateTime.UtcNow;
        var stdoutTask = ReadProcessStreamAsync(process.StandardOutput, stdout, logWriter, logLock, "OUT");
        var stderrTask = ReadProcessStreamAsync(process.StandardError, stderr, logWriter, logLock, "ERR");
        using var registration = cancellationToken.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
        });

        try
        {
            while (!process.HasExited)
            {
                if (cancellationToken.IsCancellationRequested)
                    throw new OperationCanceledException(cancellationToken);
                var elapsed = (DateTime.UtcNow - startedAt).TotalSeconds;
                var simulated = Math.Min(89, 6 + elapsed / 150.0 * 80);
                reportProgress(simulated);
                await Task.Delay(900, CancellationToken.None).ConfigureAwait(false);
            }
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested) throw new OperationCanceledException(cancellationToken);
            reportProgress(93);

            string? promptFinal = null;
            int? actualSeed = null;
            var output = stdout.ToString().Trim();
            if (output.StartsWith('{'))
            {
                try
                {
                    using var document = JsonDocument.Parse(output);
                    if (document.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.False)
                    {
                        var error = document.RootElement.TryGetProperty("error", out var errorElement)
                            ? errorElement.GetString()
                            : "ComfyUI 生成失败。";
                        throw new InvalidOperationException(error);
                    }
                    if (document.RootElement.TryGetProperty("prompt_final", out var promptEl) && promptEl.ValueKind == JsonValueKind.String)
                        promptFinal = promptEl.GetString();
                    if (document.RootElement.TryGetProperty("seed", out var seedEl) && seedEl.ValueKind == JsonValueKind.Number && seedEl.TryGetInt32(out var parsedSeed))
                        actualSeed = parsedSeed;
                }
                catch (JsonException)
                {
                    // The output file check remains authoritative if the CLI prints extra logs.
                }
            }

            if (process.ExitCode != 0)
            {
                var detail = stderr.Length > 0 ? stderr.ToString().Trim() : stdout.ToString().Trim();
                if (detail.Length > 1600) detail = detail[^1600..];
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(detail)
                    ? $"生成进程退出，代码 {process.ExitCode}。"
                    : detail);
            }
            return new ComfyCommandResult(promptFinal, actualSeed);
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
            }
            try { await Task.WhenAny(Task.WhenAll(stdoutTask, stderrTask), Task.Delay(1500)).ConfigureAwait(false); } catch { }
        }
    }

    private async Task<HealthResponse> QueryComfyStatusAsync(CancellationToken cancellationToken)
    {
        var config = _configProvider();
        var host = $"http://127.0.0.1:{config.ComfyUiPort}";
        var result = new HealthResponse
        {
            ComfyUrl = host,
            ReadyBackends = new List<string>(),
            Message = "ComfyUI 未连接。",
        };
        try
        {
            var python = ResolvePython(config);
            var script = ResolveComfyScript();
            var startInfo = new ProcessStartInfo
            {
                FileName = python,
                WorkingDirectory = _store.RootDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            startInfo.Environment["PYTHONUTF8"] = "1";
            startInfo.Environment["PYTHONIOENCODING"] = "utf-8";
            foreach (var argument in new[] { script, "status", "--host", host, "--backend", "auto" }) startInfo.ArgumentList.Add(argument);

            using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("无法启动 ComfyUI 状态检查。");
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return result;
            }
            var stdout = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);
            var json = stdout.Trim();
            if (!json.StartsWith('{')) return result;
            var status = JsonSerializer.Deserialize<ComfyStatusDocument>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (status is null) return result;
            result.Ok = status.Ok;
            result.ComfyVersion = status.ComfyUiVersion;
            result.BirefnetReady = status.BirefnetReady;
            result.ReadyBackends = status.ReadyBackends ?? new List<string>();
            result.QueueRunning = status.Queue?.Running?.Count ?? 0;
            result.QueuePending = status.Queue?.Pending?.Count ?? 0;
            if (status.Gpu is not null)
                result.Gpu = $"{CleanGpuName(status.Gpu.Name)} · {status.Gpu.VramTotalGb:0.#}GB 显存 · {status.Gpu.VramFreeGb:0.#}GB 可用";
            result.Message = status.Ok
                ? $"Qwen 2.1 / MOSS-Image 后端就绪，BiRefNet {(status.BirefnetReady ? "可用" : "未就绪")}。"
                : (string.IsNullOrWhiteSpace(status.Error) ? "ComfyUI 未就绪。" : status.Error);
            return result;
        }
        catch (Exception error)
        {
            try { File.AppendAllText(Path.Combine(_store.RootDirectory, "runner-errors.log"), $"[{DateTime.Now:O}] Health check failed: {error}\n"); } catch { }
            result.Message = error.Message;
            return result;
        }
    }

    private string ResolvePython(HostConfig config)
    {
        try
        {
            return ComfyUiService.Locate(config).PythonExecutable;
        }
        catch
        {
            return "python";
        }
    }

    private static string ResolveComfyScript()
    {
        var candidates = new[]
        {
            Path.Combine(AppPaths.ToolsDirectory, "comfyui_ui.py"),
            Path.Combine(Directory.GetCurrentDirectory(), "integrations", "comfyui", "comfyui_ui.py"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "integrations", "comfyui", "comfyui_ui.py")),
        };
        return candidates.FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException("找不到 comfyui_ui.py。请重新安装或构建 Game UI Studio。");
    }

    private static async Task ReadProcessStreamAsync(
        StreamReader reader,
        StringBuilder sink,
        StreamWriter log,
        object logLock,
        string prefix)
    {
        while (true)
        {
            var line = await reader.ReadLineAsync().ConfigureAwait(false);
            if (line is null) break;
            sink.AppendLine(line);
            lock (logLock)
            {
                log.WriteLine($"[{prefix}] {line}");
            }
        }
    }

    private static string QuoteForDisplay(string value) =>
        value.Contains(' ') || value.Contains('"') ? $"\"{value.Replace("\"", "\\\"")}\"" : value;

    private static string CleanGpuName(string? name) =>
        (name ?? "GPU").Replace("cuda:0 ", "", StringComparison.OrdinalIgnoreCase)
            .Replace(" : cudaMallocAsync", "", StringComparison.OrdinalIgnoreCase)
            .Trim();
}
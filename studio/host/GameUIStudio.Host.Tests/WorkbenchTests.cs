using System.Drawing;
using System.Drawing.Imaging;
using GameUIStudio.Host;
using GameUIStudio.Host.Services;
using GameUIStudio.Host.Services.Workbench;
using Xunit;

namespace GameUIStudio.Host.Tests;

public sealed class WorkbenchStoreTests
{
    [Fact]
    public void PersistsProjectsAssetsAndJobs()
    {
        using var temp = new TempDirectory();
        var store = new WorkbenchStore(temp.Path);
        store.Initialize();
        var project = store.ListProjects().Single();
        var file = Path.Combine(temp.Path, "asset.png");
        File.WriteAllBytes(file, new byte[] { 1, 2, 3 });
        var asset = store.AddAsset(new StudioAssetRecord
        {
            Id = WorkbenchStore.NewId("ast"),
            ProjectId = project.Id,
            Name = "test",
            Kind = "generation",
            FileName = "asset.png",
            FilePath = file,
            FileSize = 3,
            CreatedAt = WorkbenchStore.Now(),
        });
        var job = new StudioJob
        {
            Id = WorkbenchStore.NewId("job"),
            ProjectId = project.Id,
            Tool = "generate",
            Status = "queued",
            Label = "test job",
            CreatedAt = WorkbenchStore.Now(),
        };
        store.UpsertJob(job);

        var reloaded = new WorkbenchStore(temp.Path);
        reloaded.Initialize();
        Assert.Single(reloaded.ListProjects());
        Assert.Single(reloaded.ListAssets(project.Id));
        Assert.Single(reloaded.ListJobs(project.Id));
        Assert.Equal(asset.Id, reloaded.GetAsset(asset.Id)?.Id);
    }

    [Fact]
    public async Task AssetAndJobActivityMoveProjectToTop()
    {
        using var temp = new TempDirectory();
        var store = new WorkbenchStore(temp.Path);
        store.Initialize();
        var first = store.ListProjects().Single();

        await Task.Delay(20);
        var second = store.CreateProject("second");
        Assert.Equal(second.Id, store.ListProjects()[0].Id);

        await Task.Delay(20);
        var file = Path.Combine(temp.Path, "activity.png");
        File.WriteAllBytes(file, new byte[] { 1 });
        store.AddAsset(new StudioAssetRecord
        {
            Id = WorkbenchStore.NewId("ast"),
            ProjectId = first.Id,
            Name = "activity",
            FileName = "activity.png",
            FilePath = file,
            FileSize = 1,
            CreatedAt = WorkbenchStore.Now(),
        });
        Assert.Equal(first.Id, store.ListProjects()[0].Id);

        await Task.Delay(20);
        store.UpsertJob(new StudioJob
        {
            Id = WorkbenchStore.NewId("job"),
            ProjectId = second.Id,
            Tool = "generate",
            Status = "queued",
            Label = "activity",
            CreatedAt = WorkbenchStore.Now(),
        });
        Assert.Equal(second.Id, store.ListProjects()[0].Id);
    }

    [Fact]
    public void DeleteAssetMarksTrashedAndPurgeRemovesFile()
    {
        using var temp = new TempDirectory();
        var store = new WorkbenchStore(temp.Path);
        store.Initialize();
        var project = store.ListProjects().Single();
        var file = Path.Combine(temp.Path, "asset.png");
        File.WriteAllBytes(file, new byte[] { 1 });
        var asset = store.AddAsset(new StudioAssetRecord
        {
            Id = WorkbenchStore.NewId("ast"),
            ProjectId = project.Id,
            Name = "delete-me",
            FileName = "asset.png",
            FilePath = file,
            FileSize = 1,
            CreatedAt = WorkbenchStore.Now(),
        });

        // 删除是软删除：进入回收站，文件与元数据保留，仅标记 DeletedAt。
        Assert.True(store.DeleteAsset(asset.Id));
        Assert.True(File.Exists(file));
        Assert.NotNull(store.GetAsset(asset.Id)?.DeletedAt);

        // 彻底删除才移除文件与元数据。
        Assert.True(store.PurgeAsset(asset.Id));
        Assert.False(File.Exists(file));
        Assert.Null(store.GetAsset(asset.Id));
    }

    [Fact]
    public void RecoversRunningJobsAfterRestart()
    {
        using var temp = new TempDirectory();
        var store = new WorkbenchStore(temp.Path);
        store.Initialize();
        var project = store.ListProjects().Single();
        store.UpsertJob(new StudioJob
        {
            Id = WorkbenchStore.NewId("job"),
            ProjectId = project.Id,
            Tool = "generate",
            Status = "running",
            Label = "interrupted",
            CreatedAt = WorkbenchStore.Now(),
        });

        store.RecoverInterruptedJobs();

        var job = store.ListJobs(project.Id).Single();
        Assert.Equal("failed", job.Status);
        Assert.Contains("中断", job.Error);
    }
}

public sealed class WorkbenchImageToolTests
{
    [Fact]
    public async Task CropCreatesRequestedDimensions()
    {
        using var temp = new TempDirectory();
        var source = Path.Combine(temp.Path, "source.png");
        var output = Path.Combine(temp.Path, "crop.png");
        using (var bitmap = new System.Drawing.Bitmap(200, 100))
        {
            using var graphics = System.Drawing.Graphics.FromImage(bitmap);
            graphics.Clear(System.Drawing.Color.White);
            bitmap.Save(source, System.Drawing.Imaging.ImageFormat.Png);
        }

        await WorkbenchImageTools.CropAsync(source, output, new RegionRect { X = 0.1, Y = 0.2, Width = 0.5, Height = 0.4 }, CancellationToken.None);

        var size = WorkbenchImageTools.GetDimensions(output);
        Assert.Equal(100, size.Width);
        Assert.Equal(40, size.Height);
    }

    [Fact]
    public async Task InpaintMaskMatchesSourceAndMarksOnlySelection()
    {
        using var temp = new TempDirectory();
        var source = Path.Combine(temp.Path, "source.png");
        var maskPath = Path.Combine(temp.Path, "mask.png");
        using (var bitmap = new System.Drawing.Bitmap(200, 100))
        {
            using var graphics = System.Drawing.Graphics.FromImage(bitmap);
            graphics.Clear(System.Drawing.Color.Black);
            bitmap.Save(source, System.Drawing.Imaging.ImageFormat.Png);
        }

        await WorkbenchImageTools.CreateInpaintMaskAsync(
            source,
            maskPath,
            new RegionRect { X = 0.25, Y = 0.2, Width = 0.4, Height = 0.5 },
            blurRadius: 0,
            CancellationToken.None);

        using var mask = new System.Drawing.Bitmap(maskPath);
        Assert.Equal(200, mask.Width);
        Assert.Equal(100, mask.Height);
        Assert.Equal(255, mask.GetPixel(100, 50).R);
        Assert.Equal(0, mask.GetPixel(2, 2).R);
    }

    [Fact]
    public void StyleHintIncludesSourcePaletteAndAccentHues()
    {
        using var temp = new TempDirectory();
        var source = Path.Combine(temp.Path, "style.png");
        using (var bitmap = new System.Drawing.Bitmap(64, 64))
        using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
        using (var teal = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(0, 96, 64)))
        using (var magenta = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(96, 0, 96)))
        {
            graphics.Clear(System.Drawing.Color.FromArgb(8, 8, 10));
            graphics.FillRectangle(teal, 0, 0, 32, 64);
            graphics.FillRectangle(magenta, 32, 0, 32, 64);
            bitmap.Save(source, System.Drawing.Imaging.ImageFormat.Png);
        }

        var hint = WorkbenchImageTools.DescribeInpaintStyle(source).ToLowerInvariant();

        Assert.Contains("dominant colors #", hint);
        Assert.Contains("teal", hint);
        Assert.Contains("magenta", hint);
    }

    [Fact]
    public void CalculatesCenteredOutpaintLayout()
    {
        var square = WorkbenchImageTools.CalculateOutpaintLayout(200, 100, "1:1");
        Assert.Equal(200, square.Width);
        Assert.Equal(200, square.Height);
        Assert.Equal(new System.Drawing.Rectangle(0, 50, 200, 100), square.SourceRect);

        var wide = WorkbenchImageTools.CalculateOutpaintLayout(200, 100, "16:9");
        Assert.Equal(200, wide.Width);
        Assert.Equal(112, wide.Height);
        Assert.Equal(new System.Drawing.Rectangle(0, 6, 200, 100), wide.SourceRect);
    }

    [Fact]
    public async Task CompositeWithMaskKeepsPixelsOutsideMask()
    {
        using var temp = new TempDirectory();
        var source = Path.Combine(temp.Path, "source.png");
        var generated = Path.Combine(temp.Path, "generated.png");
        var maskPath = Path.Combine(temp.Path, "mask.png");
        var output = Path.Combine(temp.Path, "output.png");
        using (var bitmap = new System.Drawing.Bitmap(100, 100))
        using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
        {
            graphics.Clear(System.Drawing.Color.Red);
            bitmap.Save(source, System.Drawing.Imaging.ImageFormat.Png);
        }
        using (var bitmap = new System.Drawing.Bitmap(100, 100))
        using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
        {
            graphics.Clear(System.Drawing.Color.Blue);
            bitmap.Save(generated, System.Drawing.Imaging.ImageFormat.Png);
        }
        using (var bitmap = new System.Drawing.Bitmap(100, 100))
        using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
        {
            graphics.Clear(System.Drawing.Color.Black);
            using var brush = new System.Drawing.SolidBrush(System.Drawing.Color.White);
            graphics.FillRectangle(brush, 40, 40, 20, 20);
            bitmap.Save(maskPath, System.Drawing.Imaging.ImageFormat.Png);
        }

        await WorkbenchImageTools.CompositeWithMaskAsync(source, generated, maskPath, output, CancellationToken.None);

        using var result = new System.Drawing.Bitmap(output);
        Assert.Equal(System.Drawing.Color.Red.ToArgb(), result.GetPixel(5, 5).ToArgb());
        Assert.Equal(System.Drawing.Color.Blue.ToArgb(), result.GetPixel(50, 50).ToArgb());
    }
}

public sealed class GenerationArgumentsTests
{
    [Fact]
    public void ResolvesDualEngineRoutingAndSingleBackendFallback()
    {
        Assert.Equal("moss", GenerationRunner.ResolveWorkflowMode("page", "auto"));
        Assert.Equal("moss", GenerationRunner.ResolveWorkflowMode("component", "auto"));
        Assert.Equal("moss", GenerationRunner.ResolveWorkflowMode("panel", "auto"));
        Assert.Equal("qwen21", GenerationRunner.ResolveWorkflowMode("qwen21", "auto"));
        Assert.Equal("qwen21", GenerationRunner.ResolveWorkflowMode("character", "auto"));
        Assert.Equal("qwen21-edit", GenerationRunner.ResolveWorkflowMode("reference", "auto"));
        Assert.Equal("qwen21-edit", GenerationRunner.ResolveWorkflowMode("layout", "auto"));

        Assert.Equal("qwen21", GenerationRunner.ResolveWorkflowMode("component", "qwen21"));
        Assert.Equal("qwen21-edit", GenerationRunner.ResolveWorkflowMode("layout", "qwen21"));
        Assert.Equal("moss-edit", GenerationRunner.ResolveWorkflowMode("reference", "auto", hasReferences: true, allowText: true, readyBackends: new[] { "moss", "qwen21" }));

        // 单后端环境自动降级
        Assert.Equal("qwen21", GenerationRunner.ResolveWorkflowMode("page", "auto", readyBackends: new[] { "qwen21" }));
        Assert.Equal("moss", GenerationRunner.ResolveWorkflowMode("character", "auto", readyBackends: new[] { "moss" }));
        Assert.Equal("moss-edit", GenerationRunner.ResolveWorkflowMode("reference", "auto", hasReferences: true, readyBackends: new[] { "moss" }));
    }

    [Fact]
    public void RoutesReferenceAwareModesToImageWorkflows()
    {
        Assert.Equal("qwen21-edit", GenerationRunner.ResolveWorkflowMode("qwen21", "auto", hasReferences: true));
        Assert.Equal("qwen21-edit", GenerationRunner.ResolveWorkflowMode("character", "qwen21", hasReferences: true));
        Assert.Equal("qwen21", GenerationRunner.ResolveWorkflowMode("character", "auto", hasReferences: false));
        Assert.Equal("moss-edit", GenerationRunner.ResolveWorkflowMode("character", "moss", hasReferences: true));
    }

    [Fact]
    public void MossModelRoutesGenericModesToInternalWorkflows()
    {
        Assert.Equal("moss", GenerationRunner.ResolveWorkflowMode("qwen21", "moss"));
        Assert.Equal("moss", GenerationRunner.ResolveWorkflowMode("page", "moss"));
        Assert.Equal("moss-edit", GenerationRunner.ResolveWorkflowMode("qwen21-edit", "moss", hasReferences: true));
        Assert.Equal("moss-edit", GenerationRunner.ResolveWorkflowMode("reference", "moss", hasReferences: true));
    }

    [Fact]
    public void IntentAndRawPromptDecoupleFromSelectedModel()
    {
        var nonUiQwenArgs = GenerationRunner.BuildGenerationArguments(
            new GenerationRequest { ProjectId = "prj", Mode = "qwen21", Model = "qwen21", Prompt = "浮空遗迹场景" },
            Array.Empty<string>(), "out.png", "http://127.0.0.1:8188");
        Assert.Contains("--raw-prompt", nonUiQwenArgs);
        Assert.DoesNotContain("--intent", nonUiQwenArgs);

        var nonUiCharArgs = GenerationRunner.BuildGenerationArguments(
            new GenerationRequest { ProjectId = "prj", Mode = "character", Model = "auto", Prompt = "游侠立绘" },
            Array.Empty<string>(), "out.png", "http://127.0.0.1:8188");
        Assert.Contains("--raw-prompt", nonUiCharArgs);

        var componentQwenArgs = GenerationRunner.BuildGenerationArguments(
            new GenerationRequest { ProjectId = "prj", Mode = "component", Model = "qwen21", Prompt = "木盾按钮" },
            Array.Empty<string>(), "out.png", "http://127.0.0.1:8188");
        Assert.Equal("qwen21", componentQwenArgs[0]);
        Assert.Contains("--intent", componentQwenArgs);
        Assert.Equal("component", componentQwenArgs[componentQwenArgs.IndexOf("--intent") + 1]);

        var pageAllowTextArgs = GenerationRunner.BuildGenerationArguments(
            new GenerationRequest { ProjectId = "prj", Mode = "page", Model = "auto", Prompt = "标题写着\"背包\"", AllowText = true },
            Array.Empty<string>(), "out.png", "http://127.0.0.1:8188");
        Assert.Equal("moss", pageAllowTextArgs[0]);
        Assert.Contains("--allow-text", pageAllowTextArgs);

        var pageNoTextArgs = GenerationRunner.BuildGenerationArguments(
            new GenerationRequest { ProjectId = "prj", Mode = "page", Model = "auto", Prompt = "奇幻主界面", AllowText = false },
            Array.Empty<string>(), "out.png", "http://127.0.0.1:8188");
        Assert.DoesNotContain("--allow-text", pageNoTextArgs);
        Assert.Contains("empty tooltip box", pageNoTextArgs[pageNoTextArgs.IndexOf("--negative") + 1]);
    }

    [Fact]
    public void CharacterPromptExplicitlyRejectsUiOutput()
    {
        var prompt = GenerationRunner.BuildModePrompt("character", "一只拿篮球的小鸡", hasReferences: false);
        var negative = GenerationRunner.BuildModeNegativePrompt("character", null);

        Assert.Contains("not a game UI", prompt);
        Assert.Contains("no interface", prompt);
        Assert.Contains("game UI", negative);
        Assert.Contains("HUD", negative);
    }

    [Fact]
    public void ChinesePromptGetsEnglishVisualKeywordHints()
    {
        var hint = GenerationRunner.AppendEnglishPromptHints("小鸡战斗机角色，俯视图，篮球，中分发型，背带裤，立绘");
        Assert.Contains("fighter jet", hint);
        Assert.Contains("top-down view", hint);
        Assert.Contains("basketball", hint);
        Assert.Contains("overalls", hint);
        Assert.Contains("full-body character illustration", hint);
    }

    [Fact]
    public void NegatedPromptTermsDoNotAddOppositeKeywordHints()
    {
        const string scenePrompt = "图中无人物、文字或人工痕迹";
        Assert.Equal(scenePrompt, GenerationRunner.AppendEnglishPromptHints(scenePrompt));
        Assert.DoesNotContain("zebra", GenerationRunner.AppendEnglishPromptHints("不要生成斑马"));
    }

    [Fact]
    public void MossTextModesPassRawPromptWithoutUiSuffix()
    {
        var textRequest = new GenerationRequest
        {
            Mode = "qwen21",
            Model = "moss",
            Prompt = "原始丛林瀑布",
            Aspect = "1:1",
            Megapixels = 1,
            Seed = 42,
            Steps = 25,
        };
        var textArgs = GenerationRunner.BuildGenerationArguments(
            textRequest, Array.Empty<string>(), "text.png", "http://127.0.0.1:8188");

        var pageRequest = new GenerationRequest
        {
            Mode = "page",
            Model = "moss",
            Prompt = "奇幻游戏主界面",
            Aspect = "16:9",
            Megapixels = 1,
            Seed = 42,
            Steps = 25,
        };
        var pageArgs = GenerationRunner.BuildGenerationArguments(
            pageRequest, Array.Empty<string>(), "page.png", "http://127.0.0.1:8188");

        Assert.Contains("--raw-prompt", textArgs);
        Assert.DoesNotContain("--raw-prompt", pageArgs);
    }

    [Fact]
    public void ReferenceTransformationPromptPrioritizesRequestedRedesign()
    {
        var prompt = GenerationRunner.BuildModePrompt("qwen21", "改成战斗机角色并换俯视角", hasReferences: true);
        var negative = GenerationRunner.BuildModeNegativePrompt("qwen21", null, "改成战斗机角色", hasReferences: true);

        Assert.Contains("instead of copying the reference composition", prompt);
        Assert.Contains("requested camera angle", prompt);
        Assert.True(GenerationRunner.RequestsTransformation("改成战斗机角色"));
        Assert.Contains("unchanged reference", negative);
    }

    [Fact]
    public async Task TextModeDoesNotInferReferenceRequirementFromPrompt()
    {
        using var temp = new TempDirectory();
        var store = new WorkbenchStore(temp.Path);
        store.Initialize();
        var project = store.ListProjects().Single();
        var runner = new GenerationRunner(store, () => new HostConfig());

        var jobs = await runner.EnqueueGenerationAsync(new GenerationRequest
        {
            ProjectId = project.Id,
            Mode = "qwen21",
            Model = "qwen21",
            Prompt = "将图中的角色改成战斗机角色",
            Aspect = "1:1",
            Megapixels = 1,
            Seed = 42,
            Steps = 25,
        });

        Assert.Single(jobs);
        Assert.Empty(jobs[0].Generation!.InputAssetIds);
    }

    [Fact]
    public void TextModeWithReferenceUsesReferenceEditAndGroundingPrompt()
    {
        using var temp = new TempDirectory();
        var reference = Path.Combine(temp.Path, "ref.png");
        File.WriteAllBytes(reference, new byte[] { 1 });
        var request = new GenerationRequest
        {
            ProjectId = "prj_test",
            Mode = "qwen21",
            Model = "qwen21",
            Prompt = "将图中的角色改成战斗机形象",
            Aspect = "16:9",
            Megapixels = 1,
            Seed = 42,
            Steps = 25,
        };

        var args = GenerationRunner.BuildGenerationArguments(request, new[] { reference }, Path.Combine(temp.Path, "out.png"), "http://127.0.0.1:8188");

        Assert.Equal("qwen21-edit", args[0]);
        var prompt = args[args.IndexOf("--prompt") + 1];
        Assert.Contains("identity and explicitly named features", prompt);
        Assert.Contains("Do not replace the reference", prompt);
    }

    [Fact]
    public void IncludesReferenceImagesAndQwenCacheOptions()
    {
        using var temp = new TempDirectory();
        var reference = Path.Combine(temp.Path, "ref.png");
        File.WriteAllBytes(reference, new byte[] { 1 });
        var output = Path.Combine(temp.Path, "out.png");
        var request = new GenerationRequest
        {
            ProjectId = "prj_test",
            Mode = "qwen21-edit",
            Prompt = "make it game ready",
            NegativePrompt = "blurry",
            Aspect = "1:1",
            Megapixels = 1,
            Seed = 42,
            Steps = 25,
            InputAssetIds = new List<string> { "ast_test" },
        };

        var args = GenerationRunner.BuildGenerationArguments(request, new[] { reference }, output, "http://127.0.0.1:8188");

        Assert.Equal("qwen21-edit", args[0]);
        Assert.Contains("--image", args);
        Assert.Contains(reference, args);
        Assert.Contains("--negative", args);
        Assert.Contains("--cache-device", args);
        Assert.Contains("cpu", args);
        Assert.Contains(output, args);
    }
}

public sealed class DecomposeToolTests
{
    private static (WorkbenchStore Store, GenerationRunner Runner, string ProjectId, string AssetId) CreateRunner()
    {
        var temp = new TempDirectory();
        var store = new WorkbenchStore(temp.Path);
        store.Initialize();
        var project = store.ListProjects().Single();
        var file = Path.Combine(temp.Path, "screenshot.png");
        File.WriteAllBytes(file, new byte[] { 1, 2, 3 });
        var asset = store.AddAsset(new StudioAssetRecord
        {
            Id = WorkbenchStore.NewId("ast"),
            ProjectId = project.Id,
            Name = "screenshot",
            Kind = "reference",
            FileName = "screenshot.png",
            FilePath = file,
            FileSize = 3,
            CreatedAt = WorkbenchStore.Now(),
        });
        var runner = new GenerationRunner(store, () => new HostConfig());
        return (store, runner, project.Id, asset.Id);
    }

    [Fact]
    public async Task DecomposeRequiresBoxSelection()
    {
        var (_, runner, projectId, assetId) = CreateRunner();
        var request = new ToolRunRequest
        {
            ProjectId = projectId,
            Tool = "decompose",
            AssetId = assetId,
        };

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => runner.EnqueueToolAsync(request));
        Assert.Contains("框选", error.Message);
    }

    [Fact]
    public async Task DecomposeNormalizesBoxesAndDefaultsToAiMethod()
    {
        var (_, runner, projectId, assetId) = CreateRunner();
        var request = new ToolRunRequest
        {
            ProjectId = projectId,
            Tool = "decompose",
            AssetId = assetId,
            Boxes = new List<ComponentBox>
            {
                new() { X = -0.2, Y = 0.1, Width = 1.6, Height = 0.2, Kind = "ICON" },
            },
        };

        var job = await runner.EnqueueToolAsync(request);

        var stored = job.ToolRequest!;
        var box = Assert.Single(stored.Boxes!);
        Assert.Equal(1, box.Width);
        Assert.Equal(0, box.X);
        Assert.Equal("icon", box.Kind);
        Assert.Equal("ai", stored.Method);
        Assert.Contains("组件拆解", job.Label);
        Assert.Contains("图标", job.Label);
    }

    [Fact]
    public async Task DecomposeRejectsUnknownComponentKind()
    {
        var (_, runner, projectId, assetId) = CreateRunner();
        var request = new ToolRunRequest
        {
            ProjectId = projectId,
            Tool = "decompose",
            AssetId = assetId,
            Boxes = new List<ComponentBox>
            {
                new() { X = 0.1, Y = 0.1, Width = 0.3, Height = 0.3, Kind = "spaceship" },
            },
        };

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => runner.EnqueueToolAsync(request));
        Assert.Contains("不支持的组件类别", error.Message);
    }

    [Fact]
    public async Task TextEditRequiresPromptAndQueuesAsTextEdit()
    {
        var (_, runner, projectId, assetId) = CreateRunner();
        var missingPrompt = new ToolRunRequest
        {
            ProjectId = projectId,
            Tool = "text-edit",
            AssetId = assetId,
        };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => runner.EnqueueToolAsync(missingPrompt));
        Assert.Contains("文字修改指令", error.Message);

        var job = await runner.EnqueueToolAsync(new ToolRunRequest
        {
            ProjectId = projectId,
            Tool = "text-edit",
            AssetId = assetId,
            Prompt = "将右侧的“侠客”改为“大侠”，保持字体和排版不变。",
        });

        Assert.Equal("text-edit", job.Tool);
        Assert.Equal("文字修改", job.Label);
        Assert.Null(job.ToolRequest!.Region);
        Assert.Empty(job.Warnings);
    }

    [Fact]
    public async Task TextLikeLocalEditQueuesWithWarningButObjectEditDoesNot()
    {
        var (_, runner, projectId, assetId) = CreateRunner();
        var textJob = await runner.EnqueueToolAsync(new ToolRunRequest
        {
            ProjectId = projectId,
            Tool = "local-edit",
            AssetId = assetId,
            Prompt = "将右侧的侠客两个字改为大侠",
            Region = new RegionRect { X = 0.8, Y = 0.2, Width = 0.1, Height = 0.1 },
        });
        var objectJob = await runner.EnqueueToolAsync(new ToolRunRequest
        {
            ProjectId = projectId,
            Tool = "local-edit",
            AssetId = assetId,
            Prompt = "将选中的人物替换成一只小狗",
            Region = new RegionRect { X = 0.2, Y = 0.2, Width = 0.3, Height = 0.4 },
        });

        Assert.Single(textJob.Warnings);
        Assert.Contains("text-edit", textJob.Warnings[0]);
        Assert.Empty(objectJob.Warnings);
    }

    [Theory]
    [InlineData("将右侧的侠客改为大侠", true)]
    [InlineData("修改按钮文字：侠客 → 大侠", true)]
    [InlineData("将选中的人物替换成一只小狗", false)]
    [InlineData("修复选区内的手部细节", false)]
    public void DetectsExplicitTextEditIntent(string prompt, bool expected)
    {
        Assert.Equal(expected, GenerationRunner.LooksLikeTextEditPrompt(prompt));
    }

    [Fact]
    public void ComponentPromptTracesReferenceOnMagenta()
    {
        var prompt = GenerationRunner.BuildComponentPrompt("button");
        Assert.Contains("game UI button", prompt);
        Assert.Contains("FF00FF", prompt);
        Assert.Contains("Remove any text", prompt);
    }

    [Fact]
    public void ZebraPromptGetsEnglishVisualKeywordHints()
    {
        var hinted = GenerationRunner.AppendEnglishPromptHints("生成斑马");
        Assert.Contains("zebra", hinted);
    }

    [Fact]
    public void ReplacementPromptDemandsVisibleChange()
    {
        var prompt = GenerationRunner.BuildInpaintReplacementPrompt("生成斑马");
        Assert.Contains("must clearly change", prompt);
        Assert.Contains("zebra", prompt);
        Assert.DoesNotContain("exact palette", prompt);
    }

    [Fact]
    public void OutpaintPromptAsksForSceneContinuationNotWhiteBorder()
    {
        var prompt = GenerationRunner.BuildOutpaintPrompt("自然延续原图场景", "dominant colors #A22921");
        Assert.Contains("masked border region", prompt);
        Assert.Contains("自然延续原图场景", prompt);
        Assert.DoesNotContain("white masked border", prompt);
    }

    [Fact]
    public async Task PrepareOutpaintMirrorsEdgesIntoBorder()
    {
        using var temp = new TempDirectory();
        var sourcePath = Path.Combine(temp.Path, "src.png");
        using (var src = new Bitmap(64, 64, PixelFormat.Format32bppArgb))
        {
            for (var y = 0; y < 64; y++)
                for (var x = 0; x < 64; x++)
                    src.SetPixel(x, y, Color.FromArgb(255, (x * 4) % 256, (y * 4) % 256, 99));
            src.Save(sourcePath, ImageFormat.Png);
        }
        var basePath = Path.Combine(temp.Path, "base.png");
        var maskPath = Path.Combine(temp.Path, "mask.png");

        var layout = await WorkbenchImageTools.PrepareOutpaintAsync(sourcePath, basePath, maskPath, "16:9", CancellationToken.None);

        Assert.Equal(120, layout.Width);
        var padX = layout.SourceRect.X;
        Assert.Equal(28, padX);
        using var baseImage = new Bitmap(basePath);
        // 左侧扩展带是水平镜像：dest x=5 ← src x=padX-1-5=22（紧邻源边的列镜像第 0 列）；中心 1:1 保留源图。
        var mirroredPx = padX - 1 - 5;
        Assert.InRange(baseImage.GetPixel(5, 32).R, (mirroredPx * 4) % 256 - 2, (mirroredPx * 4) % 256 + 2);
        Assert.InRange(baseImage.GetPixel(30, 32).R, (2 * 4) % 256 - 2, (2 * 4) % 256 + 2);
    }
}

public sealed class WorkbenchDirectoryManagerTests
{
    [Fact]
    public void ValidateSwitchRejectsSameNestedAndNonEmptyTargets()
    {
        using var temp = new TempDirectory();
        var source = Path.Combine(temp.Path, "source");
        Directory.CreateDirectory(source);

        Assert.Throws<InvalidOperationException>(() => WorkbenchDirectoryManager.ValidateSwitch(source, source));

        var child = Path.Combine(source, "child");
        Assert.Throws<InvalidOperationException>(() => WorkbenchDirectoryManager.ValidateSwitch(source, child));

        var targetParent = Path.Combine(temp.Path, "target-parent");
        var nestedSource = Path.Combine(targetParent, "source");
        Directory.CreateDirectory(nestedSource);
        Assert.Throws<InvalidOperationException>(() => WorkbenchDirectoryManager.ValidateSwitch(nestedSource, targetParent));

        var nonEmpty = Path.Combine(temp.Path, "non-empty");
        Directory.CreateDirectory(nonEmpty);
        File.WriteAllText(Path.Combine(nonEmpty, "existing.txt"), "keep");
        Assert.Throws<InvalidOperationException>(() => WorkbenchDirectoryManager.ValidateSwitch(source, nonEmpty));

        var fileTarget = Path.Combine(temp.Path, "target-file");
        File.WriteAllText(fileTarget, "not a directory");
        Assert.Throws<InvalidOperationException>(() => WorkbenchDirectoryManager.ValidateSwitch(source, fileTarget));
    }

    [Fact]
    public void ValidateSwitchAcceptsNewOrEmptyTarget()
    {
        using var temp = new TempDirectory();
        var source = Path.Combine(temp.Path, "source");
        Directory.CreateDirectory(source);

        var newTarget = Path.Combine(temp.Path, "new-target");
        Assert.Equal(Path.GetFullPath(newTarget), WorkbenchDirectoryManager.ValidateSwitch(source, newTarget));

        var emptyTarget = Path.Combine(temp.Path, "empty-target");
        Directory.CreateDirectory(emptyTarget);
        Assert.Equal(Path.GetFullPath(emptyTarget), WorkbenchDirectoryManager.ValidateSwitch(source, emptyTarget));
    }

    [Fact]
    public async Task CopyAtomicAsyncCopiesCompleteWorkspaceAndKeepsSource()
    {
        using var temp = new TempDirectory();
        var source = Path.Combine(temp.Path, "source");
        var target = Path.Combine(temp.Path, "target");
        Directory.CreateDirectory(Path.Combine(source, "projects", "prj_1", "assets"));
        Directory.CreateDirectory(Path.Combine(source, "jobs"));
        File.WriteAllText(Path.Combine(source, "workbench.json"), "{\"projects\":[]}");
        File.WriteAllText(Path.Combine(source, "projects", "prj_1", "assets", "asset.png"), "png-data");

        await WorkbenchDirectoryManager.CopyAtomicAsync(source, target);

        Assert.True(Directory.Exists(source));
        Assert.True(Directory.Exists(Path.Combine(target, "projects", "prj_1", "assets")));
        Assert.True(Directory.Exists(Path.Combine(target, "jobs")));
        Assert.Equal("{\"projects\":[]}", File.ReadAllText(Path.Combine(target, "workbench.json")));
        Assert.Equal("png-data", File.ReadAllText(Path.Combine(target, "projects", "prj_1", "assets", "asset.png")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(temp.Path, ".target.tmp-*"));

        WorkbenchDirectoryManager.CleanupFailedTarget(target);
        Assert.False(Directory.Exists(target));
        Assert.True(Directory.Exists(source));
    }

    [Fact]
    public async Task CopiedWorkspaceCanBeReloadedWithProjectsAssetsAndJobs()
    {
        using var temp = new TempDirectory();
        var source = Path.Combine(temp.Path, "source");
        var store = new WorkbenchStore(source);
        store.Initialize();
        var project = store.ListProjects().Single();
        Directory.CreateDirectory(store.GetAssetDirectory(project.Id));
        var file = Path.Combine(store.GetAssetDirectory(project.Id), "asset.png");
        File.WriteAllBytes(file, new byte[] { 1, 2, 3 });
        var asset = store.AddAsset(new StudioAssetRecord
        {
            Id = WorkbenchStore.NewId("ast"),
            ProjectId = project.Id,
            Name = "copied",
            FileName = "asset.png",
            FilePath = file,
            FileSize = 3,
            CreatedAt = WorkbenchStore.Now(),
        });
        var jobId = WorkbenchStore.NewId("job");
        var logPath = store.GetJobLogPath(jobId);
        Directory.CreateDirectory(store.JobsDirectory);
        File.WriteAllText(logPath, "log");
        store.UpsertJob(new StudioJob
        {
            Id = jobId,
            ProjectId = project.Id,
            Tool = "generate",
            Status = "succeeded",
            Label = "copied job",
            LogPath = logPath,
            CreatedAt = WorkbenchStore.Now(),
        });

        var target = Path.Combine(temp.Path, "target");
        await WorkbenchDirectoryManager.CopyAtomicAsync(source, target);
        var reloaded = new WorkbenchStore(target);

        Assert.Equal(project.Id, Assert.Single(reloaded.ListProjects()).Id);
        Assert.Equal(asset.Id, Assert.Single(reloaded.ListAssets(project.Id)).Id);
        var copiedJob = Assert.Single(reloaded.ListJobs(project.Id));
        Assert.Equal("copied job", copiedJob.Label);
        var copiedAsset = Assert.IsType<StudioAssetRecord>(reloaded.GetAssetRecord(asset.Id));
        Assert.StartsWith(Path.GetFullPath(target), copiedAsset.FilePath, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(copiedJob.LogPath);
        Assert.StartsWith(Path.GetFullPath(target), copiedJob.LogPath!, StringComparison.OrdinalIgnoreCase);

        Assert.True(reloaded.PurgeAsset(asset.Id));
        Assert.False(File.Exists(copiedAsset.FilePath));
        Assert.True(File.Exists(file));
    }
}

public sealed class SkillUpdatePromptTests
{
    [Theory]
    [InlineData("macos-arm64", "codex")]
    [InlineData("macos-x64", "cursor")]
    [InlineData("windows-x64", "codex")]
    [InlineData("windows-x64", "cursor")]
    public void BuildsPlatformSpecificManagedSyncCommand(string platform, string client)
    {
        var prompt = new ClientPromptBuilder().BuildSkillUpdate(platform, client);

        Assert.Contains("game-ui-studio-maintenance", prompt.Text);
        Assert.Contains("只运行托管同步器", prompt.Text);
        Assert.Contains("不要手工复制", prompt.Text);
        Assert.Contains($"--client {client} --json", prompt.Text);
        Assert.Contains("restart_required", prompt.Text);
        if (platform.StartsWith("macos", StringComparison.Ordinal))
        {
            Assert.Contains("game-ui-studio-sync", prompt.Text);
            Assert.DoesNotContain("game-ui-studio-sync.cmd", prompt.Text);
            Assert.Contains("bash", prompt.Text);
        }
        else
        {
            Assert.Contains("game-ui-studio-sync.cmd", prompt.Text);
            Assert.Contains("PowerShell", prompt.Text);
            Assert.Contains("Test-Path", prompt.Text);
        }
    }

    [Fact]
    public void RejectsUnknownPlatformOrClient()
    {
        var builder = new ClientPromptBuilder();
        Assert.Throws<ArgumentException>(() => builder.BuildSkillUpdate("linux-x64", "codex"));
        Assert.Throws<ArgumentException>(() => builder.BuildSkillUpdate("windows-x64", "unknown"));
    }
}

public sealed class UiKitPipelineTests
{
    [Fact]
    public void AllPresetsHaveNonOverlappingSlotsWithMinimumGapAndDivisibleBy16Dimensions()
    {
        Assert.Equal(4, UiKitBlueprintCatalog.All.Count);
        foreach (var preset in UiKitBlueprintCatalog.All)
        {
            Assert.Equal(0, preset.Width % 16);
            Assert.Equal(0, preset.Height % 16);
            Assert.NotEmpty(preset.Slots);

            var uniqueIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < preset.Slots.Count; i++)
            {
                var a = preset.Slots[i];
                Assert.True(uniqueIds.Add(a.SlotId), $"Duplicate slotId {a.SlotId} in {preset.Id}");
                Assert.Equal(4, a.Bbox.Length);
                Assert.InRange(a.Bbox[0], 0, 1000);
                Assert.InRange(a.Bbox[1], 0, 1000);
                Assert.InRange(a.Bbox[2], 0, 1000);
                Assert.InRange(a.Bbox[3], 0, 1000);
                Assert.True(a.Bbox[2] > a.Bbox[0] && a.Bbox[3] > a.Bbox[1]);
                Assert.DoesNotContain("empty center", a.RoleHint, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("#FF00FF", a.RoleHint, StringComparison.OrdinalIgnoreCase);

                for (var j = i + 1; j < preset.Slots.Count; j++)
                {
                    var b = preset.Slots[j];
                    var gapY = Math.Max(b.Bbox[0] - a.Bbox[2], a.Bbox[0] - b.Bbox[2]);
                    var gapX = Math.Max(b.Bbox[1] - a.Bbox[3], a.Bbox[1] - b.Bbox[3]);
                    var separation = Math.Max(gapX, gapY);
                    Assert.True(
                        separation >= 40,
                        $"Slots {a.SlotId} and {b.SlotId} in {preset.Id} have separation {separation} < 40");
                }
            }
        }
    }

    [Fact]
    public void PlannerChoosesNeutralBackdropAndRichGenreArtWithoutSlotBackgroundPollution()
    {
        var blueprint = UiKitBlueprintCatalog.Resolve("core");
        Assert.Equal(UiKitBackdrop.DarkNeutral, UiKitPromptPlanner.ChooseBackdrop("赛博朋克霓虹商店套件"));
        Assert.Equal(UiKitBackdrop.DarkNeutral, UiKitPromptPlanner.ChooseBackdrop("Frost white ice HUD"));
        Assert.Equal(UiKitBackdrop.LightNeutral, UiKitPromptPlanner.ChooseBackdrop("挂机修仙小游戏"));

        var xianxiaPlan = UiKitPromptPlanner.BuildLocalPlan("挂机修仙小游戏", blueprint);
        Assert.Equal(UiKitBackdrop.LightNeutral, xianxiaPlan.Backdrop);
        Assert.Contains("#F5F5F5", xianxiaPlan.GlobalPrompt);
        Assert.Contains("Xianxia", xianxiaPlan.GlobalPrompt, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("#FF00FF", xianxiaPlan.GlobalPrompt, StringComparison.OrdinalIgnoreCase);

        var forbiddenInSlots = new[] { "#ff00ff", "#00ff00", "#f5f5f5", "#181a20", "magenta", "background", "backdrop" };
        foreach (var kv in xianxiaPlan.SlotDescriptions)
        {
            foreach (var bad in forbiddenInSlots)
                Assert.DoesNotContain(bad, kv.Value, StringComparison.OrdinalIgnoreCase);
        }

        var cyberPlan = UiKitPromptPlanner.BuildLocalPlan("赛博朋克霓虹商店", blueprint);
        Assert.Equal(UiKitBackdrop.DarkNeutral, cyberPlan.Backdrop);
        Assert.Contains("#181A20", cyberPlan.GlobalPrompt);
        Assert.Contains("cyberpunk", cyberPlan.GlobalPrompt, StringComparison.OrdinalIgnoreCase);
        foreach (var kv in cyberPlan.SlotDescriptions)
        {
            foreach (var bad in forbiddenInSlots)
                Assert.DoesNotContain(bad, kv.Value, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task RefineSlotCutoutFloodFillsBorderFallbackAndRestoresEnclosedInteriorHoles()
    {
        using var temp = new TempDirectory();
        var cropPath = Path.Combine(temp.Path, "crop.png");
        var backdropColor = System.Drawing.Color.FromArgb(255, 245, 245, 245);
        var frameColor = System.Drawing.Color.FromArgb(255, 212, 168, 75);
        var innerWoodColor = System.Drawing.Color.FromArgb(255, 52, 38, 30);

        using (var crop = new System.Drawing.Bitmap(120, 80, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using var g = System.Drawing.Graphics.FromImage(crop);
            g.Clear(backdropColor);
            using var frameBrush = new System.Drawing.SolidBrush(frameColor);
            g.FillRectangle(frameBrush, 20, 20, 80, 40);
            using var woodBrush = new System.Drawing.SolidBrush(innerWoodColor);
            g.FillRectangle(woodBrush, 28, 26, 64, 28);
            crop.Save(cropPath, System.Drawing.Imaging.ImageFormat.Png);
        }

        // Empty BiRefNet result should trigger border flood-fill fallback and preserve whole panel
        var emptyBirefnetPath = Path.Combine(temp.Path, "birefnet-empty.png");
        using (var empty = new System.Drawing.Bitmap(120, 80, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using var g = System.Drawing.Graphics.FromImage(empty);
            g.Clear(System.Drawing.Color.Transparent);
            empty.Save(emptyBirefnetPath, System.Drawing.Imaging.ImageFormat.Png);
        }

        var fallbackOut = Path.Combine(temp.Path, "fallback-out.png");
        var fallback = await WorkbenchImageTools.RefineSlotCutoutAsync(
            cropPath, emptyBirefnetPath, UiKitBackdrop.LightNeutral, fallbackOut, paddingPx: 4);
        Assert.True(fallback.UsedChromaFallback);
        Assert.InRange(fallback.Width, 84, 92);
        Assert.InRange(fallback.Height, 44, 52);
        using (var verifyFallback = new System.Drawing.Bitmap(fallbackOut))
        {
            Assert.Equal(0, verifyFallback.GetPixel(0, 0).A);
            Assert.Equal(255, verifyFallback.GetPixel(fallback.Width / 2, fallback.Height / 2).A);
        }

        // Simulate BiRefNet mistakenly hollowing out the dark wood inner panel (enclosed center A=0)
        var hollowedBirefnetPath = Path.Combine(temp.Path, "birefnet-hollowed.png");
        using (var hollowed = new System.Drawing.Bitmap(120, 80, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using var g = System.Drawing.Graphics.FromImage(hollowed);
            g.Clear(System.Drawing.Color.Transparent);
            using var frameBrush = new System.Drawing.SolidBrush(frameColor);
            g.FillRectangle(frameBrush, 20, 20, 80, 40);
            using var clearBrush = new System.Drawing.SolidBrush(System.Drawing.Color.Transparent);
            g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
            g.FillRectangle(clearBrush, 30, 28, 60, 24);
            hollowed.Save(hollowedBirefnetPath, System.Drawing.Imaging.ImageFormat.Png);
        }

        var repairedOut = Path.Combine(temp.Path, "repaired-out.png");
        var repaired = await WorkbenchImageTools.RefineSlotCutoutAsync(
            cropPath, hollowedBirefnetPath, UiKitBackdrop.LightNeutral, repairedOut, paddingPx: 4);
        Assert.False(repaired.UsedChromaFallback);
        using (var verifyRepaired = new System.Drawing.Bitmap(repairedOut))
        {
            Assert.Equal(0, verifyRepaired.GetPixel(0, 0).A);
            var centerPixel = verifyRepaired.GetPixel(repaired.Width / 2, repaired.Height / 2);
            Assert.Equal(255, centerPixel.A);
            Assert.True(Math.Abs(centerPixel.R - innerWoodColor.R) <= 4);
        }
    }

    [Fact]
    public async Task ComposeTransparentSheetAndBuildZipProduceValidArtifacts()
    {
        using var temp = new TempDirectory();
        var item1 = Path.Combine(temp.Path, "btn.png");
        var item2 = Path.Combine(temp.Path, "badge.png");
        foreach (var path in new[] { item1, item2 })
        {
            using var bmp = new System.Drawing.Bitmap(64, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using var g = System.Drawing.Graphics.FromImage(bmp);
            g.Clear(System.Drawing.Color.FromArgb(255, 65, 130, 245));
            bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        }

        var sheetPath = Path.Combine(temp.Path, "ui-kit-sheet.png");
        await WorkbenchImageTools.ComposeTransparentKitSheetAsync(
            1408, 1056,
            new[]
            {
                (item1, new[] { 410, 40, 570, 330 }),
                (item2, new[] { 410, 700, 570, 960 }),
            },
            sheetPath,
            CancellationToken.None);

        Assert.True(File.Exists(sheetPath));
        using (var sheet = new System.Drawing.Bitmap(sheetPath))
        {
            Assert.Equal(1408, sheet.Width);
            Assert.Equal(1056, sheet.Height);
            Assert.Equal(0, sheet.GetPixel(0, 0).A);
            Assert.Equal(255, sheet.GetPixel(260, 515).A);
        }

        var zipPath = Path.Combine(temp.Path, "kit.zip");
        await WorkbenchImageTools.BuildKitZipAsync(
            sheetPath,
            new[] { ("primary_btn", item1), ("badge_tag", item2) },
            "{\"preset\":\"core\"}",
            zipPath,
            CancellationToken.None);

        Assert.True(File.Exists(zipPath));
        using var archive = System.IO.Compression.ZipFile.OpenRead(zipPath);
        var entryNames = archive.Entries.Select(e => e.FullName).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("ui-kit-sheet.png", entryNames);
        Assert.Contains("components/primary_btn.png", entryNames);
        Assert.Contains("components/badge_tag.png", entryNames);
        Assert.Contains("kit-manifest.json", entryNames);
    }

    [Fact]
    public void ExtractUiStyleProfileExtractsPaletteAndLocksReferencePlan()
    {
        using var temp = new TempDirectory();
        var refPath = Path.Combine(temp.Path, "ref-ui.png");
        using (var bmp = new System.Drawing.Bitmap(120, 80, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using var g = System.Drawing.Graphics.FromImage(bmp);
            g.Clear(System.Drawing.Color.FromArgb(255, 28, 36, 62));
            using var gold = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 224, 178, 64));
            g.FillRectangle(gold, 16, 16, 88, 12);
            bmp.Save(refPath, System.Drawing.Imaging.ImageFormat.Png);
        }

        var profile = WorkbenchImageTools.ExtractUiStyleProfile(refPath);
        Assert.NotEmpty(profile.PaletteHex);
        Assert.Equal(UiKitBackdrop.LightNeutral, profile.RecommendedBackdrop);

        var blueprint = UiKitBlueprintCatalog.Resolve("core");
        var plan = UiKitPromptPlanner.BuildLocalPlan("奇幻商店界面", blueprint, profile);
        Assert.Equal("local+reference", plan.PlannerSource);
        Assert.Contains(profile.PaletteHex[0], plan.GlobalPrompt);

        var forbiddenInSlots = new[] { "#ff00ff", "#00ff00", "#f5f5f5", "#181a20", "magenta", "background", "backdrop" };
        foreach (var kv in plan.SlotDescriptions)
        {
            foreach (var bad in forbiddenInSlots)
                Assert.DoesNotContain(bad, kv.Value, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task EstimateNineSliceAndButtonStatesAndZipExtraEntriesWorkEndToEnd()
    {
        using var temp = new TempDirectory();
        var btnPath = Path.Combine(temp.Path, "btn.png");
        using (var bmp = new System.Drawing.Bitmap(160, 64, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using var g = System.Drawing.Graphics.FromImage(bmp);
            g.Clear(System.Drawing.Color.Transparent);
            using var border = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 220, 175, 70));
            g.FillRectangle(border, 8, 8, 144, 48);
            using var center = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 45, 95, 130));
            g.FillRectangle(center, 22, 18, 116, 28);
            bmp.Save(btnPath, System.Drawing.Imaging.ImageFormat.Png);
        }

        Assert.True(WorkbenchImageTools.IsNineSliceSlot("primary_btn"));
        Assert.False(WorkbenchImageTools.IsNineSliceSlot("icon_1"));

        var margins = WorkbenchImageTools.EstimateNineSlice(btnPath, "primary_btn");
        Assert.InRange(margins.Left, 6, 76);
        Assert.InRange(margins.Right, 6, 76);
        Assert.InRange(margins.Top, 6, 28);
        Assert.InRange(margins.Bottom, 6, 28);
        Assert.True(margins.Left + margins.Right <= 152);
        Assert.True(margins.Top + margins.Bottom <= 56);

        var states = await WorkbenchImageTools.GenerateButtonStatesAsync(
            btnPath, temp.Path, "primary", CancellationToken.None);
        Assert.True(File.Exists(states.NormalPath));
        Assert.True(File.Exists(states.HoverPath));
        Assert.True(File.Exists(states.PressedPath));
        Assert.True(File.Exists(states.DisabledPath));
        Assert.True(File.Exists(states.StripPath));

        using (var normal = new System.Drawing.Bitmap(states.NormalPath))
        using (var hover = new System.Drawing.Bitmap(states.HoverPath))
        using (var pressed = new System.Drawing.Bitmap(states.PressedPath))
        using (var disabled = new System.Drawing.Bitmap(states.DisabledPath))
        using (var strip = new System.Drawing.Bitmap(states.StripPath))
        {
            Assert.Equal(160, hover.Width);
            Assert.Equal(64, hover.Height);
            Assert.Equal(160 * 4 + 16 * 3, strip.Width);
            var nPx = normal.GetPixel(80, 32);
            var hPx = hover.GetPixel(80, 32);
            var pPx = pressed.GetPixel(80, 32);
            var dPx = disabled.GetPixel(80, 32);
            Assert.True(hPx.R + hPx.G + hPx.B > nPx.R + nPx.G + nPx.B);
            Assert.True(pPx.R + pPx.G + pPx.B < nPx.R + nPx.G + nPx.B);
            Assert.InRange(dPx.A, 150, 220);
        }

        var zipPath = Path.Combine(temp.Path, "kit-with-states.zip");
        await WorkbenchImageTools.BuildKitZipAsync(
            btnPath,
            new[] { ("primary_btn", btnPath) },
            "{\"preset\":\"core\"}",
            zipPath,
            CancellationToken.None,
            new[]
            {
                ("states/primary_btn_hover.png", states.HoverPath),
                ("states/primary_btn_pressed.png", states.PressedPath),
                ("states/primary_btn_disabled.png", states.DisabledPath),
            });

        using var archive = System.IO.Compression.ZipFile.OpenRead(zipPath);
        var entries = archive.Entries.Select(e => e.FullName).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("states/primary_btn_hover.png", entries);
        Assert.Contains("states/primary_btn_pressed.png", entries);
        Assert.Contains("states/primary_btn_disabled.png", entries);
    }
}

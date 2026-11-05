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
    public void DeleteAssetRemovesFileAndMetadata()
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

        Assert.True(store.DeleteAsset(asset.Id));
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
    public void ResolvesExplicitModelToWorkflowMode()
    {
        Assert.Equal("page", GenerationRunner.ResolveWorkflowMode("qwen21", "flux3"));
        Assert.Equal("reference", GenerationRunner.ResolveWorkflowMode("qwen21-edit", "flux3"));
        Assert.Equal("qwen21", GenerationRunner.ResolveWorkflowMode("component", "qwen21"));
        Assert.Equal("qwen21-edit", GenerationRunner.ResolveWorkflowMode("layout", "qwen21"));
        Assert.Equal("panel", GenerationRunner.ResolveWorkflowMode("panel", "auto"));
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
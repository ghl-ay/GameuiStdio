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
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GameUIStudio.Host.Services.Workbench;

public sealed class WorkbenchStore
{
    private readonly object _gate = new();
    private readonly JsonSerializerOptions _json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
    private WorkbenchState _state = new();

    public WorkbenchStore(string? rootDirectory = null)
    {
        RootDirectory = Path.GetFullPath(
            string.IsNullOrWhiteSpace(rootDirectory) ? DefaultRootDirectory : rootDirectory);
        StatePath = Path.Combine(RootDirectory, "workbench.json");
        JobsDirectory = Path.Combine(RootDirectory, "jobs");
        ProjectsDirectory = Path.Combine(RootDirectory, "projects");
        EnsureDirectories();
        Load();
    }

    public static string DefaultRootDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".game-ui-studio",
        "workbench");

    public string RootDirectory { get; }
    public string StatePath { get; }
    public string JobsDirectory { get; }
    public string ProjectsDirectory { get; }

    public void Initialize()
    {
        lock (_gate)
        {
            if (_state.Projects.Count == 0)
            {
                _state.Projects.Add(BuildProject("我的游戏", "本地游戏美术资产项目"));
                SaveUnsafe();
            }
            foreach (var project in _state.Projects)
            {
                Directory.CreateDirectory(GetProjectDirectory(project.Id));
                Directory.CreateDirectory(Path.Combine(GetProjectDirectory(project.Id), "assets"));
            }
        }
    }

    public IReadOnlyList<StudioProject> ListProjects()
    {
        lock (_gate)
        {
            return _state.Projects
                .OrderByDescending(project => project.UpdatedAt, StringComparer.Ordinal)
                .Select(Clone)
                .ToList();
        }
    }

    public StudioProject? GetProject(string id)
    {
        lock (_gate)
        {
            var project = _state.Projects.FirstOrDefault(item => item.Id == id);
            return project is null ? null : Clone(project);
        }
    }

    public StudioProject CreateProject(string name, string? description = null, string? styleNotes = null)
    {
        lock (_gate)
        {
            var project = BuildProject(name, description);
            project.StyleNotes = styleNotes?.Trim() ?? "";
            _state.Projects.Add(project);
            Directory.CreateDirectory(GetProjectDirectory(project.Id));
            Directory.CreateDirectory(Path.Combine(GetProjectDirectory(project.Id), "assets"));
            SaveUnsafe();
            return Clone(project);
        }
    }

    public StudioProject? UpdateProject(string id, string? name, string? description, string? styleNotes)
    {
        lock (_gate)
        {
            var project = _state.Projects.FirstOrDefault(item => item.Id == id);
            if (project is null) return null;
            if (!string.IsNullOrWhiteSpace(name)) project.Name = name.Trim();
            if (description is not null) project.Description = description.Trim();
            if (styleNotes is not null) project.StyleNotes = styleNotes.Trim();
            project.UpdatedAt = Now();
            SaveUnsafe();
            return Clone(project);
        }
    }

    public StudioAssetDto? GetAsset(string id)
    {
        lock (_gate)
        {
            var asset = _state.Assets.FirstOrDefault(item => item.Id == id);
            return asset is null ? null : ToDto(asset);
        }
    }

    public StudioAssetRecord? GetAssetRecord(string id)
    {
        lock (_gate)
        {
            var asset = _state.Assets.FirstOrDefault(item => item.Id == id);
            return asset is null ? null : CloneAsset(asset);
        }
    }

    public IReadOnlyList<StudioAssetDto> ListAssets(string projectId, bool trashed = false)
    {
        lock (_gate)
        {
            return _state.Assets
                .Where(asset => asset.ProjectId == projectId)
                .Where(asset => trashed ? asset.DeletedAt is not null : asset.DeletedAt is null)
                .OrderByDescending(asset => asset.CreatedAt, StringComparer.Ordinal)
                .Select(ToDto)
                .ToList();
        }
    }

    public StudioAssetDto AddAsset(StudioAssetRecord asset)
    {
        lock (_gate)
        {
            _state.Assets.RemoveAll(item => item.Id == asset.Id);
            _state.Assets.Add(asset);
            TouchProjectUnsafe(asset.ProjectId);
            SaveUnsafe();
            return ToDto(asset);
        }
    }

    public StudioAssetDto? UpdateAsset(string id, Action<StudioAssetRecord> mutate)
    {
        lock (_gate)
        {
            var asset = _state.Assets.FirstOrDefault(item => item.Id == id);
            if (asset is null) return null;
            mutate(asset);
            TouchProjectUnsafe(asset.ProjectId);
            SaveUnsafe();
            return ToDto(asset);
        }
    }

    public bool DeleteAsset(string id)
    {
        lock (_gate)
        {
            var asset = _state.Assets.FirstOrDefault(item => item.Id == id);
            if (asset is null || asset.DeletedAt is not null) return false;
            asset.DeletedAt = Now();
            SaveUnsafe();
            return true;
        }
    }

    public StudioAssetDto? RestoreAsset(string id)
    {
        lock (_gate)
        {
            var asset = _state.Assets.FirstOrDefault(item => item.Id == id);
            if (asset is null || asset.DeletedAt is null) return null;
            asset.DeletedAt = null;
            SaveUnsafe();
            return ToDto(asset);
        }
    }

    public bool PurgeAsset(string id)
    {
        lock (_gate)
        {
            var asset = _state.Assets.FirstOrDefault(item => item.Id == id);
            if (asset is null) return false;
            _state.Assets.Remove(asset);
            SaveUnsafe();
            try
            {
                if (!string.IsNullOrWhiteSpace(asset.FilePath) && File.Exists(asset.FilePath))
                    File.Delete(asset.FilePath);
            }
            catch
            {
                // The metadata should still disappear if the file is locked.
            }
            return true;
        }
    }

    public int PurgeAllTrashed(string projectId)
    {
        lock (_gate)
        {
            var targets = _state.Assets
                .Where(asset => asset.ProjectId == projectId && asset.DeletedAt is not null)
                .ToList();
            foreach (var asset in targets)
            {
                _state.Assets.Remove(asset);
                try
                {
                    if (!string.IsNullOrWhiteSpace(asset.FilePath) && File.Exists(asset.FilePath))
                        File.Delete(asset.FilePath);
                }
                catch
                {
                    // Keep going; a locked file stays on disk but its record is gone.
                }
            }
            if (targets.Count > 0) SaveUnsafe();
            return targets.Count;
        }
    }

    public IReadOnlyList<StudioJob> ListJobs(string projectId, int limit = 100)
    {
        lock (_gate)
        {
            return _state.Jobs
                .Where(job => job.ProjectId == projectId)
                .OrderByDescending(job => job.CreatedAt, StringComparer.Ordinal)
                .Take(Math.Clamp(limit, 1, 500))
                .Select(CloneJob)
                .ToList();
        }
    }

    public StudioJob? GetJob(string id)
    {
        lock (_gate)
        {
            var job = _state.Jobs.FirstOrDefault(item => item.Id == id);
            return job is null ? null : CloneJob(job);
        }
    }

    public void UpsertJob(StudioJob job)
    {
        lock (_gate)
        {
            var index = _state.Jobs.FindIndex(item => item.Id == job.Id);
            if (index >= 0) _state.Jobs[index] = CloneJob(job);
            else _state.Jobs.Add(CloneJob(job));
            TouchProjectUnsafe(job.ProjectId);
            SaveUnsafe();
        }
    }

    public StudioJob? UpdateJob(string id, Action<StudioJob> update)
    {
        lock (_gate)
        {
            var job = _state.Jobs.FirstOrDefault(item => item.Id == id);
            if (job is null) return null;
            update(job);
            SaveUnsafe();
            return CloneJob(job);
        }
    }

    public IReadOnlyList<string> GetResumableJobIds()
    {
        lock (_gate)
        {
            return _state.Jobs
                .Where(job => job.Status == "queued")
                .OrderBy(job => job.CreatedAt, StringComparer.Ordinal)
                .Select(job => job.Id)
                .ToList();
        }
    }

    public void RecoverInterruptedJobs()
    {
        lock (_gate)
        {
            var changed = false;
            foreach (var job in _state.Jobs.Where(job => job.Status == "running"))
            {
                job.Status = "failed";
                job.Error = "应用重启，任务已中断。请重新提交。";
                job.FinishedAt = Now();
                job.Progress = 0;
                changed = true;
            }
            if (changed) SaveUnsafe();
        }
    }

    public string GetProjectDirectory(string projectId) => Path.Combine(ProjectsDirectory, projectId);
    public string GetAssetDirectory(string projectId) => Path.Combine(GetProjectDirectory(projectId), "assets");
    public string GetJobLogPath(string jobId) => Path.Combine(JobsDirectory, $"{jobId}.log");

    public static string NewId(string prefix) => $"{prefix}_{Guid.NewGuid():N}"[..(prefix.Length + 13)];
    public static string Now() => DateTimeOffset.UtcNow.ToString("O");

    private void EnsureDirectories()
    {
        Directory.CreateDirectory(RootDirectory);
        Directory.CreateDirectory(JobsDirectory);
        Directory.CreateDirectory(ProjectsDirectory);
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(StatePath)) return;
            var json = File.ReadAllText(StatePath);
            _state = JsonSerializer.Deserialize<WorkbenchState>(json, _json) ?? new WorkbenchState();
            _state.Projects ??= new();
            _state.Assets ??= new();
            _state.Jobs ??= new();
            RepairStoredPaths();
        }
        catch
        {
            _state = new WorkbenchState();
        }
    }

    private void RepairStoredPaths()
    {
        foreach (var asset in _state.Assets)
        {
            if (string.IsNullOrWhiteSpace(asset.FilePath)) continue;
            var resolved = ResolveStoredPath(asset.FilePath);
            if (IsInsideRoot(resolved))
            {
                asset.FilePath = resolved;
                continue;
            }

            var fileName = Path.GetFileName(
                string.IsNullOrWhiteSpace(asset.FileName) ? asset.FilePath : asset.FileName);
            if (!string.IsNullOrWhiteSpace(fileName))
                asset.FilePath = Path.Combine(GetAssetDirectory(asset.ProjectId), fileName);
        }

        foreach (var job in _state.Jobs)
        {
            if (string.IsNullOrWhiteSpace(job.LogPath)) continue;
            var resolved = ResolveStoredPath(job.LogPath);
            job.LogPath = IsInsideRoot(resolved) ? resolved : GetJobLogPath(job.Id);
        }
    }

    private string ResolveStoredPath(string path) =>
        Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(RootDirectory, path));

    private bool IsInsideRoot(string path)
    {
        var relative = Path.GetRelativePath(RootDirectory, path);
        return relative == "." ||
               (!Path.IsPathRooted(relative) &&
                relative != ".." &&
                !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
                !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal));
    }

    private void SaveUnsafe()
    {
        var temp = StatePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_state, _json));
        File.Move(temp, StatePath, overwrite: true);
    }

    private static StudioProject BuildProject(string name, string? description)
    {
        var time = Now();
        return new StudioProject
        {
            Id = NewId("prj"),
            Name = string.IsNullOrWhiteSpace(name) ? "未命名项目" : name.Trim(),
            Description = description?.Trim() ?? "",
            CreatedAt = time,
            UpdatedAt = time,
        };
    }

    private void TouchProjectUnsafe(string projectId)
    {
        var project = _state.Projects.FirstOrDefault(item => item.Id == projectId);
        if (project is not null) project.UpdatedAt = Now();
    }

    private static StudioProject Clone(StudioProject source) => new()
    {
        Id = source.Id,
        Name = source.Name,
        Description = source.Description,
        StyleNotes = source.StyleNotes,
        CreatedAt = source.CreatedAt,
        UpdatedAt = source.UpdatedAt,
    };

    private static StudioAssetRecord CloneAsset(StudioAssetRecord source) => new()
    {
        Id = source.Id,
        ProjectId = source.ProjectId,
        Name = source.Name,
        Kind = source.Kind,
        FileName = source.FileName,
        FilePath = source.FilePath,
        MimeType = source.MimeType,
        Width = source.Width,
        Height = source.Height,
        FileSize = source.FileSize,
        Metadata = new Dictionary<string, object?>(source.Metadata),
        CreatedAt = source.CreatedAt,
        DeletedAt = source.DeletedAt,
    };

    private static StudioJob CloneJob(StudioJob source) => new()
    {
        Id = source.Id,
        ProjectId = source.ProjectId,
        Tool = source.Tool,
        Status = source.Status,
        Label = source.Label,
        Progress = source.Progress,
        Generation = source.Generation is null ? null : new GenerationRequest
        {
            ProjectId = source.Generation.ProjectId,
            Mode = source.Generation.Mode,
            Model = source.Generation.Model,
            Prompt = source.Generation.Prompt,
            NegativePrompt = source.Generation.NegativePrompt,
            Aspect = source.Generation.Aspect,
            Megapixels = source.Generation.Megapixels,
            Count = source.Generation.Count,
            Seed = source.Generation.Seed,
            Steps = source.Generation.Steps,
            InputAssetIds = new List<string>(source.Generation.InputAssetIds),
        },
        ToolRequest = source.ToolRequest is null ? null : new ToolRunRequest
        {
            ProjectId = source.ToolRequest.ProjectId,
            Tool = source.ToolRequest.Tool,
            AssetId = source.ToolRequest.AssetId,
            Prompt = source.ToolRequest.Prompt,
            Scale = source.ToolRequest.Scale,
            OutpaintRatio = source.ToolRequest.OutpaintRatio,
            Method = source.ToolRequest.Method,
            Region = source.ToolRequest.Region is null ? null : new RegionRect
            {
                X = source.ToolRequest.Region.X,
                Y = source.ToolRequest.Region.Y,
                Width = source.ToolRequest.Region.Width,
                Height = source.ToolRequest.Region.Height,
            },
            Boxes = source.ToolRequest.Boxes is null
                ? null
                : source.ToolRequest.Boxes.Select(box => new ComponentBox
                {
                    X = box.X,
                    Y = box.Y,
                    Width = box.Width,
                    Height = box.Height,
                    Kind = box.Kind,
                }).ToList(),
        },
        Result = source.Result is null ? null : new JobResult
        {
            Message = source.Result.Message,
            DurationMs = source.Result.DurationMs,
            Assets = source.Result.Assets.Select(item => new GeneratedAssetRef { Id = item.Id, FileUrl = item.FileUrl }).ToList(),
        },
        Warnings = new List<string>(source.Warnings ?? new List<string>()),
        Error = source.Error,
        LogPath = source.LogPath,
        CancelRequested = source.CancelRequested,
        CreatedAt = source.CreatedAt,
        StartedAt = source.StartedAt,
        FinishedAt = source.FinishedAt,
    };

    private static StudioAssetDto ToDto(StudioAssetRecord asset) => new()
    {
        Id = asset.Id,
        ProjectId = asset.ProjectId,
        Name = asset.Name,
        Kind = asset.Kind,
        FileName = asset.FileName,
        MimeType = asset.MimeType,
        Width = asset.Width,
        Height = asset.Height,
        FileSize = asset.FileSize,
        Metadata = new Dictionary<string, object?>(asset.Metadata),
        CreatedAt = asset.CreatedAt,
        DeletedAt = asset.DeletedAt,
        FileUrl = $"/api/assets/{Uri.EscapeDataString(asset.Id)}/file",
    };
}

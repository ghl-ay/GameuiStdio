using System.Text.Json.Serialization;

namespace GameUIStudio.Host.Services.Workbench;

public sealed class WorkbenchState
{
    public int SchemaVersion { get; set; } = 1;
    public List<StudioProject> Projects { get; set; } = new();
    public List<StudioAssetRecord> Assets { get; set; } = new();
    public List<StudioJob> Jobs { get; set; } = new();
}

public sealed class StudioProject
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string StyleNotes { get; set; } = "";
    public string CreatedAt { get; set; } = "";
    public string UpdatedAt { get; set; } = "";
}

public sealed class StudioAssetRecord
{
    public string Id { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "generation";
    public string FileName { get; set; } = "";
    public string FilePath { get; set; } = "";
    public string MimeType { get; set; } = "image/png";
    public int? Width { get; set; }
    public int? Height { get; set; }
    public long FileSize { get; set; }
    public Dictionary<string, object?> Metadata { get; set; } = new();
    public string CreatedAt { get; set; } = "";
    public string? DeletedAt { get; set; }
}

public sealed class StudioAssetDto
{
    public string Id { get; init; } = "";
    public string ProjectId { get; init; } = "";
    public string Name { get; init; } = "";
    public string Kind { get; init; } = "";
    public string FileName { get; init; } = "";
    public string MimeType { get; init; } = "";
    public int? Width { get; init; }
    public int? Height { get; init; }
    public long FileSize { get; init; }
    public Dictionary<string, object?> Metadata { get; init; } = new();
    public string CreatedAt { get; init; } = "";
    public string? DeletedAt { get; init; }
    public string FileUrl { get; init; } = "";
}

public sealed class StudioJob
{
    public string Id { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string Tool { get; set; } = "generate";
    public string Status { get; set; } = "queued";
    public string Label { get; set; } = "";
    public double Progress { get; set; }
    public GenerationRequest? Generation { get; set; }
    public ToolRunRequest? ToolRequest { get; set; }
    public JobResult? Result { get; set; }
    public List<string> Warnings { get; set; } = new();
    public string? Error { get; set; }
    public string? LogPath { get; set; }
    public bool CancelRequested { get; set; }
    public string CreatedAt { get; set; } = "";
    public string? StartedAt { get; set; }
    public string? FinishedAt { get; set; }
}

public sealed class JobResult
{
    public List<GeneratedAssetRef> Assets { get; set; } = new();
    public string? Message { get; set; }
    public long? DurationMs { get; set; }
}

public sealed class GeneratedAssetRef
{
    public string Id { get; set; } = "";
    public string FileUrl { get; set; } = "";
}

public sealed class GenerationRequest
{
    public string ProjectId { get; set; } = "";
    public string Mode { get; set; } = "page";
    public string Model { get; set; } = "auto";
    public string Prompt { get; set; } = "";
    public string? NegativePrompt { get; set; }
    public string Aspect { get; set; } = "16:9";
    public double Megapixels { get; set; } = 1.0;
    public int Count { get; set; } = 1;
    public int Seed { get; set; } = 42;
    public int Steps { get; set; } = 25;
    public bool AllowText { get; set; }
    public string? KitPreset { get; set; }
    public List<string> InputAssetIds { get; set; } = new();
}

public sealed class ToolRunRequest
{
    public string ProjectId { get; set; } = "";
    public string Tool { get; set; } = "cutout";
    public string AssetId { get; set; } = "";
    public string? Prompt { get; set; }
    public double Scale { get; set; } = 4;
    public RegionRect? Region { get; set; }
    public string? OutpaintRatio { get; set; }
    /// <summary>decompose：组件框选区域（归一化 0-1）。当前每次请求携带一个框。</summary>
    public List<ComponentBox>? Boxes { get; set; }
    /// <summary>decompose：ai = 重绘后抠图（默认）；quick = 直接裁切抠图。</summary>
    public string? Method { get; set; }
}

public sealed class ComponentBox
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public string Kind { get; set; } = "button";
}

public sealed class RegionRect
{
    public double X { get; set; } = 0.25;
    public double Y { get; set; } = 0.25;
    public double Width { get; set; } = 0.5;
    public double Height { get; set; } = 0.5;
}

public sealed class CreateProjectRequest
{
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string? StyleNotes { get; set; }
}

public sealed class UpdateProjectRequest
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    public string? StyleNotes { get; set; }
}

public sealed class HealthResponse
{
    public bool Ok { get; set; }
    public string ComfyUrl { get; set; } = "";
    public string? ComfyVersion { get; set; }
    public string? Gpu { get; set; }
    public List<string> ReadyBackends { get; set; } = new();
    public bool BirefnetReady { get; set; }
    public int QueueRunning { get; set; }
    public int QueuePending { get; set; }
    public int WorkbenchQueue { get; set; }
    public string Message { get; set; } = "";
}

public sealed class ComfyStatusDocument
{
    [JsonPropertyName("ok")] public bool Ok { get; set; }
    [JsonPropertyName("ready_backends")] public List<string>? ReadyBackends { get; set; }
    [JsonPropertyName("birefnet_ready")] public bool BirefnetReady { get; set; }
    [JsonPropertyName("comfyui_version")] public string? ComfyUiVersion { get; set; }
    [JsonPropertyName("queue")] public ComfyQueue? Queue { get; set; }
    [JsonPropertyName("gpu")] public ComfyGpu? Gpu { get; set; }
    [JsonPropertyName("error")] public string? Error { get; set; }
}

public sealed class ComfyQueue
{
    [JsonPropertyName("queue_running")] public List<object>? Running { get; set; }
    [JsonPropertyName("queue_pending")] public List<object>? Pending { get; set; }
}

public sealed class ComfyGpu
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("vram_total_gb")] public double VramTotalGb { get; set; }
    [JsonPropertyName("vram_free_gb")] public double VramFreeGb { get; set; }
}

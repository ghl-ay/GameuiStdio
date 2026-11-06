using System.Text.Json.Serialization;

namespace GameUIStudio.Host;

public enum ListenMode
{
    Local,
    Lan,
}

public sealed class HostConfig
{
    public int SchemaVersion { get; set; } = 1;
    public string ComfyUiRoot { get; set; } = "";
    public string? PythonExecutable { get; set; }
    public string? MainScript { get; set; }
    public int ComfyUiPort { get; set; } = 8188;
    public ListenMode ListenMode { get; set; } = ListenMode.Local;
    public string LanAddress { get; set; } = "";
    public string LanSubnet { get; set; } = "";
    public string LanInterfaceAlias { get; set; } = "";
    public string ExtraArguments { get; set; } = "";
    public int DistributionPort { get; set; } = 8190;
    public string ClientDistDirectory { get; set; } = "";
    /// <summary>创作台 API 局域网/MCP 访问令牌（Bearer），首次启动时自动生成并持久化。</summary>
    public string McpToken { get; set; } = "";
}

public sealed record ComfyUiInstallation(
    string Root,
    string PythonExecutable,
    string MainScript,
    string WorkingDirectory);

public sealed record ServiceStatus(bool Running, bool Healthy, string Message);

public sealed record BackendReadiness(
    bool FluxReady,
    bool QwenReady,
    bool BirefnetReady,
    string Message,
    string GpuSummary);

public sealed class CatalogDocument
{
    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; set; }
    [JsonPropertyName("product_version")]
    public string ProductVersion { get; set; } = "";
    [JsonPropertyName("entries")]
    public Dictionary<string, CatalogEntry> Entries { get; set; } = new();
}

public sealed class CatalogEntry
{
    [JsonPropertyName("platform")]
    public string Platform { get; set; } = "";
    [JsonPropertyName("label")]
    public string Label { get; set; } = "";
    [JsonPropertyName("arch")]
    public string Arch { get; set; } = "";
    [JsonPropertyName("minimum_os")]
    public string MinimumOs { get; set; } = "";
    [JsonPropertyName("archive")]
    public string Archive { get; set; } = "";
    [JsonPropertyName("sha256")]
    public string Sha256 { get; set; } = "";
    [JsonPropertyName("size")]
    public long Size { get; set; }
    [JsonPropertyName("product_version")]
    public string ProductVersion { get; set; } = "";
    [JsonPropertyName("clients")]
    public List<string> Clients { get; set; } = new();
}

public sealed class GeneratedPrompt
{
    public string Platform { get; init; } = "";
    public string Client { get; init; } = "";
    public string Text { get; init; } = "";
    public string ArchiveUrl { get; init; } = "";
    public string ArchiveName { get; init; } = "";
    public string Sha256 { get; init; } = "";
}

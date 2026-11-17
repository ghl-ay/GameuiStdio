using System.Text.Json.Serialization;

namespace GameUIStudio.Host;

public enum ListenMode
{
    Local,
    Lan,
}

public enum AppThemePreference
{
    System,
    Light,
    Dark,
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
    public bool AutoSelectLanInterface { get; set; } = true;
    public string ExtraArguments { get; set; } = "";
    public int DistributionPort { get; set; } = 8190;
    public string ClientDistDirectory { get; set; } = "";
    public string OutputDirectory { get; set; } = "";
    public AppThemePreference ThemePreference { get; set; } = AppThemePreference.System;
}

public sealed record ComfyUiInstallation(
    string Root,
    string PythonExecutable,
    string MainScript,
    string WorkingDirectory);

public sealed record ServiceStatus(bool Running, bool Healthy, string Message);

/// <summary>
/// 一次后端探测的结果。
///
/// 注意它和 <see cref="ServiceStatus"/> 是两件事：
///   ServiceStatus  = ComfyUI 进程/HTTP 服务是否活着，由轮询自动更新
///   BackendReadiness = 模型与节点是否齐备，需要真正跑一次探测脚本
/// 两者的时机不同步，UI 上必须分开呈现，否则会出现「服务在运行、
/// 设备面板却写着等待启动」这种自相矛盾的画面。
/// </summary>
public sealed record BackendReadiness(
    bool FluxReady,
    bool QwenReady,
    bool BirefnetReady,
    string Message,
    string GpuSummary,
    string GpuName = "",
    double VramTotalGb = 0,
    double VramFreeGb = 0,
    bool Probed = true,
    bool MossReady = false)
{
    /// <summary>探测没跑成（服务未启动、脚本缺失、输出解析失败）时的占位结果。</summary>
    public static BackendReadiness Unavailable(string message, string gpuSummary = "GPU 信息不可用")
        => new(false, false, false, message, gpuSummary, Probed: false);
}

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

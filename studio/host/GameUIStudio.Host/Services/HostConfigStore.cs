using System.Text.Json;

namespace GameUIStudio.Host;

public static class AppPaths
{
    public static string BaseDirectory => AppContext.BaseDirectory;
    public static string DataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "GameUIStudio");
    public static string ConfigPath => Path.Combine(DataDirectory, "config.json");
    public static string LogsDirectory => Path.Combine(DataDirectory, "logs");
    public static string ToolsDirectory => Path.Combine(BaseDirectory, "Tools");
    public static string WorkflowsDirectory => Path.Combine(BaseDirectory, "Workflows");
    public static string ClientDistDirectory => Path.Combine(BaseDirectory, "client-dist");
    public static string DistributionTokenPath => Path.Combine(DataDirectory, "distribution-token.txt");
    public static string WebViewDataDirectory => Path.Combine(DataDirectory, "WebView2");
    public static string FirewallScript => Path.Combine(BaseDirectory, "scripts", "setup_studio_firewall.ps1");

    public static void EnsureDataDirectories()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(WebViewDataDirectory);
    }
}

public sealed class HostConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    public HostConfig Load()
    {
        try
        {
            if (!File.Exists(AppPaths.ConfigPath))
            {
                return new HostConfig();
            }
            return JsonSerializer.Deserialize<HostConfig>(
                File.ReadAllText(AppPaths.ConfigPath),
                JsonOptions) ?? new HostConfig();
        }
        catch
        {
            return new HostConfig();
        }
    }

    public void Save(HostConfig config)
    {
        AppPaths.EnsureDataDirectories();
        File.WriteAllText(
            AppPaths.ConfigPath,
            JsonSerializer.Serialize(config, JsonOptions) + Environment.NewLine);
    }
}

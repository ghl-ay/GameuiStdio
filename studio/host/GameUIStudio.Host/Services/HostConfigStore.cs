using System.Text.Json;

namespace GameUIStudio.Host;

public static class AppPaths
{
    public static string BaseDirectory => AppContext.BaseDirectory;
    // 数据目录解析顺序：
    //   1. 环境变量 GAMEUI_DATA_DIR（调试/临时指定）
    //   2. 程序目录下的 data\ 子目录（便携模式，打包版自带）
    //   3. %LOCALAPPDATA%\GameUIStudio（默认）
    // 之所以支持前两种：%LOCALAPPDATA%\GameUIStudio 一旦被高完整性进程（提权运行）写过，
    // 普通权限启动就会在保存 config.json 时被拒绝并直接崩溃。
    public static string DataDirectory
    {
        get
        {
            var overridden = Environment.GetEnvironmentVariable("GAMEUI_DATA_DIR");
            if (!string.IsNullOrWhiteSpace(overridden)) return overridden;

            var portable = Path.Combine(BaseDirectory, "data");
            if (Directory.Exists(portable)) return portable;

            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "GameUIStudio");
        }
    }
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
        var temp = AppPaths.ConfigPath + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(config, JsonOptions) + Environment.NewLine);
            File.Move(temp, AppPaths.ConfigPath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            catch
            {
                // 清理临时配置失败不覆盖原始异常。
            }
        }
    }
}

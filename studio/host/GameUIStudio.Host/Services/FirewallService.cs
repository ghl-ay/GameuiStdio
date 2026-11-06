using System.Diagnostics;

namespace GameUIStudio.Host.Services;

public sealed class FirewallService
{
    public async Task ApplyAsync(HostConfig config, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(config.LanInterfaceAlias) || string.IsNullOrWhiteSpace(config.LanSubnet))
        {
            throw new InvalidOperationException("局域网接口或子网为空，无法创建防火墙规则。");
        }
        if (!File.Exists(AppPaths.FirewallScript))
        {
            throw new FileNotFoundException($"防火墙脚本不存在：{AppPaths.FirewallScript}");
        }
        Directory.CreateDirectory(AppPaths.LogsDirectory);
        var logPath = Path.Combine(AppPaths.LogsDirectory, $"firewall-{DateTime.Now:yyyyMMdd-HHmmss}.log");
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            UseShellExecute = true,
            Verb = "runas",
        };
        var arguments = new[]
        {
            "-NoProfile",
            "-ExecutionPolicy", "Bypass",
            "-File", AppPaths.FirewallScript,
            "-InterfaceAlias", config.LanInterfaceAlias,
            "-RemoteAddress", config.LanSubnet,
            "-Ports", $"{config.ComfyUiPort},{config.DistributionPort},{Workbench.StudioServer.PreferredPort}",
            "-LogPath", logPath,
            "-SetPrivate",
        };
        psi.Arguments = string.Join(" ", arguments.Select(value => $"\"{value.Replace("\"", "\\\"")}\""));
        using var process = Process.Start(psi);
        if (process is null) throw new InvalidOperationException("无法启动管理员防火墙配置。");
        await process.WaitForExitAsync(cancellationToken);
        if (process.ExitCode != 0)
        {
            var detail = File.Exists(logPath) ? File.ReadAllText(logPath).Trim() : "";
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(detail)
                    ? $"防火墙配置失败，退出码 {process.ExitCode}。"
                    : $"防火墙配置失败：{detail}");
        }
    }
}

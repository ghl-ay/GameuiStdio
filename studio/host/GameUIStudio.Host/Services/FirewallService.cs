using System.Diagnostics;
using System.Net;
using System.Text.Json;

namespace GameUIStudio.Host.Services;

public sealed class FirewallService
{
    public async Task<bool> IsConfiguredAsync(HostConfig config, CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(AppPaths.LogsDirectory)) Directory.CreateDirectory(AppPaths.LogsDirectory);
        var (hostProgram, comfyProgram) = await GetRuleProgramsAsync(config, cancellationToken);
        var expectedRules = string.Join(",", new[]
        {
            config.ComfyUiPort,
            config.DistributionPort,
            Workbench.StudioServer.PreferredPort,
        }.Select(port => $@"@{{ Name = 'GameUIStudio_{port}'; DisplayName = 'Game UI Studio {port}'; Port = {port}; Program = '{EscapePowerShellValue(port == config.ComfyUiPort ? comfyProgram : hostProgram)}'; LocalAddress = '{EscapePowerShellValue(config.LanAddress)}'; InterfaceAlias = '{EscapePowerShellValue(config.LanInterfaceAlias)}' }}"));
        var remoteAddresses = string.Join(",", GetRemoteAddressVariants(config.LanSubnet)
            .Select(value => $"'{value.Replace("'", "''", StringComparison.Ordinal)}'"));
        var script = $$"""
$expectedRules = @({{expectedRules}})
$remoteAddresses = @({{remoteAddresses}})
$expectedNames = @($expectedRules | ForEach-Object { $_.Name })
$unexpectedRules = @(Get-NetFirewallRule -DisplayName 'Game UI Studio *' -ErrorAction SilentlyContinue |
    Where-Object { $expectedNames -notcontains $_.Name })
$unexpectedRules += @(Get-NetFirewallRule -Group 'Game UI Studio' -ErrorAction SilentlyContinue |
    Where-Object { $expectedNames -notcontains $_.Name })
if ($unexpectedRules.Count -gt 0) { exit 1 }
foreach ($expected in $expectedRules) {
    $rule = Get-NetFirewallRule -Name $expected.Name -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $rule -or $rule.DisplayName -ne $expected.DisplayName -or $rule.Enabled -ne 'True' -or $rule.Direction -ne 'Inbound' -or $rule.Action -ne 'Allow') { exit 1 }
    $portFilter = $rule | Get-NetFirewallPortFilter
    $addressFilter = $rule | Get-NetFirewallAddressFilter
    $appFilter = $rule | Get-NetFirewallApplicationFilter
    $interfaceFilter = $rule | Get-NetFirewallInterfaceFilter
    if ($portFilter.Protocol -ne 'TCP' -or @($portFilter.LocalPort) -notcontains "$($expected.Port)") { exit 1 }
    if ($expected.Program -and $appFilter.Program -ne $expected.Program) { exit 1 }
    $localMatched = $false
    foreach ($candidate in @($addressFilter.LocalAddress)) {
        if ($candidate -eq $expected.LocalAddress -or $candidate.StartsWith("$($expected.LocalAddress)/")) { $localMatched = $true; break }
    }
    if (-not $localMatched) { exit 1 }
    if (@($interfaceFilter.InterfaceAlias) -notcontains $expected.InterfaceAlias) { exit 1 }
    $addressMatched = $false
    foreach ($candidate in @($addressFilter.RemoteAddress)) {
        if ($remoteAddresses -contains $candidate) { $addressMatched = $true; break }
    }
    if (-not $addressMatched) { exit 1 }
}
exit 0
""";
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add(script);
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("无法读取防火墙状态。");
        await process.WaitForExitAsync(cancellationToken);
        return process.ExitCode == 0;
    }

    public async Task<bool> HasAnyRulesAsync(CancellationToken cancellationToken = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add("if (@(Get-NetFirewallRule -DisplayName 'Game UI Studio *' -ErrorAction SilentlyContinue).Count -gt 0 -or @(Get-NetFirewallRule -Group 'Game UI Studio' -ErrorAction SilentlyContinue).Count -gt 0) { exit 0 }; exit 1");
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("无法读取防火墙状态。");
        await process.WaitForExitAsync(cancellationToken);
        return process.ExitCode == 0;
    }

    public async Task ApplyAsync(HostConfig config, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(config.LanInterfaceAlias) || string.IsNullOrWhiteSpace(config.LanSubnet))
        {
            throw new InvalidOperationException("局域网接口或子网为空，无法创建防火墙规则。");
        }
        await RunElevatedAsync(config, remove: false, "防火墙配置", cancellationToken);
    }

    public async Task RemoveAsync(HostConfig config, CancellationToken cancellationToken = default)
    {
        await RunElevatedAsync(config, remove: true, "防火墙规则移除", cancellationToken);
    }

    private async Task RunElevatedAsync(HostConfig config, bool remove, string action, CancellationToken cancellationToken)
    {
        if (!File.Exists(AppPaths.FirewallScript))
            throw new FileNotFoundException($"防火墙脚本不存在：{AppPaths.FirewallScript}");

        Directory.CreateDirectory(AppPaths.LogsDirectory);
        var logPath = Path.Combine(AppPaths.LogsDirectory, $"firewall-{(remove ? "remove" : "apply")}-{DateTime.Now:yyyyMMdd-HHmmss}.log");
        var (hostProgram, comfyProgram) = remove
            ? ("", "")
            : await GetRuleProgramsAsync(config, cancellationToken);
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
            "-LocalAddress", config.LanAddress,
            "-Ports", $"{config.ComfyUiPort},{config.DistributionPort},{Workbench.StudioServer.PreferredPort}",
            "-ComfyPort", config.ComfyUiPort.ToString(),
            "-HostProgram", hostProgram,
            "-ComfyProgram", comfyProgram,
            "-LogPath", logPath,
        };
        if (remove)
            arguments = arguments.Append("-Remove").ToArray();
        psi.Arguments = string.Join(" ", arguments.Select(value => $"\"{value.Replace("\"", "\\\"")}\""));
        Process? process;
        try
        {
            process = Process.Start(psi);
        }
        catch (System.ComponentModel.Win32Exception error) when (error.NativeErrorCode == 1223)
        {
            throw new OperationCanceledException($"已取消管理员授权，{action}未执行。", error);
        }

        using (process)
        {
            if (process is null) throw new InvalidOperationException("无法启动管理员防火墙配置。");
            await process.WaitForExitAsync(cancellationToken);
            if (process.ExitCode != 0)
            {
                var detail = File.Exists(logPath) ? File.ReadAllText(logPath).Trim() : "";
                throw new InvalidOperationException(
                    string.IsNullOrWhiteSpace(detail)
                        ? $"{action}失败，退出码 {process.ExitCode}。"
                        : $"{action}失败：{detail}");
            }

            if (remove)
            {
                if (await HasAnyRulesAsync(cancellationToken))
                    throw new InvalidOperationException("防火墙规则移除后仍有残留。");
            }
            else if (!await IsConfiguredAsync(config, cancellationToken))
            {
                throw new InvalidOperationException("防火墙规则写入后校验失败。");
            }
        }
    }

    private static IEnumerable<string> GetRemoteAddressVariants(string subnet)
    {
        yield return subnet;
        var parts = subnet.Split('/', 2);
        if (parts.Length != 2) yield break;
        if (!IPAddress.TryParse(parts[0], out var network)) yield break;
        if (!int.TryParse(parts[1], out var prefix) || prefix is < 0 or > 32) yield break;

        var maskValue = prefix == 0 ? 0u : uint.MaxValue << (32 - prefix);
        var mask = new IPAddress(new[]
        {
            (byte)(maskValue >> 24),
            (byte)(maskValue >> 16),
            (byte)(maskValue >> 8),
            (byte)maskValue,
        });
        yield return $"{network}/{mask}";
    }

    private static async Task<(string HostProgram, string ComfyProgram)> GetRuleProgramsAsync(
        HostConfig config,
        CancellationToken cancellationToken)
    {
        var hostProgram = Environment.ProcessPath ??
                          Path.Combine(AppContext.BaseDirectory, "GameUIStudioHost.exe");
        var listening = await TryGetListeningProcessAsync(config.ComfyUiPort, cancellationToken);
        ComfyUiInstallation? installation = null;
        try { installation = ComfyUiService.Locate(config); } catch { }
        var comfyProgram = installation?.PythonExecutable ?? "";
        if (string.IsNullOrWhiteSpace(comfyProgram) || !File.Exists(comfyProgram))
            throw new InvalidOperationException("无法确定 ComfyUI 的可执行文件，已拒绝创建端口级放行规则。");
        if (listening is not null)
        {
            var commandMatches = installation is not null &&
                                 listening.CommandLine.Contains(installation.PythonExecutable, StringComparison.OrdinalIgnoreCase) &&
                                 listening.CommandLine.Contains(installation.MainScript, StringComparison.OrdinalIgnoreCase);
            var pathMatches = string.Equals(
                Path.GetFullPath(listening.Path),
                Path.GetFullPath(comfyProgram),
                StringComparison.OrdinalIgnoreCase);
            if (!commandMatches && !pathMatches)
            {
                throw new InvalidOperationException(
                    $"端口 {config.ComfyUiPort} 当前由其他程序占用：{listening.Path}。请关闭该程序或修正 ComfyUI 安装目录后重试。");
            }
        }
        return (hostProgram, comfyProgram);
    }

    private static string EscapePowerShellValue(string value) =>
        value.Replace("'", "''", StringComparison.Ordinal);

    private static async Task<ListeningProcess?> TryGetListeningProcessAsync(int port, CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add($$"""
$connection = Get-NetTCPConnection -State Listen -LocalPort {{port}} -ErrorAction SilentlyContinue | Select-Object -First 1
if ($connection) {
    $process = Get-CimInstance Win32_Process -Filter "ProcessId=$($connection.OwningProcess)" -ErrorAction SilentlyContinue
    if ($process) {
        [pscustomobject]@{
            Path = try { (Get-Process -Id $connection.OwningProcess -ErrorAction Stop).Path } catch { "" }
            CommandLine = $process.CommandLine
        } | ConvertTo-Json -Compress
    }
}
""");
        using var process = Process.Start(psi);
        if (process is null) return null;
        var output = await process.StandardOutput.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        var json = output.Trim();
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<ListeningProcess>(json); } catch { return null; }
    }

    private sealed record ListeningProcess(string Path, string CommandLine);
}

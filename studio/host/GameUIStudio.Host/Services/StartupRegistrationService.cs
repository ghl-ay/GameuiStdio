using Microsoft.Win32;

namespace GameUIStudio.Host.Services;

/// <summary>
/// 当前用户级开机自启。只写 HKCU 的 Run 项，不需要管理员权限，
/// 同时也允许用户在 Windows 任务管理器 > 启动应用里单独禁用。
/// </summary>
public sealed class StartupRegistrationService
{
    public const string ValueName = "GameUIStudioHost";
    public const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string BackgroundArgument = "--background";
    private readonly string _runKeyPath;

    public StartupRegistrationService(string? runKeyPath = null)
    {
        _runKeyPath = runKeyPath ?? RunKeyPath;
    }

    public string? GetCommand()
    {
        using var key = Registry.CurrentUser.OpenSubKey(_runKeyPath, writable: false);
        return key?.GetValue(ValueName) as string;
    }

    public bool IsRegistered() => !string.IsNullOrWhiteSpace(GetCommand());

    public bool IsCurrentExecutableRegistered(string? executablePath = null)
    {
        var command = GetCommand();
        return CommandTargetsExecutable(command, executablePath ?? CurrentExecutablePath()) &&
               HasBackgroundArgument(command);
    }

    /// <summary>
    /// 已加入启动项但程序被移动或复制后，把命令修复为当前 exe。
    /// 返回是否发生了修复。
    /// </summary>
    public bool RepairIfNeeded(string? executablePath = null)
    {
        var command = GetCommand();
        if (string.IsNullOrWhiteSpace(command)) return false;

        var expected = BuildCommand(executablePath ?? CurrentExecutablePath());
        if (string.Equals(command.Trim(), expected, StringComparison.OrdinalIgnoreCase)) return false;

        SetEnabled(true, executablePath);
        return true;
    }

    public void SetEnabled(bool enabled, string? executablePath = null)
    {
        if (enabled)
        {
            using var key = Registry.CurrentUser.CreateSubKey(_runKeyPath, writable: true)
                ?? throw new InvalidOperationException("无法打开当前用户的启动项注册表。");
            key.SetValue(ValueName, BuildCommand(executablePath ?? CurrentExecutablePath()), RegistryValueKind.String);
            return;
        }

        using var existing = Registry.CurrentUser.OpenSubKey(_runKeyPath, writable: true);
        if (existing?.GetValue(ValueName) is not null)
            existing.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    public static string BuildCommand(string executablePath)
    {
        var fullPath = Path.GetFullPath(executablePath);
        return $"\"{fullPath}\" {BackgroundArgument}";
    }

    public static bool IsBackgroundLaunch(IEnumerable<string> arguments) =>
        arguments.Any(argument => string.Equals(argument, BackgroundArgument, StringComparison.OrdinalIgnoreCase));

    public static bool CommandTargetsExecutable(string? command, string executablePath)
    {
        var target = ExtractExecutablePath(command);
        if (target is null) return false;

        try
        {
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return string.Equals(
                Path.GetFullPath(target).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                Path.GetFullPath(executablePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                comparison);
        }
        catch
        {
            return false;
        }
    }

    public static bool HasBackgroundArgument(string? command) =>
        command is not null &&
        command.Split('"', StringSplitOptions.RemoveEmptyEntries)
            .SelectMany(part => part.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Any(part => string.Equals(part, BackgroundArgument, StringComparison.OrdinalIgnoreCase));

    public static string? ExtractExecutablePath(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        var value = command.Trim();
        if (value[0] == '"')
        {
            var end = value.IndexOf('"', 1);
            return end > 1 ? value[1..end] : null;
        }

        var separator = value.IndexOfAny(new[] { ' ', '\t' });
        return separator > 0 ? value[..separator] : value;
    }

    public static string CurrentExecutablePath() =>
        Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "GameUIStudioHost.exe");
}

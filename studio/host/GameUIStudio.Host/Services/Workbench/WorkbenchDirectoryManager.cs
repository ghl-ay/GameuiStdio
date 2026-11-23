using System.IO;

namespace GameUIStudio.Host.Services.Workbench;

/// <summary>
/// Workbench 根目录切换的校验与原子复制。
/// 目标目录必须为空，复制完成后再替换目标，避免只复制一半的数据被当成有效工作区。
/// </summary>
public static class WorkbenchDirectoryManager
{
    public static string ValidateSwitch(string sourceDirectory, string targetDirectory)
    {
        if (string.IsNullOrWhiteSpace(sourceDirectory))
            throw new InvalidOperationException("当前工作区目录为空。");
        if (string.IsNullOrWhiteSpace(targetDirectory))
            throw new InvalidOperationException("请输入新的输出目录。");

        var source = Normalize(sourceDirectory);
        var target = ValidateConfiguredDirectory(targetDirectory);
        if (!Directory.Exists(source))
            throw new DirectoryNotFoundException($"当前工作区目录不存在：{source}");
        if (string.Equals(source, target, PathComparison))
            throw new InvalidOperationException("新输出目录不能与当前目录相同。");
        if (IsSameOrDescendant(target, source))
            throw new InvalidOperationException("新输出目录不能位于当前工作区内部。");
        if (IsSameOrDescendant(source, target))
            throw new InvalidOperationException("当前工作区不能位于新输出目录内部。");
        if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
            throw new InvalidOperationException("新输出目录必须为空，避免覆盖已有文件。");
        return target;
    }

    public static string ValidateConfiguredDirectory(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
            throw new InvalidOperationException("请输入新的输出目录。");
        var path = Normalize(directory);
        if (IsRoot(path))
            throw new InvalidOperationException("不能将磁盘根目录作为工作区输出目录。");
        if (File.Exists(path))
            throw new InvalidOperationException("输出目录是一个文件，请选择文件夹。");
        var parent = Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(parent))
            throw new InvalidOperationException("输出目录缺少有效的上级目录。");
        if (File.Exists(parent))
            throw new InvalidOperationException("输出目录的上级路径是一个文件。");
        return path;
    }

    public static async Task CopyAtomicAsync(string sourceDirectory, string targetDirectory, CancellationToken cancellationToken = default)
    {
        var source = Normalize(sourceDirectory);
        var target = Normalize(targetDirectory);
        var parent = Path.GetDirectoryName(target)
                     ?? throw new InvalidOperationException("新输出目录缺少有效的上级目录。");
        Directory.CreateDirectory(parent);

        var staging = Path.Combine(parent, $".{Path.GetFileName(target)}.tmp-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(staging);
            var directories = Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories).ToList();
            foreach (var directory in directories)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(source, directory);
                Directory.CreateDirectory(Path.Combine(staging, relative));
            }

            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(source, file);
                var destination = Path.Combine(staging, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                await using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 128 * 1024, useAsync: true);
                await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, useAsync: true);
                await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
                File.SetLastWriteTimeUtc(destination, File.GetLastWriteTimeUtc(file));
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (Directory.Exists(target))
            {
                if (Directory.EnumerateFileSystemEntries(target).Any())
                    throw new InvalidOperationException("新输出目录在复制期间出现了其他文件，已取消切换。");
                Directory.Delete(target, recursive: false);
            }
            Directory.Move(staging, target);
        }
        catch
        {
            TryDeleteDirectory(staging);
            throw;
        }
    }

    public static void CleanupFailedTarget(string targetDirectory)
    {
        if (string.IsNullOrWhiteSpace(targetDirectory)) return;
        try
        {
            TryDeleteDirectory(Normalize(targetDirectory));
        }
        catch
        {
            // 清理失败不覆盖目录切换的原始异常。
        }
    }

    private static string Normalize(string path)
    {
        var full = Path.GetFullPath(path.Trim());
        return IsRoot(full)
            ? full
            : full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static bool IsRoot(string path)
    {
        var root = Path.GetPathRoot(path);
        return !string.IsNullOrWhiteSpace(root) &&
               string.Equals(
                   Path.TrimEndingDirectorySeparator(path),
                   Path.TrimEndingDirectorySeparator(root),
                   PathComparison);
    }

    private static bool IsSameOrDescendant(string candidate, string parent)
    {
        var candidatePath = candidate.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var parentPath = parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return candidatePath.StartsWith(parentPath, PathComparison);
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch
        {
            // 清理临时目录失败不覆盖原始异常。
        }
    }
}

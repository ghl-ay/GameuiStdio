namespace GameUIStudio.Host.Services;

public sealed class WorkflowInstaller
{
    public static readonly IReadOnlyList<string> QwenWorkflowFiles = new[]
    {
        "qwen21_t2i.json",
        "qwen21_image_edit.json",
    };

    public sealed record InstallResult(int Copied, int BackedUp, string TargetDirectory);

    public InstallResult Install(string comfyUiRoot, string? sourceDirectory = null)
    {
        sourceDirectory ??= AppPaths.WorkflowsDirectory;
        if (!Directory.Exists(sourceDirectory))
        {
            throw new DirectoryNotFoundException($"随包 workflow 目录不存在：{sourceDirectory}");
        }
        var target = FindTarget(comfyUiRoot);
        Directory.CreateDirectory(target);
        var backup = target.TrimEnd('\\', '/') + ".bak-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var copied = 0;
        var backedUp = 0;
        foreach (var fileName in QwenWorkflowFiles)
        {
            var source = Path.Combine(sourceDirectory, fileName);
            if (!File.Exists(source))
            {
                throw new FileNotFoundException($"缺少 Qwen workflow：{source}");
            }
            var destination = Path.Combine(target, fileName);
            if (File.Exists(destination))
            {
                Directory.CreateDirectory(backup);
                File.Copy(destination, Path.Combine(backup, fileName), overwrite: true);
                backedUp++;
            }
            File.Copy(source, destination, overwrite: true);
            copied++;
        }
        return new InstallResult(copied, backedUp, target);
    }

    public static string FindTarget(string comfyUiRoot)
    {
        var root = Path.GetFullPath(comfyUiRoot);
        foreach (var candidate in new[]
                 {
                     Path.Combine(root, "ComfyUI", "user", "default", "workflows"),
                     Path.Combine(root, "user", "default", "workflows"),
                 })
        {
            if (Directory.Exists(candidate)) return candidate;
        }
        var desktop = Path.Combine(root, "ComfyUI", "user", "default", "workflows");
        if (Directory.Exists(Path.Combine(root, "ComfyUI"))) return desktop;
        return Path.Combine(root, "user", "default", "workflows");
    }
}

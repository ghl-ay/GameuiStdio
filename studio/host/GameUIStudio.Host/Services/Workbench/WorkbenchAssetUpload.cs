namespace GameUIStudio.Host.Services.Workbench;

/// <summary>
/// 上传校验与落盘的共享逻辑：HTTP multipart 端点与 MCP base64 工具共用同一套规则。
/// 校验失败抛 <see cref="InvalidOperationException"/>（HTTP 全局处理器转 400，MCP 转 isError）。
/// </summary>
public static class WorkbenchAssetUpload
{
    public const long MaxBytes = 50 * 1024 * 1024;
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".webp" };

    public static StudioAssetDto SaveFromBytes(
        WorkbenchStore store,
        string projectId,
        string kind,
        string originalFileName,
        byte[] data,
        Dictionary<string, object?>? metadata = null)
    {
        if (store.GetProject(projectId) is null)
            throw new InvalidOperationException("项目不存在。");
        if (data.Length == 0)
            throw new InvalidOperationException("请选择要上传的图片。");
        if (data.Length > MaxBytes)
            throw new InvalidOperationException("图片不能超过 50MB。");

        var extension = Path.GetExtension(originalFileName).ToLowerInvariant();
        if (!AllowedExtensions.Contains(extension))
            throw new InvalidOperationException("仅支持 PNG、JPG、WEBP 图片。");

        var directory = store.GetAssetDirectory(projectId);
        Directory.CreateDirectory(directory);
        var safeStem = SanitizeStem(Path.GetFileNameWithoutExtension(originalFileName));
        var fileName = $"upload_{DateTime.Now:yyyyMMdd-HHmmss}_{safeStem}_{Guid.NewGuid().ToString("N")[..8]}{extension}";
        var path = Path.Combine(directory, fileName);
        File.WriteAllBytes(path, data);

        var mime = extension switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            _ => "image/png",
        };
        int? width;
        int? height;
        try
        {
            var size = WorkbenchImageTools.GetDimensions(path);
            width = size.Width;
            height = size.Height;
        }
        catch
        {
            try { File.Delete(path); } catch { }
            throw new InvalidOperationException("无法识别该图片，请换一张文件。");
        }

        return store.AddAsset(new StudioAssetRecord
        {
            Id = WorkbenchStore.NewId("ast"),
            ProjectId = projectId,
            Name = string.IsNullOrWhiteSpace(originalFileName) ? "上传参考图" : Path.GetFileNameWithoutExtension(originalFileName),
            Kind = string.IsNullOrWhiteSpace(kind) ? "reference" : kind,
            FileName = fileName,
            FilePath = path,
            MimeType = mime,
            Width = width,
            Height = height,
            FileSize = new FileInfo(path).Length,
            Metadata = new Dictionary<string, object?>(metadata ?? new Dictionary<string, object?>())
            {
                ["originalName"] = originalFileName,
            },
            CreatedAt = WorkbenchStore.Now(),
        });
    }

    private static string SanitizeStem(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(value.Select(ch => invalid.Contains(ch) ? '-' : ch).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(clean) ? "image" : clean[..Math.Min(32, clean.Length)];
    }
}

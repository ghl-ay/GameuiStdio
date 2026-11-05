using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace GameUIStudio.Host.Services.Workbench;

public static class WorkbenchImageTools
{
    public static (int Width, int Height) GetDimensions(string path)
    {
        using var image = Image.FromFile(path);
        return (image.Width, image.Height);
    }

    public static Task UpscaleAsync(string sourcePath, string outputPath, double scale, CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var source = Image.FromFile(sourcePath);
            var factor = Math.Clamp(scale <= 0 ? 4 : scale, 1, 8);
            var width = Math.Max(1, (int)Math.Round(source.Width * factor));
            var height = Math.Max(1, (int)Math.Round(source.Height * factor));
            if ((long)width * height > 120_000_000)
                throw new InvalidOperationException("放大后的像素数过大，请降低倍率或先缩小原图。");

            using var target = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            target.SetResolution(source.HorizontalResolution, source.VerticalResolution);
            using var graphics = Graphics.FromImage(target);
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.CompositingQuality = CompositingQuality.HighQuality;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.SmoothingMode = SmoothingMode.HighQuality;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using var attributes = new ImageAttributes();
            attributes.SetWrapMode(WrapMode.TileFlipXY);
            graphics.DrawImage(source, new Rectangle(0, 0, width, height), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
            target.Save(outputPath, ImageFormat.Png);
        }, cancellationToken);
    }

    public static Task CropAsync(string sourcePath, string outputPath, RegionRect region, CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var source = Image.FromFile(sourcePath);
            var rect = ToRectangle(source.Width, source.Height, region, minimumSize: 32);
            using var target = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
            using var graphics = Graphics.FromImage(target);
            graphics.DrawImage(source, new Rectangle(0, 0, rect.Width, rect.Height), rect, GraphicsUnit.Pixel);
            target.Save(outputPath, ImageFormat.Png);
        }, cancellationToken);
    }

    public static Task CompositeAsync(string sourcePath, string patchPath, string outputPath, RegionRect region, CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var source = Image.FromFile(sourcePath);
            using var patch = Image.FromFile(patchPath);
            var rect = ToRectangle(source.Width, source.Height, region, minimumSize: 32);
            using var target = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
            using var graphics = Graphics.FromImage(target);
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.CompositingQuality = CompositingQuality.HighQuality;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(source, new Rectangle(0, 0, source.Width, source.Height));
            graphics.DrawImage(patch, rect);
            target.Save(outputPath, ImageFormat.Png);
        }, cancellationToken);
    }

    private static Rectangle ToRectangle(int width, int height, RegionRect region, int minimumSize)
    {
        var x = (int)Math.Round(Math.Clamp(region.X, 0, 0.99) * width);
        var y = (int)Math.Round(Math.Clamp(region.Y, 0, 0.99) * height);
        var w = (int)Math.Round(Math.Clamp(region.Width, 0.02, 1) * width);
        var h = (int)Math.Round(Math.Clamp(region.Height, 0.02, 1) * height);
        w = Math.Clamp(w, minimumSize, width - x);
        h = Math.Clamp(h, minimumSize, height - y);
        return new Rectangle(x, y, w, h);
    }
}
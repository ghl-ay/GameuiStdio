using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace GameUIStudio.Host.Services.Workbench;

public static class WorkbenchImageTools
{
    public static (int Width, int Height) GetDimensions(string path)
    {
        using var image = Image.FromFile(path);
        return (image.Width, image.Height);
    }

    public static string DescribeInpaintStyle(string sourcePath)
    {
        using var image = Image.FromFile(sourcePath);
        var scale = Math.Min(1d, 256d / Math.Max(1, Math.Max(image.Width, image.Height)));
        var width = Math.Max(1, (int)Math.Round(image.Width * scale));
        var height = Math.Max(1, (int)Math.Round(image.Height * scale));
        using var bitmap = NormalizeBitmap(image, width, height);
        var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var buckets = new Dictionary<int, int[]>();
        var accentBuckets = new Dictionary<int, int[]>();
        var hueWeights = new double[12];
        double luminanceSum = 0;
        double luminanceSquares = 0;
        double saturationSum = 0;
        var sampleCount = 0;
        try
        {
            var stride = Math.Abs(data.Stride);
            var pixels = new byte[stride * height];
            Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var offset = y * stride + x * 4;
                    var b = pixels[offset] / 255d;
                    var g = pixels[offset + 1] / 255d;
                    var r = pixels[offset + 2] / 255d;
                    var max = Math.Max(r, Math.Max(g, b));
                    var min = Math.Min(r, Math.Min(g, b));
                    var delta = max - min;
                    var luminance = 0.2126 * r + 0.7152 * g + 0.0722 * b;
                    var saturation = max <= 0 ? 0 : delta / max;
                    luminanceSum += luminance;
                    luminanceSquares += luminance * luminance;
                    saturationSum += saturation;
                    sampleCount++;

                    if (max > 0.035)
                    {
                        var key = ((pixels[offset + 2] >> 4) << 8) | ((pixels[offset + 1] >> 4) << 4) | (pixels[offset] >> 4);
                        var bucket = Bucket(buckets, key);
                        bucket[0] += pixels[offset + 2];
                        bucket[1] += pixels[offset + 1];
                        bucket[2] += pixels[offset];
                        bucket[3]++;
                        if (saturation > 0.24 && max > 0.18)
                        {
                            var accent = Bucket(accentBuckets, key);
                            accent[0] += pixels[offset + 2];
                            accent[1] += pixels[offset + 1];
                            accent[2] += pixels[offset];
                            accent[3]++;
                            var hue = HueBucket(r, g, b, max, delta);
                            if (hue >= 0) hueWeights[hue] += saturation * (0.25 + luminance);
                        }
                    }
                }
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        if (sampleCount == 0) return "Match the source image's exact palette, lighting, texture and level of detail.";
        var colors = new List<Color>();
        AddAccentColors(colors, accentBuckets, 6);
        AddPaletteColors(colors, buckets, 8);
        if (colors.Count == 0) colors.Add(Color.Black);
        var palette = string.Join(", ", colors.Take(8).Select(color => $"#{color.R:X2}{color.G:X2}{color.B:X2}"));
        var accentNames = Enumerable.Range(0, hueWeights.Length)
            .OrderByDescending(index => hueWeights[index])
            .Where(index => hueWeights[index] > 0.01)
            .Select(HueName)
            .Distinct()
            .Take(3)
            .ToList();
        var averageLuminance = luminanceSum / sampleCount;
        var contrast = Math.Sqrt(Math.Max(0, luminanceSquares / sampleCount - averageLuminance * averageLuminance));
        var averageSaturation = saturationSum / sampleCount;
        var tone = averageLuminance < 0.24 ? "low-key dark lighting"
            : averageLuminance < 0.48 ? "mid-dark lighting"
            : averageLuminance < 0.72 ? "balanced lighting"
            : "bright lighting";
        tone += contrast > 0.15 ? ", high contrast"
            : contrast > 0.07 ? ", moderately high contrast"
            : ", soft low contrast";
        tone += averageSaturation > 0.32 ? ", rich saturated color" : averageSaturation < 0.16 ? ", muted color" : "";
        var accentText = accentNames.Count == 0 ? "" : $" Prominent accent hues: {string.Join(" and ", accentNames)}.";
        var colorDirective = accentNames.Count == 0
            ? "Preserve the source's neutral tonal range and contrast. "
            : "Use those accent hues visibly on the replacement as directional rim lighting and color bounce, especially on its silhouette and shadow side. Avoid neutral white or gray lighting. ";
        return $"Match the source image's exact palette and rendering: dominant colors {palette}.{accentText} Use {tone}. " +
            colorDirective +
            "Apply the scene's local color spill, rim lighting, shadows and texture to the replacement. " +
            "Do not use neutral studio lighting or a plain white background.";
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

    public static Task CreateInpaintMaskAsync(
        string sourcePath,
        string maskPath,
        RegionRect region,
        int blurRadius,
        CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var source = Image.FromFile(sourcePath);
            var width = source.Width;
            var height = source.Height;
            var rect = ToRectangle(width, height, region, minimumSize: 32);

            var alpha = new byte[width * height];
            for (var y = rect.Top; y < rect.Bottom; y++)
            {
                var row = y * width;
                for (var x = rect.Left; x < rect.Right; x++) alpha[row + x] = 255;
            }
            alpha = BoxBlur(alpha, width, height, Math.Clamp(blurRadius, 0, 64));

            using var mask = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            var data = mask.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                var pixels = new byte[Math.Abs(data.Stride) * height];
                for (var i = 0; i < alpha.Length; i++)
                {
                    var value = alpha[i];
                    var offset = i * 4;
                    pixels[offset] = value;
                    pixels[offset + 1] = value;
                    pixels[offset + 2] = value;
                    pixels[offset + 3] = 255;
                }
                Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
            }
            finally
            {
                mask.UnlockBits(data);
            }
            mask.Save(maskPath, ImageFormat.Png);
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

    public static Task CompositeWithMaskAsync(
        string sourcePath,
        string generatedPath,
        string maskPath,
        string outputPath,
        CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var sourceImage = Image.FromFile(sourcePath);
            var width = sourceImage.Width;
            var height = sourceImage.Height;
            using var source = NormalizeBitmap(sourceImage, width, height);
            using var generatedImage = Image.FromFile(generatedPath);
            using var generated = NormalizeBitmap(generatedImage, width, height);
            using var maskImage = Image.FromFile(maskPath);
            using var mask = NormalizeBitmap(maskImage, width, height);
            using var output = new Bitmap(width, height, PixelFormat.Format32bppArgb);

            var sourceData = source.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var generatedData = generated.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var maskData = mask.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var outputData = output.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                var length = Math.Abs(sourceData.Stride) * height;
                var sourcePixels = new byte[length];
                var generatedPixels = new byte[length];
                var maskPixels = new byte[length];
                var outputPixels = new byte[length];
                Marshal.Copy(sourceData.Scan0, sourcePixels, 0, length);
                Marshal.Copy(generatedData.Scan0, generatedPixels, 0, length);
                Marshal.Copy(maskData.Scan0, maskPixels, 0, length);
                for (var offset = 0; offset < length; offset += 4)
                {
                    var alpha = maskPixels[offset + 2] / 255f;
                    outputPixels[offset] = Blend(sourcePixels[offset], generatedPixels[offset], alpha);
                    outputPixels[offset + 1] = Blend(sourcePixels[offset + 1], generatedPixels[offset + 1], alpha);
                    outputPixels[offset + 2] = Blend(sourcePixels[offset + 2], generatedPixels[offset + 2], alpha);
                    outputPixels[offset + 3] = 255;
                }
                Marshal.Copy(outputPixels, 0, outputData.Scan0, outputPixels.Length);
            }
            finally
            {
                source.UnlockBits(sourceData);
                generated.UnlockBits(generatedData);
                mask.UnlockBits(maskData);
                output.UnlockBits(outputData);
            }
            output.Save(outputPath, ImageFormat.Png);
        }, cancellationToken);
    }

    public sealed record OutpaintLayout(int Width, int Height, Rectangle SourceRect, string BasePath, string MaskPath);

    public static (int Width, int Height, Rectangle SourceRect) CalculateOutpaintLayout(int sourceWidth, int sourceHeight, string? ratio)
    {
        var (ratioWidth, ratioHeight) = (ratio ?? "16:9").Trim() switch
        {
            "1:1" => (1, 1),
            "4:3" => (4, 3),
            "3:4" => (3, 4),
            "9:16" => (9, 16),
            _ => (16, 9),
        };
        var targetAspect = ratioWidth / (double)ratioHeight;
        var sourceAspect = sourceWidth / (double)sourceHeight;
        var width = sourceWidth;
        var height = sourceHeight;
        if (sourceAspect < targetAspect) width = (int)Math.Round(sourceHeight * targetAspect);
        else if (sourceAspect > targetAspect) height = (int)Math.Round(sourceWidth / targetAspect);
        width = Math.Max(8, (int)Math.Ceiling(width / 8d) * 8);
        height = Math.Max(8, (int)Math.Ceiling(height / 8d) * 8);
        var x = Math.Max(0, (width - sourceWidth) / 2);
        var y = Math.Max(0, (height - sourceHeight) / 2);
        return (width, height, new Rectangle(x, y, sourceWidth, sourceHeight));
    }

    public static Task<OutpaintLayout> PrepareOutpaintAsync(
        string sourcePath,
        string basePath,
        string maskPath,
        string? ratio,
        CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var source = Image.FromFile(sourcePath);
            var (width, height, sourceRect) = CalculateOutpaintLayout(source.Width, source.Height, ratio);
            using var baseImage = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using (var graphics = Graphics.FromImage(baseImage))
            {
                graphics.CompositingMode = CompositingMode.SourceCopy;
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                // 扩展区用镜像瓦片填充：整图拉伸会把主体压扁复制到边框（模型会照抄这种坏先验），
                // 镜像能延续边缘结构，给模型一个自然可延展的起点。
                var tilesLeft = (int)Math.Ceiling(sourceRect.X / (double)source.Width);
                var tilesRight = (int)Math.Ceiling((width - sourceRect.X) / (double)source.Width);
                var tilesUp = (int)Math.Ceiling(sourceRect.Y / (double)source.Height);
                var tilesDown = (int)Math.Ceiling((height - sourceRect.Y) / (double)source.Height);
                for (var ty = -tilesUp; ty <= tilesDown; ty++)
                {
                    for (var tx = -tilesLeft; tx <= tilesRight; tx++)
                    {
                        if (tx == 0 && ty == 0) continue;
                        var flipX = Mod(tx, 2) == 1 ? -1 : 1;
                        var flipY = Mod(ty, 2) == 1 ? -1 : 1;
                        var state = graphics.Save();
                        graphics.TranslateTransform(
                            sourceRect.X + tx * source.Width + (flipX < 0 ? source.Width : 0),
                            sourceRect.Y + ty * source.Height + (flipY < 0 ? source.Height : 0));
                        graphics.ScaleTransform(flipX, flipY);
                        graphics.DrawImage(source, 0, 0);
                        graphics.Restore(state);
                    }
                }
                graphics.DrawImage(source, sourceRect);
            }
            baseImage.Save(basePath, ImageFormat.Png);

            var mask = new byte[width * height];
            for (var y = 0; y < height; y++)
            {
                var row = y * width;
                for (var x = 0; x < width; x++)
                {
                    mask[row + x] = sourceRect.Contains(x, y) ? (byte)0 : (byte)255;
                }
            }
            var feather = Math.Clamp((int)Math.Round(Math.Min(source.Width, source.Height) * 0.015), 6, 24);
            mask = BoxBlur(mask, width, height, feather);
            using var maskImage = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            var data = maskImage.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                var pixels = new byte[Math.Abs(data.Stride) * height];
                for (var i = 0; i < mask.Length; i++)
                {
                    var offset = i * 4;
                    pixels[offset] = pixels[offset + 1] = pixels[offset + 2] = mask[i];
                    pixels[offset + 3] = 255;
                }
                Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
            }
            finally
            {
                maskImage.UnlockBits(data);
            }
            maskImage.Save(maskPath, ImageFormat.Png);
            return new OutpaintLayout(width, height, sourceRect, basePath, maskPath);
        }, cancellationToken);
    }

    public static Task CompositeOutpaintAsync(
        string generatedPath,
        string sourcePath,
        string outputPath,
        Rectangle sourceRect,
        int width,
        int height,
        CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var generatedImage = Image.FromFile(generatedPath);
            using var generated = NormalizeBitmap(generatedImage, width, height);
            using var source = Image.FromFile(sourcePath);
            using var output = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using var graphics = Graphics.FromImage(output);
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.DrawImageUnscaled(generated, 0, 0);
            graphics.DrawImage(source, sourceRect);
            output.Save(outputPath, ImageFormat.Png);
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

    private static int[] Bucket(Dictionary<int, int[]> buckets, int key)
    {
        if (!buckets.TryGetValue(key, out var bucket))
        {
            bucket = new int[4];
            buckets[key] = bucket;
        }
        return bucket;
    }

    private static void AddAccentColors(List<Color> colors, Dictionary<int, int[]> buckets, int limit)
    {
        var candidates = buckets
            .Select(pair =>
            {
                var count = Math.Max(1, pair.Value[3]);
                var color = Color.FromArgb(pair.Value[0] / count, pair.Value[1] / count, pair.Value[2] / count);
                var max = Math.Max(color.R, Math.Max(color.G, color.B)) / 255d;
                var min = Math.Min(color.R, Math.Min(color.G, color.B)) / 255d;
                var delta = max - min;
                var saturation = max <= 0 ? 0 : delta / max;
                var hueBucket = HueBucket(color.R / 255d, color.G / 255d, color.B / 255d, max, delta);
                var score = saturation * (0.2 + max) * Math.Log(count + 1);
                return new { Color = color, Hue = hueBucket < 0 ? "" : HueName(hueBucket), Saturation = saturation, Max = max, Score = score };
            })
            .Where(item => item.Saturation > 0.24 && item.Max > 0.18)
            .GroupBy(item => item.Hue)
            .Select(group => group.OrderByDescending(item => item.Score).First())
            .OrderByDescending(item => item.Score)
            .Take(limit);
        foreach (var candidate in candidates)
        {
            if (colors.All(existing => ColorDistance(existing, candidate.Color) >= 16)) colors.Add(candidate.Color);
        }
    }

    private static void AddPaletteColors(List<Color> colors, Dictionary<int, int[]> buckets, int limit)
    {
        foreach (var pair in buckets.OrderByDescending(item => item.Value[3]).Take(limit))
        {
            var count = Math.Max(1, pair.Value[3]);
            var color = Color.FromArgb(pair.Value[0] / count, pair.Value[1] / count, pair.Value[2] / count);
            if (colors.All(existing => ColorDistance(existing, color) >= 24)) colors.Add(color);
        }
    }

    private static int ColorDistance(Color left, Color right)
    {
        var red = left.R - right.R;
        var green = left.G - right.G;
        var blue = left.B - right.B;
        return (int)Math.Sqrt(red * red + green * green + blue * blue);
    }

    private static int HueBucket(double r, double g, double b, double max, double delta)
    {
        if (delta <= 0.0001) return -1;
        double hue;
        if (Math.Abs(max - r) < 0.0001) hue = 60 * (((g - b) / delta) % 6);
        else if (Math.Abs(max - g) < 0.0001) hue = 60 * ((b - r) / delta + 2);
        else hue = 60 * ((r - g) / delta + 4);
        if (hue < 0) hue += 360;
        return hue switch
        {
            < 15 => 0,
            < 45 => 1,
            < 70 => 2,
            < 90 => 3,
            < 150 => 4,
            < 180 => 5,
            < 205 => 6,
            < 250 => 7,
            < 285 => 8,
            < 325 => 9,
            < 345 => 10,
            _ => 11,
        };
    }

    private static string HueName(int bucket) => bucket switch
    {
        0 => "red",
        1 => "orange",
        2 => "amber",
        3 => "yellow",
        4 => "green",
        5 => "teal",
        6 => "cyan",
        7 => "blue",
        8 => "violet",
        9 => "magenta",
        10 => "rose",
        _ => "crimson",
    };

    /// <summary>周期镜像取模：负数瓦片序号也能得到正确的 0/1 交替。</summary>
    private static int Mod(int value, int modulus)
    {
        return ((value % modulus) + modulus) % modulus;
    }

    private static Rectangle ToRectangle(int width, int height, RegionRect region, int minimumSize)    {
        var x = (int)Math.Round(Math.Clamp(region.X, 0, 0.99) * width);
        var y = (int)Math.Round(Math.Clamp(region.Y, 0, 0.99) * height);
        var w = (int)Math.Round(Math.Clamp(region.Width, 0.02, 1) * width);
        var h = (int)Math.Round(Math.Clamp(region.Height, 0.02, 1) * height);
        w = Math.Clamp(w, minimumSize, width - x);
        h = Math.Clamp(h, minimumSize, height - y);
        return new Rectangle(x, y, w, h);
    }

    private static Bitmap NormalizeBitmap(Image source, int width, int height)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.CompositingMode = CompositingMode.SourceCopy;
        graphics.CompositingQuality = CompositingQuality.HighQuality;
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.DrawImage(source, new Rectangle(0, 0, width, height));
        return bitmap;
    }

    private static byte Blend(byte source, byte generated, float alpha)
    {
        return (byte)Math.Clamp((int)Math.Round(source * (1f - alpha) + generated * alpha), 0, 255);
    }

    private static byte[] BoxBlur(byte[] source, int width, int height, int radius)
    {
        if (radius <= 0) return source;
        var horizontal = new byte[source.Length];
        var output = new byte[source.Length];
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            var sum = 0;
            for (var x = -radius; x <= radius; x++) sum += source[row + Math.Clamp(x, 0, width - 1)];
            for (var x = 0; x < width; x++)
            {
                horizontal[row + x] = (byte)(sum / (radius * 2 + 1));
                var add = Math.Clamp(x + radius + 1, 0, width - 1);
                var remove = Math.Clamp(x - radius, 0, width - 1);
                sum += source[row + add] - source[row + remove];
            }
        }
        for (var x = 0; x < width; x++)
        {
            var sum = 0;
            for (var y = -radius; y <= radius; y++) sum += horizontal[Math.Clamp(y, 0, height - 1) * width + x];
            for (var y = 0; y < height; y++)
            {
                output[y * width + x] = (byte)(sum / (radius * 2 + 1));
                var add = Math.Clamp(y + radius + 1, 0, height - 1);
                var remove = Math.Clamp(y - radius, 0, height - 1);
                sum += horizontal[add * width + x] - horizontal[remove * width + x];
            }
        }
        return output;
    }

}
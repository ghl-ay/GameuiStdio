using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace GameUIStudio.Host.Services.Workbench;

public sealed record UiKitReferenceStyle(
    IReadOnlyList<string> PaletteHex,
    IReadOnlyList<string> AccentHues,
    string ToneDescription,
    UiKitBackdrop RecommendedBackdrop,
    string StylePromptCue);

public sealed record NineSliceMargins(int Left, int Top, int Right, int Bottom);

public sealed record ButtonStatesResult(
    string NormalPath,
    string HoverPath,
    string PressedPath,
    string DisabledPath,
    string StripPath);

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

    public static Task<(int CropWidth, int CropHeight)> CropNormalizedBboxAsync(
        string sourcePath,
        int[] bbox,
        int marginPx,
        string outputPath,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (bbox.Length < 4)
            throw new ArgumentException("bbox must contain 4 coordinates [y0, x0, y1, x1].", nameof(bbox));

        using var raw = new Bitmap(sourcePath);
        using var bitmap = NormalizeBitmap(raw, raw.Width, raw.Height);

        var x0 = Math.Clamp((int)Math.Floor(bbox[1] / 1000.0 * bitmap.Width) - marginPx, 0, Math.Max(0, bitmap.Width - 1));
        var y0 = Math.Clamp((int)Math.Floor(bbox[0] / 1000.0 * bitmap.Height) - marginPx, 0, Math.Max(0, bitmap.Height - 1));
        var x1 = Math.Clamp((int)Math.Ceiling(bbox[3] / 1000.0 * bitmap.Width) + marginPx, x0 + 1, bitmap.Width);
        var y1 = Math.Clamp((int)Math.Ceiling(bbox[2] / 1000.0 * bitmap.Height) + marginPx, y0 + 1, bitmap.Height);

        var cropRect = new Rectangle(x0, y0, Math.Max(1, x1 - x0), Math.Max(1, y1 - y0));
        using var output = new Bitmap(cropRect.Width, cropRect.Height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(output))
        {
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.DrawImage(bitmap, new Rectangle(0, 0, cropRect.Width, cropRect.Height), cropRect, GraphicsUnit.Pixel);
        }

        EnsureParentDirectory(outputPath);
        output.Save(outputPath, ImageFormat.Png);
        return Task.FromResult((output.Width, output.Height));
    }

    public static Task<(int Width, int Height, double ForegroundRatio, bool UsedChromaFallback)> RefineSlotCutoutAsync(
        string slotCropPath,
        string? birefnetCutoutPath,
        UiKitBackdrop backdrop,
        string outputPath,
        int paddingPx = 4,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var rawSource = new Bitmap(slotCropPath);
        using var sourceCrop = NormalizeBitmap(rawSource, rawSource.Width, rawSource.Height);
        var bgColor = SampleOuterBackdropColor(sourceCrop, backdrop);

        var hasBirefnet = !string.IsNullOrWhiteSpace(birefnetCutoutPath) && File.Exists(birefnetCutoutPath);
        Bitmap working;
        var usedFallback = !hasBirefnet;

        if (hasBirefnet)
        {
            using var rawCutout = new Bitmap(birefnetCutoutPath!);
            working = NormalizeBitmap(rawCutout, rawCutout.Width, rawCutout.Height);
            var ratio = MeasureForegroundRatio(working);
            if (ratio < 0.015)
            {
                working.Dispose();
                working = NormalizeBitmap(sourceCrop, sourceCrop.Width, sourceCrop.Height);
                ApplyBorderFloodFillCutout(working, bgColor);
                usedFallback = true;
            }
            else
            {
                if (working.Width == sourceCrop.Width && working.Height == sourceCrop.Height)
                    RestoreEnclosedInteriorHoles(working, sourceCrop, bgColor);
                CleanNeutralBackdropFringe(working, bgColor);
            }
        }
        else
        {
            working = NormalizeBitmap(sourceCrop, sourceCrop.Width, sourceCrop.Height);
            ApplyBorderFloodFillCutout(working, bgColor);
        }

        using (working)
        {
            var finalRatio = MeasureForegroundRatio(working);
            using var trimmed = TrimAlphaWithPadding(working, paddingPx);
            EnsureParentDirectory(outputPath);
            trimmed.Save(outputPath, ImageFormat.Png);
            return Task.FromResult((trimmed.Width, trimmed.Height, finalRatio, usedFallback));
        }
    }

    public static Task ComposeTransparentKitSheetAsync(
        int width,
        int height,
        IReadOnlyList<(string ImagePath, int[] Bbox)> items,
        string outputPath,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var sheet = new Bitmap(Math.Max(16, width), Math.Max(16, height), PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(sheet))
        {
            graphics.Clear(Color.Transparent);
            graphics.CompositingMode = CompositingMode.SourceOver;
            graphics.CompositingQuality = CompositingQuality.HighQuality;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.SmoothingMode = SmoothingMode.HighQuality;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;

            foreach (var (imagePath, bbox) in items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!File.Exists(imagePath) || bbox.Length < 4)
                    continue;

                using var raw = new Bitmap(imagePath);
                using var component = NormalizeBitmap(raw, raw.Width, raw.Height);

                var tx = bbox[1] / 1000.0 * width;
                var ty = bbox[0] / 1000.0 * height;
                var tw = Math.Max(4.0, (bbox[3] - bbox[1]) / 1000.0 * width);
                var th = Math.Max(4.0, (bbox[2] - bbox[0]) / 1000.0 * height);

                var scale = Math.Min(tw / component.Width, th / component.Height);
                var drawW = Math.Max(1f, (float)(component.Width * scale));
                var drawH = Math.Max(1f, (float)(component.Height * scale));
                var drawX = (float)(tx + (tw - drawW) / 2.0);
                var drawY = (float)(ty + (th - drawH) / 2.0);

                graphics.DrawImage(component, drawX, drawY, drawW, drawH);
            }
        }

        EnsureParentDirectory(outputPath);
        sheet.Save(outputPath, ImageFormat.Png);
        return Task.CompletedTask;
    }

    public static UiKitReferenceStyle ExtractUiStyleProfile(string sourcePath)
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
                    if (pixels[offset + 3] < 32)
                        continue;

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
                        if (saturation > 0.22 && max > 0.16)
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

        if (sampleCount == 0)
        {
            return new UiKitReferenceStyle(
                PaletteHex: new[] { "#2E3545", "#D4A84B", "#F2EAD8" },
                AccentHues: Array.Empty<string>(),
                ToneDescription: "balanced contrast",
                RecommendedBackdrop: UiKitBackdrop.LightNeutral,
                StylePromptCue: "Match the reference image's unified material language, crisp highlights, and cohesive game UI palette");
        }

        var colors = new List<Color>();
        AddAccentColors(colors, accentBuckets, 4);
        AddPaletteColors(colors, buckets, 6);
        if (colors.Count == 0) colors.Add(Color.FromArgb(46, 53, 69));
        var paletteHex = colors.Take(6).Select(color => $"#{color.R:X2}{color.G:X2}{color.B:X2}").ToList();
        var accentNames = Enumerable.Range(0, hueWeights.Length)
            .OrderByDescending(index => hueWeights[index])
            .Where(index => hueWeights[index] > 0.01)
            .Select(HueName)
            .Where(name => !string.Equals(name, "magenta", StringComparison.OrdinalIgnoreCase))
            .Distinct()
            .Take(3)
            .ToList();

        var averageLuminance = luminanceSum / sampleCount;
        var contrast = Math.Sqrt(Math.Max(0, luminanceSquares / sampleCount - averageLuminance * averageLuminance));
        var averageSaturation = saturationSum / sampleCount;

        var tone = averageLuminance < 0.28 ? "deep low-key value palette"
            : averageLuminance < 0.56 ? "rich balanced value palette"
            : "bright luminous light-toned value palette";
        tone += contrast > 0.16 ? ", crisp high contrast"
            : contrast > 0.08 ? ", clean sculpted contrast"
            : ", soft harmonious contrast";
        tone += averageSaturation > 0.34 ? ", vibrant saturated accents" : averageSaturation < 0.16 ? ", restrained muted finish" : "";

        var recommendedBackdrop = averageLuminance < 0.62 ? UiKitBackdrop.LightNeutral : UiKitBackdrop.DarkNeutral;
        var accentCue = accentNames.Count > 0 ? $" with {string.Join(" and ", accentNames)} accent trims" : "";
        var stylePromptCue =
            $"Strictly match the reference UI palette ({string.Join(", ", paletteHex)}) and {tone}{accentCue}, preserving cohesive surface finish, border bevels, and lighting direction";

        return new UiKitReferenceStyle(paletteHex, accentNames, tone, recommendedBackdrop, stylePromptCue);
    }

    public static Task PrepareImageOnNeutralBackdropAsync(
        string transparentPngPath,
        UiKitBackdrop backdrop,
        int targetLongEdge,
        string outputPath,
        CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var raw = new Bitmap(transparentPngPath);
            using var source = NormalizeBitmap(raw, raw.Width, raw.Height);

            var edge = Math.Clamp(targetLongEdge, 256, 1536);
            var ratio = source.Width / (double)Math.Max(1, source.Height);
            int canvasW, canvasH;
            if (ratio >= 1.0)
            {
                canvasW = edge;
                canvasH = Math.Max(256, (int)Math.Round(edge / ratio / 16.0) * 16);
            }
            else
            {
                canvasH = edge;
                canvasW = Math.Max(256, (int)Math.Round(edge * ratio / 16.0) * 16);
            }

            var fillColor = backdrop == UiKitBackdrop.DarkNeutral
                ? Color.FromArgb(255, 24, 26, 32)
                : Color.FromArgb(255, 245, 245, 245);

            using var canvas = new Bitmap(canvasW, canvasH, PixelFormat.Format32bppArgb);
            using (var graphics = Graphics.FromImage(canvas))
            {
                graphics.Clear(fillColor);
                graphics.CompositingMode = CompositingMode.SourceOver;
                graphics.CompositingQuality = CompositingQuality.HighQuality;
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.SmoothingMode = SmoothingMode.HighQuality;

                var availW = canvasW * 0.78;
                var availH = canvasH * 0.78;
                var scale = Math.Min(availW / Math.Max(1, source.Width), availH / Math.Max(1, source.Height));
                var drawW = Math.Max(1f, (float)(source.Width * scale));
                var drawH = Math.Max(1f, (float)(source.Height * scale));
                var drawX = (float)((canvasW - drawW) / 2.0);
                var drawY = (float)((canvasH - drawH) / 2.0);
                graphics.DrawImage(source, drawX, drawY, drawW, drawH);
            }

            EnsureParentDirectory(outputPath);
            canvas.Save(outputPath, ImageFormat.Png);
        }, cancellationToken);
    }

    public static bool IsNineSliceSlot(string? slotId)
    {
        if (string.IsNullOrWhiteSpace(slotId)) return false;
        var lower = slotId.ToLowerInvariant();
        return lower.Contains("panel", StringComparison.Ordinal)
            || lower.Contains("card", StringComparison.Ordinal)
            || lower.Contains("btn", StringComparison.Ordinal)
            || lower.Contains("bar", StringComparison.Ordinal)
            || lower.Contains("pill", StringComparison.Ordinal)
            || lower.Contains("header", StringComparison.Ordinal)
            || lower.Contains("tracker", StringComparison.Ordinal)
            || lower.Contains("tag", StringComparison.Ordinal)
            || lower.Contains("banner", StringComparison.Ordinal)
            || lower.Contains("switch", StringComparison.Ordinal);
    }

    public static NineSliceMargins EstimateNineSlice(string pngPath, string? slotId = null)
    {
        using var raw = new Bitmap(pngPath);
        using var bitmap = NormalizeBitmap(raw, raw.Width, raw.Height);
        var w = bitmap.Width;
        var h = bitmap.Height;
        if (w <= 16 || h <= 16)
        {
            var mW = Math.Max(1, w / 4);
            var mH = Math.Max(1, h / 4);
            return new NineSliceMargins(mW, mH, mW, mH);
        }

        var rect = new Rectangle(0, 0, w, h);
        var data = bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var minX = w;
        var minY = h;
        var maxX = -1;
        var maxY = -1;

        var leftCut = 0;
        var rightCut = 0;
        var topCut = 0;
        var bottomCut = 0;

        try
        {
            var bytes = new byte[data.Stride * h];
            Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            for (var y = 0; y < h; y++)
            {
                var row = y * data.Stride;
                for (var x = 0; x < w; x++)
                {
                    if (bytes[row + x * 4 + 3] <= 8) continue;
                    if (x < minX) minX = x;
                    if (y < minY) minY = y;
                    if (x > maxX) maxX = x;
                    if (y > maxY) maxY = y;
                }
            }

            if (maxX <= minX + 4 || maxY <= minY + 4)
                return new NineSliceMargins(Math.Max(6, w / 5), Math.Max(6, h / 5), Math.Max(6, w / 5), Math.Max(6, h / 5));

            var contentW = maxX - minX + 1;
            var contentH = maxY - minY + 1;
            var midX = minX + contentW / 2;
            var midY = minY + contentH / 2;
            var midIdx = midY * data.Stride + midX * 4;
            var centerColor = Color.FromArgb(255, bytes[midIdx + 2], bytes[midIdx + 1], bytes[midIdx]);

            var lower = (slotId ?? "").ToLowerInvariant();
            var isCompact = lower.Contains("btn", StringComparison.Ordinal)
                || lower.Contains("pill", StringComparison.Ordinal)
                || lower.Contains("bar", StringComparison.Ordinal)
                || lower.Contains("tag", StringComparison.Ordinal)
                || lower.Contains("switch", StringComparison.Ordinal);

            var defaultXRatio = isCompact ? 0.24 : 0.16;
            var defaultYRatio = isCompact ? 0.30 : 0.18;

            int ScanX(int start, int step, int limit)
            {
                for (var offset = 0; offset < limit; offset++)
                {
                    var x = start + offset * step;
                    var idx = midY * data.Stride + x * 4;
                    if (bytes[idx + 3] > 220 && RgbDistance(bytes[idx + 2], bytes[idx + 1], bytes[idx], centerColor) < 18.0 && offset >= 6)
                        return offset + 6;
                }
                return (int)Math.Round(contentW * defaultXRatio);
            }

            int ScanY(int start, int step, int limit)
            {
                for (var offset = 0; offset < limit; offset++)
                {
                    var y = start + offset * step;
                    var idx = y * data.Stride + midX * 4;
                    if (bytes[idx + 3] > 220 && RgbDistance(bytes[idx + 2], bytes[idx + 1], bytes[idx], centerColor) < 18.0 && offset >= 6)
                        return offset + 6;
                }
                return (int)Math.Round(contentH * defaultYRatio);
            }

            var xLimit = Math.Max(8, (int)Math.Round(contentW * 0.38));
            var yLimit = Math.Max(8, (int)Math.Round(contentH * 0.38));
            leftCut = minX + ScanX(minX, 1, xLimit);
            rightCut = (w - 1 - maxX) + ScanX(maxX, -1, xLimit);
            topCut = minY + ScanY(minY, 1, yLimit);
            bottomCut = (h - 1 - maxY) + ScanY(maxY, -1, yLimit);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        var maxSideW = Math.Max(6, (w - 8) / 2);
        var maxSideH = Math.Max(6, (h - 8) / 2);
        var minMarginW = Math.Min(6, maxSideW);
        var minMarginH = Math.Min(6, maxSideH);

        return new NineSliceMargins(
            Left: Math.Clamp(leftCut, minMarginW, maxSideW),
            Top: Math.Clamp(topCut, minMarginH, maxSideH),
            Right: Math.Clamp(rightCut, minMarginW, maxSideW),
            Bottom: Math.Clamp(bottomCut, minMarginH, maxSideH));
    }

    public static Task<ButtonStatesResult> GenerateButtonStatesAsync(
        string sourcePngPath,
        string outputDir,
        string basePrefix,
        CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(outputDir);
            var safePrefix = string.IsNullOrWhiteSpace(basePrefix) ? "button" : basePrefix.Trim();
            var normalPath = Path.Combine(outputDir, $"{safePrefix}_normal.png");
            var hoverPath = Path.Combine(outputDir, $"{safePrefix}_hover.png");
            var pressedPath = Path.Combine(outputDir, $"{safePrefix}_pressed.png");
            var disabledPath = Path.Combine(outputDir, $"{safePrefix}_disabled.png");
            var stripPath = Path.Combine(outputDir, $"{safePrefix}_states_strip.png");

            using var raw = new Bitmap(sourcePngPath);
            using var normal = NormalizeBitmap(raw, raw.Width, raw.Height);
            normal.Save(normalPath, ImageFormat.Png);

            using var hover = TransformButtonState(normal, mode: "hover");
            hover.Save(hoverPath, ImageFormat.Png);

            using var pressed = TransformButtonState(normal, mode: "pressed");
            pressed.Save(pressedPath, ImageFormat.Png);

            using var disabled = TransformButtonState(normal, mode: "disabled");
            disabled.Save(disabledPath, ImageFormat.Png);

            const int gap = 16;
            var stripWidth = normal.Width * 4 + gap * 3;
            using var strip = new Bitmap(stripWidth, normal.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(strip))
            {
                g.Clear(Color.Transparent);
                g.CompositingMode = CompositingMode.SourceOver;
                g.DrawImage(normal, 0, 0, normal.Width, normal.Height);
                g.DrawImage(hover, normal.Width + gap, 0, normal.Width, normal.Height);
                g.DrawImage(pressed, (normal.Width + gap) * 2, 0, normal.Width, normal.Height);
                g.DrawImage(disabled, (normal.Width + gap) * 3, 0, normal.Width, normal.Height);
            }
            strip.Save(stripPath, ImageFormat.Png);

            return new ButtonStatesResult(normalPath, hoverPath, pressedPath, disabledPath, stripPath);
        }, cancellationToken);
    }

    private static Bitmap TransformButtonState(Bitmap source, string mode)
    {
        var w = source.Width;
        var h = source.Height;
        var target = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var rect = new Rectangle(0, 0, w, h);
        var sData = source.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var tData = target.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            var sBytes = new byte[sData.Stride * h];
            var tBytes = new byte[tData.Stride * h];
            Marshal.Copy(sData.Scan0, sBytes, 0, sBytes.Length);

            var shiftY = mode == "pressed" && h > 8 ? 2 : 0;
            for (var y = 0; y < h; y++)
            {
                var srcY = y - shiftY;
                var tRow = y * tData.Stride;
                if (srcY < 0 || srcY >= h) continue;

                var sRow = srcY * sData.Stride;
                var topGlow = Math.Max(0.0, 1.0 - srcY / Math.Max(1.0, h * 0.65)) * 10.0;
                for (var x = 0; x < w; x++)
                {
                    var sIdx = sRow + x * 4;
                    var tIdx = tRow + x * 4;
                    var a = sBytes[sIdx + 3];
                    if (a == 0) continue;

                    double b = sBytes[sIdx];
                    double g = sBytes[sIdx + 1];
                    double r = sBytes[sIdx + 2];

                    if (mode == "hover")
                    {
                        var luma = 0.299 * r + 0.587 * g + 0.114 * b;
                        r = r * 1.12 + (r - luma) * 0.12 + topGlow;
                        g = g * 1.12 + (g - luma) * 0.12 + topGlow;
                        b = b * 1.12 + (b - luma) * 0.12 + topGlow;
                    }
                    else if (mode == "pressed")
                    {
                        r = (r - 128.0) * 1.06 + 128.0 * 0.86;
                        g = (g - 128.0) * 1.06 + 128.0 * 0.86;
                        b = (b - 128.0) * 1.06 + 128.0 * 0.86;
                    }
                    else if (mode == "disabled")
                    {
                        var luma = 0.299 * r + 0.587 * g + 0.114 * b;
                        r = (r * 0.15 + luma * 0.85) * 0.92 + 12.0;
                        g = (g * 0.15 + luma * 0.85) * 0.92 + 12.0;
                        b = (b * 0.15 + luma * 0.85) * 0.92 + 12.0;
                        a = (byte)Math.Clamp((int)Math.Round(a * 0.78), 0, 255);
                    }

                    tBytes[tIdx] = (byte)Math.Clamp((int)Math.Round(b), 0, 255);
                    tBytes[tIdx + 1] = (byte)Math.Clamp((int)Math.Round(g), 0, 255);
                    tBytes[tIdx + 2] = (byte)Math.Clamp((int)Math.Round(r), 0, 255);
                    tBytes[tIdx + 3] = a;
                }
            }

            Marshal.Copy(tBytes, 0, tData.Scan0, tBytes.Length);
        }
        finally
        {
            source.UnlockBits(sData);
            target.UnlockBits(tData);
        }
        return target;
    }

    public static Task BuildKitZipAsync(
        string sheetPath,
        IReadOnlyList<(string SlotId, string FilePath)> components,
        string manifestJson,
        string zipOutputPath,
        CancellationToken cancellationToken,
        IReadOnlyList<(string EntryPath, string FilePath)>? extraEntries = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureParentDirectory(zipOutputPath);
        if (File.Exists(zipOutputPath))
            File.Delete(zipOutputPath);

        using var archive = ZipFile.Open(zipOutputPath, ZipArchiveMode.Create);
        if (File.Exists(sheetPath))
            archive.CreateEntryFromFile(sheetPath, "ui-kit-sheet.png", CompressionLevel.Optimal);

        foreach (var (slotId, filePath) in components)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(filePath))
                continue;
            archive.CreateEntryFromFile(filePath, $"components/{slotId}.png", CompressionLevel.Optimal);
        }

        if (extraEntries is not null)
        {
            foreach (var (entryPath, filePath) in extraEntries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(entryPath) || entryPath.Contains("..", StringComparison.Ordinal) || !File.Exists(filePath))
                    continue;
                archive.CreateEntryFromFile(filePath, entryPath.Replace('\\', '/'), CompressionLevel.Optimal);
            }
        }

        var manifestEntry = archive.CreateEntry("kit-manifest.json", CompressionLevel.Optimal);
        using (var writer = new StreamWriter(manifestEntry.Open()))
        {
            writer.Write(manifestJson);
        }

        return Task.CompletedTask;
    }

    private static void EnsureParentDirectory(string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);
    }

    private static double MeasureForegroundRatio(Bitmap bitmap)
    {
        var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        var data = bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var bytes = new byte[data.Stride * bitmap.Height];
            Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            long foreground = 0;
            for (var y = 0; y < bitmap.Height; y++)
            {
                var rowOffset = y * data.Stride;
                for (var x = 0; x < bitmap.Width; x++)
                {
                    if (bytes[rowOffset + x * 4 + 3] > 24)
                        foreground++;
                }
            }

            var total = (double)bitmap.Width * bitmap.Height;
            return total > 0 ? foreground / total : 0;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    private static Color SampleOuterBackdropColor(Bitmap bitmap, UiKitBackdrop expected)
    {
        var fallback = expected == UiKitBackdrop.DarkNeutral
            ? Color.FromArgb(255, 24, 26, 32)
            : Color.FromArgb(255, 245, 245, 245);

        if (bitmap.Width < 4 || bitmap.Height < 4)
            return fallback;

        var rs = new List<byte>();
        var gs = new List<byte>();
        var bs = new List<byte>();
        var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        var data = bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var bytes = new byte[data.Stride * bitmap.Height];
            Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            void Collect(int x, int y)
            {
                var idx = y * data.Stride + x * 4;
                if (bytes[idx + 3] < 200) return;
                bs.Add(bytes[idx]);
                gs.Add(bytes[idx + 1]);
                rs.Add(bytes[idx + 2]);
            }

            var border = Math.Min(3, Math.Min(bitmap.Width, bitmap.Height) / 4);
            for (var x = 0; x < bitmap.Width; x++)
            {
                for (var y = 0; y < border; y++)
                {
                    Collect(x, y);
                    Collect(x, bitmap.Height - 1 - y);
                }
            }
            for (var y = border; y < bitmap.Height - border; y++)
            {
                for (var x = 0; x < border; x++)
                {
                    Collect(x, y);
                    Collect(bitmap.Width - 1 - x, y);
                }
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        if (rs.Count == 0)
            return fallback;

        rs.Sort();
        gs.Sort();
        bs.Sort();
        var mid = rs.Count / 2;
        var median = Color.FromArgb(255, rs[mid], gs[mid], bs[mid]);
        var lum = (median.R + median.G + median.B) / 3.0;
        if (expected == UiKitBackdrop.LightNeutral && lum < 155)
            return fallback;
        if (expected == UiKitBackdrop.DarkNeutral && lum > 115)
            return fallback;

        return median;
    }

    private static double RgbDistance(byte r, byte g, byte b, Color target)
    {
        var dr = r - target.R;
        var dg = g - target.G;
        var db = b - target.B;
        return Math.Sqrt(dr * dr + dg * dg + db * db);
    }

    private static void ApplyBorderFloodFillCutout(Bitmap bitmap, Color bgColor)
    {
        var w = bitmap.Width;
        var h = bitmap.Height;
        var total = w * h;
        var cleared = new bool[total];
        var rect = new Rectangle(0, 0, w, h);
        var data = bitmap.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            var bytes = new byte[data.Stride * h];
            Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            var queue = new Queue<int>();

            void TrySeed(int x, int y)
            {
                var p = y * w + x;
                if (cleared[p]) return;
                var idx = y * data.Stride + x * 4;
                if (RgbDistance(bytes[idx + 2], bytes[idx + 1], bytes[idx], bgColor) <= 44.0)
                {
                    cleared[p] = true;
                    bytes[idx + 3] = 0;
                    queue.Enqueue(p);
                }
            }

            for (var x = 0; x < w; x++)
            {
                TrySeed(x, 0);
                if (h > 1) TrySeed(x, h - 1);
            }
            for (var y = 1; y < h - 1; y++)
            {
                TrySeed(0, y);
                if (w > 1) TrySeed(w - 1, y);
            }

            while (queue.Count > 0)
            {
                var p = queue.Dequeue();
                var px = p % w;
                var py = p / w;
                if (px > 0) TrySeed(px - 1, py);
                if (px + 1 < w) TrySeed(px + 1, py);
                if (py > 0) TrySeed(px, py - 1);
                if (py + 1 < h) TrySeed(px, py + 1);
            }

            for (var y = 0; y < h; y++)
            {
                var rowOffset = y * data.Stride;
                for (var x = 0; x < w; x++)
                {
                    var p = y * w + x;
                    if (cleared[p]) continue;
                    var touchesCleared = (x > 0 && cleared[p - 1])
                        || (x + 1 < w && cleared[p + 1])
                        || (y > 0 && cleared[p - w])
                        || (y + 1 < h && cleared[p + w]);
                    if (!touchesCleared) continue;

                    var idx = rowOffset + x * 4;
                    var dist = RgbDistance(bytes[idx + 2], bytes[idx + 1], bytes[idx], bgColor);
                    if (dist < 64.0)
                    {
                        var keep = Math.Clamp((dist - 40.0) / 24.0, 0.0, 1.0);
                        bytes[idx + 3] = (byte)Math.Round(bytes[idx + 3] * keep);
                    }
                }
            }

            Marshal.Copy(bytes, 0, data.Scan0, bytes.Length);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    private static void RestoreEnclosedInteriorHoles(Bitmap working, Bitmap sourceCrop, Color bgColor)
    {
        var w = working.Width;
        var h = working.Height;
        var outsideBg = new bool[w * h];
        var rect = new Rectangle(0, 0, w, h);
        var wData = working.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        var sData = sourceCrop.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var wBytes = new byte[wData.Stride * h];
            var sBytes = new byte[sData.Stride * h];
            Marshal.Copy(wData.Scan0, wBytes, 0, wBytes.Length);
            Marshal.Copy(sData.Scan0, sBytes, 0, sBytes.Length);

            var queue = new Queue<int>();
            void TryMarkOutside(int x, int y)
            {
                var p = y * w + x;
                if (outsideBg[p]) return;
                var idx = y * wData.Stride + x * 4;
                if (wBytes[idx + 3] <= 40)
                {
                    outsideBg[p] = true;
                    queue.Enqueue(p);
                }
            }

            for (var x = 0; x < w; x++)
            {
                TryMarkOutside(x, 0);
                if (h > 1) TryMarkOutside(x, h - 1);
            }
            for (var y = 1; y < h - 1; y++)
            {
                TryMarkOutside(0, y);
                if (w > 1) TryMarkOutside(w - 1, y);
            }

            while (queue.Count > 0)
            {
                var p = queue.Dequeue();
                var px = p % w;
                var py = p / w;
                if (px > 0) TryMarkOutside(px - 1, py);
                if (px + 1 < w) TryMarkOutside(px + 1, py);
                if (py > 0) TryMarkOutside(px, py - 1);
                if (py + 1 < h) TryMarkOutside(px, py + 1);
            }

            for (var y = 0; y < h; y++)
            {
                var wRow = y * wData.Stride;
                var sRow = y * sData.Stride;
                for (var x = 0; x < w; x++)
                {
                    var p = y * w + x;
                    if (outsideBg[p]) continue;

                    var wIdx = wRow + x * 4;
                    if (wBytes[wIdx + 3] > 40) continue;

                    var sIdx = sRow + x * 4;
                    if (sBytes[sIdx + 3] < 200) continue;
                    var dist = RgbDistance(sBytes[sIdx + 2], sBytes[sIdx + 1], sBytes[sIdx], bgColor);
                    if (dist > 32.0)
                    {
                        wBytes[wIdx] = sBytes[sIdx];
                        wBytes[wIdx + 1] = sBytes[sIdx + 1];
                        wBytes[wIdx + 2] = sBytes[sIdx + 2];
                        wBytes[wIdx + 3] = 255;
                    }
                }
            }

            Marshal.Copy(wBytes, 0, wData.Scan0, wBytes.Length);
        }
        finally
        {
            working.UnlockBits(wData);
            sourceCrop.UnlockBits(sData);
        }
    }

    private static void CleanNeutralBackdropFringe(Bitmap bitmap, Color bgColor)
    {
        var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        var data = bitmap.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            var bytes = new byte[data.Stride * bitmap.Height];
            Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            for (var y = 0; y < bitmap.Height; y++)
            {
                var rowOffset = y * data.Stride;
                for (var x = 0; x < bitmap.Width; x++)
                {
                    var idx = rowOffset + x * 4;
                    var a = bytes[idx + 3];
                    if (a == 0 || a >= 245)
                        continue;

                    var dist = RgbDistance(bytes[idx + 2], bytes[idx + 1], bytes[idx], bgColor);
                    if (dist <= 22.0)
                    {
                        bytes[idx + 3] = (byte)Math.Round(a * (dist / 22.0));
                    }
                }
            }

            Marshal.Copy(bytes, 0, data.Scan0, bytes.Length);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    private static Bitmap TrimAlphaWithPadding(Bitmap bitmap, int paddingPx)
    {
        var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        var data = bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var minX = bitmap.Width;
        var minY = bitmap.Height;
        var maxX = -1;
        var maxY = -1;

        try
        {
            var bytes = new byte[data.Stride * bitmap.Height];
            Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            for (var y = 0; y < bitmap.Height; y++)
            {
                var rowOffset = y * data.Stride;
                for (var x = 0; x < bitmap.Width; x++)
                {
                    if (bytes[rowOffset + x * 4 + 3] <= 8)
                        continue;
                    if (x < minX) minX = x;
                    if (y < minY) minY = y;
                    if (x > maxX) maxX = x;
                    if (y > maxY) maxY = y;
                }
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        if (maxX < minX || maxY < minY)
        {
            return new Bitmap(bitmap.Width, bitmap.Height, PixelFormat.Format32bppArgb);
        }

        var x0 = Math.Max(0, minX - paddingPx);
        var y0 = Math.Max(0, minY - paddingPx);
        var x1 = Math.Min(bitmap.Width, maxX + 1 + paddingPx);
        var y1 = Math.Min(bitmap.Height, maxY + 1 + paddingPx);
        var crop = new Rectangle(x0, y0, Math.Max(1, x1 - x0), Math.Max(1, y1 - y0));

        var trimmed = new Bitmap(crop.Width, crop.Height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(trimmed))
        {
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.DrawImage(bitmap, new Rectangle(0, 0, crop.Width, crop.Height), crop, GraphicsUnit.Pixel);
        }

        return trimmed;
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
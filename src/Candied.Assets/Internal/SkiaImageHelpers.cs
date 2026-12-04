using System;
using System.IO;
using SkiaSharp;
using Svg.Skia;

namespace Candied.Assets.Internal;

internal readonly record struct RgbaPixel(byte R, byte G, byte B, byte A);

internal static class SkiaImageHelpers
{
    public static bool IsSvgFile(string filePath) =>
        !string.IsNullOrWhiteSpace(filePath) &&
        filePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase);

    public static SKBitmap CreateRgbaBitmap(int width, int height)
    {
        var bmp = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        bmp.Erase(SKColors.Transparent);
        return bmp;
    }

    public static SKBitmap CloneRgbaBitmap(SKBitmap source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var copy = CreateRgbaBitmap(source.Width, source.Height);
        source.GetPixelSpan().CopyTo(copy.GetPixelSpan());
        return copy;
    }

    public static SKBitmap LoadRgbaBitmap(string filePath, int hintWidth = 256, int hintHeight = 256)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("File path cannot be empty.", nameof(filePath));
        }

        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException($"Image file not found: '{filePath}'.", filePath);
        }

        if (IsSvgFile(filePath))
        {
            using var svg = new SKSvg();
            var picture = svg.Load(filePath)
                ?? throw new InvalidOperationException($"Failed to parse SVG document '{filePath}'.");

            var bounds = picture.CullRect;
            float srcW = bounds.Width > 0 ? bounds.Width : Math.Max(1, hintWidth);
            float srcH = bounds.Height > 0 ? bounds.Height : Math.Max(1, hintHeight);

            int outW = Math.Clamp(hintWidth > 0 ? hintWidth : (int)Math.Ceiling(srcW), 4, 4096);
            int outH = Math.Clamp(hintHeight > 0 ? hintHeight : (int)Math.Ceiling(srcH), 4, 4096);

            float scale = Math.Min(outW / srcW, outH / srcH);
            float drawW = srcW * scale;
            float drawH = srcH * scale;
            float offsetX = (outW - drawW) * 0.5f;
            float offsetY = (outH - drawH) * 0.5f;

            var bmp = CreateRgbaBitmap(outW, outH);
            using var canvas = new SKCanvas(bmp);
            canvas.Clear(SKColors.Transparent);
            canvas.Translate(offsetX - (bounds.Left * scale), offsetY - (bounds.Top * scale));
            canvas.Scale(scale, scale);
            canvas.DrawPicture(picture);
            canvas.Flush();
            return bmp;
        }

        using var decoded = SKBitmap.Decode(filePath)
            ?? throw new InvalidOperationException($"Failed to decode raster image '{filePath}'.");

        return NormalizeDecodedBitmap(decoded);
    }

    public static SKBitmap LoadRgbaBitmap(byte[] encodedBytes)
    {
        ArgumentNullException.ThrowIfNull(encodedBytes);
        using var decoded = SKBitmap.Decode(encodedBytes)
            ?? throw new InvalidOperationException("Failed to decode raster image bytes.");

        return NormalizeDecodedBitmap(decoded);
    }

    private static SKBitmap NormalizeDecodedBitmap(SKBitmap decoded)
    {
        if (decoded.ColorType == SKColorType.Rgba8888 && decoded.AlphaType == SKAlphaType.Unpremul)
        {
            return CloneRgbaBitmap(decoded);
        }

        var normalized = CreateRgbaBitmap(decoded.Width, decoded.Height);
        if (!decoded.CopyTo(normalized, SKColorType.Rgba8888))
        {
            using var img = SKImage.FromBitmap(decoded);
            using var canvas = new SKCanvas(normalized);
            canvas.Clear(SKColors.Transparent);
            canvas.DrawImage(img, 0, 0, default(SKSamplingOptions), null);
            canvas.Flush();
        }

        // Convert premultiplied pixels to unpremultiplied RGBA8888 if needed
        if (decoded.AlphaType == SKAlphaType.Premul)
        {
            UnpremultiplyInPlace(normalized);
        }

        return normalized;
    }

    public static SKBitmap ResizeRgba(SKBitmap source, int targetWidth, int targetHeight, SKSamplingOptions sampling)
    {
        ArgumentNullException.ThrowIfNull(source);
        var info = new SKImageInfo(targetWidth, targetHeight, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        var resized = source.Resize(info, sampling);
        if (resized != null)
        {
            return resized;
        }

        var fallback = CreateRgbaBitmap(targetWidth, targetHeight);
        using var img = SKImage.FromBitmap(source);
        using var canvas = new SKCanvas(fallback);
        canvas.Clear(SKColors.Transparent);
        canvas.DrawImage(img, new SKRect(0, 0, targetWidth, targetHeight), sampling, null);
        canvas.Flush();
        return fallback;
    }

    public static SKBitmap CropRgba(SKBitmap source, int x, int y, int width, int height)
    {
        var cropped = CreateRgbaBitmap(width, height);
        var srcSpan = source.GetPixelSpan();
        var dstSpan = cropped.GetPixelSpan();
        int srcStride = source.Width * 4;
        int dstStride = width * 4;

        for (int row = 0; row < height; row++)
        {
            int srcOffset = ((y + row) * srcStride) + (x * 4);
            int dstOffset = row * dstStride;
            srcSpan.Slice(srcOffset, dstStride).CopyTo(dstSpan.Slice(dstOffset, dstStride));
        }

        return cropped;
    }

    public static void SavePng(SKBitmap bitmap, string outputPath)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        string? dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None);
        data.SaveTo(fs);
    }

    public static RgbaPixel GetPixel(Span<byte> rgbaSpan, int width, int x, int y)
    {
        int i = ((y * width) + x) * 4;
        return new RgbaPixel(rgbaSpan[i], rgbaSpan[i + 1], rgbaSpan[i + 2], rgbaSpan[i + 3]);
    }

    public static void SetPixel(Span<byte> rgbaSpan, int width, int x, int y, RgbaPixel p)
    {
        int i = ((y * width) + x) * 4;
        rgbaSpan[i] = p.R;
        rgbaSpan[i + 1] = p.G;
        rgbaSpan[i + 2] = p.B;
        rgbaSpan[i + 3] = p.A;
    }

    private static void UnpremultiplyInPlace(SKBitmap bmp)
    {
        var span = bmp.GetPixelSpan();
        for (int i = 0; i < span.Length; i += 4)
        {
            byte a = span[i + 3];
            if (a == 0)
            {
                span[i] = 0;
                span[i + 1] = 0;
                span[i + 2] = 0;
            }
            else if (a < 255)
            {
                float inv = 255f / a;
                span[i] = (byte)Math.Clamp((int)MathF.Round(span[i] * inv), 0, 255);
                span[i + 1] = (byte)Math.Clamp((int)MathF.Round(span[i + 1] * inv), 0, 255);
                span[i + 2] = (byte)Math.Clamp((int)MathF.Round(span[i + 2] * inv), 0, 255);
            }
        }
    }
}

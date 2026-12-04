using System;
using System.Collections.Generic;
using System.IO;
using Candied.Core.Models;
using SkiaSharp;

namespace Candied.Assets.Internal;

internal static class SpriteNormalizerAndCompositor
{
    public static SKBitmap NormalizeSubject(
        SKBitmap source,
        AssetTechnicalSpec spec,
        IReadOnlyList<RgbaPixel>? paletteColors)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(spec);

        int targetW = Math.Clamp(spec.TargetWidth <= 0 ? source.Width : spec.TargetWidth, 4, 4096);
        int targetH = Math.Clamp(spec.TargetHeight <= 0 ? source.Height : spec.TargetHeight, 4, 4096);
        var framing = spec.Framing ?? new AssetFramingSpec();

        SKBitmap working = source;
        bool ownsWorking = false;

        try
        {
            if (framing.TrimAndCenter && spec.AlphaMode != AlphaPolicy.Opaque)
            {
                if (TryComputeOpaqueBounds(source, out int bx, out int by, out int bw, out int bh))
                {
                    working = SkiaImageHelpers.CropRgba(source, bx, by, bw, bh);
                    ownsWorking = true;
                }
            }

            int padX = spec.AlphaMode == AlphaPolicy.Opaque
                ? 0
                : (int)Math.Floor(targetW * Math.Clamp(framing.PaddingRatio, 0f, 0.4f));
            int padY = spec.AlphaMode == AlphaPolicy.Opaque
                ? 0
                : (int)Math.Floor(targetH * Math.Clamp(framing.PaddingRatio, 0f, 0.4f));

            int fitW = Math.Max(1, targetW - (padX * 2));
            int fitH = Math.Max(1, targetH - (padY * 2));

            int resizeW;
            int resizeH;
            if (spec.AlphaMode == AlphaPolicy.Opaque)
            {
                resizeW = targetW;
                resizeH = targetH;
            }
            else
            {
                double scale = Math.Min((double)fitW / working.Width, (double)fitH / working.Height);
                resizeW = Math.Max(1, (int)Math.Round(working.Width * scale));
                resizeH = Math.Max(1, (int)Math.Round(working.Height * scale));
            }

            var sampling = spec.Sampling == SamplingPolicy.PixelNearest
                ? new SKSamplingOptions(SKFilterMode.Nearest)
                : new SKSamplingOptions(SKCubicResampler.Mitchell);

            using var resized = SkiaImageHelpers.ResizeRgba(working, resizeW, resizeH, sampling);
            var canvas = SkiaImageHelpers.CreateRgbaBitmap(targetW, targetH);

            int offsetX = spec.AlphaMode == AlphaPolicy.Opaque
                ? 0
                : Math.Clamp((int)Math.Round((targetW - resized.Width) * Math.Clamp(framing.PivotX, 0f, 1f)), 0, Math.Max(0, targetW - resized.Width));
            int offsetY = spec.AlphaMode == AlphaPolicy.Opaque
                ? 0
                : Math.Clamp((int)Math.Round((targetH - resized.Height) * Math.Clamp(1f - framing.PivotY, 0f, 1f)), 0, Math.Max(0, targetH - resized.Height));

            var srcSpan = resized.GetPixelSpan();
            var dstSpan = canvas.GetPixelSpan();

            for (int y = 0; y < resized.Height; y++)
            {
                for (int x = 0; x < resized.Width; x++)
                {
                    var p = SkiaImageHelpers.GetPixel(srcSpan, resized.Width, x, y);
                    if (spec.AlphaMode == AlphaPolicy.BinaryCutout)
                    {
                        p = p.A >= 128 ? p with { A = 255 } : new RgbaPixel(0, 0, 0, 0);
                    }
                    else if (spec.AlphaMode == AlphaPolicy.Opaque)
                    {
                        p = p with { A = 255 };
                    }

                    if (p.A > 0 &&
                        spec.PaletteEnforcement == PaletteEnforcementPolicy.StrictQuantize &&
                        paletteColors != null &&
                        paletteColors.Count > 0)
                    {
                        p = ColorAndPaletteAnalyzer.FindClosestPaletteColor(p, paletteColors);
                    }

                    SkiaImageHelpers.SetPixel(dstSpan, targetW, offsetX + x, offsetY + y, p);
                }
            }

            if (spec.AddOutlineThicknessPx > 0 && spec.AlphaMode != AlphaPolicy.Opaque)
            {
                if (!ColorAndPaletteAnalyzer.TryParseHex(spec.AddOutlineColorHex, out var outlineColor))
                {
                    outlineColor = new RgbaPixel(24, 20, 37, 255);
                }

                ApplyOutline(canvas, Math.Clamp(spec.AddOutlineThicknessPx, 1, 6), outlineColor);
            }

            if (spec.CompositeLayers != null && spec.CompositeLayers.Count > 0)
            {
                ApplyCompositeLayers(canvas, spec.CompositeLayers);
            }

            return canvas;
        }
        finally
        {
            if (ownsWorking)
            {
                working.Dispose();
            }
        }
    }

    public static void SaveDerivedOutputs(
        SKBitmap normalized,
        AssetDerivedOutputSpec? spec,
        string outputDir,
        string filePrefix,
        IDictionary<string, string> derivedOutputs)
    {
        if (spec == null)
        {
            return;
        }

        if (spec.GenerateAlphaMask)
        {
            using var mask = SkiaImageHelpers.CreateRgbaBitmap(normalized.Width, normalized.Height);
            var nSpan = normalized.GetPixelSpan();
            var mSpan = mask.GetPixelSpan();
            for (int i = 0; i < nSpan.Length; i += 4)
            {
                byte a = nSpan[i + 3];
                mSpan[i] = a;
                mSpan[i + 1] = a;
                mSpan[i + 2] = a;
                mSpan[i + 3] = 255;
            }

            string maskPath = Path.Combine(outputDir, $"{filePrefix}_alpha_mask.png");
            SkiaImageHelpers.SavePng(mask, maskPath);
            derivedOutputs["alpha_mask"] = maskPath;
        }

        if (spec.GenerateNormalMap)
        {
            using var normal = GenerateNormalMapFromHeight(normalized, spec.NormalStrength);
            string normalPath = Path.Combine(outputDir, $"{filePrefix}_normal_map.png");
            SkiaImageHelpers.SavePng(normal, normalPath);
            derivedOutputs["normal_map"] = normalPath;
        }
    }

    private static SKBitmap GenerateNormalMapFromHeight(SKBitmap src, float strength)
    {
        int w = src.Width;
        int h = src.Height;
        float effStrength = Math.Clamp(strength <= 0 ? 2.0f : strength, 0.1f, 16f);
        var srcSpan = src.GetPixelSpan();

        static float SampleHeight(Span<byte> s, int width, int height, int x, int y)
        {
            int cx = Math.Clamp(x, 0, width - 1);
            int cy = Math.Clamp(y, 0, height - 1);
            var p = SkiaImageHelpers.GetPixel(s, width, cx, cy);
            if (p.A < 8)
            {
                return 0f;
            }

            float lum = ((0.299f * p.R) + (0.587f * p.G) + (0.114f * p.B)) / 255f;
            return lum * (p.A / 255f);
        }

        var normalMap = SkiaImageHelpers.CreateRgbaBitmap(w, h);
        var dstSpan = normalMap.GetPixelSpan();
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                float tl = SampleHeight(srcSpan, w, h, x - 1, y - 1);
                float t = SampleHeight(srcSpan, w, h, x, y - 1);
                float tr = SampleHeight(srcSpan, w, h, x + 1, y - 1);
                float l = SampleHeight(srcSpan, w, h, x - 1, y);
                float r = SampleHeight(srcSpan, w, h, x + 1, y);
                float bl = SampleHeight(srcSpan, w, h, x - 1, y + 1);
                float b = SampleHeight(srcSpan, w, h, x, y + 1);
                float br = SampleHeight(srcSpan, w, h, x + 1, y + 1);

                float dx = ((tr + (2f * r) + br) - (tl + (2f * l) + bl)) * effStrength;
                float dy = ((bl + (2f * b) + br) - (tl + (2f * t) + tr)) * effStrength;
                float dz = 1.0f;

                float len = MathF.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
                float nx = ((-dx / len) * 0.5f) + 0.5f;
                float ny = ((-dy / len) * 0.5f) + 0.5f;
                float nz = ((dz / len) * 0.5f) + 0.5f;

                SkiaImageHelpers.SetPixel(dstSpan, w, x, y, new RgbaPixel(
                    (byte)Math.Clamp((int)MathF.Round(nx * 255f), 0, 255),
                    (byte)Math.Clamp((int)MathF.Round(ny * 255f), 0, 255),
                    (byte)Math.Clamp((int)MathF.Round(nz * 255f), 0, 255),
                    255));
            }
        }

        return normalMap;
    }

    private static void ApplyOutline(SKBitmap canvas, int thickness, RgbaPixel outlineColor)
    {
        int w = canvas.Width;
        int h = canvas.Height;
        var span = canvas.GetPixelSpan();
        var sourceAlpha = new byte[w * h];
        for (int i = 0; i < sourceAlpha.Length; i++)
        {
            sourceAlpha[i] = span[(i * 4) + 3];
        }

        int rSq = thickness * thickness;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                if (sourceAlpha[(y * w) + x] >= 128)
                {
                    continue;
                }

                bool hasOpaqueNeighbor = false;
                for (int dy = -thickness; dy <= thickness && !hasOpaqueNeighbor; dy++)
                {
                    int ny = y + dy;
                    if (ny < 0 || ny >= h)
                    {
                        continue;
                    }

                    for (int dx = -thickness; dx <= thickness; dx++)
                    {
                        if ((dx * dx) + (dy * dy) > rSq)
                        {
                            continue;
                        }

                        int nx = x + dx;
                        if (nx >= 0 && nx < w && sourceAlpha[(ny * w) + nx] >= 128)
                        {
                            hasOpaqueNeighbor = true;
                            break;
                        }
                    }
                }

                if (hasOpaqueNeighbor)
                {
                    SkiaImageHelpers.SetPixel(span, w, x, y, outlineColor with { A = 255 });
                }
            }
        }
    }

    private static void ApplyCompositeLayers(SKBitmap canvas, IReadOnlyList<AssetCompositeLayerSpec> layers)
    {
        int w = canvas.Width;
        int h = canvas.Height;
        var dstSpan = canvas.GetPixelSpan();

        foreach (var layer in layers)
        {
            if (string.IsNullOrWhiteSpace(layer.ImagePath) || !File.Exists(layer.ImagePath))
            {
                continue;
            }

            using var rawLayer = SkiaImageHelpers.LoadRgbaBitmap(layer.ImagePath, w, h);
            using var sizedLayer = rawLayer.Width == w && rawLayer.Height == h
                ? SkiaImageHelpers.CloneRgbaBitmap(rawLayer)
                : SkiaImageHelpers.ResizeRgba(rawLayer, w, h, new SKSamplingOptions(SKCubicResampler.Mitchell));

            var laySpan = sizedLayer.GetPixelSpan();
            float opacity = Math.Clamp(layer.Opacity, 0f, 1f);
            string role = (layer.Role ?? "overlay").Trim().ToLowerInvariant();

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    var dst = SkiaImageHelpers.GetPixel(dstSpan, w, x, y);
                    var lay = SkiaImageHelpers.GetPixel(laySpan, w, x, y);

                    if (role == "mask")
                    {
                        float maskFactor = (lay.A / 255f) * (((0.299f * lay.R) + (0.587f * lay.G) + (0.114f * lay.B)) / 255f);
                        byte newA = (byte)Math.Clamp((int)MathF.Round(dst.A * maskFactor), 0, 255);
                        SkiaImageHelpers.SetPixel(dstSpan, w, x, y, dst with { A = newA });
                    }
                    else if (role == "underlay")
                    {
                        SkiaImageHelpers.SetPixel(dstSpan, w, x, y, AlphaBlend(lay, opacity, dst, 1.0f));
                    }
                    else
                    {
                        SkiaImageHelpers.SetPixel(dstSpan, w, x, y, AlphaBlend(dst, 1.0f, lay, opacity));
                    }
                }
            }
        }
    }

    private static RgbaPixel AlphaBlend(RgbaPixel bottom, float bottomOpacity, RgbaPixel top, float topOpacity)
    {
        float ba = (bottom.A / 255f) * bottomOpacity;
        float ta = (top.A / 255f) * topOpacity;
        float outA = ta + (ba * (1f - ta));
        if (outA <= 0.0001f)
        {
            return new RgbaPixel(0, 0, 0, 0);
        }

        float r = ((top.R * ta) + (bottom.R * ba * (1f - ta))) / outA;
        float g = ((top.G * ta) + (bottom.G * ba * (1f - ta))) / outA;
        float b = ((top.B * ta) + (bottom.B * ba * (1f - ta))) / outA;

        return new RgbaPixel(
            (byte)Math.Clamp((int)MathF.Round(r), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(g), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(b), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(outA * 255f), 0, 255));
    }

    private static bool TryComputeOpaqueBounds(SKBitmap img, out int bx, out int by, out int bw, out int bh)
    {
        int w = img.Width;
        int h = img.Height;
        var span = img.GetPixelSpan();
        int minX = w;
        int minY = h;
        int maxX = -1;
        int maxY = -1;

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                if (SkiaImageHelpers.GetPixel(span, w, x, y).A >= 16)
                {
                    if (x < minX) minX = x;
                    if (y < minY) minY = y;
                    if (x > maxX) maxX = x;
                    if (y > maxY) maxY = y;
                }
            }
        }

        if (maxX < minX || maxY < minY)
        {
            bx = by = bw = bh = 0;
            return false;
        }

        bx = minX;
        by = minY;
        bw = maxX - minX + 1;
        bh = maxY - minY + 1;
        return true;
    }
}

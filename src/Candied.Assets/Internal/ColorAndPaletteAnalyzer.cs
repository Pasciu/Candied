using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SkiaSharp;

namespace Candied.Assets.Internal;

internal readonly record struct LabColor(double L, double A, double B);

internal sealed record ReferenceImageMetrics(
    int Width,
    int Height,
    double OpaqueFillRatio,
    bool IsPixelArt,
    bool HasOutline,
    IReadOnlyList<RgbaPixel> PaletteColors
);

internal static class ColorAndPaletteAnalyzer
{
    public static string ToHex(RgbaPixel c) =>
        string.Create(CultureInfo.InvariantCulture, $"#{c.R:X2}{c.G:X2}{c.B:X2}");

    public static bool TryParseHex(string? hex, out RgbaPixel color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(hex))
        {
            return false;
        }

        string clean = hex.Trim().TrimStart('#');
        if (clean.Length != 6 && clean.Length != 8)
        {
            return false;
        }

        if (!byte.TryParse(clean.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r) ||
            !byte.TryParse(clean.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g) ||
            !byte.TryParse(clean.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
        {
            return false;
        }

        byte a = 255;
        if (clean.Length == 8 &&
            !byte.TryParse(clean.AsSpan(6, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out a))
        {
            return false;
        }

        color = new RgbaPixel(r, g, b, a);
        return true;
    }

    public static LabColor RgbToLab(byte r, byte g, byte b)
    {
        static double ToLinear(byte channel)
        {
            double c = channel / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        double rl = ToLinear(r);
        double gl = ToLinear(g);
        double bl = ToLinear(b);

        double x = (rl * 0.4124564 + gl * 0.3575761 + bl * 0.1804375) / 0.95047;
        double y = (rl * 0.2126729 + gl * 0.7151522 + bl * 0.0721750) / 1.00000;
        double z = (rl * 0.0193339 + gl * 0.1191920 + bl * 0.9503041) / 1.08883;

        static double F(double t) => t > 0.008856 ? Math.Cbrt(t) : (7.787 * t) + (16.0 / 116.0);

        double fx = F(x);
        double fy = F(y);
        double fz = F(z);

        return new LabColor(
            L: (116.0 * fy) - 16.0,
            A: 500.0 * (fx - fy),
            B: 200.0 * (fy - fz));
    }

    public static double DeltaE(LabColor c1, LabColor c2)
    {
        double dl = c1.L - c2.L;
        double da = c1.A - c2.A;
        double db = c1.B - c2.B;
        return Math.Sqrt((dl * dl) + (da * da) + (db * db));
    }

    public static ReferenceImageMetrics AnalyzeImage(SKBitmap image, int maxPaletteColors = 12)
    {
        ArgumentNullException.ThrowIfNull(image);

        int width = image.Width;
        int height = image.Height;
        int totalPixels = Math.Max(1, width * height);
        var span = image.GetPixelSpan();

        var opaqueSamples = new List<RgbaPixel>(Math.Min(totalPixels, 4096));
        int opaqueCount = 0;
        int borderNeighbors = 0;
        int darkOutlineNeighbors = 0;
        int hardStepCount = 0;
        int comparedPairs = 0;
        var uniqueRgb = new HashSet<uint>();

        int sampleStride = Math.Max(1, totalPixels / 4096);
        int pixelIdx = 0;

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                var p = SkiaImageHelpers.GetPixel(span, width, x, y);
                bool isOpaque = p.A >= 128;

                if (isOpaque)
                {
                    opaqueCount++;
                    if (uniqueRgb.Count < 4096)
                    {
                        uniqueRgb.Add(((uint)p.R << 16) | ((uint)p.G << 8) | p.B);
                    }

                    if (pixelIdx % sampleStride == 0)
                    {
                        opaqueSamples.Add(p);
                    }

                    bool nearTransparent =
                        x == 0 || x == width - 1 || y == 0 || y == height - 1 ||
                        SkiaImageHelpers.GetPixel(span, width, x - 1, y).A < 32 ||
                        SkiaImageHelpers.GetPixel(span, width, x + 1, y).A < 32 ||
                        SkiaImageHelpers.GetPixel(span, width, x, y - 1).A < 32 ||
                        SkiaImageHelpers.GetPixel(span, width, x, y + 1).A < 32;

                    if (nearTransparent)
                    {
                        borderNeighbors++;
                        double lum = (0.299 * p.R) + (0.587 * p.G) + (0.114 * p.B);
                        if (lum < 75.0)
                        {
                            darkOutlineNeighbors++;
                        }
                    }

                    if (x > 0)
                    {
                        var left = SkiaImageHelpers.GetPixel(span, width, x - 1, y);
                        if (left.A >= 128)
                        {
                            comparedPairs++;
                            int diff = Math.Abs(p.R - left.R) + Math.Abs(p.G - left.G) + Math.Abs(p.B - left.B);
                            if (diff == 0 || diff >= 45)
                            {
                                hardStepCount++;
                            }
                        }
                    }
                }

                pixelIdx++;
            }
        }

        double fillRatio = (double)opaqueCount / totalPixels;
        bool hasOutline = borderNeighbors >= 8 && ((double)darkOutlineNeighbors / borderNeighbors) >= 0.45;
        bool smallSprite = width <= 96 && height <= 96 && uniqueRgb.Count <= 64;
        bool sharpSteps = comparedPairs > 0 && ((double)hardStepCount / comparedPairs) >= 0.72;
        bool isPixelArt = smallSprite || (width <= 160 && height <= 160 && uniqueRgb.Count <= 96 && sharpSteps);

        var palette = ExtractPaletteKMeans(opaqueSamples, maxPaletteColors);

        return new ReferenceImageMetrics(
            Width: width,
            Height: height,
            OpaqueFillRatio: Math.Round(fillRatio, 4),
            IsPixelArt: isPixelArt,
            HasOutline: hasOutline,
            PaletteColors: palette);
    }

    public static List<RgbaPixel> ExtractPaletteKMeans(IReadOnlyList<RgbaPixel> samples, int k)
    {
        if (samples == null || samples.Count == 0 || k <= 0)
        {
            return [];
        }

        var distinct = samples
            .GroupBy(c => ((c.R >> 2) << 12) | ((c.G >> 2) << 6) | (c.B >> 2))
            .OrderByDescending(g => g.Count())
            .Select(g => g.First())
            .ToList();

        int clusterCount = Math.Min(k, distinct.Count);
        if (clusterCount <= 0)
        {
            return [];
        }

        if (distinct.Count <= clusterCount)
        {
            return distinct;
        }

        var centroids = new (double R, double G, double B)[clusterCount];
        for (int i = 0; i < clusterCount; i++)
        {
            int idx = (int)Math.Floor((double)i * distinct.Count / clusterCount);
            var c = distinct[Math.Min(idx, distinct.Count - 1)];
            centroids[i] = (c.R, c.G, c.B);
        }

        var assignments = new int[samples.Count];
        for (int iter = 0; iter < 8; iter++)
        {
            var sumR = new double[clusterCount];
            var sumG = new double[clusterCount];
            var sumB = new double[clusterCount];
            var counts = new int[clusterCount];

            for (int s = 0; s < samples.Count; s++)
            {
                var p = samples[s];
                int best = 0;
                double bestDist = double.MaxValue;

                for (int c = 0; c < clusterCount; c++)
                {
                    double dr = p.R - centroids[c].R;
                    double dg = p.G - centroids[c].G;
                    double db = p.B - centroids[c].B;
                    double d = (dr * dr) + (dg * dg) + (db * db);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        best = c;
                    }
                }

                assignments[s] = best;
                sumR[best] += p.R;
                sumG[best] += p.G;
                sumB[best] += p.B;
                counts[best]++;
            }

            for (int c = 0; c < clusterCount; c++)
            {
                if (counts[c] > 0)
                {
                    centroids[c] = (sumR[c] / counts[c], sumG[c] / counts[c], sumB[c] / counts[c]);
                }
            }
        }

        var finalCounts = new int[clusterCount];
        foreach (int a in assignments)
        {
            finalCounts[a]++;
        }

        var result = new List<(RgbaPixel Color, int Count)>(clusterCount);
        for (int c = 0; c < clusterCount; c++)
        {
            if (finalCounts[c] == 0)
            {
                continue;
            }

            var col = new RgbaPixel(
                (byte)Math.Clamp(Math.Round(centroids[c].R), 0, 255),
                (byte)Math.Clamp(Math.Round(centroids[c].G), 0, 255),
                (byte)Math.Clamp(Math.Round(centroids[c].B), 0, 255),
                255);

            result.Add((col, finalCounts[c]));
        }

        return result
            .OrderByDescending(x => x.Count)
            .Select(x => x.Color)
            .ToList();
    }

    public static double? ComputeMeanPaletteDeltaE(SKBitmap candidate, IReadOnlyList<RgbaPixel> referencePalette)
    {
        if (referencePalette == null || referencePalette.Count == 0)
        {
            return null;
        }

        var refLabs = referencePalette.Select(c => RgbToLab(c.R, c.G, c.B)).ToList();
        var span = candidate.GetPixelSpan();
        double totalMinDelta = 0;
        int count = 0;

        int stride = Math.Max(1, (candidate.Width * candidate.Height) / 2048);
        int idx = 0;

        for (int y = 0; y < candidate.Height; y++)
        {
            for (int x = 0; x < candidate.Width; x++)
            {
                var p = SkiaImageHelpers.GetPixel(span, candidate.Width, x, y);
                if (p.A >= 128 && idx % stride == 0)
                {
                    var lab = RgbToLab(p.R, p.G, p.B);
                    double minD = double.MaxValue;
                    foreach (var r in refLabs)
                    {
                        double d = DeltaE(lab, r);
                        if (d < minD)
                        {
                            minD = d;
                        }
                    }

                    totalMinDelta += minD;
                    count++;
                }

                idx++;
            }
        }

        return count == 0 ? null : Math.Round(totalMinDelta / count, 2);
    }

    public static RgbaPixel FindClosestPaletteColor(RgbaPixel source, IReadOnlyList<RgbaPixel> palette)
    {
        if (palette == null || palette.Count == 0)
        {
            return source;
        }

        var srcLab = RgbToLab(source.R, source.G, source.B);
        var best = palette[0];
        double bestDist = double.MaxValue;

        foreach (var c in palette)
        {
            double d = DeltaE(srcLab, RgbToLab(c.R, c.G, c.B));
            if (d < bestDist)
            {
                bestDist = d;
                best = c;
            }
        }

        return new RgbaPixel(best.R, best.G, best.B, source.A);
    }
}

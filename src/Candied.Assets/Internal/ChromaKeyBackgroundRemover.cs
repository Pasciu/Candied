using System;
using System.Collections.Generic;
using Candied.Core.Models;
using SkiaSharp;

namespace Candied.Assets.Internal;

internal sealed record ChromaRemovalOutcome(
    bool HasExistingMeaningfulAlpha,
    bool BorderWasUniform,
    double ResidualOpaqueRatio,
    RgbaPixel DetectedBackdropColor
);

internal static class ChromaKeyBackgroundRemover
{
    public static ChromaRemovalOutcome InspectAndRemoveBackdrop(
        SKBitmap image,
        AlphaPolicy alphaMode,
        string? recommendedChromaHex)
    {
        ArgumentNullException.ThrowIfNull(image);

        int w = image.Width;
        int h = image.Height;
        int total = Math.Max(1, w * h);
        var span = image.GetPixelSpan();

        int alreadyTransparent = 0;
        var borderPixels = new List<RgbaPixel>((w + h) * 2);

        for (int x = 0; x < w; x++)
        {
            borderPixels.Add(SkiaImageHelpers.GetPixel(span, w, x, 0));
            if (h > 1)
            {
                borderPixels.Add(SkiaImageHelpers.GetPixel(span, w, x, h - 1));
            }
        }

        for (int y = 1; y < h - 1; y++)
        {
            borderPixels.Add(SkiaImageHelpers.GetPixel(span, w, 0, y));
            if (w > 1)
            {
                borderPixels.Add(SkiaImageHelpers.GetPixel(span, w, w - 1, y));
            }
        }

        for (int i = 0; i < span.Length; i += 4)
        {
            if (span[i + 3] < 245)
            {
                alreadyTransparent++;
            }
        }

        if (alphaMode is AlphaPolicy.Opaque or AlphaPolicy.PreserveSource)
        {
            if (alphaMode == AlphaPolicy.Opaque)
            {
                for (int i = 0; i < span.Length; i += 4)
                {
                    span[i + 3] = 255;
                }
            }

            return new ChromaRemovalOutcome(
                HasExistingMeaningfulAlpha: true,
                BorderWasUniform: true,
                ResidualOpaqueRatio: 1.0 - ((double)alreadyTransparent / total),
                DetectedBackdropColor: default);
        }

        double existingTransparentRatio = (double)alreadyTransparent / total;
        int borderTransparent = 0;
        foreach (var bp in borderPixels)
        {
            if (bp.A < 32)
            {
                borderTransparent++;
            }
        }

        if (existingTransparentRatio >= 0.05 && borderPixels.Count > 0 && (double)borderTransparent / borderPixels.Count >= 0.70)
        {
            NormalizeAlphaAndDefringe(image, alphaMode, default, suppressSpill: false);
            return new ChromaRemovalOutcome(
                HasExistingMeaningfulAlpha: true,
                BorderWasUniform: true,
                ResidualOpaqueRatio: CountOpaqueRatio(span),
                DetectedBackdropColor: default);
        }

        RgbaPixel backdrop = EstimateBorderMedianColor(borderPixels);
        if (ColorAndPaletteAnalyzer.TryParseHex(recommendedChromaHex, out var expectedChroma))
        {
            double distToExpected = ColorDistanceRgb(backdrop, expectedChroma);
            if (distToExpected <= 65.0)
            {
                backdrop = expectedChroma;
            }
        }

        int uniformMatches = 0;
        foreach (var bp in borderPixels)
        {
            if (bp.A < 32 || ColorDistanceRgb(bp, backdrop) <= 42.0)
            {
                uniformMatches++;
            }
        }

        bool borderUniform = borderPixels.Count > 0 && ((double)uniformMatches / borderPixels.Count) >= 0.82;
        if (!borderUniform)
        {
            return new ChromaRemovalOutcome(
                HasExistingMeaningfulAlpha: false,
                BorderWasUniform: false,
                ResidualOpaqueRatio: 1.0,
                DetectedBackdropColor: backdrop);
        }

        var visited = new bool[w * h];
        var queue = new Queue<int>((w * 2) + (h * 2));
        var backdropLab = ColorAndPaletteAnalyzer.RgbToLab(backdrop.R, backdrop.G, backdrop.B);

        static void TryEnqueue(Span<byte> s, int width, int height, bool[] vis, Queue<int> q, RgbaPixel bg, LabColor bgLab, int px, int py)
        {
            if (px < 0 || px >= width || py < 0 || py >= height)
            {
                return;
            }

            int idx = (py * width) + px;
            if (vis[idx])
            {
                return;
            }

            var c = SkiaImageHelpers.GetPixel(s, width, px, py);
            if (c.A < 24 || IsBackdropMatch(c, bg, bgLab, hardThreshold: 44.0))
            {
                vis[idx] = true;
                q.Enqueue(idx);
            }
        }

        for (int x = 0; x < w; x++)
        {
            TryEnqueue(span, w, h, visited, queue, backdrop, backdropLab, x, 0);
            TryEnqueue(span, w, h, visited, queue, backdrop, backdropLab, x, h - 1);
        }

        for (int y = 0; y < h; y++)
        {
            TryEnqueue(span, w, h, visited, queue, backdrop, backdropLab, 0, y);
            TryEnqueue(span, w, h, visited, queue, backdrop, backdropLab, w - 1, y);
        }

        while (queue.Count > 0)
        {
            int cur = queue.Dequeue();
            int cx = cur % w;
            int cy = cur / w;

            var old = SkiaImageHelpers.GetPixel(span, w, cx, cy);
            SkiaImageHelpers.SetPixel(span, w, cx, cy, old with { A = 0 });

            TryEnqueue(span, w, h, visited, queue, backdrop, backdropLab, cx - 1, cy);
            TryEnqueue(span, w, h, visited, queue, backdrop, backdropLab, cx + 1, cy);
            TryEnqueue(span, w, h, visited, queue, backdrop, backdropLab, cx, cy - 1);
            TryEnqueue(span, w, h, visited, queue, backdrop, backdropLab, cx, cy + 1);
        }

        if (alphaMode == AlphaPolicy.SmoothAlpha)
        {
            ApplySoftChromaEdgeFeather(image, backdrop, backdropLab);
        }

        NormalizeAlphaAndDefringe(image, alphaMode, backdrop, suppressSpill: true);

        return new ChromaRemovalOutcome(
            HasExistingMeaningfulAlpha: false,
            BorderWasUniform: true,
            ResidualOpaqueRatio: CountOpaqueRatio(span),
            DetectedBackdropColor: backdrop);
    }

    public static void NormalizeAlphaAndDefringe(
        SKBitmap image,
        AlphaPolicy alphaMode,
        RgbaPixel backdropColor,
        bool suppressSpill)
    {
        int w = image.Width;
        int h = image.Height;
        var span = image.GetPixelSpan();

        if (alphaMode == AlphaPolicy.BinaryCutout)
        {
            for (int i = 0; i < span.Length; i += 4)
            {
                if (span[i + 3] >= 128)
                {
                    span[i + 3] = 255;
                }
                else
                {
                    span[i] = 0;
                    span[i + 1] = 0;
                    span[i + 2] = 0;
                    span[i + 3] = 0;
                }
            }
        }

        if (!suppressSpill)
        {
            return;
        }

        using var clone = SkiaImageHelpers.CloneRgbaBitmap(image);
        var cloneSpan = clone.GetPixelSpan();

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                var p = SkiaImageHelpers.GetPixel(cloneSpan, w, x, y);
                if (p.A == 0)
                {
                    SkiaImageHelpers.SetPixel(span, w, x, y, new RgbaPixel(0, 0, 0, 0));
                    continue;
                }

                bool nearTransparent =
                    (x > 0 && SkiaImageHelpers.GetPixel(cloneSpan, w, x - 1, y).A < 32) ||
                    (x < w - 1 && SkiaImageHelpers.GetPixel(cloneSpan, w, x + 1, y).A < 32) ||
                    (y > 0 && SkiaImageHelpers.GetPixel(cloneSpan, w, x, y - 1).A < 32) ||
                    (y < h - 1 && SkiaImageHelpers.GetPixel(cloneSpan, w, x, y + 1).A < 32);

                if (nearTransparent && ColorDistanceRgb(p, backdropColor) < 90.0)
                {
                    if (TryFindNearestCleanOpaqueNeighbor(cloneSpan, w, h, x, y, backdropColor, out var clean))
                    {
                        SkiaImageHelpers.SetPixel(span, w, x, y, clean with { A = p.A });
                    }
                    else if (p.A < 180)
                    {
                        SkiaImageHelpers.SetPixel(span, w, x, y, new RgbaPixel(0, 0, 0, 0));
                    }
                }
            }
        }
    }

    private static void ApplySoftChromaEdgeFeather(SKBitmap image, RgbaPixel backdrop, LabColor backdropLab)
    {
        int w = image.Width;
        int h = image.Height;
        using var snapshot = SkiaImageHelpers.CloneRgbaBitmap(image);
        var snapSpan = snapshot.GetPixelSpan();
        var dstSpan = image.GetPixelSpan();

        for (int y = 1; y < h - 1; y++)
        {
            for (int x = 1; x < w - 1; x++)
            {
                var p = SkiaImageHelpers.GetPixel(snapSpan, w, x, y);
                if (p.A == 0)
                {
                    continue;
                }

                bool touchesBg =
                    SkiaImageHelpers.GetPixel(snapSpan, w, x - 1, y).A == 0 ||
                    SkiaImageHelpers.GetPixel(snapSpan, w, x + 1, y).A == 0 ||
                    SkiaImageHelpers.GetPixel(snapSpan, w, x, y - 1).A == 0 ||
                    SkiaImageHelpers.GetPixel(snapSpan, w, x, y + 1).A == 0;

                if (!touchesBg)
                {
                    continue;
                }

                double dist = ColorAndPaletteAnalyzer.DeltaE(
                    ColorAndPaletteAnalyzer.RgbToLab(p.R, p.G, p.B),
                    backdropLab);

                if (dist < 22.0)
                {
                    SkiaImageHelpers.SetPixel(dstSpan, w, x, y, new RgbaPixel(0, 0, 0, 0));
                }
                else if (dist < 40.0)
                {
                    byte newA = (byte)Math.Clamp((int)Math.Round(((dist - 22.0) / 18.0) * p.A), 0, 255);
                    SkiaImageHelpers.SetPixel(dstSpan, w, x, y, p with { A = newA });
                }
            }
        }
    }

    private static bool TryFindNearestCleanOpaqueNeighbor(
        Span<byte> span,
        int w,
        int h,
        int cx,
        int cy,
        RgbaPixel backdrop,
        out RgbaPixel neighbor)
    {
        neighbor = default;
        double bestScore = double.MinValue;
        bool found = false;

        for (int dy = -2; dy <= 2; dy++)
        {
            int ny = cy + dy;
            if (ny < 0 || ny >= h)
            {
                continue;
            }

            for (int dx = -2; dx <= 2; dx++)
            {
                int nx = cx + dx;
                if ((dx == 0 && dy == 0) || nx < 0 || nx >= w)
                {
                    continue;
                }

                var cand = SkiaImageHelpers.GetPixel(span, w, nx, ny);
                if (cand.A < 220)
                {
                    continue;
                }

                double distFromBackdrop = ColorDistanceRgb(cand, backdrop);
                if (distFromBackdrop > bestScore)
                {
                    bestScore = distFromBackdrop;
                    neighbor = cand;
                    found = true;
                }
            }
        }

        return found && bestScore > 75.0;
    }

    private static RgbaPixel EstimateBorderMedianColor(List<RgbaPixel> borderPixels)
    {
        if (borderPixels.Count == 0)
        {
            return new RgbaPixel(255, 0, 255, 255);
        }

        var rs = new List<byte>(borderPixels.Count);
        var gs = new List<byte>(borderPixels.Count);
        var bs = new List<byte>(borderPixels.Count);

        foreach (var p in borderPixels)
        {
            if (p.A >= 32)
            {
                rs.Add(p.R);
                gs.Add(p.G);
                bs.Add(p.B);
            }
        }

        if (rs.Count == 0)
        {
            return new RgbaPixel(0, 0, 0, 0);
        }

        rs.Sort();
        gs.Sort();
        bs.Sort();
        int mid = rs.Count / 2;
        return new RgbaPixel(rs[mid], gs[mid], bs[mid], 255);
    }

    private static bool IsBackdropMatch(RgbaPixel c, RgbaPixel backdrop, LabColor backdropLab, double hardThreshold)
    {
        if (ColorDistanceRgb(c, backdrop) <= hardThreshold)
        {
            return true;
        }

        var lab = ColorAndPaletteAnalyzer.RgbToLab(c.R, c.G, c.B);
        return ColorAndPaletteAnalyzer.DeltaE(lab, backdropLab) <= 18.0;
    }

    private static double ColorDistanceRgb(RgbaPixel a, RgbaPixel b)
    {
        double dr = a.R - b.R;
        double dg = a.G - b.G;
        double db = a.B - b.B;
        return Math.Sqrt((dr * dr) + (dg * dg) + (db * db));
    }

    private static double CountOpaqueRatio(Span<byte> span)
    {
        int opaque = 0;
        int total = Math.Max(1, span.Length / 4);
        for (int i = 0; i < span.Length; i += 4)
        {
            if (span[i + 3] >= 32)
            {
                opaque++;
            }
        }

        return (double)opaque / total;
    }
}

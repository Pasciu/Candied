using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using SkiaSharp;

namespace Candied.Assets.Internal;

internal sealed record ContactSheetCandidateTile(
    string Label,
    SKBitmap Image,
    bool PassedTechnicalGate,
    bool HasWarnings
);

internal static class ComparisonContactSheetRenderer
{
    private static readonly RgbaPixel CanvasBg = new(20, 20, 24, 255);
    private static readonly RgbaPixel TileFrameBg = new(30, 30, 36, 255);
    private static readonly RgbaPixel CheckerA = new(42, 42, 50, 255);
    private static readonly RgbaPixel CheckerB = new(56, 56, 66, 255);
    private static readonly RgbaPixel BorderNeutral = new(68, 68, 82, 255);
    private static readonly RgbaPixel PassColor = new(16, 185, 129, 255);
    private static readonly RgbaPixel WarnColor = new(245, 158, 11, 255);
    private static readonly RgbaPixel FailColor = new(239, 68, 68, 255);
    private static readonly RgbaPixel RefAccent = new(56, 189, 248, 255);
    private static readonly RgbaPixel TextLight = new(235, 238, 245, 255);
    private static readonly RgbaPixel TextMuted = new(156, 163, 175, 255);

    public static void Render(
        IReadOnlyList<string> vanillaReferencePaths,
        IReadOnlyList<ContactSheetCandidateTile> candidates,
        string outputPngPath)
    {
        var refImages = new List<(string Label, SKBitmap Img)>();
        try
        {
            int maxRefs = Math.Min(4, vanillaReferencePaths.Count);
            for (int i = 0; i < maxRefs; i++)
            {
                string refPath = vanillaReferencePaths[i];
                if (File.Exists(refPath))
                {
                    try
                    {
                        var img = SkiaImageHelpers.LoadRgbaBitmap(refPath, 160, 160);
                        refImages.Add((string.Create(CultureInfo.InvariantCulture, $"VANILLA {i + 1}"), img));
                    }
                    catch
                    {
                    }
                }
            }

            const int tileSize = 160;
            const int labelHeight = 28;
            const int headerHeight = 28;
            const int padding = 16;
            const int gap = 14;
            int cols = Math.Max(2, Math.Max(refImages.Count, Math.Min(4, candidates.Count)));
            int candidateRows = Math.Max(1, (int)Math.Ceiling(candidates.Count / (double)cols));
            bool hasRefs = refImages.Count > 0;
            int totalRows = (hasRefs ? 1 : 0) + candidateRows;

            int tileBoxW = tileSize + 12;
            int tileBoxH = tileSize + labelHeight + 12;
            int canvasW = (padding * 2) + (cols * tileBoxW) + ((cols - 1) * gap);
            int canvasH = (padding * 2) + headerHeight + (totalRows * tileBoxH) + ((totalRows - 1) * gap) + (hasRefs ? 20 : 0);

            using var sheet = SkiaImageHelpers.CreateRgbaBitmap(canvasW, canvasH);
            FillRect(sheet, 0, 0, canvasW, canvasH, CanvasBg);

            DrawBitmapText(sheet, "CANDIED ASSET SYNTHESIS QC SHEET", padding, padding, TextLight, scale: 2);

            int curY = padding + headerHeight;

            if (hasRefs)
            {
                DrawBitmapText(sheet, "VANILLA REFERENCES", padding, curY, RefAccent, scale: 1);
                curY += 12;

                for (int i = 0; i < refImages.Count; i++)
                {
                    int x = padding + (i * (tileBoxW + gap));
                    DrawTile(sheet, x, curY, tileBoxW, tileBoxH, tileSize, refImages[i].Img, refImages[i].Label, RefAccent);
                }

                curY += tileBoxH + gap + 8;
            }

            DrawBitmapText(sheet, "GENERATED CANDIDATES", padding, curY, TextMuted, scale: 1);
            curY += 12;

            for (int i = 0; i < candidates.Count; i++)
            {
                int row = i / cols;
                int col = i % cols;
                int x = padding + (col * (tileBoxW + gap));
                int y = curY + (row * (tileBoxH + gap));
                var c = candidates[i];
                var accent = !c.PassedTechnicalGate ? FailColor : (c.HasWarnings ? WarnColor : PassColor);
                DrawTile(sheet, x, y, tileBoxW, tileBoxH, tileSize, c.Image, c.Label, accent);
            }

            SkiaImageHelpers.SavePng(sheet, outputPngPath);
        }
        finally
        {
            foreach (var (_, img) in refImages)
            {
                img.Dispose();
            }
        }
    }

    private static void DrawTile(
        SKBitmap canvas,
        int x,
        int y,
        int boxW,
        int boxH,
        int previewSize,
        SKBitmap content,
        string label,
        RgbaPixel accentColor)
    {
        FillRect(canvas, x, y, boxW, boxH, TileFrameBg);
        DrawBorder(canvas, x, y, boxW, boxH, BorderNeutral);
        FillRect(canvas, x, y, boxW, 4, accentColor);

        int previewX = x + 6;
        int previewY = y + 8;
        DrawCheckerboard(canvas, previewX, previewY, previewSize, previewSize, cellSize: 10);

        double scale = Math.Min((double)previewSize / Math.Max(1, content.Width), (double)previewSize / Math.Max(1, content.Height));
        int rw = Math.Max(1, (int)Math.Round(content.Width * scale));
        int rh = Math.Max(1, (int)Math.Round(content.Height * scale));

        var sampling = content.Width <= previewSize && content.Height <= previewSize
            ? new SKSamplingOptions(SKFilterMode.Nearest)
            : new SKSamplingOptions(SKCubicResampler.Mitchell);

        using var resized = SkiaImageHelpers.ResizeRgba(content, rw, rh, sampling);

        int drawX = previewX + ((previewSize - resized.Width) / 2);
        int drawY = previewY + ((previewSize - resized.Height) / 2);

        var rSpan = resized.GetPixelSpan();
        var cSpan = canvas.GetPixelSpan();

        for (int py = 0; py < resized.Height; py++)
        {
            for (int px = 0; px < resized.Width; px++)
            {
                var src = SkiaImageHelpers.GetPixel(rSpan, resized.Width, px, py);
                if (src.A == 0)
                {
                    continue;
                }

                int tx = drawX + px;
                int ty = drawY + py;
                if (tx < 0 || tx >= canvas.Width || ty < 0 || ty >= canvas.Height)
                {
                    continue;
                }

                if (src.A == 255)
                {
                    SkiaImageHelpers.SetPixel(cSpan, canvas.Width, tx, ty, src);
                }
                else
                {
                    var dst = SkiaImageHelpers.GetPixel(cSpan, canvas.Width, tx, ty);
                    float a = src.A / 255f;
                    float inv = 1f - a;
                    SkiaImageHelpers.SetPixel(cSpan, canvas.Width, tx, ty, new RgbaPixel(
                        (byte)Math.Clamp((src.R * a) + (dst.R * inv), 0, 255),
                        (byte)Math.Clamp((src.G * a) + (dst.G * inv), 0, 255),
                        (byte)Math.Clamp((src.B * a) + (dst.B * inv), 0, 255),
                        255));
                }
            }
        }

        DrawBitmapText(canvas, label.ToUpperInvariant(), x + 6, previewY + previewSize + 8, TextLight, scale: 1);
    }

    private static void DrawCheckerboard(SKBitmap img, int x, int y, int w, int h, int cellSize)
    {
        var span = img.GetPixelSpan();
        for (int py = 0; py < h; py++)
        {
            for (int px = 0; px < w; px++)
            {
                bool even = ((px / cellSize) + (py / cellSize)) % 2 == 0;
                int tx = x + px;
                int ty = y + py;
                if (tx >= 0 && tx < img.Width && ty >= 0 && ty < img.Height)
                {
                    SkiaImageHelpers.SetPixel(span, img.Width, tx, ty, even ? CheckerA : CheckerB);
                }
            }
        }
    }

    public static void FillRect(SKBitmap img, int x, int y, int w, int h, RgbaPixel color)
    {
        var span = img.GetPixelSpan();
        int xEnd = Math.Min(img.Width, x + w);
        int yEnd = Math.Min(img.Height, y + h);
        for (int py = Math.Max(0, y); py < yEnd; py++)
        {
            for (int px = Math.Max(0, x); px < xEnd; px++)
            {
                SkiaImageHelpers.SetPixel(span, img.Width, px, py, color);
            }
        }
    }

    private static void DrawBorder(SKBitmap img, int x, int y, int w, int h, RgbaPixel color)
    {
        FillRect(img, x, y, w, 1, color);
        FillRect(img, x, y + h - 1, w, 1, color);
        FillRect(img, x, y, 1, h, color);
        FillRect(img, x + w - 1, y, 1, h, color);
    }

    private static readonly Dictionary<char, byte[]> Font3x5 = new()
    {
        ['A'] = [0b010, 0b101, 0b111, 0b101, 0b101],
        ['B'] = [0b110, 0b101, 0b110, 0b101, 0b110],
        ['C'] = [0b011, 0b100, 0b100, 0b100, 0b011],
        ['D'] = [0b110, 0b101, 0b101, 0b101, 0b110],
        ['E'] = [0b111, 0b100, 0b110, 0b100, 0b111],
        ['F'] = [0b111, 0b100, 0b110, 0b100, 0b100],
        ['G'] = [0b011, 0b100, 0b101, 0b101, 0b011],
        ['H'] = [0b101, 0b101, 0b111, 0b101, 0b101],
        ['I'] = [0b111, 0b010, 0b010, 0b010, 0b111],
        ['J'] = [0b001, 0b001, 0b001, 0b101, 0b010],
        ['K'] = [0b101, 0b101, 0b110, 0b101, 0b101],
        ['L'] = [0b100, 0b100, 0b100, 0b100, 0b111],
        ['M'] = [0b101, 0b111, 0b101, 0b101, 0b101],
        ['N'] = [0b110, 0b101, 0b101, 0b101, 0b101],
        ['O'] = [0b010, 0b101, 0b101, 0b101, 0b010],
        ['P'] = [0b110, 0b101, 0b110, 0b100, 0b100],
        ['Q'] = [0b010, 0b101, 0b101, 0b011, 0b001],
        ['R'] = [0b110, 0b101, 0b110, 0b101, 0b101],
        ['S'] = [0b011, 0b100, 0b010, 0b001, 0b110],
        ['T'] = [0b111, 0b010, 0b010, 0b010, 0b010],
        ['U'] = [0b101, 0b101, 0b101, 0b101, 0b111],
        ['V'] = [0b101, 0b101, 0b101, 0b101, 0b010],
        ['W'] = [0b101, 0b101, 0b101, 0b111, 0b101],
        ['X'] = [0b101, 0b101, 0b010, 0b101, 0b101],
        ['Y'] = [0b101, 0b101, 0b010, 0b010, 0b010],
        ['Z'] = [0b111, 0b001, 0b010, 0b100, 0b111],
        ['0'] = [0b111, 0b101, 0b101, 0b101, 0b111],
        ['1'] = [0b010, 0b110, 0b010, 0b010, 0b111],
        ['2'] = [0b110, 0b001, 0b010, 0b100, 0b111],
        ['3'] = [0b110, 0b001, 0b010, 0b001, 0b110],
        ['4'] = [0b101, 0b101, 0b111, 0b001, 0b001],
        ['5'] = [0b111, 0b100, 0b110, 0b001, 0b110],
        ['6'] = [0b011, 0b100, 0b111, 0b101, 0b111],
        ['7'] = [0b111, 0b001, 0b010, 0b010, 0b010],
        ['8'] = [0b111, 0b101, 0b111, 0b101, 0b111],
        ['9'] = [0b111, 0b101, 0b111, 0b001, 0b110],
        ['#'] = [0b101, 0b111, 0b101, 0b111, 0b101],
        ['-'] = [0b000, 0b000, 0b111, 0b000, 0b000],
        ['_'] = [0b000, 0b000, 0b000, 0b000, 0b111],
        [':'] = [0b000, 0b010, 0b000, 0b010, 0b000],
        ['.'] = [0b000, 0b000, 0b000, 0b000, 0b010],
        ['/'] = [0b001, 0b001, 0b010, 0b100, 0b100],
        ['('] = [0b010, 0b100, 0b100, 0b100, 0b010],
        [')'] = [0b010, 0b001, 0b001, 0b001, 0b010],
        ['['] = [0b110, 0b100, 0b100, 0b100, 0b110],
        [']'] = [0b011, 0b001, 0b001, 0b001, 0b011],
        [' '] = [0b000, 0b000, 0b000, 0b000, 0b000]
    };

    public static void DrawBitmapText(SKBitmap img, string text, int x, int y, RgbaPixel color, int scale)
    {
        int curX = x;
        foreach (char ch in text)
        {
            if (curX + (3 * scale) >= img.Width)
            {
                break;
            }

            if (Font3x5.TryGetValue(ch, out var glyph))
            {
                for (int row = 0; row < 5; row++)
                {
                    byte bits = glyph[row];
                    for (int col = 0; col < 3; col++)
                    {
                        if ((bits & (1 << (2 - col))) != 0)
                        {
                            FillRect(img, curX + (col * scale), y + (row * scale), scale, scale, color);
                        }
                    }
                }
            }

            curX += 4 * scale;
        }
    }
}

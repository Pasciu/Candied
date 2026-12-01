using System;
using System.Collections.Generic;

namespace Candied.Vision.Analysis;

/// <summary>
/// Pure, zero-dependency in-memory contact-sheet composer that stitches a sequence of timestamped
/// PNG frames into a labeled multi-frame visual grid with crisp 5x7 bitmap HUD badges.
/// </summary>
public static class PurePngContactSheetBuilder
{
    private const int PaddingPx = 6;

    public static byte[] BuildContactSheet(
        IReadOnlyList<(byte[] PngBytes, string Label)> frames,
        out int sheetWidth,
        out int sheetHeight,
        int maxTileWidth = 480,
        int columns = 3)
    {
        sheetWidth = 0;
        sheetHeight = 0;

        if (frames == null || frames.Count == 0)
        {
            return Array.Empty<byte>();
        }

        var decoded = new List<(byte[] Rgba, int W, int H, string Label)>(frames.Count);
        foreach (var (png, label) in frames)
        {
            if (png == null || png.Length == 0)
            {
                continue;
            }

            try
            {
                byte[] rgba = PurePngDecoder.DecodeRgba(png, out int w, out int h);
                if (w > 0 && h > 0)
                {
                    decoded.Add((rgba, w, h, label ?? string.Empty));
                }
            }
            catch
            {
            }
        }

        if (decoded.Count == 0)
        {
            return Array.Empty<byte>();
        }

        int effectiveCols = Math.Clamp(columns, 1, Math.Max(1, decoded.Count));
        if (decoded.Count == 2)
        {
            effectiveCols = 2;
        }
        else if (decoded.Count == 4 && columns >= 2)
        {
            effectiveCols = 2;
        }

        int rows = (decoded.Count + effectiveCols - 1) / effectiveCols;
        int srcW = decoded[0].W;
        int srcH = decoded[0].H;
        int tileW = Math.Clamp(Math.Min(srcW, maxTileWidth), 120, 960);
        int tileH = Math.Max(68, (int)Math.Round((double)tileW * srcH / Math.Max(1, srcW)));

        sheetWidth = PaddingPx + effectiveCols * (tileW + PaddingPx);
        sheetHeight = PaddingPx + rows * (tileH + PaddingPx);

        byte[] canvas = new byte[sheetWidth * sheetHeight * 4];
        FillBackground(canvas, 18, 18, 22);

        for (int idx = 0; idx < decoded.Count; idx++)
        {
            int col = idx % effectiveCols;
            int row = idx / effectiveCols;
            int destX = PaddingPx + col * (tileW + PaddingPx);
            int destY = PaddingPx + row * (tileH + PaddingPx);

            var item = decoded[idx];
            BlitScaled(item.Rgba, item.W, item.H, canvas, sheetWidth, sheetHeight, destX, destY, tileW, tileH);
            DrawRectBorder(canvas, sheetWidth, sheetHeight, destX - 1, destY - 1, tileW + 2, tileH + 2, 56, 189, 248);

            if (!string.IsNullOrWhiteSpace(item.Label))
            {
                DrawLabelBadge(canvas, sheetWidth, sheetHeight, destX + 6, destY + 6, item.Label.Trim());
            }
        }

        return PurePngDecoder.EncodeRgbaToPng(canvas, sheetWidth, sheetHeight);
    }

    private static void FillBackground(byte[] rgba, byte r, byte g, byte b)
    {
        for (int i = 0; i < rgba.Length; i += 4)
        {
            rgba[i] = r;
            rgba[i + 1] = g;
            rgba[i + 2] = b;
            rgba[i + 3] = 255;
        }
    }

    private static void BlitScaled(
        byte[] src,
        int srcW,
        int srcH,
        byte[] dst,
        int dstW,
        int dstH,
        int offsetX,
        int offsetY,
        int targetW,
        int targetH)
    {
        for (int ty = 0; ty < targetH; ty++)
        {
            int dy = offsetY + ty;
            if (dy < 0 || dy >= dstH) continue;
            int sy = Math.Min(srcH - 1, (ty * srcH) / targetH);

            for (int tx = 0; tx < targetW; tx++)
            {
                int dx = offsetX + tx;
                if (dx < 0 || dx >= dstW) continue;
                int sx = Math.Min(srcW - 1, (tx * srcW) / targetW);

                int sIdx = (sy * srcW + sx) * 4;
                int dIdx = (dy * dstW + dx) * 4;
                dst[dIdx] = src[sIdx];
                dst[dIdx + 1] = src[sIdx + 1];
                dst[dIdx + 2] = src[sIdx + 2];
                dst[dIdx + 3] = 255;
            }
        }
    }

    private static void DrawRectBorder(
        byte[] dst,
        int dstW,
        int dstH,
        int x,
        int y,
        int w,
        int h,
        byte r,
        byte g,
        byte b)
    {
        for (int ix = x; ix < x + w; ix++)
        {
            SetPixel(dst, dstW, dstH, ix, y, r, g, b);
            SetPixel(dst, dstW, dstH, ix, y + h - 1, r, g, b);
        }

        for (int iy = y; iy < y + h; iy++)
        {
            SetPixel(dst, dstW, dstH, x, iy, r, g, b);
            SetPixel(dst, dstW, dstH, x + w - 1, iy, r, g, b);
        }
    }

    private static void DrawLabelBadge(
        byte[] dst,
        int dstW,
        int dstH,
        int x,
        int y,
        string label)
    {
        const int scale = 2;
        const int glyphW = 5 * scale;
        const int glyphH = 7 * scale;
        const int spacing = 1 * scale;

        string text = label.Length > 22 ? label[..22] : label;
        int textPxW = text.Length * (glyphW + spacing) - spacing;
        int boxW = textPxW + 10;
        int boxH = glyphH + 8;

        for (int by = y; by < y + boxH; by++)
        {
            if (by < 0 || by >= dstH) continue;
            for (int bx = x; bx < x + boxW; bx++)
            {
                if (bx < 0 || bx >= dstW) continue;
                int idx = (by * dstW + bx) * 4;
                dst[idx] = (byte)(dst[idx] / 4);
                dst[idx + 1] = (byte)(dst[idx + 1] / 4);
                dst[idx + 2] = (byte)(dst[idx + 2] / 4);
                dst[idx + 3] = 255;
            }
        }

        int cursorX = x + 5;
        int cursorY = y + 4;
        foreach (char rawChar in text)
        {
            byte[] rows = GetGlyph5x7(char.ToUpperInvariant(rawChar));
            for (int gy = 0; gy < 7; gy++)
            {
                byte rowBits = rows[gy];
                for (int gx = 0; gx < 5; gx++)
                {
                    if ((rowBits & (1 << (4 - gx))) != 0)
                    {
                        for (int sy = 0; sy < scale; sy++)
                        {
                            for (int sx = 0; sx < scale; sx++)
                            {
                                SetPixel(dst, dstW, dstH, cursorX + gx * scale + sx, cursorY + gy * scale + sy, 250, 204, 21);
                            }
                        }
                    }
                }
            }

            cursorX += glyphW + spacing;
        }
    }

    private static void SetPixel(byte[] dst, int dstW, int dstH, int x, int y, byte r, byte g, byte b)
    {
        if (x < 0 || x >= dstW || y < 0 || y >= dstH) return;
        int idx = (y * dstW + x) * 4;
        dst[idx] = r;
        dst[idx + 1] = g;
        dst[idx + 2] = b;
        dst[idx + 3] = 255;
    }

    private static byte[] GetGlyph5x7(char c) => c switch
    {
        '0' => [0x0E, 0x11, 0x13, 0x15, 0x19, 0x11, 0x0E],
        '1' => [0x04, 0x0C, 0x04, 0x04, 0x04, 0x04, 0x0E],
        '2' => [0x0E, 0x11, 0x01, 0x06, 0x08, 0x10, 0x1F],
        '3' => [0x1F, 0x02, 0x04, 0x02, 0x01, 0x11, 0x0E],
        '4' => [0x02, 0x06, 0x0A, 0x12, 0x1F, 0x02, 0x02],
        '5' => [0x1F, 0x10, 0x1E, 0x01, 0x01, 0x11, 0x0E],
        '6' => [0x06, 0x08, 0x10, 0x1E, 0x11, 0x11, 0x0E],
        '7' => [0x1F, 0x01, 0x02, 0x04, 0x08, 0x08, 0x08],
        '8' => [0x0E, 0x11, 0x11, 0x0E, 0x11, 0x11, 0x0E],
        '9' => [0x0E, 0x11, 0x11, 0x0F, 0x01, 0x02, 0x0C],
        '#' => [0x0A, 0x1F, 0x0A, 0x0A, 0x1F, 0x0A, 0x00],
        '+' => [0x00, 0x04, 0x04, 0x1F, 0x04, 0x04, 0x00],
        '-' => [0x00, 0x00, 0x00, 0x1F, 0x00, 0x00, 0x00],
        '.' => [0x00, 0x00, 0x00, 0x00, 0x00, 0x0C, 0x0C],
        ':' => [0x00, 0x0C, 0x0C, 0x00, 0x0C, 0x0C, 0x00],
        'S' => [0x0F, 0x10, 0x10, 0x0E, 0x01, 0x01, 0x1E],
        'M' => [0x11, 0x1B, 0x15, 0x15, 0x11, 0x11, 0x11],
        'F' => [0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x10],
        'T' => [0x1F, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04],
        ' ' => [0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00],
        _ => [0x0E, 0x11, 0x01, 0x06, 0x04, 0x00, 0x04]
    };
}

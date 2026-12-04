using System;
using System.IO;
using Candied.Core.Models;
using SkiaSharp;

namespace Candied.Assets.Internal.Mesh3D;

internal static class MeshTurnaroundRenderer
{
    private static readonly RgbaPixel CanvasBg = new(24, 24, 30, 255);
    private static readonly RgbaPixel QuadrantDivider = new(58, 58, 72, 255);
    private static readonly RgbaPixel GroundAxis = new(44, 52, 68, 255);
    private static readonly RgbaPixel LabelColor = new(209, 213, 219, 255);
    private static readonly RgbaPixel DefaultBaseColor = new(184, 194, 212, 255);

    private static readonly (string Label, float YawDegrees, float PitchDegrees)[] Views =
    [
        ("FRONT (0)", 0f, 15f),
        ("RIGHT (90)", 90f, 15f),
        ("BACK (180)", 180f, 15f),
        ("LEFT (270)", 270f, 15f)
    ];

    public static void RenderFourAngleTurnaround(
        Mesh3DDocument doc,
        MeshTechnicalSpec spec,
        string? albedoTexturePath,
        string outputPngPath)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(spec);

        const int canvasSize = 512;
        const int quadSize = 256;

        SKBitmap? albedo = TryLoadAlbedo(albedoTexturePath, doc.EmbeddedAlbedoBytes);
        RgbaPixel flatColor = ColorAndPaletteAnalyzer.TryParseHex(spec.BaseColorHex ?? string.Empty, out var parsed)
            ? parsed
            : DefaultBaseColor;

        try
        {
            using var canvas = SkiaImageHelpers.CreateRgbaBitmap(canvasSize, canvasSize);
            ComparisonContactSheetRenderer.FillRect(canvas, 0, 0, canvasSize, canvasSize, CanvasBg);

            var bounds = Mesh3DBounds.Compute(doc.Positions);
            var center = bounds.IsValid ? bounds.Center : default;
            float radius = bounds.IsValid ? MathF.Max(1e-4f, bounds.Size.Length() * 0.5f) : 1f;
            float scalePx = (quadSize * 0.42f) / radius;

            var zBuffer = new float[quadSize * quadSize];
            var lightDir = new Vec3(0.45f, 0.72f, 0.52f).Normalized();

            for (int q = 0; q < Views.Length; q++)
            {
                int qx = (q % 2) * quadSize;
                int qy = (q / 2) * quadSize;

                // Subtle horizon baseline in each quadrant
                ComparisonContactSheetRenderer.FillRect(canvas, qx + 16, qy + (int)(quadSize * 0.78f), quadSize - 32, 1, GroundAxis);

                Array.Fill(zBuffer, float.NegativeInfinity);
                RasterizeView(
                    doc,
                    canvas,
                    zBuffer,
                    qx,
                    qy,
                    quadSize,
                    center,
                    scalePx,
                    Views[q].YawDegrees,
                    Views[q].PitchDegrees,
                    lightDir,
                    albedo,
                    flatColor);

                ComparisonContactSheetRenderer.DrawBitmapText(
                    canvas,
                    Views[q].Label,
                    qx + 10,
                    qy + 10,
                    LabelColor,
                    scale: 1);
            }

            ComparisonContactSheetRenderer.FillRect(canvas, quadSize, 0, 1, canvasSize, QuadrantDivider);
            ComparisonContactSheetRenderer.FillRect(canvas, 0, quadSize, canvasSize, 1, QuadrantDivider);

            SkiaImageHelpers.SavePng(canvas, outputPngPath);
        }
        finally
        {
            albedo?.Dispose();
        }
    }

    public static bool RenderCompositeFromViews(string viewsDirectory, string outputPngPath)
    {
        const int canvasSize = 512;
        const int quadSize = 256;

        try
        {
            string[] fileNames = ["view_0.png", "view_90.png", "view_180.png", "view_270.png"];
            foreach (var f in fileNames)
            {
                if (!File.Exists(Path.Combine(viewsDirectory, f)))
                {
                    return false;
                }
            }

            using var canvas = SkiaImageHelpers.CreateRgbaBitmap(canvasSize, canvasSize);
            ComparisonContactSheetRenderer.FillRect(canvas, 0, 0, canvasSize, canvasSize, CanvasBg);
            var cSpan = canvas.GetPixelSpan();

            for (int q = 0; q < Views.Length; q++)
            {
                int qx = (q % 2) * quadSize;
                int qy = (q / 2) * quadSize;
                using var viewRaw = SkiaImageHelpers.LoadRgbaBitmap(Path.Combine(viewsDirectory, fileNames[q]), quadSize, quadSize);
                using var viewBmp = viewRaw.Width == quadSize && viewRaw.Height == quadSize
                    ? SkiaImageHelpers.CloneRgbaBitmap(viewRaw)
                    : SkiaImageHelpers.ResizeRgba(viewRaw, quadSize, quadSize, new SKSamplingOptions(SKCubicResampler.Mitchell));

                var vSpan = viewBmp.GetPixelSpan();
                for (int py = 0; py < quadSize; py++)
                {
                    for (int px = 0; px < quadSize; px++)
                    {
                        var src = SkiaImageHelpers.GetPixel(vSpan, quadSize, px, py);
                        if (src.A == 0) continue;

                        if (src.A == 255)
                        {
                            SkiaImageHelpers.SetPixel(cSpan, canvasSize, qx + px, qy + py, src);
                        }
                        else
                        {
                            var dst = SkiaImageHelpers.GetPixel(cSpan, canvasSize, qx + px, qy + py);
                            float a = src.A / 255f;
                            float inv = 1f - a;
                            SkiaImageHelpers.SetPixel(cSpan, canvasSize, qx + px, qy + py, new RgbaPixel(
                                (byte)Math.Clamp((src.R * a) + (dst.R * inv), 0, 255),
                                (byte)Math.Clamp((src.G * a) + (dst.G * inv), 0, 255),
                                (byte)Math.Clamp((src.B * a) + (dst.B * inv), 0, 255),
                                255));
                        }
                    }
                }

                ComparisonContactSheetRenderer.DrawBitmapText(canvas, Views[q].Label, qx + 10, qy + 10, LabelColor, scale: 1);
            }

            ComparisonContactSheetRenderer.FillRect(canvas, quadSize, 0, 1, canvasSize, QuadrantDivider);
            ComparisonContactSheetRenderer.FillRect(canvas, 0, quadSize, canvasSize, 1, QuadrantDivider);
            SkiaImageHelpers.SavePng(canvas, outputPngPath);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static SKBitmap? TryLoadAlbedo(string? albedoTexturePath, byte[]? embeddedBytes)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(albedoTexturePath) && File.Exists(albedoTexturePath))
            {
                return SkiaImageHelpers.LoadRgbaBitmap(albedoTexturePath, 512, 512);
            }

            if (embeddedBytes is { Length: > 0 })
            {
                return SkiaImageHelpers.LoadRgbaBitmap(embeddedBytes);
            }
        }
        catch
        {
        }

        return null;
    }

    private static void RasterizeView(
        Mesh3DDocument doc,
        SKBitmap canvas,
        float[] zBuffer,
        int originX,
        int originY,
        int quadSize,
        Vec3 center,
        float scalePx,
        float yawDeg,
        float pitchDeg,
        Vec3 lightDir,
        SKBitmap? albedo,
        RgbaPixel flatColor)
    {
        float yaw = yawDeg * (MathF.PI / 180f);
        float pitch = pitchDeg * (MathF.PI / 180f);
        float cosY = MathF.Cos(yaw), sinY = MathF.Sin(yaw);
        float cosP = MathF.Cos(pitch), sinP = MathF.Sin(pitch);

        var cSpan = canvas.GetPixelSpan();
        var albedoSpan = albedo != null ? albedo.GetPixelSpan() : Span<byte>.Empty;
        int albedoW = albedo?.Width ?? 0;
        int albedoH = albedo?.Height ?? 0;

        float halfQuad = quadSize * 0.5f;

        Vec3 TransformPoint(Vec3 p)
        {
            var rel = p - center;
            float rx = (rel.X * cosY) - (rel.Z * sinY);
            float rz = (rel.X * sinY) + (rel.Z * cosY);
            float ry = rel.Y;

            float py = (ry * cosP) - (rz * sinP);
            float pz = (ry * sinP) + (rz * cosP);
            return new Vec3(
                halfQuad + (rx * scalePx),
                halfQuad - (py * scalePx),
                pz);
        }

        Vec3 TransformNormal(Vec3 n)
        {
            float rx = (n.X * cosY) - (n.Z * sinY);
            float rz = (n.X * sinY) + (n.Z * cosY);
            float ry = n.Y;

            float py = (ry * cosP) - (rz * sinP);
            float pz = (ry * sinP) + (rz * cosP);
            return new Vec3(rx, py, pz).Normalized();
        }

        for (int i = 0; i < doc.Triangles.Count; i++)
        {
            var tri = doc.Triangles[i];
            if (tri.V0 < 0 || tri.V1 < 0 || tri.V2 < 0 ||
                tri.V0 >= doc.Positions.Count || tri.V1 >= doc.Positions.Count || tri.V2 >= doc.Positions.Count)
            {
                continue;
            }

            var p0 = TransformPoint(doc.Positions[tri.V0]);
            var p1 = TransformPoint(doc.Positions[tri.V1]);
            var p2 = TransformPoint(doc.Positions[tri.V2]);

            float area = ((p1.X - p0.X) * (p2.Y - p0.Y)) - ((p2.X - p0.X) * (p1.Y - p0.Y));
            if (MathF.Abs(area) < 1e-4f)
            {
                continue;
            }

            Vec3 vNormal;
            if (tri.N0 >= 0 && tri.N0 < doc.Normals.Count &&
                tri.N1 >= 0 && tri.N1 < doc.Normals.Count &&
                tri.N2 >= 0 && tri.N2 < doc.Normals.Count)
            {
                vNormal = TransformNormal((doc.Normals[tri.N0] + doc.Normals[tri.N1] + doc.Normals[tri.N2]).Normalized());
            }
            else
            {
                var rawN = Vec3.Cross(
                    doc.Positions[tri.V1] - doc.Positions[tri.V0],
                    doc.Positions[tri.V2] - doc.Positions[tri.V0]);
                vNormal = TransformNormal(rawN.Normalized());
            }

            // Two-sided illumination with subtle backface dimming so inverted winding stays visible
            float ndl = Vec3.Dot(vNormal, lightDir);
            bool backFacing = area > 0f; // screen Y-down
            float lighting = backFacing
                ? Math.Clamp(0.28f + (MathF.Abs(ndl) * 0.35f), 0.22f, 0.7f)
                : Math.Clamp(0.32f + (MathF.Max(0f, ndl) * 0.68f) + (vNormal.Y * 0.1f), 0.28f, 1.1f);

            int minX = Math.Clamp((int)MathF.Floor(MathF.Min(p0.X, MathF.Min(p1.X, p2.X))), 0, quadSize - 1);
            int maxX = Math.Clamp((int)MathF.Ceiling(MathF.Max(p0.X, MathF.Max(p1.X, p2.X))), 0, quadSize - 1);
            int minY = Math.Clamp((int)MathF.Floor(MathF.Min(p0.Y, MathF.Min(p1.Y, p2.Y))), 0, quadSize - 1);
            int maxY = Math.Clamp((int)MathF.Ceiling(MathF.Max(p0.Y, MathF.Max(p1.Y, p2.Y))), 0, quadSize - 1);

            bool hasTriUvs = albedo != null &&
                tri.U0 >= 0 && tri.U0 < doc.Uvs.Count &&
                tri.U1 >= 0 && tri.U1 < doc.Uvs.Count &&
                tri.U2 >= 0 && tri.U2 < doc.Uvs.Count;

            Vec2 uv0 = hasTriUvs ? doc.Uvs[tri.U0] : default;
            Vec2 uv1 = hasTriUvs ? doc.Uvs[tri.U1] : default;
            Vec2 uv2 = hasTriUvs ? doc.Uvs[tri.U2] : default;

            float invArea = 1f / area;

            for (int py = minY; py <= maxY; py++)
            {
                for (int px = minX; px <= maxX; px++)
                {
                    float fx = px + 0.5f;
                    float fy = py + 0.5f;

                    float w0 = (((p2.X - p1.X) * (fy - p1.Y)) - ((p2.Y - p1.Y) * (fx - p1.X))) * invArea;
                    float w1 = (((p0.X - p2.X) * (fy - p2.Y)) - ((p0.Y - p2.Y) * (fx - p2.X))) * invArea;
                    float w2 = 1f - w0 - w1;

                    if (w0 < -1e-4f || w1 < -1e-4f || w2 < -1e-4f)
                    {
                        continue;
                    }

                    float depth = (w0 * p0.Z) + (w1 * p1.Z) + (w2 * p2.Z);
                    int zIdx = (py * quadSize) + px;
                    if (depth <= zBuffer[zIdx])
                    {
                        continue;
                    }

                    zBuffer[zIdx] = depth;

                    RgbaPixel baseCol = flatColor;
                    if (hasTriUvs)
                    {
                        float u = (w0 * uv0.X) + (w1 * uv1.X) + (w2 * uv2.X);
                        float v = (w0 * uv0.Y) + (w1 * uv1.Y) + (w2 * uv2.Y);
                        int tx = Math.Clamp((int)(Wrap01(u) * (albedoW - 1)), 0, albedoW - 1);
                        int ty = Math.Clamp((int)((1f - Wrap01(v)) * (albedoH - 1)), 0, albedoH - 1);
                        baseCol = SkiaImageHelpers.GetPixel(albedoSpan, albedoW, tx, ty);
                    }

                    var shaded = new RgbaPixel(
                        (byte)Math.Clamp((int)MathF.Round(baseCol.R * lighting), 0, 255),
                        (byte)Math.Clamp((int)MathF.Round(baseCol.G * lighting), 0, 255),
                        (byte)Math.Clamp((int)MathF.Round(baseCol.B * lighting), 0, 255),
                        255);

                    SkiaImageHelpers.SetPixel(cSpan, canvas.Width, originX + px, originY + py, shaded);
                }
            }
        }
    }

    private static float Wrap01(float val)
    {
        float f = val - MathF.Floor(val);
        return f < 0f ? f + 1f : f;
    }
}

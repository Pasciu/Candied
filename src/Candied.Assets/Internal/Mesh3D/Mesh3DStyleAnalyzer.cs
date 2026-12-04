using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Candied.Core.Models;

namespace Candied.Assets.Internal.Mesh3D;

internal sealed record MeshStyleSample(
    string SourceMeshPath,
    int TriangleCount,
    string ShadingMode,
    float BoundsWidth,
    float BoundsHeight,
    float BoundsDepth,
    float MaxScaleMeters,
    bool HasUvs
);

internal static class Mesh3DStyleAnalyzer
{
    public static bool IsMeshFile(string filePath) =>
        !string.IsNullOrWhiteSpace(filePath) &&
        (filePath.EndsWith(".obj", StringComparison.OrdinalIgnoreCase) ||
         filePath.EndsWith(".glb", StringComparison.OrdinalIgnoreCase));

    public static Mesh3DDocument ParseMeshDocument(string meshPath)
    {
        if (string.IsNullOrWhiteSpace(meshPath) || !File.Exists(meshPath))
        {
            throw new FileNotFoundException($"Mesh file not found: '{meshPath}'.", meshPath);
        }

        string name = Path.GetFileNameWithoutExtension(meshPath);
        if (meshPath.EndsWith(".glb", StringComparison.OrdinalIgnoreCase))
        {
            return GlbMeshCodec.Parse(File.ReadAllBytes(meshPath), name);
        }

        return WavefrontObjCodec.Parse(File.ReadAllText(meshPath), name);
    }

    public static string? TryFindSiblingAlbedoPath(string meshPath)
    {
        if (string.IsNullOrWhiteSpace(meshPath))
        {
            return null;
        }

        string? dir = Path.GetDirectoryName(meshPath);
        string stem = Path.GetFileNameWithoutExtension(meshPath);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
        {
            return null;
        }

        string[] directCandidates =
        [
            Path.Combine(dir, $"{stem}.png"),
            Path.Combine(dir, $"{stem}_albedo.png"),
            Path.Combine(dir, $"{stem}_diffuse.png"),
            Path.Combine(dir, $"{stem}_basecolor.png")
        ];

        foreach (var cand in directCandidates)
        {
            if (File.Exists(cand))
            {
                return cand;
            }
        }

        string matJson = Path.Combine(dir, $"{stem}.json");
        if (File.Exists(matJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(matJson));
                if (doc.RootElement.TryGetProperty("textures", out var textures) && textures.ValueKind == JsonValueKind.Object)
                {
                    foreach (var key in new[] { "_BaseMap", "_MainTex", "_Albedo" })
                    {
                        if (textures.TryGetProperty(key, out var slot) &&
                            slot.ValueKind == JsonValueKind.Object &&
                            slot.TryGetProperty("textureName", out var tn) &&
                            tn.ValueKind == JsonValueKind.String)
                        {
                            string? texName = tn.GetString();
                            if (!string.IsNullOrWhiteSpace(texName))
                            {
                                string texFile = Path.Combine(dir, $"{texName}.png");
                                if (File.Exists(texFile))
                                {
                                    return texFile;
                                }
                            }
                        }
                    }
                }
            }
            catch
            {
            }
        }

        return null;
    }

    public static MeshStyleSample AnalyzeMeshDocument(Mesh3DDocument doc, string sourceMeshPath)
    {
        var bounds = Mesh3DBounds.Compute(doc.Positions);
        var size = bounds.IsValid ? bounds.Size : default;
        float maxScale = bounds.IsValid ? MathF.Max(0.01f, bounds.MaxDimension) : 1.0f;

        bool hasUvs = doc.Uvs.Count > 0 &&
                      doc.Triangles.Count > 0 &&
                      doc.Triangles.Any(t => t.U0 >= 0 && t.U1 >= 0 && t.U2 >= 0);

        string shadingMode = ClassifyShadingMode(doc);

        return new MeshStyleSample(
            SourceMeshPath: sourceMeshPath,
            TriangleCount: doc.Triangles.Count,
            ShadingMode: shadingMode,
            BoundsWidth: MathF.Round(size.X, 4),
            BoundsHeight: MathF.Round(size.Y, 4),
            BoundsDepth: MathF.Round(size.Z, 4),
            MaxScaleMeters: MathF.Round(maxScale, 4),
            HasUvs: hasUvs);
    }

    public static MeshStyleDna AggregateStyleDna(IReadOnlyList<MeshStyleSample> samples)
    {
        if (samples.Count == 0)
        {
            return new MeshStyleDna(0, 0, 0, "Smooth", 1f, 1f, 1f, 1f, 0.0, []);
        }

        var tris = samples.Select(s => s.TriangleCount).OrderBy(x => x).ToList();
        int typicalTris = tris[tris.Count / 2];
        int minTris = tris[0];
        int maxTris = tris[^1];

        int flatCount = samples.Count(s => string.Equals(s.ShadingMode, "FlatFaceted", StringComparison.OrdinalIgnoreCase));
        int smoothCount = samples.Count(s => string.Equals(s.ShadingMode, "Smooth", StringComparison.OrdinalIgnoreCase));
        string shading = flatCount > smoothCount
            ? "FlatFaceted"
            : (smoothCount > 0 && flatCount == 0 ? "Smooth" : (smoothCount >= flatCount ? "Smooth" : "Mixed"));

        float avgW = MathF.Round(samples.Average(s => s.BoundsWidth), 4);
        float avgH = MathF.Round(samples.Average(s => s.BoundsHeight), 4);
        float avgD = MathF.Round(samples.Average(s => s.BoundsDepth), 4);

        var scales = samples.Select(s => s.MaxScaleMeters).OrderBy(x => x).ToList();
        float recScale = MathF.Round(scales[scales.Count / 2], 4);
        double uvCoverage = Math.Round((double)samples.Count(s => s.HasUvs) / samples.Count, 3);

        return new MeshStyleDna(
            TypicalTriangleCount: typicalTris,
            MinTriangleCount: minTris,
            MaxTriangleCount: maxTris,
            ShadingMode: shading,
            TypicalBoundsWidth: avgW,
            TypicalBoundsHeight: avgH,
            TypicalBoundsDepth: avgD,
            RecommendedScaleMeters: recScale > 0f ? recScale : 1f,
            UvCoverageRatio: uvCoverage,
            SourceMeshPaths: samples.Select(s => s.SourceMeshPath).ToList());
    }

    private static string ClassifyShadingMode(Mesh3DDocument doc)
    {
        if (doc.Triangles.Count == 0 || doc.Normals.Count == 0 || doc.Positions.Count == 0)
        {
            return "FlatFaceted";
        }

        var normalsByPosKey = new Dictionary<(int X, int Y, int Z), List<Vec3>>();
        int trianglesChecked = 0;
        int flatTriangles = 0;

        for (int i = 0; i < doc.Triangles.Count; i++)
        {
            var t = doc.Triangles[i];
            if (t.V0 < 0 || t.V1 < 0 || t.V2 < 0 ||
                t.N0 < 0 || t.N1 < 0 || t.N2 < 0 ||
                t.N0 >= doc.Normals.Count || t.N1 >= doc.Normals.Count || t.N2 >= doc.Normals.Count)
            {
                continue;
            }

            trianglesChecked++;
            var p0 = doc.Positions[t.V0];
            var p1 = doc.Positions[t.V1];
            var p2 = doc.Positions[t.V2];
            var faceNormal = Vec3.Cross(p1 - p0, p2 - p0).Normalized();

            var n0 = doc.Normals[t.N0];
            var n1 = doc.Normals[t.N1];
            var n2 = doc.Normals[t.N2];

            float d0 = Vec3.Dot(n0, faceNormal);
            float d1 = Vec3.Dot(n1, faceNormal);
            float d2 = Vec3.Dot(n2, faceNormal);
            if (d0 > 0.995f && d1 > 0.995f && d2 > 0.995f &&
                Vec3.Dot(n0, n1) > 0.995f && Vec3.Dot(n1, n2) > 0.995f)
            {
                flatTriangles++;
            }

            RecordPosNormal(normalsByPosKey, p0, n0);
            RecordPosNormal(normalsByPosKey, p1, n1);
            RecordPosNormal(normalsByPosKey, p2, n2);
        }

        if (trianglesChecked == 0)
        {
            return "FlatFaceted";
        }

        int sharpVerts = 0;
        int multiTriangleVerts = 0;
        foreach (var list in normalsByPosKey.Values)
        {
            if (list.Count < 2) continue;
            multiTriangleVerts++;
            bool allAligned = true;
            var first = list[0];
            for (int k = 1; k < list.Count; k++)
            {
                if (Vec3.Dot(first, list[k]) < 0.96f)
                {
                    allAligned = false;
                    break;
                }
            }

            if (!allAligned)
            {
                sharpVerts++;
            }
        }

        double flatRatio = (double)flatTriangles / trianglesChecked;
        if (multiTriangleVerts > 0)
        {
            double sharpRatio = (double)sharpVerts / multiTriangleVerts;
            if (sharpRatio >= 0.55 || flatRatio >= 0.75) return "FlatFaceted";
            if (sharpRatio <= 0.15 && flatRatio < 0.4) return "Smooth";
            return "Mixed";
        }

        return flatRatio >= 0.7 ? "FlatFaceted" : "Smooth";
    }

    private static void RecordPosNormal(
        Dictionary<(int X, int Y, int Z), List<Vec3>> map,
        Vec3 pos,
        Vec3 norm)
    {
        var key = (
            (int)MathF.Round(pos.X * 1000f),
            (int)MathF.Round(pos.Y * 1000f),
            (int)MathF.Round(pos.Z * 1000f));

        if (!map.TryGetValue(key, out var list))
        {
            list = [];
            map[key] = list;
        }

        if (list.Count < 8)
        {
            list.Add(norm.Normalized());
        }
    }
}

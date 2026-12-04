using System;
using System.Linq;
using Candied.Core.Models;

namespace Candied.Assets.Internal.Mesh3D;

internal static class Mesh3DNormalizer
{
    public static MeshMetricsSnapshot Normalize(
        Mesh3DDocument doc,
        MeshTechnicalSpec spec,
        string sourceFormat,
        bool usedBlenderCli)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(spec);

        var bounds = Mesh3DBounds.Compute(doc.Positions);
        if (bounds.IsValid && doc.Positions.Count > 0)
        {
            Vec3 shift = spec.PivotPolicy switch
            {
                MeshPivotPolicy.BottomCenter => new Vec3(bounds.Center.X, bounds.Min.Y, bounds.Center.Z),
                MeshPivotPolicy.CenterBounds => bounds.Center,
                _ => default
            };

            float maxDim = bounds.MaxDimension;
            float scale = spec.TargetScaleMeters > 0f && maxDim > 1e-6f
                ? spec.TargetScaleMeters / maxDim
                : 1f;

            for (int i = 0; i < doc.Positions.Count; i++)
            {
                var p = (doc.Positions[i] - shift) * scale;
                if (spec.FlipHandednessX)
                {
                    p = new Vec3(-p.X, p.Y, p.Z);
                }

                doc.Positions[i] = p;
            }

            if (spec.FlipHandednessX)
            {
                for (int i = 0; i < doc.Normals.Count; i++)
                {
                    var n = doc.Normals[i];
                    doc.Normals[i] = new Vec3(-n.X, n.Y, n.Z).Normalized();
                }

                for (int i = 0; i < doc.Triangles.Count; i++)
                {
                    var t = doc.Triangles[i];
                    doc.Triangles[i] = new Mesh3DTriangle(
                        t.V0, t.V2, t.V1,
                        t.N0, t.N2, t.N1,
                        t.U0, t.U2, t.U1,
                        t.SubMeshIndex);
                }
            }
        }

        bool missingNormals = doc.Normals.Count == 0 || doc.Triangles.Any(t => t.N0 < 0 || t.N1 < 0 || t.N2 < 0);
        if (spec.RecalculateNormalsIfMissing && missingNormals && doc.Positions.Count > 0 && doc.Triangles.Count > 0)
        {
            RecalculateSmoothNormals(doc);
        }

        var finalBounds = Mesh3DBounds.Compute(doc.Positions);
        var size = finalBounds.IsValid ? finalBounds.Size : default;

        bool hasNormals = doc.Normals.Count > 0 && doc.Triangles.Count > 0 && doc.Triangles.All(t => t.N0 >= 0 && t.N1 >= 0 && t.N2 >= 0);
        bool hasUvs = doc.Uvs.Count > 0 && doc.Triangles.Count > 0 && doc.Triangles.All(t => t.U0 >= 0 && t.U1 >= 0 && t.U2 >= 0);

        return new MeshMetricsSnapshot(
            VertexCount: doc.Positions.Count,
            TriangleCount: doc.Triangles.Count,
            HasNormals: hasNormals,
            HasUvs: hasUvs,
            SubMeshCount: Math.Max(1, doc.SubMeshNames.Count),
            BoundsWidth: MathF.Round(size.X, 4),
            BoundsHeight: MathF.Round(size.Y, 4),
            BoundsDepth: MathF.Round(size.Z, 4),
            Format: sourceFormat,
            UsedBlenderCli: usedBlenderCli);
    }

    private static void RecalculateSmoothNormals(Mesh3DDocument doc)
    {
        var accum = new Vec3[doc.Positions.Count];
        for (int i = 0; i < doc.Triangles.Count; i++)
        {
            var t = doc.Triangles[i];
            if (t.V0 < 0 || t.V1 < 0 || t.V2 < 0 ||
                t.V0 >= doc.Positions.Count || t.V1 >= doc.Positions.Count || t.V2 >= doc.Positions.Count)
            {
                continue;
            }

            var p0 = doc.Positions[t.V0];
            var p1 = doc.Positions[t.V1];
            var p2 = doc.Positions[t.V2];
            var faceNormal = Vec3.Cross(p1 - p0, p2 - p0);
            accum[t.V0] += faceNormal;
            accum[t.V1] += faceNormal;
            accum[t.V2] += faceNormal;
        }

        doc.Normals.Clear();
        for (int i = 0; i < accum.Length; i++)
        {
            doc.Normals.Add(accum[i].Length() > 1e-8f ? accum[i].Normalized() : new Vec3(0f, 1f, 0f));
        }

        for (int i = 0; i < doc.Triangles.Count; i++)
        {
            var t = doc.Triangles[i];
            doc.Triangles[i] = t with { N0 = t.V0, N1 = t.V1, N2 = t.V2 };
        }
    }
}

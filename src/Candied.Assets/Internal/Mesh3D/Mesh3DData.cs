using System;
using System.Collections.Generic;

namespace Candied.Assets.Internal.Mesh3D;

internal readonly record struct Vec2(float X, float Y);

internal readonly record struct Vec3(float X, float Y, float Z)
{
    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vec3 operator *(Vec3 a, float s) => new(a.X * s, a.Y * s, a.Z * s);

    public static float Dot(Vec3 a, Vec3 b) => (a.X * b.X) + (a.Y * b.Y) + (a.Z * b.Z);

    public static Vec3 Cross(Vec3 a, Vec3 b) => new(
        (a.Y * b.Z) - (a.Z * b.Y),
        (a.Z * b.X) - (a.X * b.Z),
        (a.X * b.Y) - (a.Y * b.X));

    public float Length() => MathF.Sqrt((X * X) + (Y * Y) + (Z * Z));

    public Vec3 Normalized()
    {
        float len = Length();
        return len > 1e-8f ? new Vec3(X / len, Y / len, Z / len) : new Vec3(0f, 1f, 0f);
    }
}

internal readonly record struct Mesh3DBounds(Vec3 Min, Vec3 Max)
{
    public bool IsValid => Max.X >= Min.X && Max.Y >= Min.Y && Max.Z >= Min.Z;
    public Vec3 Size => new(Math.Max(0f, Max.X - Min.X), Math.Max(0f, Max.Y - Min.Y), Math.Max(0f, Max.Z - Min.Z));
    public Vec3 Center => new((Min.X + Max.X) * 0.5f, (Min.Y + Max.Y) * 0.5f, (Min.Z + Max.Z) * 0.5f);
    public float MaxDimension => MathF.Max(Size.X, MathF.Max(Size.Y, Size.Z));

    public static Mesh3DBounds Compute(IReadOnlyList<Vec3> positions)
    {
        if (positions.Count == 0)
        {
            return new Mesh3DBounds(default, new Vec3(-1f, -1f, -1f));
        }

        float minX = float.PositiveInfinity, minY = float.PositiveInfinity, minZ = float.PositiveInfinity;
        float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity, maxZ = float.NegativeInfinity;

        for (int i = 0; i < positions.Count; i++)
        {
            var p = positions[i];
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.Z < minZ) minZ = p.Z;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
            if (p.Z > maxZ) maxZ = p.Z;
        }

        return new Mesh3DBounds(new Vec3(minX, minY, minZ), new Vec3(maxX, maxY, maxZ));
    }
}

internal readonly record struct Mesh3DTriangle(
    int V0,
    int V1,
    int V2,
    int N0,
    int N1,
    int N2,
    int U0,
    int U1,
    int U2,
    int SubMeshIndex
);

internal sealed class Mesh3DDocument
{
    public string Name { get; set; } = "Mesh";
    public List<Vec3> Positions { get; } = [];
    public List<Vec3> Normals { get; } = [];
    public List<Vec2> Uvs { get; } = [];
    public List<Mesh3DTriangle> Triangles { get; } = [];
    public List<string> SubMeshNames { get; } = [];
    public byte[]? EmbeddedAlbedoBytes { get; set; }

    public Mesh3DDocument(string? name = null)
    {
        if (!string.IsNullOrWhiteSpace(name))
        {
            Name = name.Trim();
        }
    }

    public int GetOrAddSubMesh(string subMeshName)
    {
        string clean = string.IsNullOrWhiteSpace(subMeshName) ? "default" : subMeshName.Trim();
        for (int i = 0; i < SubMeshNames.Count; i++)
        {
            if (string.Equals(SubMeshNames[i], clean, StringComparison.Ordinal))
            {
                return i;
            }
        }

        SubMeshNames.Add(clean);
        return SubMeshNames.Count - 1;
    }
}

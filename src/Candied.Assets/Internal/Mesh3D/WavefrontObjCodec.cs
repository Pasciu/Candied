using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Candied.Assets.Internal.Mesh3D;

internal static class WavefrontObjCodec
{
    private static readonly char[] WhitespaceSeparators = [' ', '\t'];
    private static readonly string[] LineSeparators = ["\r\n", "\r", "\n"];

    public static Mesh3DDocument Parse(string objText, string name = "Mesh")
    {
        var doc = new Mesh3DDocument(name);
        if (string.IsNullOrWhiteSpace(objText))
        {
            return doc;
        }

        int currentSubMesh = 0;
        var faceCorners = new List<(int V, int U, int N)>(8);
        var lines = objText.Split(LineSeparators, StringSplitOptions.RemoveEmptyEntries);

        foreach (var rawLine in lines)
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            var tokens = line.Split(WhitespaceSeparators, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0)
            {
                continue;
            }

            switch (tokens[0])
            {
                case "o" when tokens.Length >= 2 && doc.Positions.Count == 0 && doc.Triangles.Count == 0:
                    doc.Name = tokens[1];
                    break;

                case "g" when tokens.Length >= 2:
                    currentSubMesh = doc.GetOrAddSubMesh(tokens[1]);
                    break;

                case "usemtl" when tokens.Length >= 2:
                    currentSubMesh = doc.GetOrAddSubMesh(tokens[1]);
                    break;

                case "v" when tokens.Length >= 4:
                    if (TryParseFloat(tokens[1], out float vx) &&
                        TryParseFloat(tokens[2], out float vy) &&
                        TryParseFloat(tokens[3], out float vz))
                    {
                        doc.Positions.Add(new Vec3(vx, vy, vz));
                    }

                    break;

                case "vn" when tokens.Length >= 4:
                    if (TryParseFloat(tokens[1], out float nx) &&
                        TryParseFloat(tokens[2], out float ny) &&
                        TryParseFloat(tokens[3], out float nz))
                    {
                        doc.Normals.Add(new Vec3(nx, ny, nz).Normalized());
                    }

                    break;

                case "vt" when tokens.Length >= 3:
                    if (TryParseFloat(tokens[1], out float u) &&
                        TryParseFloat(tokens[2], out float v))
                    {
                        doc.Uvs.Add(new Vec2(u, v));
                    }

                    break;

                case "f" when tokens.Length >= 4:
                    faceCorners.Clear();
                    for (int i = 1; i < tokens.Length; i++)
                    {
                        if (TryParseFaceVertex(tokens[i], doc.Positions.Count, doc.Uvs.Count, doc.Normals.Count, out var corner))
                        {
                            faceCorners.Add(corner);
                        }
                    }

                    if (faceCorners.Count >= 3)
                    {
                        if (doc.SubMeshNames.Count == 0)
                        {
                            doc.GetOrAddSubMesh(doc.Name);
                        }

                        var c0 = faceCorners[0];
                        for (int i = 1; i < faceCorners.Count - 1; i++)
                        {
                            var c1 = faceCorners[i];
                            var c2 = faceCorners[i + 1];
                            doc.Triangles.Add(new Mesh3DTriangle(
                                c0.V, c1.V, c2.V,
                                c0.N, c1.N, c2.N,
                                c0.U, c1.U, c2.U,
                                currentSubMesh));
                        }
                    }

                    break;
            }
        }

        return doc;
    }

    public static string Write(Mesh3DDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);

        var sb = new StringBuilder();
        sb.AppendLine("# Exported cleanly by Candied");
        sb.AppendLine(CultureInfo.InvariantCulture, $"o {doc.Name}");

        for (int i = 0; i < doc.Positions.Count; i++)
        {
            var p = doc.Positions[i];
            sb.AppendLine(CultureInfo.InvariantCulture, $"v {p.X:0.######} {p.Y:0.######} {p.Z:0.######}");
        }

        for (int i = 0; i < doc.Uvs.Count; i++)
        {
            var uv = doc.Uvs[i];
            sb.AppendLine(CultureInfo.InvariantCulture, $"vt {uv.X:0.######} {uv.Y:0.######}");
        }

        for (int i = 0; i < doc.Normals.Count; i++)
        {
            var n = doc.Normals[i];
            sb.AppendLine(CultureInfo.InvariantCulture, $"vn {n.X:0.######} {n.Y:0.######} {n.Z:0.######}");
        }

        int lastSubMesh = -1;
        for (int i = 0; i < doc.Triangles.Count; i++)
        {
            var t = doc.Triangles[i];
            if (t.SubMeshIndex != lastSubMesh)
            {
                string gName = t.SubMeshIndex >= 0 && t.SubMeshIndex < doc.SubMeshNames.Count
                    ? doc.SubMeshNames[t.SubMeshIndex]
                    : $"submesh_{Math.Max(0, t.SubMeshIndex)}";
                sb.AppendLine(CultureInfo.InvariantCulture, $"g {gName}");
                lastSubMesh = t.SubMeshIndex;
            }

            sb.Append("f ");
            AppendCorner(sb, t.V0, t.U0, t.N0);
            sb.Append(' ');
            AppendCorner(sb, t.V1, t.U1, t.N1);
            sb.Append(' ');
            AppendCorner(sb, t.V2, t.U2, t.N2);
            sb.AppendLine();
        }

        return sb.ToString();
    }

    private static void AppendCorner(StringBuilder sb, int v, int u, int n)
    {
        sb.Append(v + 1);
        if (u >= 0 && n >= 0)
        {
            sb.Append('/').Append(u + 1).Append('/').Append(n + 1);
        }
        else if (u >= 0)
        {
            sb.Append('/').Append(u + 1);
        }
        else if (n >= 0)
        {
            sb.Append("//").Append(n + 1);
        }
    }

    private static bool TryParseFaceVertex(
        string token,
        int vCount,
        int uCount,
        int nCount,
        out (int V, int U, int N) result)
    {
        result = (-1, -1, -1);
        var parts = token.Split('/');
        if (!TryResolveIndex(parts[0], vCount, out int vIdx))
        {
            return false;
        }

        int uIdx = -1;
        if (parts.Length >= 2 && !string.IsNullOrEmpty(parts[1]))
        {
            TryResolveIndex(parts[1], uCount, out uIdx);
        }

        int nIdx = -1;
        if (parts.Length >= 3 && !string.IsNullOrEmpty(parts[2]))
        {
            TryResolveIndex(parts[2], nCount, out nIdx);
        }

        result = (vIdx, uIdx, nIdx);
        return true;
    }

    private static bool TryResolveIndex(string token, int count, out int zeroBased)
    {
        zeroBased = -1;
        if (!int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out int raw) || raw == 0)
        {
            return false;
        }

        int idx = raw > 0 ? raw - 1 : count + raw;
        if (idx < 0 || idx >= count)
        {
            return false;
        }

        zeroBased = idx;
        return true;
    }

    private static bool TryParseFloat(string token, out float value) =>
        float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
}

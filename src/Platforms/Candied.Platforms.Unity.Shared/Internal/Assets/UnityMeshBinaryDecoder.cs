using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Candied.Platforms.Unity.Shared.Internal.Assets;

internal readonly record struct UnityVertexChannelInfo(
    int Stream,
    int Offset,
    int Format,
    int Dimension
);

internal readonly record struct UnitySubMeshSlice(
    uint FirstByte,
    uint IndexCount,
    int Topology
);

internal sealed record DecodedUnityMesh(
    string Name,
    IReadOnlyList<(float X, float Y, float Z)> Positions,
    IReadOnlyList<(float X, float Y, float Z)> Normals,
    IReadOnlyList<(float U, float V)> Uvs,
    IReadOnlyList<(int A, int B, int C, int SubMesh)> Triangles
);

internal static class UnityMeshBinaryDecoder
{
    public static DecodedUnityMesh DecodeMesh(
        string name,
        int vertexCount,
        IReadOnlyList<UnityVertexChannelInfo> channels,
        byte[] vertexData,
        byte[] indexBuffer,
        int indexFormat,
        IReadOnlyList<UnitySubMeshSlice> subMeshes,
        IReadOnlyList<int>? streamStrides = null)
    {
        var positions = new List<(float X, float Y, float Z)>(Math.Max(0, vertexCount));
        var normals = new List<(float X, float Y, float Z)>(Math.Max(0, vertexCount));
        var uvs = new List<(float U, float V)>(Math.Max(0, vertexCount));
        var triangles = new List<(int A, int B, int C, int SubMesh)>();

        if (vertexCount <= 0 || vertexData == null || vertexData.Length == 0 || channels.Count == 0)
        {
            return new DecodedUnityMesh(name, positions, normals, uvs, triangles);
        }

        // Unity packs extra channel flags into the upper bits of VertexChannel.dimension (low 4 bits = component count).
        int maxStream = 0;
        for (int i = 0; i < channels.Count; i++)
        {
            int dim = channels[i].Dimension & 0x0F;
            if (dim > 0 && channels[i].Stream > maxStream)
            {
                maxStream = channels[i].Stream;
            }
        }

        var computedStrides = new int[maxStream + 1];
        var computedOffsets = new int[maxStream + 1];

        for (int s = 0; s <= maxStream; s++)
        {
            int stride = 0;
            for (int c = 0; c < channels.Count; c++)
            {
                var ch = channels[c];
                int dim = ch.Dimension & 0x0F;
                if (ch.Stream == s && dim > 0)
                {
                    int end = ch.Offset + (dim * GetFormatByteSize(ch.Format));
                    if (end > stride)
                    {
                        stride = end;
                    }
                }
            }

            if (streamStrides != null && s < streamStrides.Count && streamStrides[s] > 0)
            {
                stride = streamStrides[s];
            }

            computedStrides[s] = stride;
            computedOffsets[s] = s == 0 ? 0 : ((computedOffsets[s - 1] + (computedStrides[s - 1] * vertexCount) + 15) & ~15);
        }

        UnityVertexChannelInfo? posCh = channels.Count > 0 && (channels[0].Dimension & 0x0F) >= 3 ? channels[0] : null;
        UnityVertexChannelInfo? normCh = channels.Count > 1 && (channels[1].Dimension & 0x0F) >= 3 ? channels[1] : null;
        UnityVertexChannelInfo? uvCh = channels.Count > 4 && (channels[4].Dimension & 0x0F) >= 2
            ? channels[4]
            : (channels.Count > 3 && (channels[3].Dimension & 0x0F) >= 2 ? channels[3] : null);

        if (posCh.HasValue && computedStrides[posCh.Value.Stream] > 0)
        {
            var ch = posCh.Value;
            int streamStart = computedOffsets[ch.Stream];
            int stride = computedStrides[ch.Stream];
            for (int v = 0; v < vertexCount; v++)
            {
                int off = streamStart + (v * stride) + ch.Offset;
                positions.Add(ReadVec3(vertexData, off, ch.Format));
            }
        }

        if (normCh.HasValue && computedStrides[normCh.Value.Stream] > 0)
        {
            var ch = normCh.Value;
            int streamStart = computedOffsets[ch.Stream];
            int stride = computedStrides[ch.Stream];
            for (int v = 0; v < vertexCount; v++)
            {
                int off = streamStart + (v * stride) + ch.Offset;
                normals.Add(ReadVec3(vertexData, off, ch.Format));
            }
        }

        if (uvCh.HasValue && computedStrides[uvCh.Value.Stream] > 0)
        {
            var ch = uvCh.Value;
            int streamStart = computedOffsets[ch.Stream];
            int stride = computedStrides[ch.Stream];
            for (int v = 0; v < vertexCount; v++)
            {
                int off = streamStart + (v * stride) + ch.Offset;
                uvs.Add(ReadVec2(vertexData, off, ch.Format));
            }
        }

        if (indexBuffer != null && indexBuffer.Length > 0 && positions.Count > 0)
        {
            int indexBytes = indexFormat == 1 ? 4 : 2;
            var slices = subMeshes.Count > 0
                ? subMeshes
                : [new UnitySubMeshSlice(0u, (uint)(indexBuffer.Length / indexBytes), 0)];

            for (int smIdx = 0; smIdx < slices.Count; smIdx++)
            {
                var sm = slices[smIdx];
                if (sm.Topology != 0 || sm.IndexCount < 3)
                {
                    continue;
                }

                int startByte = (int)sm.FirstByte;
                for (uint i = 0; i + 2 < sm.IndexCount; i += 3)
                {
                    int b0 = startByte + ((int)i * indexBytes);
                    int b1 = b0 + indexBytes;
                    int b2 = b1 + indexBytes;
                    if (b2 + indexBytes > indexBuffer.Length)
                    {
                        break;
                    }

                    int a = ReadIndex(indexBuffer, b0, indexBytes);
                    int b = ReadIndex(indexBuffer, b1, indexBytes);
                    int c = ReadIndex(indexBuffer, b2, indexBytes);
                    if (a >= 0 && b >= 0 && c >= 0 && a < positions.Count && b < positions.Count && c < positions.Count)
                    {
                        triangles.Add((a, b, c, smIdx));
                    }
                }
            }
        }

        return new DecodedUnityMesh(name, positions, normals, uvs, triangles);
    }

    public static string WriteWavefrontObj(DecodedUnityMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        var sb = new StringBuilder();
        sb.AppendLine("# Extracted from Unity Mesh by Candied");
        sb.AppendLine(CultureInfo.InvariantCulture, $"o {mesh.Name}");

        for (int i = 0; i < mesh.Positions.Count; i++)
        {
            var (x, y, z) = mesh.Positions[i];
            sb.AppendLine(CultureInfo.InvariantCulture, $"v {x:0.######} {y:0.######} {z:0.######}");
        }

        bool hasUvs = mesh.Uvs.Count == mesh.Positions.Count;
        if (hasUvs)
        {
            for (int i = 0; i < mesh.Uvs.Count; i++)
            {
                var (u, v) = mesh.Uvs[i];
                sb.AppendLine(CultureInfo.InvariantCulture, $"vt {u:0.######} {v:0.######}");
            }
        }

        bool hasNorms = mesh.Normals.Count == mesh.Positions.Count;
        if (hasNorms)
        {
            for (int i = 0; i < mesh.Normals.Count; i++)
            {
                var (nx, ny, nz) = mesh.Normals[i];
                sb.AppendLine(CultureInfo.InvariantCulture, $"vn {nx:0.######} {ny:0.######} {nz:0.######}");
            }
        }

        int lastSubMesh = -1;
        for (int i = 0; i < mesh.Triangles.Count; i++)
        {
            var (a, b, c, sm) = mesh.Triangles[i];
            if (sm != lastSubMesh)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"g submesh_{sm}");
                lastSubMesh = sm;
            }

            sb.Append("f ");
            AppendVertexRef(sb, a + 1, hasUvs, hasNorms);
            sb.Append(' ');
            AppendVertexRef(sb, b + 1, hasUvs, hasNorms);
            sb.Append(' ');
            AppendVertexRef(sb, c + 1, hasUvs, hasNorms);
            sb.AppendLine();
        }

        return sb.ToString();
    }

    private static void AppendVertexRef(StringBuilder sb, int idx1, bool hasUvs, bool hasNorms)
    {
        sb.Append(idx1);
        if (hasUvs && hasNorms)
        {
            sb.Append('/').Append(idx1).Append('/').Append(idx1);
        }
        else if (hasUvs)
        {
            sb.Append('/').Append(idx1);
        }
        else if (hasNorms)
        {
            sb.Append("//").Append(idx1);
        }
    }

    private static int GetFormatByteSize(int format) => format switch
    {
        0 => 4,  // Float32
        1 => 2,  // Float16
        2 => 1,  // UNorm8
        3 => 1,  // SNorm8
        4 => 2,  // UNorm16
        5 => 2,  // SNorm16
        6 => 1,  // UInt8
        7 => 1,  // SInt8
        8 => 2,  // UInt16
        9 => 2,  // SInt16
        10 => 4, // UInt32
        11 => 4, // SInt32
        _ => 4
    };

    private static float ReadScalar(byte[] data, int offset, int format)
    {
        int size = GetFormatByteSize(format);
        if (offset < 0 || offset + size > data.Length)
        {
            return 0f;
        }

        return format switch
        {
            0 => BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(offset, 4)),
            1 => (float)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset, 2))),
            2 => data[offset] / 255f,
            3 => Math.Max(-1f, (sbyte)data[offset] / 127f),
            4 => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset, 2)) / 65535f,
            5 => Math.Max(-1f, BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(offset, 2)) / 32767f),
            _ => 0f
        };
    }

    private static (float X, float Y, float Z) ReadVec3(byte[] data, int offset, int format)
    {
        int s = GetFormatByteSize(format);
        return (
            ReadScalar(data, offset, format),
            ReadScalar(data, offset + s, format),
            ReadScalar(data, offset + (s * 2), format));
    }

    private static (float U, float V) ReadVec2(byte[] data, int offset, int format)
    {
        int s = GetFormatByteSize(format);
        return (
            ReadScalar(data, offset, format),
            ReadScalar(data, offset + s, format));
    }

    private static int ReadIndex(byte[] data, int offset, int indexBytes) =>
        indexBytes == 4
            ? (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4))
            : BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset, 2));
}

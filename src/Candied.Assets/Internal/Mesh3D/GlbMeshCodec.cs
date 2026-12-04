using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace Candied.Assets.Internal.Mesh3D;

internal static class GlbMeshCodec
{
    private const uint GlbMagic = 0x46546C67; // "glTF"
    private const uint ChunkTypeJson = 0x4E4F534A; // "JSON"
    private const uint ChunkTypeBin = 0x004E4942; // "BIN\0"

    public static Mesh3DDocument Parse(byte[] glbBytes, string name = "Mesh")
    {
        ArgumentNullException.ThrowIfNull(glbBytes);
        if (glbBytes.Length < 20)
        {
            throw new InvalidOperationException("GLB file is too small to contain a valid header.");
        }

        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(glbBytes.AsSpan(0, 4));
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(glbBytes.AsSpan(4, 4));
        if (magic != GlbMagic || version != 2)
        {
            throw new InvalidOperationException("Invalid glTF 2.0 binary (.glb) header.");
        }

        byte[]? jsonBytes = null;
        byte[]? binBytes = null;
        int offset = 12;

        while (offset + 8 <= glbBytes.Length)
        {
            uint chunkLength = BinaryPrimitives.ReadUInt32LittleEndian(glbBytes.AsSpan(offset, 4));
            uint chunkType = BinaryPrimitives.ReadUInt32LittleEndian(glbBytes.AsSpan(offset + 4, 4));
            offset += 8;

            if (chunkLength > (uint)(glbBytes.Length - offset))
            {
                break;
            }

            if (chunkType == ChunkTypeJson && jsonBytes == null)
            {
                jsonBytes = glbBytes.AsSpan(offset, (int)chunkLength).ToArray();
            }
            else if (chunkType == ChunkTypeBin && binBytes == null)
            {
                binBytes = glbBytes.AsSpan(offset, (int)chunkLength).ToArray();
            }

            offset += (int)chunkLength;
        }

        if (jsonBytes == null)
        {
            throw new InvalidOperationException("GLB archive is missing its JSON chunk.");
        }

        using var jsonDoc = JsonDocument.Parse(Encoding.UTF8.GetString(jsonBytes).TrimEnd('\0'));
        var root = jsonDoc.RootElement;

        var bufferViews = ReadArray(root, "bufferViews");
        var accessors = ReadArray(root, "accessors");
        var meshes = ReadArray(root, "meshes");
        var nodes = ReadArray(root, "nodes");

        var doc = new Mesh3DDocument(name);
        if (meshes.Count == 0 || binBytes == null)
        {
            return doc;
        }

        var meshTransforms = CollectMeshNodeWorldMatrices(nodes, meshes.Count);

        for (int meshIdx = 0; meshIdx < meshes.Count; meshIdx++)
        {
            var meshElem = meshes[meshIdx];
            string meshLabel = meshElem.TryGetProperty("name", out var mn) && mn.ValueKind == JsonValueKind.String
                ? (mn.GetString() ?? $"mesh_{meshIdx}")
                : $"mesh_{meshIdx}";

            var transform = meshTransforms.TryGetValue(meshIdx, out var mat) ? mat : Matrix4x4.Identity;
            var primitives = ReadArray(meshElem, "primitives");

            for (int primIdx = 0; primIdx < primitives.Count; primIdx++)
            {
                var prim = primitives[primIdx];
                int mode = prim.TryGetProperty("mode", out var mp) && mp.TryGetInt32(out int mVal) ? mVal : 4;
                if (mode != 4)
                {
                    continue;
                }

                if (!prim.TryGetProperty("attributes", out var attrs) ||
                    !attrs.TryGetProperty("POSITION", out var posAccElem) ||
                    !posAccElem.TryGetInt32(out int posAccIdx))
                {
                    continue;
                }

                var posList = ReadVec3Accessor(accessors, bufferViews, binBytes, posAccIdx);
                if (posList.Count == 0)
                {
                    continue;
                }

                List<Vec3>? normList = null;
                if (attrs.TryGetProperty("NORMAL", out var normAccElem) && normAccElem.TryGetInt32(out int normAccIdx))
                {
                    normList = ReadVec3Accessor(accessors, bufferViews, binBytes, normAccIdx);
                }

                List<Vec2>? uvList = null;
                if (attrs.TryGetProperty("TEXCOORD_0", out var uvAccElem) && uvAccElem.TryGetInt32(out int uvAccIdx))
                {
                    uvList = ReadVec2Accessor(accessors, bufferViews, binBytes, uvAccIdx);
                }

                int basePosOffset = doc.Positions.Count;
                int baseNormOffset = doc.Normals.Count;
                int baseUvOffset = doc.Uvs.Count;

                for (int i = 0; i < posList.Count; i++)
                {
                    var p = Vector3.Transform(new Vector3(posList[i].X, posList[i].Y, posList[i].Z), transform);
                    doc.Positions.Add(new Vec3(p.X, p.Y, p.Z));
                }

                bool hasNorms = normList != null && normList.Count == posList.Count;
                if (hasNorms)
                {
                    for (int i = 0; i < normList!.Count; i++)
                    {
                        var n = Vector3.TransformNormal(new Vector3(normList[i].X, normList[i].Y, normList[i].Z), transform);
                        doc.Normals.Add(new Vec3(n.X, n.Y, n.Z).Normalized());
                    }
                }

                bool hasUvs = uvList != null && uvList.Count == posList.Count;
                if (hasUvs)
                {
                    for (int i = 0; i < uvList!.Count; i++)
                    {
                        doc.Uvs.Add(uvList[i]);
                    }
                }

                List<int> indices;
                if (prim.TryGetProperty("indices", out var idxAccElem) && idxAccElem.TryGetInt32(out int idxAccIdx))
                {
                    indices = ReadIndexAccessor(accessors, bufferViews, binBytes, idxAccIdx);
                }
                else
                {
                    indices = new List<int>(posList.Count);
                    for (int i = 0; i < posList.Count; i++)
                    {
                        indices.Add(i);
                    }
                }

                int subMeshIndex = doc.GetOrAddSubMesh(primitives.Count > 1 ? $"{meshLabel}_{primIdx}" : meshLabel);

                for (int i = 0; i + 2 < indices.Count; i += 3)
                {
                    int i0 = indices[i];
                    int i1 = indices[i + 1];
                    int i2 = indices[i + 2];
                    if (i0 < 0 || i1 < 0 || i2 < 0 ||
                        i0 >= posList.Count || i1 >= posList.Count || i2 >= posList.Count)
                    {
                        continue;
                    }

                    doc.Triangles.Add(new Mesh3DTriangle(
                        basePosOffset + i0, basePosOffset + i1, basePosOffset + i2,
                        hasNorms ? baseNormOffset + i0 : -1, hasNorms ? baseNormOffset + i1 : -1, hasNorms ? baseNormOffset + i2 : -1,
                        hasUvs ? baseUvOffset + i0 : -1, hasUvs ? baseUvOffset + i1 : -1, hasUvs ? baseUvOffset + i2 : -1,
                        subMeshIndex));
                }
            }
        }

        doc.EmbeddedAlbedoBytes = TryExtractEmbeddedAlbedo(root, bufferViews, binBytes);
        return doc;
    }

    private static byte[]? TryExtractEmbeddedAlbedo(
        JsonElement root,
        List<JsonElement> bufferViews,
        byte[] binBytes)
    {
        var materials = ReadArray(root, "materials");
        var textures = ReadArray(root, "textures");
        var images = ReadArray(root, "images");
        if (materials.Count == 0 || textures.Count == 0 || images.Count == 0)
        {
            return null;
        }

        if (!materials[0].TryGetProperty("pbrMetallicRoughness", out var pbr) ||
            !pbr.TryGetProperty("baseColorTexture", out var bct) ||
            !bct.TryGetProperty("index", out var texIdxElem) ||
            !texIdxElem.TryGetInt32(out int texIdx) ||
            texIdx < 0 || texIdx >= textures.Count)
        {
            return null;
        }

        if (!textures[texIdx].TryGetProperty("source", out var srcElem) ||
            !srcElem.TryGetInt32(out int imgIdx) ||
            imgIdx < 0 || imgIdx >= images.Count)
        {
            return null;
        }

        if (!images[imgIdx].TryGetProperty("bufferView", out var bvElem) ||
            !bvElem.TryGetInt32(out int bvIdx) ||
            bvIdx < 0 || bvIdx >= bufferViews.Count)
        {
            return null;
        }

        var bv = bufferViews[bvIdx];
        int byteOffset = bv.TryGetProperty("byteOffset", out var bo) ? bo.GetInt32() : 0;
        int byteLength = bv.TryGetProperty("byteLength", out var bl) ? bl.GetInt32() : 0;
        if (byteOffset < 0 || byteLength <= 0 || byteOffset + byteLength > binBytes.Length)
        {
            return null;
        }

        return binBytes.AsSpan(byteOffset, byteLength).ToArray();
    }

    private static Dictionary<int, Matrix4x4> CollectMeshNodeWorldMatrices(List<JsonElement> nodes, int meshCount)
    {
        var result = new Dictionary<int, Matrix4x4>();
        if (nodes.Count == 0)
        {
            return result;
        }

        var localMatrices = new Matrix4x4[nodes.Count];
        var parents = new int[nodes.Count];
        Array.Fill(parents, -1);

        for (int i = 0; i < nodes.Count; i++)
        {
            localMatrices[i] = ReadNodeLocalMatrix(nodes[i]);
            if (nodes[i].TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
            {
                foreach (var child in children.EnumerateArray())
                {
                    if (child.TryGetInt32(out int cIdx) && cIdx >= 0 && cIdx < nodes.Count)
                    {
                        parents[cIdx] = i;
                    }
                }
            }
        }

        for (int i = 0; i < nodes.Count; i++)
        {
            if (!nodes[i].TryGetProperty("mesh", out var meshProp) || !meshProp.TryGetInt32(out int mIdx))
            {
                continue;
            }

            if (mIdx < 0 || mIdx >= meshCount || result.ContainsKey(mIdx))
            {
                continue;
            }

            Matrix4x4 world = localMatrices[i];
            int p = parents[i];
            int guard = 0;
            while (p >= 0 && guard++ < nodes.Count)
            {
                world = world * localMatrices[p];
                p = parents[p];
            }

            result[mIdx] = world;
        }

        return result;
    }

    private static Matrix4x4 ReadNodeLocalMatrix(JsonElement node)
    {
        if (node.TryGetProperty("matrix", out var matElem) && matElem.ValueKind == JsonValueKind.Array && matElem.GetArrayLength() == 16)
        {
            var m = new float[16];
            int idx = 0;
            foreach (var v in matElem.EnumerateArray())
            {
                m[idx++] = v.GetSingle();
            }

            return new Matrix4x4(
                m[0], m[1], m[2], m[3],
                m[4], m[5], m[6], m[7],
                m[8], m[9], m[10], m[11],
                m[12], m[13], m[14], m[15]);
        }

        var t = Vector3.Zero;
        if (node.TryGetProperty("translation", out var tElem) && tElem.ValueKind == JsonValueKind.Array && tElem.GetArrayLength() >= 3)
        {
            t = new Vector3(tElem[0].GetSingle(), tElem[1].GetSingle(), tElem[2].GetSingle());
        }

        var r = Quaternion.Identity;
        if (node.TryGetProperty("rotation", out var rElem) && rElem.ValueKind == JsonValueKind.Array && rElem.GetArrayLength() >= 4)
        {
            r = Quaternion.Normalize(new Quaternion(rElem[0].GetSingle(), rElem[1].GetSingle(), rElem[2].GetSingle(), rElem[3].GetSingle()));
        }

        var s = Vector3.One;
        if (node.TryGetProperty("scale", out var sElem) && sElem.ValueKind == JsonValueKind.Array && sElem.GetArrayLength() >= 3)
        {
            s = new Vector3(sElem[0].GetSingle(), sElem[1].GetSingle(), sElem[2].GetSingle());
        }

        return Matrix4x4.CreateScale(s) * Matrix4x4.CreateFromQuaternion(r) * Matrix4x4.CreateTranslation(t);
    }

    private static List<Vec3> ReadVec3Accessor(
        List<JsonElement> accessors,
        List<JsonElement> bufferViews,
        byte[] bin,
        int accIdx)
    {
        var list = new List<Vec3>();
        if (!TryGetAccessorLayout(accessors, bufferViews, bin.Length, accIdx, defaultElementBytes: 12, out var layout))
        {
            return list;
        }

        for (int i = 0; i < layout.Count; i++)
        {
            int pos = layout.StartByte + (i * layout.Stride);
            if (pos + 12 > bin.Length) break;
            float x = BinaryPrimitives.ReadSingleLittleEndian(bin.AsSpan(pos, 4));
            float y = BinaryPrimitives.ReadSingleLittleEndian(bin.AsSpan(pos + 4, 4));
            float z = BinaryPrimitives.ReadSingleLittleEndian(bin.AsSpan(pos + 8, 4));
            list.Add(new Vec3(x, y, z));
        }

        return list;
    }

    private static List<Vec2> ReadVec2Accessor(
        List<JsonElement> accessors,
        List<JsonElement> bufferViews,
        byte[] bin,
        int accIdx)
    {
        var list = new List<Vec2>();
        if (!TryGetAccessorLayout(accessors, bufferViews, bin.Length, accIdx, defaultElementBytes: 8, out var layout))
        {
            return list;
        }

        for (int i = 0; i < layout.Count; i++)
        {
            int pos = layout.StartByte + (i * layout.Stride);
            if (pos + 8 > bin.Length) break;
            float u = BinaryPrimitives.ReadSingleLittleEndian(bin.AsSpan(pos, 4));
            float v = BinaryPrimitives.ReadSingleLittleEndian(bin.AsSpan(pos + 4, 4));
            // glTF V=0 is top; Wavefront OBJ / Unity UV V=0 is bottom
            list.Add(new Vec2(u, 1f - v));
        }

        return list;
    }

    private static List<int> ReadIndexAccessor(
        List<JsonElement> accessors,
        List<JsonElement> bufferViews,
        byte[] bin,
        int accIdx)
    {
        var list = new List<int>();
        if (accIdx < 0 || accIdx >= accessors.Count)
        {
            return list;
        }

        int compType = accessors[accIdx].TryGetProperty("componentType", out var ct) ? ct.GetInt32() : 5123;
        int elemSize = compType switch
        {
            5121 => 1,
            5123 => 2,
            5125 => 4,
            _ => 2
        };

        if (!TryGetAccessorLayout(accessors, bufferViews, bin.Length, accIdx, elemSize, out var layout))
        {
            return list;
        }

        for (int i = 0; i < layout.Count; i++)
        {
            int pos = layout.StartByte + (i * layout.Stride);
            if (pos + elemSize > bin.Length) break;
            int idx = compType switch
            {
                5121 => bin[pos],
                5123 => BinaryPrimitives.ReadUInt16LittleEndian(bin.AsSpan(pos, 2)),
                5125 => (int)BinaryPrimitives.ReadUInt32LittleEndian(bin.AsSpan(pos, 4)),
                _ => 0
            };
            list.Add(idx);
        }

        return list;
    }

    private readonly record struct AccessorLayout(int StartByte, int Stride, int Count);

    private static bool TryGetAccessorLayout(
        List<JsonElement> accessors,
        List<JsonElement> bufferViews,
        int binLength,
        int accIdx,
        int defaultElementBytes,
        out AccessorLayout layout)
    {
        layout = default;
        if (accIdx < 0 || accIdx >= accessors.Count)
        {
            return false;
        }

        var acc = accessors[accIdx];
        if (!acc.TryGetProperty("bufferView", out var bvProp) || !bvProp.TryGetInt32(out int bvIdx) ||
            bvIdx < 0 || bvIdx >= bufferViews.Count)
        {
            return false;
        }

        var bv = bufferViews[bvIdx];
        int bvOffset = bv.TryGetProperty("byteOffset", out var bvo) ? bvo.GetInt32() : 0;
        int accOffset = acc.TryGetProperty("byteOffset", out var ao) ? ao.GetInt32() : 0;
        int count = acc.TryGetProperty("count", out var cProp) ? cProp.GetInt32() : 0;
        int stride = bv.TryGetProperty("byteStride", out var bsProp) && bsProp.GetInt32() > 0
            ? bsProp.GetInt32()
            : defaultElementBytes;

        int start = bvOffset + accOffset;
        if (start < 0 || start >= binLength || count <= 0)
        {
            return false;
        }

        layout = new AccessorLayout(start, stride, count);
        return true;
    }

    private static List<JsonElement> ReadArray(JsonElement parent, string propName)
    {
        var list = new List<JsonElement>();
        if (parent.TryGetProperty(propName, out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                list.Add(item);
            }
        }

        return list;
    }
}

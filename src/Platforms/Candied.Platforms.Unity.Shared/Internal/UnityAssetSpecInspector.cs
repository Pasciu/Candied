using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using Candied.Core.Errors;
using Candied.Core.Models;
using Candied.Platforms.Unity.Shared.Contracts;
using Candied.Platforms.Unity.Shared.Internal.Assets;
using Candied.Primitives;

namespace Candied.Platforms.Unity.Shared.Internal;

internal sealed class UnityAssetSpecInspector : IUnityAssetSpecInspector
{
    private static readonly byte[] EmbeddedClassData = LoadEmbeddedClassData();

    private static byte[] LoadEmbeddedClassData()
    {
        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream("Candied.Platforms.Unity.Shared.Resources.classdata.tpk")
            ?? throw new InvalidOperationException("Embedded resource 'Candied.Platforms.Unity.Shared.Resources.classdata.tpk' was not found.");

        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    public Task<Result<AssetInspectionSpec, AssetSynthesisError>> InspectAssetTechnicalSpecAsync(
        TargetDescriptor target,
        string assetNameOrPattern,
        string? assetType = null,
        long? assetKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);

        if (string.IsNullOrWhiteSpace(assetNameOrPattern) && !assetKey.HasValue)
        {
            return Task.FromResult(Result.Fail<AssetInspectionSpec, AssetSynthesisError>(
                new AssetSynthesisError("Provide an asset name/pattern or assetKey to inspect Unity metadata.")));
        }

        return Task.Run(() =>
        {
            var am = new AssetsManager();
            try
            {
                using var stream = new MemoryStream(EmbeddedClassData, false);
                am.LoadClassPackage(stream);

                var containers = UnityAssetContainerScanner.CollectAssetContainers(target);
                bool matchAll = string.IsNullOrWhiteSpace(assetType) || string.Equals(assetType, "All", StringComparison.OrdinalIgnoreCase);
                bool wantSprites = matchAll || string.Equals(assetType, "Sprite", StringComparison.OrdinalIgnoreCase);
                bool wantTextures = matchAll || string.Equals(assetType, "Texture2D", StringComparison.OrdinalIgnoreCase);
                bool wantMeshes = matchAll || string.Equals(assetType, "Mesh", StringComparison.OrdinalIgnoreCase);
                bool wantMaterials = matchAll || string.Equals(assetType, "Material", StringComparison.OrdinalIgnoreCase);

                AssetInspectionSpec? match = null;

                UnityAssetContainerScanner.ProcessContainers(am, containers, (inst, containerName, _) =>
                {
                    if (ct.IsCancellationRequested || match != null)
                    {
                        return;
                    }

                    if (wantSprites)
                    {
                        foreach (var inf in inst.file.GetAssetsOfType(AssetClassID.Sprite))
                        {
                            if (ct.IsCancellationRequested || match != null) break;
                            if (assetKey.HasValue && inf.PathId != assetKey.Value) continue;

                            try
                            {
                                var bf = am.GetBaseField(inst, inf);
                                string name = bf["m_Name"].AsString;
                                if (string.IsNullOrWhiteSpace(name)) continue;
                                if (!assetKey.HasValue && !MatchesName(name, assetNameOrPattern)) continue;

                                match = BuildSpriteSpec(am, inst, inf, bf, name, containerName);
                            }
                            catch
                            {
                            }
                        }
                    }

                    if (wantTextures && match == null)
                    {
                        foreach (var inf in inst.file.GetAssetsOfType(AssetClassID.Texture2D))
                        {
                            if (ct.IsCancellationRequested || match != null) break;
                            if (assetKey.HasValue && inf.PathId != assetKey.Value) continue;

                            try
                            {
                                var bf = am.GetBaseField(inst, inf);
                                string name = bf["m_Name"].AsString;
                                if (string.IsNullOrWhiteSpace(name)) continue;
                                if (!assetKey.HasValue && !MatchesName(name, assetNameOrPattern)) continue;

                                match = BuildTextureSpec(inf, bf, name, containerName);
                            }
                            catch
                            {
                            }
                        }
                    }

                    if (wantMeshes && match == null)
                    {
                        foreach (var inf in inst.file.GetAssetsOfType(AssetClassID.Mesh))
                        {
                            if (ct.IsCancellationRequested || match != null) break;
                            if (assetKey.HasValue && inf.PathId != assetKey.Value) continue;

                            try
                            {
                                var bf = am.GetBaseField(inst, inf);
                                string name = bf["m_Name"].AsString;
                                if (string.IsNullOrWhiteSpace(name)) continue;
                                if (!assetKey.HasValue && !MatchesName(name, assetNameOrPattern)) continue;

                                match = BuildMeshSpec(inf, bf, name, containerName);
                            }
                            catch
                            {
                            }
                        }
                    }

                    if (wantMaterials && match == null)
                    {
                        foreach (var inf in inst.file.GetAssetsOfType(AssetClassID.Material))
                        {
                            if (ct.IsCancellationRequested || match != null) break;
                            if (assetKey.HasValue && inf.PathId != assetKey.Value) continue;

                            try
                            {
                                var bf = am.GetBaseField(inst, inf);
                                string name = bf["m_Name"].AsString;
                                if (string.IsNullOrWhiteSpace(name)) continue;
                                if (!assetKey.HasValue && !MatchesName(name, assetNameOrPattern)) continue;

                                match = BuildMaterialSpec(am, inst, inf, bf, name, containerName);
                            }
                            catch
                            {
                            }
                        }
                    }
                }, ct);

                if (match == null)
                {
                    return Result.Fail<AssetInspectionSpec, AssetSynthesisError>(new AssetSynthesisError(
                        $"No matching Sprite, Texture2D, Mesh, or Material asset found for '{assetNameOrPattern}' (key={assetKey?.ToString(CultureInfo.InvariantCulture) ?? "none"})."));
                }

                return Result.Ok<AssetInspectionSpec, AssetSynthesisError>(match);
            }
            catch (Exception ex)
            {
                return Result.Fail<AssetInspectionSpec, AssetSynthesisError>(
                    new AssetSynthesisError($"Failed to inspect Unity asset metadata: {ex.Message}"));
            }
            finally
            {
                am.UnloadAll();
            }
        }, ct);
    }

    private static AssetInspectionSpec BuildSpriteSpec(
        AssetsManager am,
        AssetsFileInstance inst,
        AssetFileInfo inf,
        AssetTypeValueField bf,
        string name,
        string containerName)
    {
        var rect = bf["m_Rect"];
        int width = Math.Max(1, (int)MathF.Round(GetFloat(rect["width"], 64f)));
        int height = Math.Max(1, (int)MathF.Round(GetFloat(rect["height"], 64f)));
        float ppu = GetFloat(bf["m_PixelsToUnits"], 100f);

        var pivotField = bf["m_Pivot"];
        float pivotX = !pivotField.IsDummy ? GetFloat(pivotField["x"], 0.5f) : 0.5f;
        float pivotY = !pivotField.IsDummy ? GetFloat(pivotField["y"], 0.5f) : 0.5f;

        var borderField = bf["m_Border"];
        float borderLeft = !borderField.IsDummy ? GetFloat(borderField["x"], 0f) : 0f;
        float borderBottom = !borderField.IsDummy ? GetFloat(borderField["y"], 0f) : 0f;
        float borderRight = !borderField.IsDummy ? GetFloat(borderField["z"], 0f) : 0f;
        float borderTop = !borderField.IsDummy ? GetFloat(borderField["w"], 0f) : 0f;
        bool hasNineSlice = borderLeft > 0f || borderBottom > 0f || borderRight > 0f || borderTop > 0f;

        uint extrude = !bf["m_Extrude"].IsDummy ? bf["m_Extrude"].AsUInt : 1u;
        var rd = bf["m_RD"];
        uint settingsRaw = !rd["settingsRaw"].IsDummy ? rd["settingsRaw"].AsUInt : 0u;
        string meshType = (settingsRaw & 0x200) != 0 ? "Tight" : "FullRect";

        var texMeta = new TextureSettingsSnapshot(FilterMode: "Bilinear", WrapMode: "Clamp", ColorSpace: "sRGB", TextureFormat: "Unknown", MipCount: 1);
        var texRef = rd["texture"];
        if (!texRef.IsDummy)
        {
            var (_, _, texBase) = UnityCrossFileResolver.ResolveAsset(am, inst, texRef);
            if (texBase != null)
            {
                texMeta = ReadTextureSettings(texBase);
            }
        }

        var rawMetadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["assetType"] = "Sprite",
            ["pixelsPerUnit"] = ppu.ToString(CultureInfo.InvariantCulture),
            ["pivotX"] = pivotX.ToString(CultureInfo.InvariantCulture),
            ["pivotY"] = pivotY.ToString(CultureInfo.InvariantCulture),
            ["borderLeft"] = borderLeft.ToString(CultureInfo.InvariantCulture),
            ["borderBottom"] = borderBottom.ToString(CultureInfo.InvariantCulture),
            ["borderRight"] = borderRight.ToString(CultureInfo.InvariantCulture),
            ["borderTop"] = borderTop.ToString(CultureInfo.InvariantCulture),
            ["extrude"] = extrude.ToString(CultureInfo.InvariantCulture),
            ["meshType"] = meshType,
            ["filterMode"] = texMeta.FilterMode,
            ["wrapMode"] = texMeta.WrapMode,
            ["colorSpace"] = texMeta.ColorSpace,
            ["textureFormat"] = texMeta.TextureFormat,
            ["mipCount"] = texMeta.MipCount.ToString(CultureInfo.InvariantCulture)
        };

        var sampling = string.Equals(texMeta.FilterMode, "Point", StringComparison.OrdinalIgnoreCase)
            ? SamplingPolicy.PixelNearest
            : (texMeta.MipCount > 1 ? SamplingPolicy.Mipmapped : SamplingPolicy.SmoothBilinear);

        var techSpec = new AssetTechnicalSpec(
            Kind: hasNineSlice ? AssetKind.UiNineSlice : AssetKind.Sprite2D,
            TargetWidth: width,
            TargetHeight: height,
            AlphaMode: AlphaPolicy.SmoothAlpha,
            Sampling: sampling,
            Framing: new AssetFramingSpec(
                PaddingRatio: 0.06f,
                PivotX: pivotX,
                PivotY: pivotY,
                TrimAndCenter: !hasNineSlice,
                NineSliceLeft: borderLeft,
                NineSliceBottom: borderBottom,
                NineSliceRight: borderRight,
                NineSliceTop: borderTop),
            EngineMetadata: rawMetadata);

        return new AssetInspectionSpec(
            AssetName: name,
            AssetType: "Sprite",
            AssetKey: inf.PathId,
            SourceContainer: containerName,
            RecommendedTechnicalSpec: techSpec,
            RawEngineMetadata: rawMetadata);
    }

    private static AssetInspectionSpec BuildTextureSpec(
        AssetFileInfo inf,
        AssetTypeValueField bf,
        string name,
        string containerName)
    {
        int width = Math.Max(1, bf["m_Width"].AsInt);
        int height = Math.Max(1, bf["m_Height"].AsInt);
        var texMeta = ReadTextureSettings(bf);

        var rawMetadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["assetType"] = "Texture2D",
            ["filterMode"] = texMeta.FilterMode,
            ["wrapMode"] = texMeta.WrapMode,
            ["colorSpace"] = texMeta.ColorSpace,
            ["textureFormat"] = texMeta.TextureFormat,
            ["mipCount"] = texMeta.MipCount.ToString(CultureInfo.InvariantCulture)
        };

        var sampling = string.Equals(texMeta.FilterMode, "Point", StringComparison.OrdinalIgnoreCase)
            ? SamplingPolicy.PixelNearest
            : (texMeta.MipCount > 1 ? SamplingPolicy.Mipmapped : SamplingPolicy.SmoothBilinear);

        var kind = string.Equals(texMeta.WrapMode, "Repeat", StringComparison.OrdinalIgnoreCase)
            ? AssetKind.TileableTexture
            : AssetKind.Texture2D;

        var techSpec = new AssetTechnicalSpec(
            Kind: kind,
            TargetWidth: width,
            TargetHeight: height,
            AlphaMode: AlphaPolicy.SmoothAlpha,
            Sampling: sampling,
            Framing: new AssetFramingSpec(PaddingRatio: 0f, PivotX: 0.5f, PivotY: 0.5f, TrimAndCenter: false),
            EngineMetadata: rawMetadata);

        return new AssetInspectionSpec(
            AssetName: name,
            AssetType: "Texture2D",
            AssetKey: inf.PathId,
            SourceContainer: containerName,
            RecommendedTechnicalSpec: techSpec,
            RawEngineMetadata: rawMetadata);
    }

    private static AssetInspectionSpec BuildMeshSpec(
        AssetFileInfo inf,
        AssetTypeValueField bf,
        string name,
        string containerName)
    {
        var vd = bf["m_VertexData"];
        int vertexCount = !vd.IsDummy && !vd["m_VertexCount"].IsDummy ? vd["m_VertexCount"].AsInt : 0;

        int triCount = 0;
        var subMeshes = UnityMultiTypeAssetExtractor.GetArrayChildren(bf["m_SubMeshes"]);
        foreach (var sm in subMeshes)
        {
            if (!sm["indexCount"].IsDummy)
            {
                triCount += (int)(sm["indexCount"].AsUInt / 3u);
            }
        }

        var channels = UnityMultiTypeAssetExtractor.GetArrayChildren(vd["m_Channels"]);
        bool hasNormals = channels.Count > 1 && !channels[1]["dimension"].IsDummy && (channels[1]["dimension"].AsInt & 0x0F) >= 3;
        bool hasUvs = (channels.Count > 4 && !channels[4]["dimension"].IsDummy && (channels[4]["dimension"].AsInt & 0x0F) >= 2) ||
                      (channels.Count > 3 && !channels[3]["dimension"].IsDummy && (channels[3]["dimension"].AsInt & 0x0F) >= 2);

        var aabb = bf["m_LocalAABB"];
        var ext = aabb["m_Extent"];
        float boundsW = !ext.IsDummy ? MathF.Max(0f, GetFloat(ext["x"], 0.5f) * 2f) : 1f;
        float boundsH = !ext.IsDummy ? MathF.Max(0f, GetFloat(ext["y"], 0.5f) * 2f) : 1f;
        float boundsD = !ext.IsDummy ? MathF.Max(0f, GetFloat(ext["z"], 0.5f) * 2f) : 1f;
        float maxScale = MathF.Max(0.01f, MathF.Max(boundsW, MathF.Max(boundsH, boundsD)));

        var rawMetadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["assetType"] = "Mesh",
            ["vertexCount"] = vertexCount.ToString(CultureInfo.InvariantCulture),
            ["triangleCount"] = triCount.ToString(CultureInfo.InvariantCulture),
            ["subMeshCount"] = Math.Max(1, subMeshes.Count).ToString(CultureInfo.InvariantCulture),
            ["hasNormals"] = hasNormals.ToString(),
            ["hasUvs"] = hasUvs.ToString(),
            ["boundsWidth"] = MathF.Round(boundsW, 4).ToString(CultureInfo.InvariantCulture),
            ["boundsHeight"] = MathF.Round(boundsH, 4).ToString(CultureInfo.InvariantCulture),
            ["boundsDepth"] = MathF.Round(boundsD, 4).ToString(CultureInfo.InvariantCulture)
        };

        var meshSpec = new MeshTechnicalSpec(
            TargetScaleMeters: MathF.Round(maxScale, 3),
            MaxTriangles: Math.Max(1000, triCount > 0 ? (int)(triCount * 1.25f) : 25000),
            RequireUvs: hasUvs);

        var techSpec = new AssetTechnicalSpec(
            Kind: AssetKind.Mesh3D,
            TargetWidth: 512,
            TargetHeight: 512,
            AlphaMode: AlphaPolicy.Opaque,
            Sampling: SamplingPolicy.Mipmapped,
            EngineMetadata: rawMetadata,
            MeshSpec: meshSpec);

        return new AssetInspectionSpec(
            AssetName: name,
            AssetType: "Mesh",
            AssetKey: inf.PathId,
            SourceContainer: containerName,
            RecommendedTechnicalSpec: techSpec,
            RawEngineMetadata: rawMetadata);
    }

    private static AssetInspectionSpec BuildMaterialSpec(
        AssetsManager am,
        AssetsFileInstance inst,
        AssetFileInfo inf,
        AssetTypeValueField bf,
        string name,
        string containerName)
    {
        string shaderName = "Standard";
        var shaderRef = bf["m_Shader"];
        if (!shaderRef.IsDummy)
        {
            var (_, _, shaderBase) = UnityCrossFileResolver.ResolveAsset(am, inst, shaderRef);
            if (shaderBase != null)
            {
                string? parsed = !shaderBase["m_ParsedForm"].IsDummy && !shaderBase["m_ParsedForm"]["m_Name"].IsDummy
                    ? shaderBase["m_ParsedForm"]["m_Name"].AsString
                    : (!shaderBase["m_Name"].IsDummy ? shaderBase["m_Name"].AsString : null);
                if (!string.IsNullOrWhiteSpace(parsed))
                {
                    shaderName = parsed;
                }
            }
        }

        int texWidth = 512;
        int texHeight = 512;
        var texMeta = new TextureSettingsSnapshot("Bilinear", "Repeat", "sRGB", "Unknown", 1);
        string? mainTexName = null;
        string baseColorHex = "#FFFFFF";
        float metallic = 0f;
        float smoothness = 0.5f;

        var savedProps = bf["m_SavedProperties"];
        if (!savedProps.IsDummy)
        {
            foreach (var pair in UnityMultiTypeAssetExtractor.GetArrayChildren(savedProps["m_TexEnvs"]))
            {
                string? key = pair["first"]?.AsString;
                if (!string.Equals(key, "_MainTex", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(key, "_BaseMap", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var texRef = pair["second"]["m_Texture"];
                if (!texRef.IsDummy)
                {
                    var (_, _, texBase) = UnityCrossFileResolver.ResolveAsset(am, inst, texRef);
                    if (texBase != null)
                    {
                        mainTexName = !texBase["m_Name"].IsDummy ? texBase["m_Name"].AsString : mainTexName;
                        texWidth = !texBase["m_Width"].IsDummy && texBase["m_Width"].AsInt > 0 ? texBase["m_Width"].AsInt : texWidth;
                        texHeight = !texBase["m_Height"].IsDummy && texBase["m_Height"].AsInt > 0 ? texBase["m_Height"].AsInt : texHeight;
                        texMeta = ReadTextureSettings(texBase);
                        break;
                    }
                }
            }

            foreach (var pair in UnityMultiTypeAssetExtractor.GetArrayChildren(savedProps["m_Floats"]))
            {
                string? key = pair["first"]?.AsString;
                if (string.Equals(key, "_Metallic", StringComparison.OrdinalIgnoreCase) && !pair["second"].IsDummy)
                {
                    metallic = pair["second"].AsFloat;
                }
                else if ((string.Equals(key, "_Glossiness", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(key, "_Smoothness", StringComparison.OrdinalIgnoreCase)) &&
                         !pair["second"].IsDummy)
                {
                    smoothness = pair["second"].AsFloat;
                }
            }

            foreach (var pair in UnityMultiTypeAssetExtractor.GetArrayChildren(savedProps["m_Colors"]))
            {
                string? key = pair["first"]?.AsString;
                if (!string.Equals(key, "_Color", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(key, "_BaseColor", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var col = pair["second"];
                if (!col.IsDummy)
                {
                    byte r = (byte)Math.Clamp((int)MathF.Round(GetFloat(col["r"], 1f) * 255f), 0, 255);
                    byte g = (byte)Math.Clamp((int)MathF.Round(GetFloat(col["g"], 1f) * 255f), 0, 255);
                    byte b = (byte)Math.Clamp((int)MathF.Round(GetFloat(col["b"], 1f) * 255f), 0, 255);
                    baseColorHex = string.Create(CultureInfo.InvariantCulture, $"#{r:X2}{g:X2}{b:X2}");
                    break;
                }
            }
        }

        var rawMetadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["assetType"] = "Material",
            ["shaderHint"] = shaderName,
            ["baseColorHex"] = baseColorHex,
            ["metallic"] = metallic.ToString(CultureInfo.InvariantCulture),
            ["smoothness"] = smoothness.ToString(CultureInfo.InvariantCulture),
            ["mainTextureName"] = mainTexName ?? string.Empty,
            ["filterMode"] = texMeta.FilterMode,
            ["wrapMode"] = texMeta.WrapMode,
            ["colorSpace"] = texMeta.ColorSpace
        };

        var sampling = string.Equals(texMeta.FilterMode, "Point", StringComparison.OrdinalIgnoreCase)
            ? SamplingPolicy.PixelNearest
            : (texMeta.MipCount > 1 ? SamplingPolicy.Mipmapped : SamplingPolicy.SmoothBilinear);

        var techSpec = new AssetTechnicalSpec(
            Kind: AssetKind.Material3D,
            TargetWidth: texWidth,
            TargetHeight: texHeight,
            AlphaMode: AlphaPolicy.Opaque,
            Sampling: sampling,
            Framing: new AssetFramingSpec(PaddingRatio: 0f, PivotX: 0.5f, PivotY: 0.5f, TrimAndCenter: false),
            EngineMetadata: rawMetadata,
            MeshSpec: new MeshTechnicalSpec(
                PreferredShaderHint: shaderName,
                BaseColorHex: baseColorHex,
                Metallic: metallic,
                Smoothness: smoothness));

        return new AssetInspectionSpec(
            AssetName: name,
            AssetType: "Material",
            AssetKey: inf.PathId,
            SourceContainer: containerName,
            RecommendedTechnicalSpec: techSpec,
            RawEngineMetadata: rawMetadata);
    }

    private readonly record struct TextureSettingsSnapshot(
        string FilterMode,
        string WrapMode,
        string ColorSpace,
        string TextureFormat,
        int MipCount
    );

    private static TextureSettingsSnapshot ReadTextureSettings(AssetTypeValueField texField)
    {
        var ts = texField["m_TextureSettings"];
        int filterInt = !ts.IsDummy && !ts["m_FilterMode"].IsDummy ? ts["m_FilterMode"].AsInt : 1;
        int wrapInt = !ts.IsDummy && !ts["m_WrapU"].IsDummy ? ts["m_WrapU"].AsInt : 1;
        int colorSpaceInt = !texField["m_ColorSpace"].IsDummy ? texField["m_ColorSpace"].AsInt : 1;
        int formatInt = !texField["m_TextureFormat"].IsDummy ? texField["m_TextureFormat"].AsInt : 0;
        int mipCount = !texField["m_MipCount"].IsDummy ? texField["m_MipCount"].AsInt : 1;

        string filter = filterInt switch
        {
            0 => "Point",
            2 => "Trilinear",
            _ => "Bilinear"
        };

        string wrap = wrapInt switch
        {
            0 => "Repeat",
            2 => "Mirror",
            _ => "Clamp"
        };

        string colorSpace = colorSpaceInt == 0 ? "Linear" : "sRGB";
        string formatName = formatInt.ToString(CultureInfo.InvariantCulture);

        return new TextureSettingsSnapshot(filter, wrap, colorSpace, formatName, mipCount);
    }

    private static float GetFloat(AssetTypeValueField f, float fallback) =>
        f == null || f.IsDummy ? fallback : f.AsFloat;

    private static bool MatchesName(string actual, string query)
    {
        if (string.IsNullOrWhiteSpace(query) || query == "*")
        {
            return true;
        }

        return string.Equals(actual, query, StringComparison.OrdinalIgnoreCase) ||
               actual.Contains(query, StringComparison.OrdinalIgnoreCase);
    }
}

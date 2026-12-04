using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Candied.Core.Capabilities;
using Candied.Core.Errors;
using Candied.Core.Models;
using Candied.Platforms.Unity.Mono.Internal;
using Candied.Platforms.Unity.Shared.Contracts;
using Candied.Primitives;

namespace Candied.Platforms.Unity.Mono.Capabilities;

internal sealed class UnityMonoAssetIntegrationCapability(
    IUnityAssetSpecInspector specInspector,
    IUnityAssetManifestWriter manifestWriter) : IAssetIntegrationCapability
{
    public Task<Result<AssetInspectionSpec, AssetSynthesisError>> InspectAssetTechnicalSpecAsync(
        TargetDescriptor target,
        string assetNameOrPattern,
        string? assetType = null,
        long? assetKey = null,
        CancellationToken ct = default) =>
        specInspector.InspectAssetTechnicalSpecAsync(target, assetNameOrPattern, assetType, assetKey, ct);

    public async Task<Result<AssetBakeReport, AssetSynthesisError>> BakeAssetIntoModAsync(
        AssetBakeRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.ProcessedImagePath) || !File.Exists(request.ProcessedImagePath))
        {
            return Result.Fail<AssetBakeReport, AssetSynthesisError>(
                new AssetSynthesisError($"Processed image file does not exist: '{request.ProcessedImagePath}'."));
        }

        if (string.IsNullOrWhiteSpace(request.ModProjectOrDirectory))
        {
            return Result.Fail<AssetBakeReport, AssetSynthesisError>(
                new AssetSynthesisError("Mod project or directory path cannot be empty."));
        }

        try
        {
            string? csprojPath = null;
            string modDir;

            if (request.ModProjectOrDirectory.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ||
                File.Exists(request.ModProjectOrDirectory))
            {
                csprojPath = Path.GetFullPath(request.ModProjectOrDirectory);
                modDir = Path.GetDirectoryName(csprojPath) ?? Directory.GetCurrentDirectory();
            }
            else
            {
                modDir = Path.GetFullPath(request.ModProjectOrDirectory);
                if (Directory.Exists(modDir))
                {
                    csprojPath = Directory.GetFiles(modDir, "*.csproj", SearchOption.TopDirectoryOnly).FirstOrDefault();
                }
            }

            if (!Directory.Exists(modDir))
            {
                return Result.Fail<AssetBakeReport, AssetSynthesisError>(
                    new AssetSynthesisError($"Mod directory does not exist: '{modDir}'."));
            }

            string safeAssetId = CandiedStorageLayout.Sanitize(request.AssetId);
            string assetsRoot = Path.Combine(modDir, "Assets");
            string assetSubDir = Path.Combine(assetsRoot, safeAssetId);
            Directory.CreateDirectory(assetSubDir);

            var writtenFiles = new List<string>();
            string primaryExt = Path.GetExtension(request.ProcessedImagePath);
            if (string.IsNullOrWhiteSpace(primaryExt))
            {
                primaryExt = ".png";
            }

            string primaryFileName = $"{safeAssetId}{primaryExt.ToLowerInvariant()}";
            string primaryDest = Path.Combine(assetSubDir, primaryFileName);
            File.Copy(request.ProcessedImagePath, primaryDest, overwrite: true);
            writtenFiles.Add(primaryDest);

            var derivedRelPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (request.DerivedOutputPaths != null)
            {
                foreach (var kv in request.DerivedOutputPaths)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Value) && File.Exists(kv.Value))
                    {
                        string derivedExt = Path.GetExtension(kv.Value);
                        if (string.IsNullOrWhiteSpace(derivedExt))
                        {
                            derivedExt = ".png";
                        }

                        string derivedFileName = $"{safeAssetId}_{CandiedStorageLayout.Sanitize(kv.Key)}{derivedExt.ToLowerInvariant()}";
                        string derivedDest = Path.Combine(assetSubDir, derivedFileName);
                        File.Copy(kv.Value, derivedDest, overwrite: true);
                        writtenFiles.Add(derivedDest);
                        derivedRelPaths[kv.Key] = $"{safeAssetId}/{derivedFileName}";
                    }
                }
            }

            var spec = request.TechnicalSpec;
            var meta = spec.EngineMetadata;
            var framing = spec.Framing ?? new AssetFramingSpec();
            var meshSpec = spec.MeshSpec;

            float ppu = TryReadMetaFloat(meta, "pixelsPerUnit", 100f);
            float pivotX = framing.PivotX;
            float pivotY = framing.PivotY;
            float borderL = framing.NineSliceLeft > 0f ? framing.NineSliceLeft : TryReadMetaFloat(meta, "borderLeft", 0f);
            float borderB = framing.NineSliceBottom > 0f ? framing.NineSliceBottom : TryReadMetaFloat(meta, "borderBottom", 0f);
            float borderR = framing.NineSliceRight > 0f ? framing.NineSliceRight : TryReadMetaFloat(meta, "borderRight", 0f);
            float borderT = framing.NineSliceTop > 0f ? framing.NineSliceTop : TryReadMetaFloat(meta, "borderTop", 0f);

            string filterMode = spec.Sampling == SamplingPolicy.PixelNearest
                ? "Point"
                : TryReadMetaString(meta, "filterMode", spec.Sampling == SamplingPolicy.Mipmapped ? "Trilinear" : "Bilinear");
            string wrapMode = spec.Kind is AssetKind.TileableTexture or AssetKind.Material3D
                ? "Repeat"
                : TryReadMetaString(meta, "wrapMode", "Clamp");
            bool sRgb = !string.Equals(TryReadMetaString(meta, "colorSpace", "sRGB"), "Linear", StringComparison.OrdinalIgnoreCase);
            bool mipChain = spec.Sampling == SamplingPolicy.Mipmapped || spec.Kind is AssetKind.Mesh3D or AssetKind.Material3D;

            string? shaderHint = meshSpec?.PreferredShaderHint ?? TryReadOptionalMetaString(meta, "shaderHint");
            string? baseColorHex = meshSpec?.BaseColorHex ?? TryReadOptionalMetaString(meta, "baseColorHex");
            float? metallic = meshSpec?.Metallic ?? TryReadOptionalMetaFloat(meta, "metallic");
            float? smoothness = meshSpec?.Smoothness ?? TryReadOptionalMetaFloat(meta, "smoothness");
            float? scaleMeters = meshSpec?.TargetScaleMeters;

            var entry = new UnityAssetManifestEntry(
                Id: request.AssetId,
                Kind: spec.Kind.ToString(),
                RelativePath: $"{safeAssetId}/{primaryFileName}",
                DerivedPaths: derivedRelPaths.Count > 0 ? derivedRelPaths : null,
                PixelsPerUnit: ppu,
                PivotX: pivotX,
                PivotY: pivotY,
                BorderLeft: borderL,
                BorderBottom: borderB,
                BorderRight: borderR,
                BorderTop: borderT,
                FilterMode: filterMode,
                WrapMode: wrapMode,
                SRgb: sRgb,
                MipChain: mipChain,
                InjectionMode: request.InjectionMode.ToString(),
                ReplaceTargetAssetName: request.ReplaceTargetAssetName,
                ShaderHint: shaderHint,
                BaseColorHex: baseColorHex,
                Metallic: metallic,
                Smoothness: smoothness,
                ScaleMeters: scaleMeters);

            string manifestPath = Path.Combine(assetsRoot, "candied_assets.manifest.json");
            var manifestRes = await manifestWriter.UpsertEntryAsync(manifestPath, entry, ct).ConfigureAwait(false);
            if (manifestRes.IsFailure)
            {
                return Result.Fail<AssetBakeReport, AssetSynthesisError>(manifestRes.Error);
            }

            writtenFiles.Add(manifestPath);

            string modName = csprojPath != null
                ? Path.GetFileNameWithoutExtension(csprojPath)
                : new DirectoryInfo(modDir).Name;

            if (csprojPath != null && File.Exists(csprojPath))
            {
                string? managedDir = BepInEx5ModWorkspaceCapability.FindManagedDirectory(
                    Directory.Exists(request.Target.TargetPath)
                        ? request.Target.TargetPath
                        : (Path.GetDirectoryName(request.Target.TargetPath) ?? request.Target.TargetPath));
                string? imgConvPath = managedDir != null ? Path.Combine(managedDir, "UnityEngine.ImageConversionModule.dll") : null;

                string csprojXml = await File.ReadAllTextAsync(csprojPath, ct).ConfigureAwait(false);
                string updatedXml = CsprojAssetPipelineMutator.EnsureAssetPipeline(csprojXml, imgConvPath);
                if (!string.Equals(csprojXml, updatedXml, StringComparison.Ordinal))
                {
                    await File.WriteAllTextAsync(csprojPath, updatedXml, Encoding.UTF8, ct).ConfigureAwait(false);
                }
            }

            string loaderPath = Path.Combine(modDir, "AssetLoader.cs");
            string loaderCode = UnityMonoTemplateRenderers.RenderAssetLoader(modName, modName);
            await File.WriteAllTextAsync(loaderPath, loaderCode, Encoding.UTF8, ct).ConfigureAwait(false);
            writtenFiles.Add(loaderPath);

            return Result.Ok<AssetBakeReport, AssetSynthesisError>(new AssetBakeReport(
                ModDirectory: modDir,
                ManifestPath: manifestPath,
                PrimaryAssetOutputPath: primaryDest,
                WrittenFiles: writtenFiles,
                LoaderHelperPath: loaderPath));
        }
        catch (Exception ex)
        {
            return Result.Fail<AssetBakeReport, AssetSynthesisError>(
                new AssetSynthesisError($"Failed to bake asset into Unity Mono mod: {ex.Message}"));
        }
    }

    private static float TryReadMetaFloat(IReadOnlyDictionary<string, string>? meta, string key, float fallback)
    {
        if (meta != null && meta.TryGetValue(key, out var val) &&
            float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed))
        {
            return parsed;
        }

        return fallback;
    }

    private static string TryReadMetaString(IReadOnlyDictionary<string, string>? meta, string key, string fallback)
    {
        if (meta != null && meta.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val))
        {
            return val.Trim();
        }

        return fallback;
    }

    private static string? TryReadOptionalMetaString(IReadOnlyDictionary<string, string>? meta, string key)
    {
        if (meta != null && meta.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val))
        {
            return val.Trim();
        }

        return null;
    }

    private static float? TryReadOptionalMetaFloat(IReadOnlyDictionary<string, string>? meta, string key)
    {
        if (meta != null && meta.TryGetValue(key, out var val) &&
            float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed))
        {
            return parsed;
        }

        return null;
    }
}

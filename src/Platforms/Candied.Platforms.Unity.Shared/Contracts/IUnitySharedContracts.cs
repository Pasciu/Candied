using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Candied.Core.Capabilities;
using Candied.Core.Errors;
using Candied.Core.Models;
using Candied.Primitives;
using Candied.Vision.Controls;

namespace Candied.Platforms.Unity.Shared.Contracts;

public sealed record UnityInstallProbe(
    string GameRootPath,
    string DataDirectoryPath,
    string GameName,
    bool IsIl2Cpp,
    string Architecture,
    string? UnityVersion,
    ModLoaderStatus BepInExStatus
);

public interface IUnitySharedInspector
{
    UnityInstallProbe? ProbeUnityInstall(string targetPath);
}

public interface IUnityAssetPipeline : IAssetPipelineCapability
{
}

public interface IUnityRuntimeLogReader : IRuntimeLogCapability
{
}

public interface IUnityInputExtractor
{
    Task<IReadOnlyList<ControlActionEntry>> ExtractControlsOfflineAsync(
        string gameRootPath,
        string dataDirectoryPath,
        CancellationToken ct = default);
}

public interface IUnityAssetSpecInspector
{
    Task<Result<AssetInspectionSpec, AssetSynthesisError>> InspectAssetTechnicalSpecAsync(
        TargetDescriptor target,
        string assetNameOrPattern,
        string? assetType = null,
        long? assetKey = null,
        CancellationToken ct = default);
}

public sealed record UnityAssetManifestEntry(
    string Id,
    string Kind,
    string RelativePath,
    IReadOnlyDictionary<string, string>? DerivedPaths,
    float PixelsPerUnit,
    float PivotX,
    float PivotY,
    float BorderLeft,
    float BorderBottom,
    float BorderRight,
    float BorderTop,
    string FilterMode,
    string WrapMode,
    bool SRgb,
    bool MipChain,
    string InjectionMode,
    string? ReplaceTargetAssetName = null,
    string? ShaderHint = null,
    string? BaseColorHex = null,
    float? Metallic = null,
    float? Smoothness = null,
    float? ScaleMeters = null
);

public sealed record UnityAssetManifest(
    int SchemaVersion,
    IReadOnlyList<UnityAssetManifestEntry> Entries
);

public interface IUnityAssetManifestWriter
{
    Task<Result<string, AssetSynthesisError>> UpsertEntryAsync(
        string manifestPath,
        UnityAssetManifestEntry entry,
        CancellationToken ct = default);

    Task<Result<UnityAssetManifest, AssetSynthesisError>> LoadManifestAsync(
        string manifestPath,
        CancellationToken ct = default);
}

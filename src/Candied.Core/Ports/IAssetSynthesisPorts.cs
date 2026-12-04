using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Candied.Core.Errors;
using Candied.Core.Models;
using Candied.Primitives;

namespace Candied.Core.Ports;

public interface IStyleProfileStore
{
    Task<Result<Unit, AssetSynthesisError>> SaveAsync(
        StyleProfile profile,
        string filePath,
        CancellationToken ct = default);

    Task<Result<StyleProfile?, AssetSynthesisError>> LoadAsync(
        string filePath,
        CancellationToken ct = default);

    Task<Result<IReadOnlyList<StyleProfile>, AssetSynthesisError>> ListAsync(
        string stylesDirectory,
        CancellationToken ct = default);
}

public interface IGameAssetProfileStore
{
    Task<Result<Unit, AssetSynthesisError>> SaveAsync(
        GameAssetProfile profile,
        string filePath,
        CancellationToken ct = default);

    Task<Result<GameAssetProfile?, AssetSynthesisError>> LoadAsync(
        string filePath,
        CancellationToken ct = default);
}

public interface IAssetJobStore
{
    Task<Result<Unit, AssetSynthesisError>> SaveAsync(
        AssetSynthesisJob job,
        string jobDirectory,
        CancellationToken ct = default);

    Task<Result<AssetSynthesisJob?, AssetSynthesisError>> LoadAsync(
        string jobDirectory,
        CancellationToken ct = default);

    Task<Result<IReadOnlyList<AssetSynthesisJob>, AssetSynthesisError>> ListAsync(
        string generatedRootDirectory,
        CancellationToken ct = default);
}

public interface IStyleAnalyzer
{
    Task<Result<StyleProfile, AssetSynthesisError>> AnalyzeReferencesAsync(
        AssetStyleAnalysisInput input,
        CancellationToken ct = default);
}

public interface IAssetPostProcessor
{
    Task<Result<AssetPostProcessBatchResult, AssetSynthesisError>> ProcessCandidatesAsync(
        AssetPostProcessRequest request,
        CancellationToken ct = default);
}

public interface IAssetGeneratorProvider
{
    string ProviderId { get; }
    string DisplayName { get; }
    bool SupportsDirectGeneration { get; }

    Task<Result<AssetGenerationResult, AssetSynthesisError>> GenerateAsync(
        AssetGenerationRequest request,
        CancellationToken ct = default);
}

public interface IMeshReferenceRenderer
{
    Task<Result<string, AssetSynthesisError>> RenderMeshReferenceAsync(
        string meshFilePath,
        string outputPngPath,
        string? albedoTexturePath = null,
        string? baseColorHex = null,
        CancellationToken ct = default);
}

public interface I3DAssetGeneratorProvider
{
    string ProviderId { get; }
    string DisplayName { get; }

    Task<bool> IsAvailableAsync(
        string toolCacheDirectory,
        string? endpointOverride = null,
        CancellationToken ct = default);

    Task<Result<MeshGenerationResult, AssetSynthesisError>> GenerateMeshAsync(
        MeshGenerationRequest request,
        CancellationToken ct = default);
}

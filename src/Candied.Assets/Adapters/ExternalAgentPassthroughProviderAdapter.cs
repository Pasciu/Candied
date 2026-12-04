using System.Threading;
using System.Threading.Tasks;
using Candied.Core.Errors;
using Candied.Core.Models;
using Candied.Core.Ports;
using Candied.Primitives;

namespace Candied.Assets.Adapters;

/// <summary>
/// Default zero-cost provider representing external host-agent synthesis (e.g. Antigravity image-generator or SVG)
/// fed back into Candied via ingest-asset-candidate.
/// </summary>
internal sealed class ExternalAgentPassthroughProviderAdapter : IAssetGeneratorProvider
{
    public string ProviderId => "external.agent";
    public string DisplayName => "Host Agent / External Generator Passthrough";
    public bool SupportsDirectGeneration => false;

    public Task<Result<AssetGenerationResult, AssetSynthesisError>> GenerateAsync(
        AssetGenerationRequest request,
        CancellationToken ct = default)
    {
        return Task.FromResult(Result.Ok<AssetGenerationResult, AssetSynthesisError>(
            new AssetGenerationResult(
                GeneratedDirectly: false,
                RawCandidatePaths: [],
                Message: "Use the prepared AssetSynthesisBrief with the host agent's image generator or SVG renderer, then pass raw file paths to 'ingest-asset-candidate'.")));
    }
}

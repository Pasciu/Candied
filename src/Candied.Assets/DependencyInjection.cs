using Candied.Assets.Adapters;
using Candied.Assets.Internal;
using Candied.Assets.Internal.Mesh3D;
using Candied.Core.Ports;
using Candied.Core.UseCases;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Candied.Assets;

public static class DependencyInjection
{
    public static IServiceCollection AddCandiedAssetSynthesis(this IServiceCollection services)
    {
        services.TryAddSingleton<ISalientBackgroundRemover, OnnxSalientBackgroundRemover>();
        services.TryAddSingleton<IBlenderCliRunner, BlenderCliRunner>();
        services.TryAddSingleton<IMesh3DPostProcessor, Mesh3DPostProcessor>();

        services.TryAddSingleton<IStyleProfileStore, JsonStyleProfileStoreAdapter>();
        services.TryAddSingleton<IGameAssetProfileStore, JsonGameAssetProfileStoreAdapter>();
        services.TryAddSingleton<IAssetJobStore, JsonAssetJobStoreAdapter>();
        services.TryAddSingleton<IStyleAnalyzer, SkiaStyleAnalyzerAdapter>();
        services.TryAddSingleton<IAssetPostProcessor, SkiaAssetPostProcessorAdapter>();
        services.TryAddSingleton<IAssetGeneratorProvider, ExternalAgentPassthroughProviderAdapter>();
        services.TryAddSingleton<IMeshReferenceRenderer, SkiaMeshReferenceRendererAdapter>();
        services.AddSingleton<I3DAssetGeneratorProvider, BlenderAuthoring3DProviderAdapter>();
        services.AddSingleton<I3DAssetGeneratorProvider, LocalHttp3DGeneratorAdapter>();

        services.TryAddTransient<AnalyzeAssetStyleUseCase>();
        services.TryAddTransient<ManageAssetProfileUseCase>();
        services.TryAddTransient<PrepareAssetBriefUseCase>();
        services.TryAddTransient<IngestAssetCandidateUseCase>();
        services.TryAddTransient<RecordAssetReviewUseCase>();
        services.TryAddTransient<PromoteAssetUseCase>();
        services.TryAddTransient<Generate3DAssetUseCase>();

        return services;
    }
}

using System;
using System.Collections.Generic;

namespace Candied.Core.Models;

public enum StyleMode
{
    Vanilla,
    Custom,
    Free
}

public enum AssetKind
{
    Sprite2D,
    Texture2D,
    UiIcon,
    UiNineSlice,
    TileableTexture,
    Mask2D,
    Mesh3D,
    Material3D
}

public enum AlphaPolicy
{
    Opaque,
    BinaryCutout,
    SmoothAlpha,
    PreserveSource
}

public enum SamplingPolicy
{
    PixelNearest,
    SmoothBilinear,
    Mipmapped
}

public enum PaletteEnforcementPolicy
{
    None,
    SoftGuide,
    StrictQuantize
}

public enum AssetSynthesisIntent
{
    GenerateNew,
    EditFromTemplate,
    CompositeOnly
}

public enum BackgroundRemovalStrategy
{
    Auto,
    ChromaKeyOnly,
    SalientOnnxOnly,
    None
}

public enum AssetInjectionMode
{
    AddNew,
    ReplaceExisting
}

public enum MeshPivotPolicy
{
    KeepSource,
    CenterBounds,
    BottomCenter
}

public enum AssetJobStatus
{
    Prepared,
    CandidatesProcessed,
    Approved,
    RegenerationRequested,
    Rejected,
    Promoted
}

public enum AssetApprovalSource
{
    None,
    StudioHuman,
    ChatHuman
}

public sealed record VisualGrammar(
    string Medium,
    string ShadingStyle,
    string OutlineStyle,
    string Perspective,
    bool IsPixelArt,
    int PixelScale = 1,
    string? LightingDirection = null,
    IReadOnlyList<string>? NegativeConstraints = null
);

public sealed record MeshStyleDna(
    int TypicalTriangleCount,
    int MinTriangleCount,
    int MaxTriangleCount,
    string ShadingMode,
    float TypicalBoundsWidth,
    float TypicalBoundsHeight,
    float TypicalBoundsDepth,
    float RecommendedScaleMeters,
    double UvCoverageRatio,
    IReadOnlyList<string> SourceMeshPaths
);

public sealed record StyleProfile(
    string StyleId,
    string DisplayName,
    StyleMode Mode,
    string TargetName,
    IReadOnlyList<string> ReferenceImagePaths,
    VisualGrammar Grammar,
    IReadOnlyList<string> PaletteHexColors,
    double AverageOpaqueFillRatio,
    int TypicalWidth,
    int TypicalHeight,
    bool HasOutlineDetected,
    DateTimeOffset UpdatedAtUtc,
    IReadOnlyDictionary<string, string>? EngineMetadata = null,
    string? Notes = null,
    MeshStyleDna? MeshStyleDna = null
);

public sealed record AssetFramingSpec(
    float PaddingRatio = 0.08f,
    float PivotX = 0.5f,
    float PivotY = 0.5f,
    bool TrimAndCenter = true,
    float NineSliceLeft = 0f,
    float NineSliceBottom = 0f,
    float NineSliceRight = 0f,
    float NineSliceTop = 0f
);

public sealed record AssetCompositeLayerSpec(
    string Role,
    string ImagePath,
    float Opacity = 1.0f
);

public sealed record AssetDerivedOutputSpec(
    bool GenerateAlphaMask = false,
    bool GenerateNormalMap = false,
    float NormalStrength = 2.0f
);

public sealed record MeshTechnicalSpec(
    float TargetScaleMeters = 1.0f,
    int MaxTriangles = 25000,
    bool RequireUvs = true,
    bool RecalculateNormalsIfMissing = true,
    bool FlipHandednessX = false,
    MeshPivotPolicy PivotPolicy = MeshPivotPolicy.BottomCenter,
    string? AlbedoTexturePath = null,
    string? NormalMapPath = null,
    string? RoughnessOrMaskMapPath = null,
    string? PreferredShaderHint = null,
    string? BaseColorHex = null,
    float Metallic = 0f,
    float Smoothness = 0.5f,
    bool UseBlenderCliIfAvailable = true
);

public sealed record MeshMetricsSnapshot(
    int VertexCount,
    int TriangleCount,
    bool HasNormals,
    bool HasUvs,
    int SubMeshCount,
    float BoundsWidth,
    float BoundsHeight,
    float BoundsDepth,
    string Format,
    bool UsedBlenderCli,
    string? TurnaroundPreviewPath = null
);

public sealed record AssetTechnicalSpec(
    AssetKind Kind,
    int TargetWidth,
    int TargetHeight,
    AlphaPolicy AlphaMode = AlphaPolicy.SmoothAlpha,
    SamplingPolicy Sampling = SamplingPolicy.SmoothBilinear,
    PaletteEnforcementPolicy PaletteEnforcement = PaletteEnforcementPolicy.None,
    BackgroundRemovalStrategy BackgroundRemoval = BackgroundRemovalStrategy.Auto,
    AssetFramingSpec? Framing = null,
    int AddOutlineThicknessPx = 0,
    string AddOutlineColorHex = "#181425",
    IReadOnlyList<AssetCompositeLayerSpec>? CompositeLayers = null,
    AssetDerivedOutputSpec? DerivedOutputs = null,
    IReadOnlyDictionary<string, string>? EngineMetadata = null,
    MeshTechnicalSpec? MeshSpec = null
);

public sealed record AssetArchetype(
    string ArchetypeId,
    string DisplayName,
    AssetKind Kind,
    string? DefaultStyleId,
    AssetTechnicalSpec TechnicalSpec,
    IReadOnlyList<string>? SampleReferenceAssetNames = null,
    string? InjectionRecipeNotes = null
);

public sealed record GameAssetProfile(
    string TargetName,
    string PlatformId,
    DateTimeOffset UpdatedAtUtc,
    IReadOnlyList<AssetArchetype> Archetypes,
    string? GeneralInjectionNotes = null
);

public sealed record AssetInspectionSpec(
    string AssetName,
    string AssetType,
    long AssetKey,
    string SourceContainer,
    AssetTechnicalSpec RecommendedTechnicalSpec,
    IReadOnlyDictionary<string, string> RawEngineMetadata
);

public sealed record AssetQcCheckItem(
    string CheckName,
    string Severity,
    bool Passed,
    string Message
);

public sealed record AssetCandidateQcReport(
    string CandidateId,
    string RawInputPath,
    string ProcessedImagePath,
    int Width,
    int Height,
    double OpaqueRatio,
    double DirtyFringeRatio,
    double? MeanPaletteDeltaE,
    bool UsedOnnxFallback,
    bool PassedTechnicalGate,
    IReadOnlyList<AssetQcCheckItem> Checks,
    IReadOnlyDictionary<string, string>? DerivedOutputPaths = null,
    MeshMetricsSnapshot? MeshMetrics = null,
    string? PreviewImagePath = null
);

public sealed record AssetSynthesisBrief(
    string JobId,
    string AssetId,
    string SubjectPrompt,
    StyleMode Mode,
    AssetSynthesisIntent Intent,
    string? StyleId,
    string? ArchetypeId,
    IReadOnlyList<string> ReferenceImagePaths,
    string? TemplateImagePath,
    string? RecommendedChromaKeyHex,
    AssetTechnicalSpec TechnicalSpec,
    string StructuredPromptGuidance,
    IReadOnlyList<string> NegativeConstraints
);

public sealed record AssetSynthesisJob(
    string JobId,
    string TargetName,
    string AssetId,
    AssetJobStatus Status,
    AssetSynthesisBrief Brief,
    string StagingDirectory,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    IReadOnlyList<AssetCandidateQcReport>? Candidates = null,
    string? ComparisonSheetPath = null,
    string? ApprovedCandidateId = null,
    string? ReviewNotes = null,
    string? PromotedModDirectory = null,
    IReadOnlyList<string>? PromotedOutputPaths = null,
    AssetApprovalSource ApprovalSource = AssetApprovalSource.None
);

public sealed record AssetBakeRequest(
    TargetDescriptor Target,
    string ModProjectOrDirectory,
    string AssetId,
    string ProcessedImagePath,
    AssetTechnicalSpec TechnicalSpec,
    AssetInjectionMode InjectionMode = AssetInjectionMode.AddNew,
    string? ReplaceTargetAssetName = null,
    IReadOnlyDictionary<string, string>? DerivedOutputPaths = null
);

public sealed record AssetBakeReport(
    string ModDirectory,
    string ManifestPath,
    string PrimaryAssetOutputPath,
    IReadOnlyList<string> WrittenFiles,
    string? LoaderHelperPath = null
);

public sealed record AssetStyleAnalysisInput(
    string TargetName,
    string StyleId,
    string DisplayName,
    StyleMode Mode,
    IReadOnlyList<string> ReferenceImagePaths,
    VisualGrammar? GrammarOverrides = null,
    IReadOnlyDictionary<string, string>? EngineMetadata = null,
    string? Notes = null,
    string? RenderedPreviewOutputDirectory = null
);

public sealed record AssetPostProcessRequest(
    AssetSynthesisJob Job,
    IReadOnlyList<string> RawCandidatePaths,
    StyleProfile? StyleProfile,
    string ModelCacheDirectory,
    BackgroundRemovalStrategy? StrategyOverride = null,
    string? ToolCacheDirectory = null,
    bool AllowToolDownload = false,
    bool UseBlenderTurnaroundRender = false
);

public sealed record AssetPostProcessBatchResult(
    IReadOnlyList<AssetCandidateQcReport> Candidates,
    string ComparisonSheetPath,
    string QcReportPath
);

public sealed record AssetGenerationRequest(
    AssetSynthesisBrief Brief,
    string OutputDirectory,
    int CandidateCount = 2
);

public sealed record AssetGenerationResult(
    bool GeneratedDirectly,
    IReadOnlyList<string> RawCandidatePaths,
    string Message
);

public sealed record MeshGenerationRequest(
    AssetSynthesisJob Job,
    string Backend,
    StyleProfile? StyleProfile,
    string ToolCacheDirectory,
    string? BaseTemplateMeshPath = null,
    string? BlenderPythonScript = null,
    string? SourceConceptImagePath = null,
    string? AlbedoTexturePath = null,
    string? LocalEndpointOverride = null,
    bool AutoSmartUv = true,
    bool MatchVanillaShading = true,
    bool AllowToolDownload = true
);

public sealed record MeshGenerationResult(
    string ProviderId,
    IReadOnlyList<string> GeneratedMeshPaths,
    string? GeneratedAlbedoPath,
    string Message,
    IReadOnlyList<string>? Warnings = null
);

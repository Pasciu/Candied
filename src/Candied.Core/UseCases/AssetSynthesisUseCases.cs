using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Candied.Core.Analysis;
using Candied.Core.Errors;
using Candied.Core.Models;
using Candied.Core.Ports;
using Candied.Primitives;

namespace Candied.Core.UseCases;

public sealed record AnalyzeAssetStyleResult(
    StyleProfile StyleProfile,
    AssetInspectionSpec? SampledAssetSpec,
    string SavedPath
);

public sealed class AnalyzeAssetStyleUseCase(
    ITargetPlatformRegistry platformRegistry,
    IStyleAnalyzer styleAnalyzer,
    IStyleProfileStore styleStore)
{
    public async Task<Result<AnalyzeAssetStyleResult, DomainError>> ExecuteAsync(
        string targetPath,
        string? runnerPath,
        CandiedStorageLayout storageLayout,
        string styleId,
        string displayName,
        StyleMode mode,
        IReadOnlyList<string> referenceImagePaths,
        string? sampleAssetName = null,
        string? sampleAssetType = null,
        long? sampleAssetKey = null,
        VisualGrammar? grammarOverrides = null,
        string? notes = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(styleId))
        {
            return Result.Fail<AnalyzeAssetStyleResult, DomainError>(
                new AssetSynthesisError("Style ID cannot be empty."));
        }

        var inspectRes = await platformRegistry.InspectTargetAsync(targetPath, runnerPath, storageLayout, ct).ConfigureAwait(false);
        if (inspectRes.IsFailure)
        {
            return Result.Fail<AnalyzeAssetStyleResult, DomainError>(inspectRes.Error);
        }

        var target = inspectRes.Value;
        var cleanRefs = (referenceImagePaths ?? Array.Empty<string>())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (mode == StyleMode.Vanilla && cleanRefs.Count == 0)
        {
            return Result.Fail<AnalyzeAssetStyleResult, DomainError>(new AssetSynthesisError(
                "Vanilla style analysis requires at least one extracted reference image path.",
                SuggestedAction: "Call 'extract-assets' to export 2-6 representative vanilla sprites/textures into Zone 3, then pass their file paths to 'analyze-asset-style'."));
        }

        AssetInspectionSpec? sampledSpec = null;
        IReadOnlyDictionary<string, string>? engineMetadata = null;
        var platform = platformRegistry.GetPlatformById(target.PlatformId) ?? platformRegistry.ResolvePlatform(targetPath, runnerPath);

        if (!string.IsNullOrWhiteSpace(sampleAssetName) && platform.AssetIntegration != null)
        {
            var specRes = await platform.AssetIntegration.InspectAssetTechnicalSpecAsync(
                target,
                sampleAssetName,
                sampleAssetType,
                sampleAssetKey,
                ct).ConfigureAwait(false);

            if (specRes.IsSuccess)
            {
                sampledSpec = specRes.Value;
                engineMetadata = sampledSpec.RawEngineMetadata;
            }
        }

        string cleanStyleId = styleId.Trim();
        var analysisInput = new AssetStyleAnalysisInput(
            TargetName: target.Name,
            StyleId: cleanStyleId,
            DisplayName: string.IsNullOrWhiteSpace(displayName) ? cleanStyleId : displayName.Trim(),
            Mode: mode,
            ReferenceImagePaths: cleanRefs,
            GrammarOverrides: grammarOverrides,
            EngineMetadata: engineMetadata,
            Notes: notes,
            RenderedPreviewOutputDirectory: CandiedStorageLayout.Combine(
                storageLayout.GetStylesDir(target.Name),
                $"{CandiedStorageLayout.Sanitize(cleanStyleId)}_refs"));

        var analyzeRes = await styleAnalyzer.AnalyzeReferencesAsync(analysisInput, ct).ConfigureAwait(false);
        if (analyzeRes.IsFailure)
        {
            return Result.Fail<AnalyzeAssetStyleResult, DomainError>(analyzeRes.Error);
        }

        string stylePath = storageLayout.GetStyleProfilePath(target.Name, styleId.Trim());
        var saveRes = await styleStore.SaveAsync(analyzeRes.Value, stylePath, ct).ConfigureAwait(false);
        if (saveRes.IsFailure)
        {
            return Result.Fail<AnalyzeAssetStyleResult, DomainError>(saveRes.Error);
        }

        return Result.Ok<AnalyzeAssetStyleResult, DomainError>(new AnalyzeAssetStyleResult(
            analyzeRes.Value,
            sampledSpec,
            stylePath));
    }
}

public sealed class ManageAssetProfileUseCase(
    ITargetPlatformRegistry platformRegistry,
    IGameAssetProfileStore profileStore)
{
    public async Task<Result<(GameAssetProfile Profile, string SavedPath), DomainError>> GetProfileAsync(
        string targetPath,
        string? runnerPath,
        CandiedStorageLayout storageLayout,
        CancellationToken ct = default)
    {
        var inspectRes = await platformRegistry.InspectTargetAsync(targetPath, runnerPath, storageLayout, ct).ConfigureAwait(false);
        if (inspectRes.IsFailure)
        {
            return Result.Fail<(GameAssetProfile, string), DomainError>(inspectRes.Error);
        }

        var target = inspectRes.Value;
        string path = storageLayout.GetAssetProfilePath(target.Name);
        var loadRes = await profileStore.LoadAsync(path, ct).ConfigureAwait(false);
        if (loadRes.IsFailure)
        {
            return Result.Fail<(GameAssetProfile, string), DomainError>(loadRes.Error);
        }

        var profile = loadRes.Value ?? new GameAssetProfile(
            TargetName: target.Name,
            PlatformId: target.PlatformId,
            UpdatedAtUtc: DateTimeOffset.UtcNow,
            Archetypes: Array.Empty<AssetArchetype>());

        return Result.Ok<(GameAssetProfile, string), DomainError>((profile, path));
    }

    public async Task<Result<(GameAssetProfile Profile, string SavedPath), DomainError>> UpsertArchetypeAsync(
        string targetPath,
        string? runnerPath,
        CandiedStorageLayout storageLayout,
        AssetArchetype archetype,
        string? sampleAssetNameForSpec = null,
        string? sampleAssetType = null,
        string? generalInjectionNotes = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(archetype);
        if (string.IsNullOrWhiteSpace(archetype.ArchetypeId))
        {
            return Result.Fail<(GameAssetProfile, string), DomainError>(
                new AssetSynthesisError("ArchetypeId cannot be empty."));
        }

        var inspectRes = await platformRegistry.InspectTargetAsync(targetPath, runnerPath, storageLayout, ct).ConfigureAwait(false);
        if (inspectRes.IsFailure)
        {
            return Result.Fail<(GameAssetProfile, string), DomainError>(inspectRes.Error);
        }

        var target = inspectRes.Value;
        string path = storageLayout.GetAssetProfilePath(target.Name);
        var loadRes = await profileStore.LoadAsync(path, ct).ConfigureAwait(false);
        if (loadRes.IsFailure)
        {
            return Result.Fail<(GameAssetProfile, string), DomainError>(loadRes.Error);
        }

        AssetArchetype effectiveArchetype = archetype;
        var platform = platformRegistry.GetPlatformById(target.PlatformId) ?? platformRegistry.ResolvePlatform(targetPath, runnerPath);
        if (!string.IsNullOrWhiteSpace(sampleAssetNameForSpec) && platform.AssetIntegration != null)
        {
            var specRes = await platform.AssetIntegration.InspectAssetTechnicalSpecAsync(
                target,
                sampleAssetNameForSpec,
                sampleAssetType,
                null,
                ct).ConfigureAwait(false);

            if (specRes.IsSuccess)
            {
                var sampled = specRes.Value.RecommendedTechnicalSpec;
                effectiveArchetype = archetype with
                {
                    TechnicalSpec = archetype.TechnicalSpec with
                    {
                        TargetWidth = archetype.TechnicalSpec.TargetWidth > 0 ? archetype.TechnicalSpec.TargetWidth : sampled.TargetWidth,
                        TargetHeight = archetype.TechnicalSpec.TargetHeight > 0 ? archetype.TechnicalSpec.TargetHeight : sampled.TargetHeight,
                        Sampling = sampled.Sampling,
                        Framing = archetype.TechnicalSpec.Framing ?? sampled.Framing,
                        EngineMetadata = MergeDictionaries(sampled.EngineMetadata, archetype.TechnicalSpec.EngineMetadata),
                        MeshSpec = archetype.TechnicalSpec.MeshSpec ?? sampled.MeshSpec
                    }
                };
            }
        }

        var existing = loadRes.Value;
        var updatedList = (existing?.Archetypes ?? Array.Empty<AssetArchetype>())
            .Where(a => !string.Equals(a.ArchetypeId, effectiveArchetype.ArchetypeId, StringComparison.OrdinalIgnoreCase))
            .Append(effectiveArchetype)
            .OrderBy(a => a.ArchetypeId, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var updatedProfile = new GameAssetProfile(
            TargetName: target.Name,
            PlatformId: target.PlatformId,
            UpdatedAtUtc: DateTimeOffset.UtcNow,
            Archetypes: updatedList,
            GeneralInjectionNotes: generalInjectionNotes ?? existing?.GeneralInjectionNotes);

        var saveRes = await profileStore.SaveAsync(updatedProfile, path, ct).ConfigureAwait(false);
        if (saveRes.IsFailure)
        {
            return Result.Fail<(GameAssetProfile, string), DomainError>(saveRes.Error);
        }

        return Result.Ok<(GameAssetProfile, string), DomainError>((updatedProfile, path));
    }

    private static Dictionary<string, string>? MergeDictionaries(
        IReadOnlyDictionary<string, string>? baseDict,
        IReadOnlyDictionary<string, string>? overrideDict)
    {
        if (baseDict == null && overrideDict == null)
        {
            return null;
        }

        var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (baseDict != null)
        {
            foreach (var kv in baseDict)
            {
                merged[kv.Key] = kv.Value;
            }
        }

        if (overrideDict != null)
        {
            foreach (var kv in overrideDict)
            {
                merged[kv.Key] = kv.Value;
            }
        }

        return merged;
    }
}

public sealed class PrepareAssetBriefUseCase(
    ITargetPlatformRegistry platformRegistry,
    IStyleProfileStore styleStore,
    IGameAssetProfileStore assetProfileStore,
    IAssetJobStore jobStore)
{
    public async Task<Result<AssetSynthesisJob, DomainError>> ExecuteAsync(
        string targetPath,
        string? runnerPath,
        CandiedStorageLayout storageLayout,
        string assetId,
        string subjectPrompt,
        StyleMode mode,
        AssetSynthesisIntent intent = AssetSynthesisIntent.GenerateNew,
        string? styleId = null,
        string? archetypeId = null,
        IReadOnlyList<string>? additionalReferenceImagePaths = null,
        string? templateImagePath = null,
        AssetTechnicalSpec? technicalSpecOverride = null,
        string? customStyleGuidance = null,
        IReadOnlyList<string>? customPaletteHex = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(assetId))
        {
            return Result.Fail<AssetSynthesisJob, DomainError>(new AssetSynthesisError("AssetId cannot be empty."));
        }

        if (string.IsNullOrWhiteSpace(subjectPrompt) && intent != AssetSynthesisIntent.CompositeOnly)
        {
            return Result.Fail<AssetSynthesisJob, DomainError>(new AssetSynthesisError("SubjectPrompt cannot be empty."));
        }

        var inspectRes = await platformRegistry.InspectTargetAsync(targetPath, runnerPath, storageLayout, ct).ConfigureAwait(false);
        if (inspectRes.IsFailure)
        {
            return Result.Fail<AssetSynthesisJob, DomainError>(inspectRes.Error);
        }

        var target = inspectRes.Value;

        GameAssetProfile? gameProfile = null;
        var profileLoad = await assetProfileStore.LoadAsync(storageLayout.GetAssetProfilePath(target.Name), ct).ConfigureAwait(false);
        if (profileLoad.IsSuccess)
        {
            gameProfile = profileLoad.Value;
        }

        AssetArchetype? archetype = !string.IsNullOrWhiteSpace(archetypeId)
            ? gameProfile?.Archetypes.FirstOrDefault(a => string.Equals(a.ArchetypeId, archetypeId.Trim(), StringComparison.OrdinalIgnoreCase))
            : null;

        if (!string.IsNullOrWhiteSpace(archetypeId) && archetype == null)
        {
            return Result.Fail<AssetSynthesisJob, DomainError>(new AssetSynthesisError(
                $"Archetype '{archetypeId}' was not found in '{storageLayout.GetAssetProfilePath(target.Name)}'.",
                SuggestedAction: "Call 'manage-asset-profile' to register this archetype or omit 'archetypeId'."));
        }

        string? effectiveStyleId = !string.IsNullOrWhiteSpace(styleId) ? styleId.Trim() : archetype?.DefaultStyleId;
        StyleProfile? styleProfile = null;
        if (!string.IsNullOrWhiteSpace(effectiveStyleId))
        {
            var styleLoad = await styleStore.LoadAsync(storageLayout.GetStyleProfilePath(target.Name, effectiveStyleId), ct).ConfigureAwait(false);
            if (styleLoad.IsFailure)
            {
                return Result.Fail<AssetSynthesisJob, DomainError>(styleLoad.Error);
            }

            styleProfile = styleLoad.Value;
            if (styleProfile == null)
            {
                return Result.Fail<AssetSynthesisJob, DomainError>(new AssetSynthesisError(
                    $"StyleProfile '{effectiveStyleId}' does not exist for target '{target.Name}'.",
                    SuggestedAction: "Call 'analyze-asset-style' to create this style profile first."));
            }
        }

        var mergedRefs = new List<string>();
        if (styleProfile != null)
        {
            mergedRefs.AddRange(styleProfile.ReferenceImagePaths);
        }

        if (additionalReferenceImagePaths != null)
        {
            foreach (var r in additionalReferenceImagePaths)
            {
                if (!string.IsNullOrWhiteSpace(r) && !mergedRefs.Contains(r, StringComparer.OrdinalIgnoreCase))
                {
                    mergedRefs.Add(r);
                }
            }
        }

        // Hard Style Guardrails (Vanilla / Custom / Free)
        if (mode == StyleMode.Vanilla)
        {
            bool hasTemplate = !string.IsNullOrWhiteSpace(templateImagePath);
            if (mergedRefs.Count == 0 && !hasTemplate)
            {
                return Result.Fail<AssetSynthesisJob, DomainError>(new AssetSynthesisError(
                    "Vanilla style mode is blocked without real extracted game references.",
                    Detail: "Prompt-only 'make it look like the game' generation produces inconsistent mod assets.",
                    SuggestedAction: "Run 'extract-assets' on representative vanilla sprites/textures, run 'analyze-asset-style' with mode='Vanilla', and pass 'styleId' (or provide 'referenceImagePaths'/'templateImagePath')."));
            }
        }
        else if (mode == StyleMode.Custom)
        {
            bool hasCustomAnchors = styleProfile != null ||
                                    mergedRefs.Count > 0 ||
                                    !string.IsNullOrWhiteSpace(customStyleGuidance) ||
                                    (customPaletteHex != null && customPaletteHex.Count > 0);
            if (!hasCustomAnchors)
            {
                return Result.Fail<AssetSynthesisJob, DomainError>(new AssetSynthesisError(
                    "Custom style mode requires an explicit style guide, palette, or reference images.",
                    SuggestedAction: "Provide 'styleId', 'additionalReferenceImagePaths', 'customStyleGuidance', or 'customPaletteHex' so assets across the mod stay cohesive."));
            }
        }

        var defaultWidth = styleProfile?.TypicalWidth > 0 ? styleProfile.TypicalWidth : 128;
        var defaultHeight = styleProfile?.TypicalHeight > 0 ? styleProfile.TypicalHeight : 128;
        var effectiveSpec = technicalSpecOverride
            ?? archetype?.TechnicalSpec
            ?? new AssetTechnicalSpec(
                Kind: AssetKind.Sprite2D,
                TargetWidth: defaultWidth,
                TargetHeight: defaultHeight,
                AlphaMode: AlphaPolicy.BinaryCutout,
                Sampling: styleProfile?.Grammar.IsPixelArt == true ? SamplingPolicy.PixelNearest : SamplingPolicy.SmoothBilinear,
                PaletteEnforcement: mode == StyleMode.Vanilla ? PaletteEnforcementPolicy.SoftGuide : PaletteEnforcementPolicy.None,
                Framing: new AssetFramingSpec());

        if (effectiveSpec.Kind == AssetKind.Mesh3D)
        {
            var seededMeshSpec = effectiveSpec.MeshSpec;
            if (seededMeshSpec == null && styleProfile?.MeshStyleDna != null)
            {
                var dna = styleProfile.MeshStyleDna;
                seededMeshSpec = new MeshTechnicalSpec(
                    TargetScaleMeters: dna.RecommendedScaleMeters > 0f ? dna.RecommendedScaleMeters : 1.0f,
                    MaxTriangles: dna.MaxTriangleCount > 0 ? Math.Max(500, (int)MathF.Ceiling(dna.MaxTriangleCount * 1.25f)) : 25000,
                    RequireUvs: dna.UvCoverageRatio >= 0.5);
            }

            effectiveSpec = effectiveSpec with { MeshSpec = seededMeshSpec ?? new MeshTechnicalSpec() };
        }

        var activePalette = customPaletteHex != null && customPaletteHex.Count > 0
            ? customPaletteHex
            : (styleProfile?.PaletteHexColors ?? Array.Empty<string>());

        string? chromaKeyHex = effectiveSpec.Kind == AssetKind.Mesh3D
            ? null
            : ChromaKeySelector.SelectBestChromaKeyHex(effectiveSpec.AlphaMode, activePalette);

        var negativeConstraints = BuildNegativeConstraints(styleProfile, effectiveSpec, mode);
        string structuredGuidance = BuildStructuredPromptGuidance(
            assetId.Trim(),
            subjectPrompt.Trim(),
            mode,
            intent,
            styleProfile,
            archetype,
            effectiveSpec,
            activePalette,
            chromaKeyHex,
            customStyleGuidance,
            negativeConstraints);

        string jobId = string.Create(
            CultureInfo.InvariantCulture,
            $"{DateTimeOffset.UtcNow:yyyyMMdd_HHmmss}_{CandiedStorageLayout.Sanitize(assetId)}_{Guid.NewGuid().ToString("N")[..6]}");

        var brief = new AssetSynthesisBrief(
            JobId: jobId,
            AssetId: assetId.Trim(),
            SubjectPrompt: subjectPrompt.Trim(),
            Mode: mode,
            Intent: intent,
            StyleId: effectiveStyleId,
            ArchetypeId: archetype?.ArchetypeId,
            ReferenceImagePaths: mergedRefs,
            TemplateImagePath: string.IsNullOrWhiteSpace(templateImagePath) ? null : templateImagePath.Trim(),
            RecommendedChromaKeyHex: chromaKeyHex,
            TechnicalSpec: effectiveSpec,
            StructuredPromptGuidance: structuredGuidance,
            NegativeConstraints: negativeConstraints);

        string jobDir = storageLayout.GetAssetJobDir(target.Name, jobId);
        var now = DateTimeOffset.UtcNow;
        var job = new AssetSynthesisJob(
            JobId: jobId,
            TargetName: target.Name,
            AssetId: brief.AssetId,
            Status: AssetJobStatus.Prepared,
            Brief: brief,
            StagingDirectory: jobDir,
            CreatedAtUtc: now,
            UpdatedAtUtc: now);

        var saveRes = await jobStore.SaveAsync(job, jobDir, ct).ConfigureAwait(false);
        if (saveRes.IsFailure)
        {
            return Result.Fail<AssetSynthesisJob, DomainError>(saveRes.Error);
        }

        return Result.Ok<AssetSynthesisJob, DomainError>(job);
    }

    private static List<string> BuildNegativeConstraints(
        StyleProfile? styleProfile,
        AssetTechnicalSpec spec,
        StyleMode mode)
    {
        var list = new List<string>();
        if (spec.Kind == AssetKind.Mesh3D)
        {
            list.Add("no floating disconnected loose parts");
            list.Add("no flipped/inverted face winding");
            list.Add("no floor plane or background environment mesh");
            if (spec.MeshSpec?.RequireUvs != false)
            {
                list.Add("no overlapping or missing UV coordinates");
            }
        }
        else
        {
            if (spec.AlphaMode != AlphaPolicy.Opaque)
            {
                list.Add("no checkerboard background");
                list.Add("no drop shadow onto background");
                list.Add("no scenery or ground plane");
            }

            list.Add("no text, watermarks, or UI borders unless requested");
            if (styleProfile?.Grammar.IsPixelArt == true || spec.Sampling == SamplingPolicy.PixelNearest)
            {
                list.Add("no blurry anti-aliasing or soft gradients");
                list.Add("no mixels (inconsistent pixel grid sizes)");
            }
        }

        if (mode == StyleMode.Vanilla && styleProfile?.Grammar.NegativeConstraints != null)
        {
            foreach (var nc in styleProfile.Grammar.NegativeConstraints)
            {
                if (!string.IsNullOrWhiteSpace(nc) && !list.Contains(nc, StringComparer.OrdinalIgnoreCase))
                {
                    list.Add(nc);
                }
            }
        }

        return list;
    }

    private static string BuildStructuredPromptGuidance(
        string assetId,
        string subjectPrompt,
        StyleMode mode,
        AssetSynthesisIntent intent,
        StyleProfile? styleProfile,
        AssetArchetype? archetype,
        AssetTechnicalSpec spec,
        IReadOnlyList<string> paletteHex,
        string? chromaKeyHex,
        string? customStyleGuidance,
        List<string> negatives)
    {
        var sb = new StringBuilder();
        if (spec.Kind == AssetKind.Mesh3D)
        {
            var mesh = spec.MeshSpec ?? new MeshTechnicalSpec();
            sb.AppendLine(CultureInfo.InvariantCulture, $"Asset ID: {assetId} (Mesh3D, scale={mesh.TargetScaleMeters:0.###}m, maxTriangles={mesh.MaxTriangles}, pivot={mesh.PivotPolicy})");
        }
        else
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"Asset ID: {assetId} ({spec.Kind}, {spec.TargetWidth}x{spec.TargetHeight}px)");
        }

        sb.AppendLine(CultureInfo.InvariantCulture, $"Style Mode: {mode} | Intent: {intent}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Subject: {subjectPrompt}");

        if (intent == AssetSynthesisIntent.EditFromTemplate)
        {
            sb.AppendLine(spec.Kind == AssetKind.Mesh3D
                ? "Structure Constraint: Preserve overall silhouette proportions, scale, and pivot orientation from the extracted reference mesh while modifying only the requested details."
                : "Structure Constraint: Preserve silhouette scale, camera angle, framing, and outline weight from the provided template image while transforming only the requested subject details.");
        }

        if (styleProfile != null)
        {
            var g = styleProfile.Grammar;
            sb.AppendLine(CultureInfo.InvariantCulture, $"Visual Grammar ({styleProfile.DisplayName}): medium={g.Medium}; shading={g.ShadingStyle}; outline={g.OutlineStyle}; perspective={g.Perspective}; pixelArt={g.IsPixelArt}.");
            if (!string.IsNullOrWhiteSpace(g.LightingDirection))
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"Lighting: {g.LightingDirection}");
            }

            if (styleProfile.MeshStyleDna != null)
            {
                var dna = styleProfile.MeshStyleDna;
                sb.AppendLine(CultureInfo.InvariantCulture, $"3D Vanilla Style DNA: typicalTriangles={dna.TypicalTriangleCount} (range {dna.MinTriangleCount}-{dna.MaxTriangleCount}), shading={dna.ShadingMode}, bounds={dna.TypicalBoundsWidth:0.##}x{dna.TypicalBoundsHeight:0.##}x{dna.TypicalBoundsDepth:0.##}m, uvCoverage={dna.UvCoverageRatio:P0}.");
            }
        }

        if (!string.IsNullOrWhiteSpace(customStyleGuidance))
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"Custom Style Direction: {customStyleGuidance.Trim()}");
        }

        if (archetype != null && !string.IsNullOrWhiteSpace(archetype.InjectionRecipeNotes))
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"Archetype Note ({archetype.ArchetypeId}): {archetype.InjectionRecipeNotes}");
        }

        if (paletteHex.Count > 0)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"Color Palette Harmony: {string.Join(", ", paletteHex.Take(10))}");
        }

        if (spec.Kind == AssetKind.Mesh3D)
        {
            var mesh = spec.MeshSpec ?? new MeshTechnicalSpec();
            sb.AppendLine(CultureInfo.InvariantCulture, $"3D Deliverable Requirement: Export clean triangulated .obj or binary .glb mesh (UVs required={mesh.RequireUvs}, recalculateNormalsIfMissing={mesh.RecalculateNormalsIfMissing}).");
            if (!string.IsNullOrWhiteSpace(mesh.PreferredShaderHint) || !string.IsNullOrWhiteSpace(mesh.BaseColorHex))
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"Material Hint: shader={mesh.PreferredShaderHint ?? "Standard"}, baseColor={mesh.BaseColorHex ?? "#FFFFFF"}, metallic={mesh.Metallic:0.##}, smoothness={mesh.Smoothness:0.##}.");
            }
        }
        else if (spec.Kind == AssetKind.Material3D)
        {
            var mesh = spec.MeshSpec;
            sb.AppendLine("Material Texture Requirement: Render a full-bleed seamless/UV-ready albedo texture filling the entire frame without borders.");
            if (mesh != null)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"Material Properties: shader={mesh.PreferredShaderHint ?? "Standard"}, baseColor={mesh.BaseColorHex ?? "#FFFFFF"}, metallic={mesh.Metallic:0.##}, smoothness={mesh.Smoothness:0.##}.");
            }
        }
        else if (!string.IsNullOrEmpty(chromaKeyHex))
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"Backdrop Requirement: Render the isolated subject centered with ~{Math.Round((spec.Framing?.PaddingRatio ?? 0.08f) * 100)}% margin on a completely flat, solid {chromaKeyHex} background for clean chroma-key extraction.");
        }
        else if (spec.AlphaMode == AlphaPolicy.Opaque)
        {
            sb.AppendLine("Backdrop Requirement: Full-bleed opaque texture filling the entire frame.");
        }

        if (negatives.Count > 0)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"Avoid: {string.Join("; ", negatives)}");
        }

        return sb.ToString().TrimEnd();
    }
}

public sealed class IngestAssetCandidateUseCase(
    IAssetJobStore jobStore,
    IStyleProfileStore styleStore,
    IAssetPostProcessor postProcessor)
{
    public async Task<Result<AssetSynthesisJob, DomainError>> ExecuteAsync(
        string targetName,
        string jobId,
        CandiedStorageLayout storageLayout,
        IReadOnlyList<string> rawCandidatePaths,
        BackgroundRemovalStrategy? backgroundRemovalOverride = null,
        bool useBlenderTurnaroundRender = false,
        bool allowToolDownload = false,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(targetName) || string.IsNullOrWhiteSpace(jobId))
        {
            return Result.Fail<AssetSynthesisJob, DomainError>(new AssetSynthesisError("TargetName and JobId are required."));
        }

        if (rawCandidatePaths == null || rawCandidatePaths.Count == 0)
        {
            return Result.Fail<AssetSynthesisJob, DomainError>(new AssetSynthesisError("At least one raw candidate file path must be supplied."));
        }

        string jobDir = storageLayout.GetAssetJobDir(targetName, jobId);
        var loadRes = await jobStore.LoadAsync(jobDir, ct).ConfigureAwait(false);
        if (loadRes.IsFailure)
        {
            return Result.Fail<AssetSynthesisJob, DomainError>(loadRes.Error);
        }

        var job = loadRes.Value;
        if (job == null)
        {
            return Result.Fail<AssetSynthesisJob, DomainError>(new AssetSynthesisError($"Asset synthesis job '{jobId}' not found at '{jobDir}'."));
        }

        StyleProfile? styleProfile = null;
        if (!string.IsNullOrWhiteSpace(job.Brief.StyleId))
        {
            var styleRes = await styleStore.LoadAsync(storageLayout.GetStyleProfilePath(job.TargetName, job.Brief.StyleId), ct).ConfigureAwait(false);
            if (styleRes.IsSuccess)
            {
                styleProfile = styleRes.Value;
            }
        }

        var batchRes = await postProcessor.ProcessCandidatesAsync(
            new AssetPostProcessRequest(
                Job: job,
                RawCandidatePaths: rawCandidatePaths,
                StyleProfile: styleProfile,
                ModelCacheDirectory: storageLayout.GetModelCacheDir(),
                StrategyOverride: backgroundRemovalOverride,
                ToolCacheDirectory: storageLayout.GetToolCacheDir("blender"),
                AllowToolDownload: allowToolDownload,
                UseBlenderTurnaroundRender: useBlenderTurnaroundRender),
            ct).ConfigureAwait(false);

        if (batchRes.IsFailure)
        {
            return Result.Fail<AssetSynthesisJob, DomainError>(batchRes.Error);
        }

        var updated = job with
        {
            Status = AssetJobStatus.CandidatesProcessed,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
            Candidates = batchRes.Value.Candidates,
            ComparisonSheetPath = batchRes.Value.ComparisonSheetPath
        };

        var saveRes = await jobStore.SaveAsync(updated, jobDir, ct).ConfigureAwait(false);
        if (saveRes.IsFailure)
        {
            return Result.Fail<AssetSynthesisJob, DomainError>(saveRes.Error);
        }

        return Result.Ok<AssetSynthesisJob, DomainError>(updated);
    }
}

public sealed class RecordAssetReviewUseCase(
    IAssetJobStore jobStore,
    IStyleProfileStore styleStore)
{
    public async Task<Result<AssetSynthesisJob, DomainError>> ExecuteAsync(
        string targetName,
        string jobId,
        CandiedStorageLayout storageLayout,
        AssetJobStatus decision,
        string? approvedCandidateId = null,
        string? reviewNotes = null,
        bool addApprovedToStyleReferences = true,
        AssetApprovalSource approvalSource = AssetApprovalSource.None,
        CancellationToken ct = default)
    {
        if (decision is not (AssetJobStatus.Approved or AssetJobStatus.RegenerationRequested or AssetJobStatus.Rejected))
        {
            return Result.Fail<AssetSynthesisJob, DomainError>(new AssetSynthesisError(
                $"Invalid review decision '{decision}'. Expected Approved, RegenerationRequested, or Rejected."));
        }

        if (decision == AssetJobStatus.Approved && approvalSource == AssetApprovalSource.None)
        {
            return Result.Fail<AssetSynthesisJob, DomainError>(new AssetSynthesisError(
                "Asset approval requires explicit human confirmation via Candied Studio or explicit user approval in chat.",
                SuggestedAction: "Present comparison_sheet.png via 'review-asset-job' (Studio visual review card or chat prompt) and wait for the user's confirmation."));
        }

        string jobDir = storageLayout.GetAssetJobDir(targetName, jobId);
        var loadRes = await jobStore.LoadAsync(jobDir, ct).ConfigureAwait(false);
        if (loadRes.IsFailure)
        {
            return Result.Fail<AssetSynthesisJob, DomainError>(loadRes.Error);
        }

        var job = loadRes.Value;
        if (job == null)
        {
            return Result.Fail<AssetSynthesisJob, DomainError>(new AssetSynthesisError($"Asset synthesis job '{jobId}' not found."));
        }

        string? resolvedCandidateId = approvedCandidateId;
        AssetCandidateQcReport? chosenCandidate = null;

        if (decision == AssetJobStatus.Approved)
        {
            if (job.Candidates == null || job.Candidates.Count == 0)
            {
                return Result.Fail<AssetSynthesisJob, DomainError>(new AssetSynthesisError("Cannot approve a job that has no processed candidates."));
            }

            if (string.IsNullOrWhiteSpace(resolvedCandidateId))
            {
                chosenCandidate = job.Candidates.FirstOrDefault(c => c.PassedTechnicalGate) ?? job.Candidates[0];
                resolvedCandidateId = chosenCandidate.CandidateId;
            }
            else
            {
                chosenCandidate = job.Candidates.FirstOrDefault(c =>
                    string.Equals(c.CandidateId, resolvedCandidateId, StringComparison.OrdinalIgnoreCase));
                if (chosenCandidate == null)
                {
                    return Result.Fail<AssetSynthesisJob, DomainError>(new AssetSynthesisError(
                        $"Candidate '{resolvedCandidateId}' was not found in job '{jobId}'."));
                }
            }
        }

        var updated = job with
        {
            Status = decision,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
            ApprovedCandidateId = decision == AssetJobStatus.Approved ? resolvedCandidateId : null,
            ReviewNotes = string.IsNullOrWhiteSpace(reviewNotes) ? job.ReviewNotes : reviewNotes.Trim(),
            ApprovalSource = decision == AssetJobStatus.Approved ? approvalSource : AssetApprovalSource.None
        };

        var saveRes = await jobStore.SaveAsync(updated, jobDir, ct).ConfigureAwait(false);
        if (saveRes.IsFailure)
        {
            return Result.Fail<AssetSynthesisJob, DomainError>(saveRes.Error);
        }

        // Mod-wide internal consistency for Custom styles: feed approved preview/image back into style references
        if (decision == AssetJobStatus.Approved &&
            addApprovedToStyleReferences &&
            chosenCandidate != null &&
            !string.IsNullOrWhiteSpace(job.Brief.StyleId))
        {
            string refImageToAdd = chosenCandidate.PreviewImagePath ?? chosenCandidate.ProcessedImagePath;
            bool isSupportedImage =
                refImageToAdd.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                refImageToAdd.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                refImageToAdd.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ||
                refImageToAdd.EndsWith(".webp", StringComparison.OrdinalIgnoreCase);

            if (isSupportedImage)
            {
                string stylePath = storageLayout.GetStyleProfilePath(job.TargetName, job.Brief.StyleId);
                var styleRes = await styleStore.LoadAsync(stylePath, ct).ConfigureAwait(false);
                if (styleRes.IsSuccess && styleRes.Value != null && styleRes.Value.Mode == StyleMode.Custom)
                {
                    var existingRefs = styleRes.Value.ReferenceImagePaths.ToList();
                    if (!existingRefs.Contains(refImageToAdd, StringComparer.OrdinalIgnoreCase))
                    {
                        existingRefs.Add(refImageToAdd);
                        var updatedStyle = styleRes.Value with
                        {
                            ReferenceImagePaths = existingRefs,
                            UpdatedAtUtc = DateTimeOffset.UtcNow
                        };
                        await styleStore.SaveAsync(updatedStyle, stylePath, ct).ConfigureAwait(false);
                    }
                }
            }
        }

        return Result.Ok<AssetSynthesisJob, DomainError>(updated);
    }
}

public sealed class PromoteAssetUseCase(
    ITargetPlatformRegistry platformRegistry,
    IAssetJobStore jobStore)
{
    public async Task<Result<(AssetSynthesisJob Job, AssetBakeReport BakeReport), DomainError>> ExecuteAsync(
        string targetPath,
        string? runnerPath,
        CandiedStorageLayout storageLayout,
        string jobId,
        string modProjectOrDirectory,
        string? candidateId = null,
        AssetInjectionMode injectionMode = AssetInjectionMode.AddNew,
        string? replaceTargetAssetName = null,
        bool forceBypassQc = false,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(jobId) || string.IsNullOrWhiteSpace(modProjectOrDirectory))
        {
            return Result.Fail<(AssetSynthesisJob, AssetBakeReport), DomainError>(
                new AssetSynthesisError("JobId and ModProjectOrDirectory are required."));
        }

        var inspectRes = await platformRegistry.InspectTargetAsync(targetPath, runnerPath, storageLayout, ct).ConfigureAwait(false);
        if (inspectRes.IsFailure)
        {
            return Result.Fail<(AssetSynthesisJob, AssetBakeReport), DomainError>(inspectRes.Error);
        }

        var target = inspectRes.Value;
        var platform = platformRegistry.GetPlatformById(target.PlatformId) ?? platformRegistry.ResolvePlatform(targetPath, runnerPath);
        if (platform.AssetIntegration == null)
        {
            return Result.Fail<(AssetSynthesisJob, AssetBakeReport), DomainError>(
                new UnsupportedCapabilityError(platform.PlatformId, nameof(PlatformCapability.AssetIntegration)));
        }

        string jobDir = storageLayout.GetAssetJobDir(target.Name, jobId);
        var jobRes = await jobStore.LoadAsync(jobDir, ct).ConfigureAwait(false);
        if (jobRes.IsFailure)
        {
            return Result.Fail<(AssetSynthesisJob, AssetBakeReport), DomainError>(jobRes.Error);
        }

        var job = jobRes.Value;
        if (job == null)
        {
            return Result.Fail<(AssetSynthesisJob, AssetBakeReport), DomainError>(
                new AssetSynthesisError($"Asset synthesis job '{jobId}' not found."));
        }

        if (job.Status is AssetJobStatus.Rejected or AssetJobStatus.RegenerationRequested)
        {
            return Result.Fail<(AssetSynthesisJob, AssetBakeReport), DomainError>(new AssetSynthesisError(
                $"Job '{jobId}' is in status '{job.Status}' and cannot be promoted.",
                SuggestedAction: "Regenerate and ingest new candidates or review the job again before promoting."));
        }

        if (job.Status != AssetJobStatus.Approved || job.ApprovalSource == AssetApprovalSource.None)
        {
            return Result.Fail<(AssetSynthesisJob, AssetBakeReport), DomainError>(new AssetSynthesisError(
                $"Job '{jobId}' has not been approved by the user yet (status='{job.Status}', approvalSource='{job.ApprovalSource}').",
                SuggestedAction: "Call 'review-asset-job' (which opens Candied Studio's Asset Review card) and wait for explicit human approval before calling 'promote-asset'."));
        }

        if (job.Candidates == null || job.Candidates.Count == 0)
        {
            return Result.Fail<(AssetSynthesisJob, AssetBakeReport), DomainError>(
                new AssetSynthesisError($"Job '{jobId}' has no processed candidates to promote."));
        }

        string? selectedId = !string.IsNullOrWhiteSpace(candidateId) ? candidateId.Trim() : job.ApprovedCandidateId;
        var candidate = !string.IsNullOrWhiteSpace(selectedId)
            ? job.Candidates.FirstOrDefault(c => string.Equals(c.CandidateId, selectedId, StringComparison.OrdinalIgnoreCase))
            : (job.Candidates.FirstOrDefault(c => c.PassedTechnicalGate) ?? job.Candidates[0]);

        if (candidate == null)
        {
            return Result.Fail<(AssetSynthesisJob, AssetBakeReport), DomainError>(
                new AssetSynthesisError($"Candidate '{selectedId}' does not exist in job '{jobId}'."));
        }

        if (!candidate.PassedTechnicalGate && !forceBypassQc)
        {
            string failedChecks = string.Join("; ", candidate.Checks.Where(c => !c.Passed).Select(c => $"{c.CheckName}: {c.Message}"));
            return Result.Fail<(AssetSynthesisJob, AssetBakeReport), DomainError>(new AssetSynthesisError(
                $"Candidate '{candidate.CandidateId}' failed the technical QC gate: {failedChecks}",
                SuggestedAction: "Re-ingest with adjusted backgroundRemoval/spec, regenerate the asset, or pass forceBypassQc=true only if intentionally overriding."));
        }

        if (injectionMode == AssetInjectionMode.ReplaceExisting && string.IsNullOrWhiteSpace(replaceTargetAssetName))
        {
            return Result.Fail<(AssetSynthesisJob, AssetBakeReport), DomainError>(
                new AssetSynthesisError("ReplaceExisting injection mode requires 'replaceTargetAssetName'."));
        }

        var bakeRes = await platform.AssetIntegration.BakeAssetIntoModAsync(
            new AssetBakeRequest(
                Target: target,
                ModProjectOrDirectory: modProjectOrDirectory,
                AssetId: job.AssetId,
                ProcessedImagePath: candidate.ProcessedImagePath,
                TechnicalSpec: job.Brief.TechnicalSpec,
                InjectionMode: injectionMode,
                ReplaceTargetAssetName: replaceTargetAssetName,
                DerivedOutputPaths: candidate.DerivedOutputPaths),
            ct).ConfigureAwait(false);

        if (bakeRes.IsFailure)
        {
            return Result.Fail<(AssetSynthesisJob, AssetBakeReport), DomainError>(bakeRes.Error);
        }

        var updatedJob = job with
        {
            Status = AssetJobStatus.Promoted,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
            ApprovedCandidateId = candidate.CandidateId,
            PromotedModDirectory = bakeRes.Value.ModDirectory,
            PromotedOutputPaths = bakeRes.Value.WrittenFiles
        };

        var saveRes = await jobStore.SaveAsync(updatedJob, jobDir, ct).ConfigureAwait(false);
        if (saveRes.IsFailure)
        {
            return Result.Fail<(AssetSynthesisJob, AssetBakeReport), DomainError>(saveRes.Error);
        }

        return Result.Ok<(AssetSynthesisJob, AssetBakeReport), DomainError>((updatedJob, bakeRes.Value));
    }
}

public sealed record Generate3DAssetResult(
    AssetSynthesisJob Job,
    MeshGenerationResult GenerationResult,
    bool AutoIngested
);

public sealed class Generate3DAssetUseCase(
    IAssetJobStore jobStore,
    IStyleProfileStore styleStore,
    IEnumerable<I3DAssetGeneratorProvider> providers,
    IngestAssetCandidateUseCase ingestUseCase)
{
    public async Task<Result<Generate3DAssetResult, DomainError>> ExecuteAsync(
        string targetName,
        string jobId,
        CandiedStorageLayout storageLayout,
        string backend = "auto",
        string? baseTemplateMeshPath = null,
        string? blenderPythonScript = null,
        string? sourceConceptImagePath = null,
        string? albedoTexturePath = null,
        string? localEndpointOverride = null,
        bool autoSmartUv = true,
        bool matchVanillaShading = true,
        bool autoIngest = true,
        bool useBlenderTurnaroundRender = false,
        bool allowToolDownload = true,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(targetName) || string.IsNullOrWhiteSpace(jobId))
        {
            return Result.Fail<Generate3DAssetResult, DomainError>(
                new AssetSynthesisError("TargetName and JobId are required."));
        }

        string jobDir = storageLayout.GetAssetJobDir(targetName, jobId);
        var loadRes = await jobStore.LoadAsync(jobDir, ct).ConfigureAwait(false);
        if (loadRes.IsFailure)
        {
            return Result.Fail<Generate3DAssetResult, DomainError>(loadRes.Error);
        }

        var job = loadRes.Value;
        if (job == null)
        {
            return Result.Fail<Generate3DAssetResult, DomainError>(
                new AssetSynthesisError($"Asset synthesis job '{jobId}' not found at '{jobDir}'."));
        }

        if (job.Brief.TechnicalSpec.Kind != AssetKind.Mesh3D)
        {
            return Result.Fail<Generate3DAssetResult, DomainError>(new AssetSynthesisError(
                $"Job '{jobId}' has AssetKind '{job.Brief.TechnicalSpec.Kind}', expected 'Mesh3D'.",
                SuggestedAction: "Create a Mesh3D brief with 'prepare-asset-brief(kind: \"Mesh3D\", ...)' before calling 'generate-3d-asset'."));
        }

        StyleProfile? styleProfile = null;
        if (!string.IsNullOrWhiteSpace(job.Brief.StyleId))
        {
            var styleRes = await styleStore.LoadAsync(storageLayout.GetStyleProfilePath(job.TargetName, job.Brief.StyleId), ct).ConfigureAwait(false);
            if (styleRes.IsSuccess)
            {
                styleProfile = styleRes.Value;
            }
        }

        string toolCacheDir = storageLayout.GetToolCacheDir("blender");
        string normalizedBackend = string.IsNullOrWhiteSpace(backend) ? "auto" : backend.Trim().ToLowerInvariant();
        I3DAssetGeneratorProvider? selected = null;
        var providerList = providers.ToList();

        if (normalizedBackend == "auto")
        {
            if (!string.IsNullOrWhiteSpace(blenderPythonScript) || !string.IsNullOrWhiteSpace(baseTemplateMeshPath))
            {
                selected = providerList.FirstOrDefault(p => string.Equals(p.ProviderId, "blender", StringComparison.OrdinalIgnoreCase));
            }
            else if (!string.IsNullOrWhiteSpace(sourceConceptImagePath))
            {
                var localProvider = providerList.FirstOrDefault(p => string.Equals(p.ProviderId, "local_http", StringComparison.OrdinalIgnoreCase));
                if (localProvider != null && await localProvider.IsAvailableAsync(toolCacheDir, localEndpointOverride, ct).ConfigureAwait(false))
                {
                    selected = localProvider;
                }
            }

            if (selected == null)
            {
                return Result.Fail<Generate3DAssetResult, DomainError>(new AssetSynthesisError(
                    "Could not auto-select a 3D generation backend from the provided inputs.",
                    Detail: "Pass either 'blenderPythonScript'/'baseTemplateMeshPath' (for free local Blender authoring) OR configure a local image-to-3D server (CANDIED_LOCAL_3D_ENDPOINT / asset_providers.json) with 'sourceConceptImagePath'.",
                    SuggestedAction: "Provide 'blenderPythonScript' or 'baseTemplateMeshPath' with backend='blender', or configure 'localEndpoint' with backend='local_http'."));
            }
        }
        else
        {
            selected = providerList.FirstOrDefault(p => string.Equals(p.ProviderId, normalizedBackend, StringComparison.OrdinalIgnoreCase));
            if (selected == null)
            {
                return Result.Fail<Generate3DAssetResult, DomainError>(new AssetSynthesisError(
                    $"3D generation backend '{backend}' is not registered.",
                    SuggestedAction: "Use backend='blender' or backend='local_http'."));
            }
        }

        string? effectiveTemplateMesh = !string.IsNullOrWhiteSpace(baseTemplateMeshPath)
            ? baseTemplateMeshPath
            : (styleProfile?.MeshStyleDna?.SourceMeshPaths is { Count: > 0 } srcMeshes ? srcMeshes[0] : null);

        var genRequest = new MeshGenerationRequest(
            Job: job,
            Backend: selected.ProviderId,
            StyleProfile: styleProfile,
            ToolCacheDirectory: toolCacheDir,
            BaseTemplateMeshPath: string.Equals(selected.ProviderId, "blender", StringComparison.OrdinalIgnoreCase) ? effectiveTemplateMesh : baseTemplateMeshPath,
            BlenderPythonScript: blenderPythonScript,
            SourceConceptImagePath: sourceConceptImagePath,
            AlbedoTexturePath: albedoTexturePath ?? job.Brief.TechnicalSpec.MeshSpec?.AlbedoTexturePath,
            LocalEndpointOverride: localEndpointOverride,
            AutoSmartUv: autoSmartUv,
            MatchVanillaShading: matchVanillaShading,
            AllowToolDownload: allowToolDownload);

        var genRes = await selected.GenerateMeshAsync(genRequest, ct).ConfigureAwait(false);
        if (genRes.IsFailure)
        {
            return Result.Fail<Generate3DAssetResult, DomainError>(genRes.Error);
        }

        if (genRes.Value.GeneratedMeshPaths.Count == 0)
        {
            return Result.Fail<Generate3DAssetResult, DomainError>(
                new AssetSynthesisError($"3D backend '{selected.ProviderId}' completed but returned zero mesh files."));
        }

        var workingJob = job;
        string? effectiveAlbedo = genRes.Value.GeneratedAlbedoPath ?? albedoTexturePath;
        if (!string.IsNullOrWhiteSpace(effectiveAlbedo) &&
            string.IsNullOrWhiteSpace(workingJob.Brief.TechnicalSpec.MeshSpec?.AlbedoTexturePath))
        {
            var meshSpec = (workingJob.Brief.TechnicalSpec.MeshSpec ?? new MeshTechnicalSpec()) with
            {
                AlbedoTexturePath = effectiveAlbedo
            };
            workingJob = workingJob with
            {
                Brief = workingJob.Brief with
                {
                    TechnicalSpec = workingJob.Brief.TechnicalSpec with { MeshSpec = meshSpec }
                },
                UpdatedAtUtc = DateTimeOffset.UtcNow
            };

            await jobStore.SaveAsync(workingJob, jobDir, ct).ConfigureAwait(false);
        }

        if (!autoIngest)
        {
            return Result.Ok<Generate3DAssetResult, DomainError>(
                new Generate3DAssetResult(workingJob, genRes.Value, AutoIngested: false));
        }

        var ingestRes = await ingestUseCase.ExecuteAsync(
            targetName,
            jobId,
            storageLayout,
            genRes.Value.GeneratedMeshPaths,
            backgroundRemovalOverride: null,
            useBlenderTurnaroundRender: useBlenderTurnaroundRender,
            allowToolDownload: allowToolDownload,
            ct: ct).ConfigureAwait(false);

        if (ingestRes.IsFailure)
        {
            return Result.Fail<Generate3DAssetResult, DomainError>(ingestRes.Error);
        }

        return Result.Ok<Generate3DAssetResult, DomainError>(
            new Generate3DAssetResult(ingestRes.Value, genRes.Value, AutoIngested: true));
    }
}

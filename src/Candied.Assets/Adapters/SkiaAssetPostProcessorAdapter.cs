using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Candied.Assets.Internal;
using Candied.Assets.Internal.Mesh3D;
using Candied.Core.Errors;
using Candied.Core.Models;
using Candied.Core.Ports;
using Candied.Primitives;
using SkiaSharp;

namespace Candied.Assets.Adapters;

internal sealed class SkiaAssetPostProcessorAdapter(
    ISalientBackgroundRemover salientRemover,
    IMesh3DPostProcessor mesh3DPostProcessor) : IAssetPostProcessor
{
    public async Task<Result<AssetPostProcessBatchResult, AssetSynthesisError>> ProcessCandidatesAsync(
        AssetPostProcessRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var job = request.Job;
        var spec = job.Brief.TechnicalSpec;
        Directory.CreateDirectory(job.StagingDirectory);

        if (spec.Kind == AssetKind.Mesh3D)
        {
            return await Process3DMeshBatchAsync(request, job, ct).ConfigureAwait(false);
        }

        if (spec.Kind == AssetKind.Material3D)
        {
            spec = spec with
            {
                Framing = (spec.Framing ?? new AssetFramingSpec()) with { TrimAndCenter = false, PaddingRatio = 0f }
            };
        }

        var strategy = request.StrategyOverride ?? spec.BackgroundRemoval;
        var refPalette = ParsePalette(request.StyleProfile?.PaletteHexColors);

        var candidateReports = new List<AssetCandidateQcReport>(request.RawCandidatePaths.Count);
        var tiles = new List<ContactSheetCandidateTile>(request.RawCandidatePaths.Count);

        try
        {
            for (int i = 0; i < request.RawCandidatePaths.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                string rawPath = request.RawCandidatePaths[i];
                string candidateId = string.Create(CultureInfo.InvariantCulture, $"cand_{i}");

                if (string.IsNullOrWhiteSpace(rawPath) || !File.Exists(rawPath))
                {
                    return Result.Fail<AssetPostProcessBatchResult, AssetSynthesisError>(
                        new AssetSynthesisError($"Raw candidate image file does not exist: '{rawPath}'."));
                }

                string rawCopyPath = Path.Combine(job.StagingDirectory, $"raw_{i}{Path.GetExtension(rawPath)}");
                if (!string.Equals(Path.GetFullPath(rawPath), Path.GetFullPath(rawCopyPath), StringComparison.OrdinalIgnoreCase))
                {
                    File.Copy(rawPath, rawCopyPath, overwrite: true);
                }

                using SKBitmap working = SkiaImageHelpers.LoadRgbaBitmap(rawPath, spec.TargetWidth * 2, spec.TargetHeight * 2);

                bool usedOnnx = false;
                string? bgWarning = null;

                if (strategy != BackgroundRemovalStrategy.None && spec.AlphaMode != AlphaPolicy.Opaque && spec.AlphaMode != AlphaPolicy.PreserveSource)
                {
                    if (strategy == BackgroundRemovalStrategy.SalientOnnxOnly)
                    {
                        var onnxRes = await salientRemover.RemoveBackgroundAsync(working, spec.AlphaMode, request.ModelCacheDirectory, ct).ConfigureAwait(false);
                        usedOnnx = onnxRes.Succeeded;
                        bgWarning = onnxRes.WarningMessage;
                        if (onnxRes.Succeeded)
                        {
                            ChromaKeyBackgroundRemover.NormalizeAlphaAndDefringe(working, spec.AlphaMode, default, suppressSpill: false);
                        }
                        else
                        {
                            ChromaKeyBackgroundRemover.InspectAndRemoveBackdrop(working, spec.AlphaMode, job.Brief.RecommendedChromaKeyHex);
                        }
                    }
                    else
                    {
                        var chromaOutcome = ChromaKeyBackgroundRemover.InspectAndRemoveBackdrop(
                            working,
                            spec.AlphaMode,
                            job.Brief.RecommendedChromaKeyHex);

                        bool needsOnnxFallback =
                            strategy == BackgroundRemovalStrategy.Auto &&
                            !chromaOutcome.HasExistingMeaningfulAlpha &&
                            (!chromaOutcome.BorderWasUniform || chromaOutcome.ResidualOpaqueRatio >= 0.96);

                        if (needsOnnxFallback)
                        {
                            var onnxRes = await salientRemover.RemoveBackgroundAsync(working, spec.AlphaMode, request.ModelCacheDirectory, ct).ConfigureAwait(false);
                            usedOnnx = onnxRes.Succeeded;
                            bgWarning = onnxRes.WarningMessage;
                            if (onnxRes.Succeeded)
                            {
                                ChromaKeyBackgroundRemover.NormalizeAlphaAndDefringe(working, spec.AlphaMode, default, suppressSpill: false);
                            }
                        }
                    }
                }
                else if (spec.AlphaMode == AlphaPolicy.Opaque)
                {
                    ChromaKeyBackgroundRemover.InspectAndRemoveBackdrop(working, AlphaPolicy.Opaque, null);
                }

                using SKBitmap normalized = SpriteNormalizerAndCompositor.NormalizeSubject(working, spec, refPalette);
                string processedPath = Path.Combine(job.StagingDirectory, $"processed_{i}.png");
                SkiaImageHelpers.SavePng(normalized, processedPath);

                var derivedOutputs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                SpriteNormalizerAndCompositor.SaveDerivedOutputs(
                    normalized,
                    spec.DerivedOutputs,
                    job.StagingDirectory,
                    candidateId,
                    derivedOutputs);

                var qc = EvaluateQc(
                    candidateId,
                    rawCopyPath,
                    processedPath,
                    normalized,
                    spec,
                    job.Brief.Mode,
                    refPalette,
                    usedOnnx,
                    bgWarning,
                    derivedOutputs.Count > 0 ? derivedOutputs : null);

                candidateReports.Add(qc);
                bool hasWarnings = qc.Checks.Any(c => !c.Passed || string.Equals(c.Severity, "Warning", StringComparison.OrdinalIgnoreCase));
                tiles.Add(new ContactSheetCandidateTile(
                    Label: string.Create(CultureInfo.InvariantCulture, $"CAND {i} ({normalized.Width}X{normalized.Height})"),
                    Image: SkiaImageHelpers.CloneRgbaBitmap(normalized),
                    PassedTechnicalGate: qc.PassedTechnicalGate,
                    HasWarnings: hasWarnings));
            }

            string comparisonSheetPath = Path.Combine(job.StagingDirectory, "comparison_sheet.png");
            ComparisonContactSheetRenderer.Render(job.Brief.ReferenceImagePaths, tiles, comparisonSheetPath);

            string qcReportPath = Path.Combine(job.StagingDirectory, "qc_report.json");
            var qcPayload = new
            {
                jobId = job.JobId,
                assetId = job.AssetId,
                mode = job.Brief.Mode,
                comparisonSheetPath,
                candidates = candidateReports
            };
            await File.WriteAllTextAsync(qcReportPath, JsonSerializer.Serialize(qcPayload, AssetJsonConfig.Options), ct).ConfigureAwait(false);

            return Result.Ok<AssetPostProcessBatchResult, AssetSynthesisError>(
                new AssetPostProcessBatchResult(candidateReports, comparisonSheetPath, qcReportPath));
        }
        finally
        {
            foreach (var t in tiles)
            {
                t.Image.Dispose();
            }
        }
    }

    private async Task<Result<AssetPostProcessBatchResult, AssetSynthesisError>> Process3DMeshBatchAsync(
        AssetPostProcessRequest request,
        AssetSynthesisJob job,
        CancellationToken ct)
    {
        var meshRes = await mesh3DPostProcessor.ProcessCandidatesAsync(request, ct).ConfigureAwait(false);
        if (meshRes.IsFailure)
        {
            return Result.Fail<AssetPostProcessBatchResult, AssetSynthesisError>(meshRes.Error);
        }

        var candidateReports = meshRes.Value;
        var tiles = new List<ContactSheetCandidateTile>(candidateReports.Count);

        try
        {
            for (int i = 0; i < candidateReports.Count; i++)
            {
                var c = candidateReports[i];
                var previewBmp = !string.IsNullOrWhiteSpace(c.PreviewImagePath) && File.Exists(c.PreviewImagePath)
                    ? SkiaImageHelpers.LoadRgbaBitmap(c.PreviewImagePath, 256, 256)
                    : SkiaImageHelpers.CreateRgbaBitmap(256, 256);

                bool hasWarnings = c.Checks.Any(x => !x.Passed || string.Equals(x.Severity, "Warning", StringComparison.OrdinalIgnoreCase));
                int triCount = c.MeshMetrics?.TriangleCount ?? 0;
                tiles.Add(new ContactSheetCandidateTile(
                    Label: string.Create(CultureInfo.InvariantCulture, $"CAND {i} ({triCount}T)"),
                    Image: previewBmp,
                    PassedTechnicalGate: c.PassedTechnicalGate,
                    HasWarnings: hasWarnings));
            }

            string comparisonSheetPath = Path.Combine(job.StagingDirectory, "comparison_sheet.png");
            ComparisonContactSheetRenderer.Render(job.Brief.ReferenceImagePaths, tiles, comparisonSheetPath);

            string qcReportPath = Path.Combine(job.StagingDirectory, "qc_report.json");
            var qcPayload = new
            {
                jobId = job.JobId,
                assetId = job.AssetId,
                mode = job.Brief.Mode,
                comparisonSheetPath,
                candidates = candidateReports
            };
            await File.WriteAllTextAsync(qcReportPath, JsonSerializer.Serialize(qcPayload, AssetJsonConfig.Options), ct).ConfigureAwait(false);

            return Result.Ok<AssetPostProcessBatchResult, AssetSynthesisError>(
                new AssetPostProcessBatchResult(candidateReports, comparisonSheetPath, qcReportPath));
        }
        finally
        {
            foreach (var t in tiles)
            {
                t.Image.Dispose();
            }
        }
    }

    private static AssetCandidateQcReport EvaluateQc(
        string candidateId,
        string rawInputPath,
        string processedPath,
        SKBitmap normalized,
        AssetTechnicalSpec spec,
        StyleMode mode,
        List<RgbaPixel> refPalette,
        bool usedOnnxFallback,
        string? backgroundWarning,
        IReadOnlyDictionary<string, string>? derivedOutputs)
    {
        var checks = new List<AssetQcCheckItem>();
        int w = normalized.Width;
        int h = normalized.Height;
        int total = Math.Max(1, w * h);
        var span = normalized.GetPixelSpan();

        int opaque = 0;
        int semiTransparent = 0;
        int borderOpaque = 0;
        int borderTotal = 0;

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                byte a = SkiaImageHelpers.GetPixel(span, w, x, y).A;
                if (a >= 32) opaque++;
                if (a is > 8 and < 245) semiTransparent++;

                if (x == 0 || x == w - 1 || y == 0 || y == h - 1)
                {
                    borderTotal++;
                    if (a >= 128) borderOpaque++;
                }
            }
        }

        double opaqueRatio = Math.Round((double)opaque / total, 4);
        double dirtyFringeRatio = Math.Round((double)semiTransparent / total, 4);
        double borderOpaqueRatio = borderTotal > 0 ? (double)borderOpaque / borderTotal : 0.0;

        bool sizeOk = w == spec.TargetWidth && h == spec.TargetHeight;
        checks.Add(new AssetQcCheckItem(
            "Dimensions",
            "Error",
            sizeOk,
            sizeOk
                ? $"Exact dimensions {w}x{h}."
                : $"Expected {spec.TargetWidth}x{spec.TargetHeight}, got {w}x{h}."));

        bool notBlank = opaqueRatio >= 0.015;
        checks.Add(new AssetQcCheckItem(
            "NonEmptySubject",
            "Error",
            notBlank,
            notBlank ? $"Opaque coverage {opaqueRatio:P1}." : "Processed image is virtually empty (<1.5% opaque pixels)."));

        bool alphaClean = true;
        if (spec.AlphaMode is AlphaPolicy.BinaryCutout or AlphaPolicy.SmoothAlpha &&
            spec.Kind is not (AssetKind.Texture2D or AssetKind.TileableTexture) &&
            (spec.CompositeLayers == null || spec.CompositeLayers.Count == 0))
        {
            alphaClean = !(opaqueRatio > 0.985 && borderOpaqueRatio > 0.95);
            checks.Add(new AssetQcCheckItem(
                "BackgroundRemoval",
                "Error",
                alphaClean,
                alphaClean
                    ? $"Background cleanly isolated (border opaque {borderOpaqueRatio:P0}, coverage {opaqueRatio:P0})."
                    : "Background was not removed (image remains a >98.5% opaque rectangle)."));
        }

        if (!string.IsNullOrWhiteSpace(backgroundWarning))
        {
            checks.Add(new AssetQcCheckItem("OnnxFallback", "Warning", true, backgroundWarning));
        }

        double? deltaE = refPalette.Count > 0
            ? ColorAndPaletteAnalyzer.ComputeMeanPaletteDeltaE(normalized, refPalette)
            : null;

        if (deltaE.HasValue)
        {
            string severity = mode == StyleMode.Vanilla && deltaE.Value > 28.0 ? "Warning" : "Info";
            checks.Add(new AssetQcCheckItem(
                "PaletteHarmony",
                severity,
                true,
                string.Create(CultureInfo.InvariantCulture, $"Mean CIE-Lab Delta-E to reference palette: {deltaE.Value:F1}.")));
        }

        bool passedGate = checks.All(c => c.Passed || !string.Equals(c.Severity, "Error", StringComparison.OrdinalIgnoreCase));

        return new AssetCandidateQcReport(
            CandidateId: candidateId,
            RawInputPath: rawInputPath,
            ProcessedImagePath: processedPath,
            Width: w,
            Height: h,
            OpaqueRatio: opaqueRatio,
            DirtyFringeRatio: dirtyFringeRatio,
            MeanPaletteDeltaE: deltaE,
            UsedOnnxFallback: usedOnnxFallback,
            PassedTechnicalGate: passedGate,
            Checks: checks,
            DerivedOutputPaths: derivedOutputs);
    }

    private static List<RgbaPixel> ParsePalette(IReadOnlyList<string>? hexColors)
    {
        var list = new List<RgbaPixel>();
        if (hexColors == null)
        {
            return list;
        }

        foreach (var hex in hexColors)
        {
            if (ColorAndPaletteAnalyzer.TryParseHex(hex, out var c))
            {
                list.Add(c);
            }
        }

        return list;
    }
}

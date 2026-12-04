using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Candied.Assets.Internal;
using Candied.Assets.Internal.Mesh3D;
using Candied.Core.Errors;
using Candied.Core.Models;
using Candied.Core.Ports;
using Candied.Primitives;

namespace Candied.Assets.Adapters;

internal sealed class SkiaStyleAnalyzerAdapter : IStyleAnalyzer
{
    public Task<Result<StyleProfile, AssetSynthesisError>> AnalyzeReferencesAsync(
        AssetStyleAnalysisInput input,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        return Task.Run(() =>
        {
            var validPaths = input.ReferenceImagePaths
                .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (input.Mode == StyleMode.Vanilla && validPaths.Count == 0)
            {
                return Result.Fail<StyleProfile, AssetSynthesisError>(new AssetSynthesisError(
                    "None of the supplied vanilla reference image or mesh paths exist on disk.",
                    SuggestedAction: "Extract valid reference PNGs or .obj/.glb meshes via 'extract-assets' before calling 'analyze-asset-style'."));
            }

            var renderedRefImages = new List<string>();
            var paletteInputImages = new List<string>();
            var meshSamples = new List<MeshStyleSample>();

            for (int i = 0; i < validPaths.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                string path = validPaths[i];
                if (Mesh3DStyleAnalyzer.IsMeshFile(path))
                {
                    try
                    {
                        var doc = Mesh3DStyleAnalyzer.ParseMeshDocument(path);
                        if (doc.Positions.Count > 0 && doc.Triangles.Count > 0)
                        {
                            meshSamples.Add(Mesh3DStyleAnalyzer.AnalyzeMeshDocument(doc, path));
                            string? siblingAlbedo = Mesh3DStyleAnalyzer.TryFindSiblingAlbedoPath(path);

                            string previewOut = !string.IsNullOrWhiteSpace(input.RenderedPreviewOutputDirectory)
                                ? Path.Combine(input.RenderedPreviewOutputDirectory, $"{Path.GetFileNameWithoutExtension(path)}_turnaround_{i}.png")
                                : Path.Combine(Path.GetDirectoryName(path) ?? Directory.GetCurrentDirectory(), $"{Path.GetFileNameWithoutExtension(path)}_style_preview.png");

                            Directory.CreateDirectory(Path.GetDirectoryName(previewOut) ?? Directory.GetCurrentDirectory());
                            MeshTurnaroundRenderer.RenderFourAngleTurnaround(doc, new MeshTechnicalSpec(), siblingAlbedo, previewOut);
                            renderedRefImages.Add(previewOut);

                            if (!string.IsNullOrWhiteSpace(siblingAlbedo) && File.Exists(siblingAlbedo))
                            {
                                paletteInputImages.Add(siblingAlbedo);
                            }
                            else if (doc.EmbeddedAlbedoBytes is { Length: > 0 })
                            {
                                string embeddedPath = Path.Combine(Path.GetDirectoryName(previewOut) ?? Directory.GetCurrentDirectory(), $"{Path.GetFileNameWithoutExtension(path)}_albedo_{i}.png");
                                using var embBmp = SkiaImageHelpers.LoadRgbaBitmap(doc.EmbeddedAlbedoBytes);
                                SkiaImageHelpers.SavePng(embBmp, embeddedPath);
                                paletteInputImages.Add(embeddedPath);
                            }
                            else
                            {
                                paletteInputImages.Add(previewOut);
                            }
                        }
                    }
                    catch
                    {
                    }
                }
                else
                {
                    renderedRefImages.Add(path);
                    paletteInputImages.Add(path);
                }
            }

            var widths = new List<int>();
            var heights = new List<int>();
            var fillRatios = new List<double>();
            var allSampledColors = new List<RgbaPixel>();
            int pixelArtVotes = 0;
            int outlineVotes = 0;

            foreach (var imgPath in paletteInputImages.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    using var img = SkiaImageHelpers.LoadRgbaBitmap(imgPath);
                    var metrics = ColorAndPaletteAnalyzer.AnalyzeImage(img, maxPaletteColors: 8);
                    widths.Add(metrics.Width);
                    heights.Add(metrics.Height);
                    fillRatios.Add(metrics.OpaqueFillRatio);
                    if (metrics.IsPixelArt) pixelArtVotes++;
                    if (metrics.HasOutline) outlineVotes++;
                    allSampledColors.AddRange(metrics.PaletteColors);
                }
                catch
                {
                }
            }

            var consolidatedPalette = ColorAndPaletteAnalyzer.ExtractPaletteKMeans(allSampledColors, 12)
                .Select(ColorAndPaletteAnalyzer.ToHex)
                .ToList();

            MeshStyleDna? meshStyleDna = meshSamples.Count > 0 ? Mesh3DStyleAnalyzer.AggregateStyleDna(meshSamples) : null;
            bool is3DPrimary = meshStyleDna != null;

            int typicalW = is3DPrimary ? 512 : (widths.Count > 0 ? Median(widths) : 128);
            int typicalH = is3DPrimary ? 512 : (heights.Count > 0 ? Median(heights) : 128);
            double avgFill = fillRatios.Count > 0 ? Math.Round(fillRatios.Average(), 3) : 0.65;
            bool detectedPixelArt = !is3DPrimary && paletteInputImages.Count > 0 && pixelArtVotes * 2 >= paletteInputImages.Count;
            bool detectedOutline = !is3DPrimary && paletteInputImages.Count > 0 && outlineVotes * 2 >= paletteInputImages.Count;

            var overrides = input.GrammarOverrides;
            string defaultMedium = is3DPrimary
                ? "Stylized 3D game asset"
                : (detectedPixelArt ? "Crisp 2D pixel art" : "Clean 2D hand-painted / stylized game sprite");
            string defaultShading = is3DPrimary
                ? $"{meshStyleDna!.ShadingMode} 3D surface shading"
                : (detectedPixelArt ? "Clustered cel shading" : "Soft stylized cel shading");
            string defaultPerspective = is3DPrimary
                ? "3D orthographic 4-angle turnaround"
                : "Front-facing 2D game icon / orthographic sprite";

            var grammar = new VisualGrammar(
                Medium: !string.IsNullOrWhiteSpace(overrides?.Medium) ? overrides.Medium : defaultMedium,
                ShadingStyle: !string.IsNullOrWhiteSpace(overrides?.ShadingStyle) ? overrides.ShadingStyle : defaultShading,
                OutlineStyle: !string.IsNullOrWhiteSpace(overrides?.OutlineStyle)
                    ? overrides.OutlineStyle
                    : (detectedOutline ? "Consistent dark silhouette outline" : "Clean edge without heavy black outline"),
                Perspective: !string.IsNullOrWhiteSpace(overrides?.Perspective) ? overrides.Perspective : defaultPerspective,
                IsPixelArt: overrides?.IsPixelArt ?? detectedPixelArt,
                PixelScale: overrides?.PixelScale ?? 1,
                LightingDirection: overrides?.LightingDirection ?? "Top-left key light",
                NegativeConstraints: overrides?.NegativeConstraints);

            var profile = new StyleProfile(
                StyleId: input.StyleId,
                DisplayName: input.DisplayName,
                Mode: input.Mode,
                TargetName: input.TargetName,
                ReferenceImagePaths: renderedRefImages.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                Grammar: grammar,
                PaletteHexColors: consolidatedPalette,
                AverageOpaqueFillRatio: avgFill,
                TypicalWidth: typicalW,
                TypicalHeight: typicalH,
                HasOutlineDetected: detectedOutline,
                UpdatedAtUtc: DateTimeOffset.UtcNow,
                EngineMetadata: input.EngineMetadata,
                Notes: input.Notes,
                MeshStyleDna: meshStyleDna);

            return Result.Ok<StyleProfile, AssetSynthesisError>(profile);
        }, ct);
    }

    private static int Median(List<int> values)
    {
        values.Sort();
        return values[values.Count / 2];
    }
}

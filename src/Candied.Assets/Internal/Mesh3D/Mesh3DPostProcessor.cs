using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Candied.Core.Errors;
using Candied.Core.Models;
using Candied.Primitives;

namespace Candied.Assets.Internal.Mesh3D;

internal interface IMesh3DPostProcessor
{
    Task<Result<IReadOnlyList<AssetCandidateQcReport>, AssetSynthesisError>> ProcessCandidatesAsync(
        AssetPostProcessRequest request,
        CancellationToken ct = default);
}

internal sealed class Mesh3DPostProcessor(IBlenderCliRunner blenderRunner) : IMesh3DPostProcessor
{
    public async Task<Result<IReadOnlyList<AssetCandidateQcReport>, AssetSynthesisError>> ProcessCandidatesAsync(
        AssetPostProcessRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var job = request.Job;
        var spec = job.Brief.TechnicalSpec;
        var meshSpec = spec.MeshSpec ?? new MeshTechnicalSpec();

        Directory.CreateDirectory(job.StagingDirectory);
        var reports = new List<AssetCandidateQcReport>(request.RawCandidatePaths.Count);

        for (int i = 0; i < request.RawCandidatePaths.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            string rawPath = request.RawCandidatePaths[i];
            string candidateId = string.Create(CultureInfo.InvariantCulture, $"cand_{i}");

            if (string.IsNullOrWhiteSpace(rawPath) || !File.Exists(rawPath))
            {
                return Result.Fail<IReadOnlyList<AssetCandidateQcReport>, AssetSynthesisError>(
                    new AssetSynthesisError($"Raw 3D candidate file does not exist: '{rawPath}'."));
            }

            string ext = Path.GetExtension(rawPath).ToLowerInvariant();
            string rawCopyPath = Path.Combine(job.StagingDirectory, $"raw_{i}{ext}");
            if (!string.Equals(Path.GetFullPath(rawPath), Path.GetFullPath(rawCopyPath), StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(rawPath, rawCopyPath, overwrite: true);
            }

            bool requiresBlenderOnly = ext is ".fbx" or ".gltf";
            bool hasNativeParser = ext is ".obj" or ".glb";
            if (!requiresBlenderOnly && !hasNativeParser)
            {
                return Result.Fail<IReadOnlyList<AssetCandidateQcReport>, AssetSynthesisError>(
                    new AssetSynthesisError($"Unsupported 3D candidate format '{ext}'. Supported formats: .obj, .glb, or .fbx/.gltf (via portable Blender CLI)."));
            }

            string? blenderExe = requiresBlenderOnly && request.AllowToolDownload
                ? await blenderRunner.EnsureBlenderExecutableAsync(request.ToolCacheDirectory, allowDownload: true, ct).ConfigureAwait(false)
                : blenderRunner.DetectBlenderExecutable(request.ToolCacheDirectory);
            if (requiresBlenderOnly && string.IsNullOrWhiteSpace(blenderExe))
            {
                return Result.Fail<IReadOnlyList<AssetCandidateQcReport>, AssetSynthesisError>(new AssetSynthesisError(
                    $"3D format '{ext}' requires Blender CLI for conversion.",
                    SuggestedAction: "Place a portable Blender archive under '.candied/cache/tools/blender/' (or set CANDIED_BLENDER_PATH), call with allowToolDownload=true, or provide a .obj/.glb mesh instead."));
            }

            Mesh3DDocument? meshDoc = null;
            bool usedBlender = false;
            string? blenderInfoMessage = null;

            bool shouldInvokeBlender = requiresBlenderOnly ||
                (meshSpec.UseBlenderCliIfAvailable && !string.IsNullOrWhiteSpace(blenderExe));

            if (shouldInvokeBlender)
            {
                string blenderOutObj = Path.Combine(job.StagingDirectory, $"blender_{i}.obj");
                var blenderRes = await blenderRunner.NormalizeAndConvertToObjAsync(
                    rawCopyPath,
                    blenderOutObj,
                    meshSpec,
                    request.ToolCacheDirectory,
                    ct).ConfigureAwait(false);

                if (blenderRes.Succeeded && File.Exists(blenderOutObj))
                {
                    string objText = await File.ReadAllTextAsync(blenderOutObj, ct).ConfigureAwait(false);
                    meshDoc = WavefrontObjCodec.Parse(objText, job.AssetId);
                    usedBlender = true;
                    blenderInfoMessage = blenderRes.Message;
                }
                else if (requiresBlenderOnly)
                {
                    return Result.Fail<IReadOnlyList<AssetCandidateQcReport>, AssetSynthesisError>(new AssetSynthesisError(
                        $"Blender CLI failed converting '{ext}': {blenderRes.Message}"));
                }
                else
                {
                    blenderInfoMessage = $"Blender CLI fallback to pure-C# codec: {blenderRes.Message}";
                }
            }

            byte[]? fallbackEmbeddedAlbedo = null;
            if (ext == ".glb" && meshDoc != null)
            {
                // Preserve embedded baseColor texture from GLB even if Blender normalized the geometry
                try
                {
                    byte[] glbRaw = await File.ReadAllBytesAsync(rawCopyPath, ct).ConfigureAwait(false);
                    fallbackEmbeddedAlbedo = GlbMeshCodec.Parse(glbRaw, job.AssetId).EmbeddedAlbedoBytes;
                }
                catch
                {
                }
            }

            if (meshDoc == null)
            {
                try
                {
                    if (ext == ".obj")
                    {
                        string objText = await File.ReadAllTextAsync(rawCopyPath, ct).ConfigureAwait(false);
                        meshDoc = WavefrontObjCodec.Parse(objText, job.AssetId);
                    }
                    else
                    {
                        byte[] glbBytes = await File.ReadAllBytesAsync(rawCopyPath, ct).ConfigureAwait(false);
                        meshDoc = GlbMeshCodec.Parse(glbBytes, job.AssetId);
                    }
                }
                catch (Exception ex)
                {
                    return Result.Fail<IReadOnlyList<AssetCandidateQcReport>, AssetSynthesisError>(
                        new AssetSynthesisError($"Failed to parse 3D mesh '{rawPath}': {ex.Message}"));
                }
            }
            else if (fallbackEmbeddedAlbedo != null && meshDoc.EmbeddedAlbedoBytes == null)
            {
                meshDoc.EmbeddedAlbedoBytes = fallbackEmbeddedAlbedo;
            }

            var metrics = Mesh3DNormalizer.Normalize(
                meshDoc,
                meshSpec,
                ext.TrimStart('.').ToUpperInvariant(),
                usedBlender);

            string processedObjPath = Path.Combine(job.StagingDirectory, $"processed_{i}.obj");
            string canonicalObj = WavefrontObjCodec.Write(meshDoc);
            await File.WriteAllTextAsync(processedObjPath, canonicalObj, ct).ConfigureAwait(false);

            var derivedOutputs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string? resolvedAlbedoForPreview = null;

            if (!string.IsNullOrWhiteSpace(meshSpec.AlbedoTexturePath) && File.Exists(meshSpec.AlbedoTexturePath))
            {
                string destAlbedo = Path.Combine(job.StagingDirectory, $"{candidateId}_albedo.png");
                using var bmp = SkiaImageHelpers.LoadRgbaBitmap(meshSpec.AlbedoTexturePath, 512, 512);
                SkiaImageHelpers.SavePng(bmp, destAlbedo);
                derivedOutputs["albedo"] = destAlbedo;
                resolvedAlbedoForPreview = destAlbedo;
            }
            else if (meshDoc.EmbeddedAlbedoBytes is { Length: > 0 })
            {
                try
                {
                    string destAlbedo = Path.Combine(job.StagingDirectory, $"{candidateId}_albedo.png");
                    using var bmp = SkiaImageHelpers.LoadRgbaBitmap(meshDoc.EmbeddedAlbedoBytes);
                    SkiaImageHelpers.SavePng(bmp, destAlbedo);
                    derivedOutputs["albedo"] = destAlbedo;
                    resolvedAlbedoForPreview = destAlbedo;
                }
                catch
                {
                }
            }

            if (!string.IsNullOrWhiteSpace(meshSpec.NormalMapPath) && File.Exists(meshSpec.NormalMapPath))
            {
                string destNormal = Path.Combine(job.StagingDirectory, $"{candidateId}_normal_map.png");
                using var bmp = SkiaImageHelpers.LoadRgbaBitmap(meshSpec.NormalMapPath, 512, 512);
                SkiaImageHelpers.SavePng(bmp, destNormal);
                derivedOutputs["normal_map"] = destNormal;
            }

            if (!string.IsNullOrWhiteSpace(meshSpec.RoughnessOrMaskMapPath) && File.Exists(meshSpec.RoughnessOrMaskMapPath))
            {
                string destRough = Path.Combine(job.StagingDirectory, $"{candidateId}_roughness_map.png");
                using var bmp = SkiaImageHelpers.LoadRgbaBitmap(meshSpec.RoughnessOrMaskMapPath, 512, 512);
                SkiaImageHelpers.SavePng(bmp, destRough);
                derivedOutputs["roughness_map"] = destRough;
            }

            string turnaroundPath = Path.Combine(job.StagingDirectory, $"{candidateId}_turnaround.png");
            bool renderedByBlender = false;
            if (request.UseBlenderTurnaroundRender && !string.IsNullOrWhiteSpace(blenderExe))
            {
                string viewsDir = Path.Combine(job.StagingDirectory, $"{candidateId}_wb_views");
                string wbScript = BlenderAuthoringScriptRenderer.RenderWorkbenchTurnaroundScript(
                    processedObjPath,
                    resolvedAlbedoForPreview,
                    viewsDir);
                var wbRes = await blenderRunner.RunPythonScriptAsync(
                    wbScript,
                    job.StagingDirectory,
                    request.ToolCacheDirectory,
                    allowDownload: false,
                    timeoutSeconds: 60,
                    ct: ct).ConfigureAwait(false);

                if (wbRes.Succeeded && MeshTurnaroundRenderer.RenderCompositeFromViews(viewsDir, turnaroundPath))
                {
                    renderedByBlender = true;
                    blenderInfoMessage = string.IsNullOrWhiteSpace(blenderInfoMessage)
                        ? "Rendered 4-angle turnaround via Blender Workbench."
                        : $"{blenderInfoMessage} | Turnaround via Blender Workbench.";
                }
            }

            if (!renderedByBlender)
            {
                MeshTurnaroundRenderer.RenderFourAngleTurnaround(
                    meshDoc,
                    meshSpec,
                    resolvedAlbedoForPreview,
                    turnaroundPath);
            }

            metrics = metrics with { TurnaroundPreviewPath = turnaroundPath };
            var qcReport = BuildMeshQcReport(
                candidateId,
                rawCopyPath,
                processedObjPath,
                turnaroundPath,
                meshSpec,
                metrics,
                blenderInfoMessage,
                derivedOutputs.Count > 0 ? derivedOutputs : null);

            reports.Add(qcReport);
        }

        return Result.Ok<IReadOnlyList<AssetCandidateQcReport>, AssetSynthesisError>(reports);
    }

    private static AssetCandidateQcReport BuildMeshQcReport(
        string candidateId,
        string rawCopyPath,
        string processedObjPath,
        string turnaroundPath,
        MeshTechnicalSpec meshSpec,
        MeshMetricsSnapshot metrics,
        string? blenderInfoMessage,
        IReadOnlyDictionary<string, string>? derivedOutputs)
    {
        var checks = new List<AssetQcCheckItem>();

        bool nonEmpty = metrics.VertexCount >= 3 && metrics.TriangleCount >= 1;
        checks.Add(new AssetQcCheckItem(
            "NonEmptyMesh",
            "Error",
            nonEmpty,
            nonEmpty
                ? $"Geometry loaded cleanly: {metrics.VertexCount} vertices, {metrics.TriangleCount} triangles."
                : "3D mesh contains no valid vertices or triangles."));

        bool validBounds = metrics.BoundsWidth > 0f || metrics.BoundsHeight > 0f || metrics.BoundsDepth > 0f;
        checks.Add(new AssetQcCheckItem(
            "ValidBounds",
            "Error",
            validBounds,
            validBounds
                ? string.Create(CultureInfo.InvariantCulture, $"Bounds {metrics.BoundsWidth:0.##}m x {metrics.BoundsHeight:0.##}m x {metrics.BoundsDepth:0.##}m.")
                : "Degenerate zero-size bounding box."));

        bool withinTriBudget = meshSpec.MaxTriangles <= 0 || metrics.TriangleCount <= meshSpec.MaxTriangles;
        checks.Add(new AssetQcCheckItem(
            "TriangleBudget",
            "Error",
            withinTriBudget,
            withinTriBudget
                ? $"Triangle count {metrics.TriangleCount} within budget ({meshSpec.MaxTriangles})."
                : $"Triangle count {metrics.TriangleCount} exceeds MaxTriangles budget ({meshSpec.MaxTriangles})."));

        if (meshSpec.RequireUvs)
        {
            checks.Add(new AssetQcCheckItem(
                "UvCoordinates",
                "Error",
                metrics.HasUvs,
                metrics.HasUvs
                    ? "UV coordinates present on all triangles."
                    : "Mesh is missing UV coordinates (TEXCOORD_0 / vt) required by MeshSpec."));
        }

        if (!metrics.HasNormals)
        {
            checks.Add(new AssetQcCheckItem(
                "Normals",
                "Warning",
                true,
                "Mesh has incomplete vertex normals."));
        }

        if (!string.IsNullOrWhiteSpace(blenderInfoMessage))
        {
            checks.Add(new AssetQcCheckItem("BlenderCli", "Info", true, blenderInfoMessage));
        }

        bool passedGate = checks.All(c => c.Passed || !string.Equals(c.Severity, "Error", StringComparison.OrdinalIgnoreCase));

        return new AssetCandidateQcReport(
            CandidateId: candidateId,
            RawInputPath: rawCopyPath,
            ProcessedImagePath: processedObjPath,
            Width: 512,
            Height: 512,
            OpaqueRatio: 1.0,
            DirtyFringeRatio: 0.0,
            MeanPaletteDeltaE: null,
            UsedOnnxFallback: false,
            PassedTechnicalGate: passedGate,
            Checks: checks,
            DerivedOutputPaths: derivedOutputs,
            MeshMetrics: metrics,
            PreviewImagePath: turnaroundPath);
    }
}

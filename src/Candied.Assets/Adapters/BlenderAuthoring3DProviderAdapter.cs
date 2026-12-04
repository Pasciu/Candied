using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Candied.Assets.Internal.Mesh3D;
using Candied.Core.Errors;
using Candied.Core.Models;
using Candied.Core.Ports;
using Candied.Primitives;

namespace Candied.Assets.Adapters;

internal sealed class BlenderAuthoring3DProviderAdapter(IBlenderCliRunner blenderRunner) : I3DAssetGeneratorProvider
{
    public string ProviderId => "blender";
    public string DisplayName => "Blender Headless Authoring & Kitbashing Harness";

    public Task<bool> IsAvailableAsync(
        string toolCacheDirectory,
        string? endpointOverride = null,
        CancellationToken ct = default) =>
        Task.FromResult(!string.IsNullOrWhiteSpace(blenderRunner.DetectBlenderExecutable(toolCacheDirectory)));

    public async Task<Result<MeshGenerationResult, AssetSynthesisError>> GenerateMeshAsync(
        MeshGenerationRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        bool hasScript = !string.IsNullOrWhiteSpace(request.BlenderPythonScript);
        bool hasTemplate = !string.IsNullOrWhiteSpace(request.BaseTemplateMeshPath);
        if (!hasScript && !hasTemplate)
        {
            return Result.Fail<MeshGenerationResult, AssetSynthesisError>(new AssetSynthesisError(
                "Blender authoring requires either 'blenderPythonScript' or 'baseTemplateMeshPath'.",
                SuggestedAction: "Provide a procedural bpy/bmesh script or an extracted vanilla .obj/.glb mesh path in 'baseTemplateMeshPath'."));
        }

        if (hasTemplate && !File.Exists(request.BaseTemplateMeshPath!))
        {
            return Result.Fail<MeshGenerationResult, AssetSynthesisError>(new AssetSynthesisError(
                $"Base template mesh file does not exist: '{request.BaseTemplateMeshPath}'."));
        }

        var (isSafe, safetyReason) = BlenderScriptSafetyValidator.Validate(request.BlenderPythonScript);
        if (!isSafe)
        {
            return Result.Fail<MeshGenerationResult, AssetSynthesisError>(
                new AssetSynthesisError(safetyReason ?? "Blender script failed static safety validation."));
        }

        string stagingDir = request.Job.StagingDirectory;
        Directory.CreateDirectory(stagingDir);
        string outputObjPath = Path.Combine(stagingDir, "generated_blender_0.obj");
        if (File.Exists(outputObjPath))
        {
            File.Delete(outputObjPath);
        }

        string script = BlenderAuthoringScriptRenderer.RenderAuthoringHarnessScript(request, outputObjPath);
        var runRes = await blenderRunner.RunPythonScriptAsync(
            scriptContent: script,
            workingDirectory: stagingDir,
            toolCacheDirectory: request.ToolCacheDirectory,
            allowDownload: request.AllowToolDownload,
            timeoutSeconds: 120,
            ct: ct).ConfigureAwait(false);

        if (!runRes.Succeeded)
        {
            return Result.Fail<MeshGenerationResult, AssetSynthesisError>(new AssetSynthesisError(
                runRes.Message,
                SuggestedAction: "Ensure Blender is installed or reachable (or unpack portable Blender in .candied/cache/tools/blender/ or set CANDIED_BLENDER_PATH)."));
        }

        if (!File.Exists(outputObjPath))
        {
            return Result.Fail<MeshGenerationResult, AssetSynthesisError>(new AssetSynthesisError(
                "Blender authoring script finished without producing an output mesh.",
                Detail: "Verify the script creates or modifies at least one MESH object in bpy.context.scene."));
        }

        string? resolvedAlbedo = !string.IsNullOrWhiteSpace(request.AlbedoTexturePath) && File.Exists(request.AlbedoTexturePath)
            ? request.AlbedoTexturePath
            : null;

        return Result.Ok<MeshGenerationResult, AssetSynthesisError>(new MeshGenerationResult(
            ProviderId: ProviderId,
            GeneratedMeshPaths: [outputObjPath],
            GeneratedAlbedoPath: resolvedAlbedo,
            Message: runRes.Message));
    }
}

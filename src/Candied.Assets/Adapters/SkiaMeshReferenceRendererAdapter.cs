using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Candied.Assets.Internal.Mesh3D;
using Candied.Core.Errors;
using Candied.Core.Models;
using Candied.Core.Ports;
using Candied.Primitives;

namespace Candied.Assets.Adapters;

internal sealed class SkiaMeshReferenceRendererAdapter : IMeshReferenceRenderer
{
    public Task<Result<string, AssetSynthesisError>> RenderMeshReferenceAsync(
        string meshFilePath,
        string outputPngPath,
        string? albedoTexturePath = null,
        string? baseColorHex = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(meshFilePath) || !File.Exists(meshFilePath))
        {
            return Task.FromResult(Result.Fail<string, AssetSynthesisError>(
                new AssetSynthesisError($"Mesh file does not exist: '{meshFilePath}'.")));
        }

        if (!Mesh3DStyleAnalyzer.IsMeshFile(meshFilePath))
        {
            return Task.FromResult(Result.Fail<string, AssetSynthesisError>(
                new AssetSynthesisError($"Mesh reference preview supports .obj and .glb files (got '{Path.GetExtension(meshFilePath)}').")));
        }

        return Task.Run(() =>
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                var doc = Mesh3DStyleAnalyzer.ParseMeshDocument(meshFilePath);
                if (doc.Positions.Count == 0 || doc.Triangles.Count == 0)
                {
                    return Result.Fail<string, AssetSynthesisError>(
                        new AssetSynthesisError($"Mesh '{meshFilePath}' contains no valid triangles to preview."));
                }

                string? resolvedAlbedo = !string.IsNullOrWhiteSpace(albedoTexturePath) && File.Exists(albedoTexturePath)
                    ? albedoTexturePath
                    : Mesh3DStyleAnalyzer.TryFindSiblingAlbedoPath(meshFilePath);

                var spec = new MeshTechnicalSpec(BaseColorHex: baseColorHex);
                MeshTurnaroundRenderer.RenderFourAngleTurnaround(doc, spec, resolvedAlbedo, outputPngPath);
                return Result.Ok<string, AssetSynthesisError>(outputPngPath);
            }
            catch (Exception ex)
            {
                return Result.Fail<string, AssetSynthesisError>(
                    new AssetSynthesisError($"Failed to render 3D turnaround reference preview: {ex.Message}"));
            }
        }, ct);
    }
}

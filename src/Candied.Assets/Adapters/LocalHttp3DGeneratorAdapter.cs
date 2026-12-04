using System;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Candied.Assets.Internal.Mesh3D;
using Candied.Core.Errors;
using Candied.Core.Models;
using Candied.Core.Ports;
using Candied.Primitives;

namespace Candied.Assets.Adapters;

internal sealed class LocalHttp3DGeneratorAdapter : I3DAssetGeneratorProvider
{
    private readonly HttpClient? _injectedHttpClient;

    public LocalHttp3DGeneratorAdapter()
    {
    }

    internal LocalHttp3DGeneratorAdapter(HttpClient httpClient)
    {
        _injectedHttpClient = httpClient;
    }

    public string ProviderId => "local_http";
    public string DisplayName => "Local HTTP Image-to-3D Generator (Hunyuan3D / ComfyUI / TripoSR)";

    public Task<bool> IsAvailableAsync(
        string toolCacheDirectory,
        string? endpointOverride = null,
        CancellationToken ct = default)
    {
        var cfg = Local3DProviderConfig.Resolve(endpointOverride);
        bool valid = Local3DProviderConfig.TryValidateEndpointUri(cfg.EndpointUrl, out _, out _);
        return Task.FromResult(valid);
    }

    public async Task<Result<MeshGenerationResult, AssetSynthesisError>> GenerateMeshAsync(
        MeshGenerationRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var cfg = Local3DProviderConfig.Resolve(request.LocalEndpointOverride);
        if (!Local3DProviderConfig.TryValidateEndpointUri(cfg.EndpointUrl, out var endpointUri, out var validationError))
        {
            return Result.Fail<MeshGenerationResult, AssetSynthesisError>(new AssetSynthesisError(
                validationError ?? "Local HTTP 3D endpoint is not configured.",
                SuggestedAction: $"Start your local image-to-3D service (e.g. Hunyuan3D / ComfyUI) and configure CANDIED_LOCAL_3D_ENDPOINT or {Local3DProviderConfig.GetDefaultConfigFilePath()}."));
        }

        if (string.IsNullOrWhiteSpace(request.SourceConceptImagePath) || !File.Exists(request.SourceConceptImagePath))
        {
            return Result.Fail<MeshGenerationResult, AssetSynthesisError>(new AssetSynthesisError(
                "Local HTTP image-to-3D generation requires an existing 'sourceConceptImagePath' (2D Vanilla/Custom concept PNG).",
                SuggestedAction: "Generate or select a 2D concept image first, then pass its file path as 'sourceConceptImagePath'."));
        }

        Directory.CreateDirectory(request.Job.StagingDirectory);

        using var ownedClient = _injectedHttpClient == null
            ? new HttpClient { Timeout = TimeSpan.FromSeconds(cfg.TimeoutSeconds) }
            : null;
        var client = _injectedHttpClient ?? ownedClient!;

        try
        {
            using var form = new MultipartFormDataContent();
            byte[] imageBytes = await File.ReadAllBytesAsync(request.SourceConceptImagePath, ct).ConfigureAwait(false);
            var imgContent = new ByteArrayContent(imageBytes);
            imgContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            form.Add(imgContent, "image", Path.GetFileName(request.SourceConceptImagePath));

            form.Add(new StringContent(request.Job.Brief.SubjectPrompt), "prompt");
            form.Add(new StringContent(request.Job.AssetId), "asset_id");
            form.Add(new StringContent((request.Job.Brief.TechnicalSpec.MeshSpec?.MaxTriangles ?? 25000).ToString(CultureInfo.InvariantCulture)), "max_triangles");
            form.Add(new StringContent("glb"), "format");

            using var msg = new HttpRequestMessage(HttpMethod.Post, endpointUri)
            {
                Content = form
            };
            if (!string.IsNullOrWhiteSpace(cfg.AuthHeader))
            {
                msg.Headers.TryAddWithoutValidation("Authorization", cfg.AuthHeader);
            }

            using var resp = await client.SendAsync(msg, ct).ConfigureAwait(false);
            byte[] payload = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);

            if (!resp.IsSuccessStatusCode)
            {
                string errText = Encoding.UTF8.GetString(payload);
                return Result.Fail<MeshGenerationResult, AssetSynthesisError>(new AssetSynthesisError(
                    $"Local 3D HTTP endpoint returned HTTP {(int)resp.StatusCode}: {errText}".Trim()));
            }

            return await SaveParsedResponseAsync(payload, resp.Content.Headers.ContentType?.MediaType, request, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return Result.Fail<MeshGenerationResult, AssetSynthesisError>(new AssetSynthesisError(
                $"Failed reaching local 3D HTTP endpoint '{endpointUri}': {ex.Message}",
                SuggestedAction: "Verify your local Hunyuan3D/ComfyUI server is running on localhost."));
        }
    }

    private async Task<Result<MeshGenerationResult, AssetSynthesisError>> SaveParsedResponseAsync(
        byte[] payload,
        string? mediaType,
        MeshGenerationRequest request,
        CancellationToken ct)
    {
        if (payload.Length >= 4 &&
            payload[0] == (byte)'g' &&
            payload[1] == (byte)'l' &&
            payload[2] == (byte)'T' &&
            payload[3] == (byte)'F')
        {
            string outGlb = Path.Combine(request.Job.StagingDirectory, "generated_local_0.glb");
            await File.WriteAllBytesAsync(outGlb, payload, ct).ConfigureAwait(false);
            return Result.Ok<MeshGenerationResult, AssetSynthesisError>(new MeshGenerationResult(
                ProviderId,
                [outGlb],
                request.AlbedoTexturePath,
                "Generated binary .glb mesh from local HTTP image-to-3D service."));
        }

        string text = Encoding.UTF8.GetString(payload);
        if ((mediaType != null && mediaType.Contains("json", StringComparison.OrdinalIgnoreCase)) ||
            text.TrimStart().StartsWith('{'))
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                var root = doc.RootElement;
                string? albedoPath = request.AlbedoTexturePath;

                if (root.TryGetProperty("albedoBase64", out var albProp) && albProp.ValueKind == JsonValueKind.String)
                {
                    string b64 = albProp.GetString() ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(b64))
                    {
                        albedoPath = Path.Combine(request.Job.StagingDirectory, "generated_local_0_albedo.png");
                        await File.WriteAllBytesAsync(albedoPath, Convert.FromBase64String(b64), ct).ConfigureAwait(false);
                    }
                }

                if (root.TryGetProperty("glbBase64", out var glbProp) && glbProp.ValueKind == JsonValueKind.String)
                {
                    string b64 = glbProp.GetString() ?? string.Empty;
                    string outGlb = Path.Combine(request.Job.StagingDirectory, "generated_local_0.glb");
                    await File.WriteAllBytesAsync(outGlb, Convert.FromBase64String(b64), ct).ConfigureAwait(false);
                    return Result.Ok<MeshGenerationResult, AssetSynthesisError>(new MeshGenerationResult(
                        ProviderId,
                        [outGlb],
                        albedoPath,
                        "Generated binary .glb mesh from local HTTP JSON payload."));
                }

                if (root.TryGetProperty("objBase64", out var objB64Prop) && objB64Prop.ValueKind == JsonValueKind.String)
                {
                    string outObj = Path.Combine(request.Job.StagingDirectory, "generated_local_0.obj");
                    await File.WriteAllBytesAsync(outObj, Convert.FromBase64String(objB64Prop.GetString() ?? string.Empty), ct).ConfigureAwait(false);
                    return Result.Ok<MeshGenerationResult, AssetSynthesisError>(new MeshGenerationResult(
                        ProviderId,
                        [outObj],
                        albedoPath,
                        "Generated .obj mesh from local HTTP JSON payload."));
                }

                if (root.TryGetProperty("objText", out var objTxtProp) && objTxtProp.ValueKind == JsonValueKind.String)
                {
                    string outObj = Path.Combine(request.Job.StagingDirectory, "generated_local_0.obj");
                    await File.WriteAllTextAsync(outObj, objTxtProp.GetString() ?? string.Empty, Encoding.UTF8, ct).ConfigureAwait(false);
                    return Result.Ok<MeshGenerationResult, AssetSynthesisError>(new MeshGenerationResult(
                        ProviderId,
                        [outObj],
                        albedoPath,
                        "Generated .obj mesh from local HTTP JSON payload."));
                }
            }
            catch (Exception ex)
            {
                return Result.Fail<MeshGenerationResult, AssetSynthesisError>(
                    new AssetSynthesisError($"Invalid JSON payload returned by local HTTP 3D service: {ex.Message}"));
            }
        }

        if (text.Contains("\nv ", StringComparison.Ordinal) || text.StartsWith("v ", StringComparison.Ordinal))
        {
            string outObj = Path.Combine(request.Job.StagingDirectory, "generated_local_0.obj");
            await File.WriteAllTextAsync(outObj, text, Encoding.UTF8, ct).ConfigureAwait(false);
            return Result.Ok<MeshGenerationResult, AssetSynthesisError>(new MeshGenerationResult(
                ProviderId,
                [outObj],
                request.AlbedoTexturePath,
                "Generated .obj mesh from local HTTP response."));
        }

        return Result.Fail<MeshGenerationResult, AssetSynthesisError>(new AssetSynthesisError(
            "Local HTTP 3D service returned an unrecognized payload (expected binary GLB, OBJ text, or JSON with glbBase64/objBase64/objText)."));
    }
}

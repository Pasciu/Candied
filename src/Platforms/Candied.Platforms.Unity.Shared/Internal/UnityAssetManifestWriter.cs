using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Candied.Core.Errors;
using Candied.Platforms.Unity.Shared.Contracts;
using Candied.Primitives;

namespace Candied.Platforms.Unity.Shared.Internal;

internal sealed class UnityAssetManifestWriter : IUnityAssetManifestWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public async Task<Result<string, AssetSynthesisError>> UpsertEntryAsync(
        string manifestPath,
        UnityAssetManifestEntry entry,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(manifestPath))
        {
            return Result.Fail<string, AssetSynthesisError>(new AssetSynthesisError("Manifest path cannot be empty."));
        }

        try
        {
            var loadRes = await LoadManifestAsync(manifestPath, ct).ConfigureAwait(false);
            var existingEntries = loadRes.IsSuccess ? loadRes.Value.Entries : Array.Empty<UnityAssetManifestEntry>();

            var updatedEntries = existingEntries
                .Where(e => !string.Equals(e.Id, entry.Id, StringComparison.OrdinalIgnoreCase))
                .Append(entry)
                .OrderBy(e => e.Id, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var manifest = new UnityAssetManifest(SchemaVersion: 2, Entries: updatedEntries);
            string? dir = Path.GetDirectoryName(manifestPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonSerializer.Serialize(manifest, JsonOptions);
            await File.WriteAllTextAsync(manifestPath, json, Encoding.UTF8, ct).ConfigureAwait(false);
            return Result.Ok<string, AssetSynthesisError>(manifestPath);
        }
        catch (Exception ex)
        {
            return Result.Fail<string, AssetSynthesisError>(
                new AssetSynthesisError($"Failed to write Unity asset manifest '{manifestPath}': {ex.Message}"));
        }
    }

    public async Task<Result<UnityAssetManifest, AssetSynthesisError>> LoadManifestAsync(
        string manifestPath,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(manifestPath) || !File.Exists(manifestPath))
        {
            return Result.Ok<UnityAssetManifest, AssetSynthesisError>(
                new UnityAssetManifest(SchemaVersion: 1, Entries: Array.Empty<UnityAssetManifestEntry>()));
        }

        try
        {
            string json = await File.ReadAllTextAsync(manifestPath, ct).ConfigureAwait(false);
            var manifest = JsonSerializer.Deserialize<UnityAssetManifest>(json, JsonOptions);
            return Result.Ok<UnityAssetManifest, AssetSynthesisError>(
                manifest ?? new UnityAssetManifest(SchemaVersion: 1, Entries: Array.Empty<UnityAssetManifestEntry>()));
        }
        catch (Exception ex)
        {
            return Result.Fail<UnityAssetManifest, AssetSynthesisError>(
                new AssetSynthesisError($"Failed to read Unity asset manifest '{manifestPath}': {ex.Message}"));
        }
    }
}

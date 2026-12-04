using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Candied.Core.Errors;
using Candied.Core.Models;
using Candied.Core.Ports;
using Candied.Primitives;

namespace Candied.Assets.Adapters;

internal static class AssetJsonConfig
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };
}

internal sealed class JsonStyleProfileStoreAdapter : IStyleProfileStore
{
    public async Task<Result<Unit, AssetSynthesisError>> SaveAsync(
        StyleProfile profile,
        string filePath,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return Result.Fail<Unit, AssetSynthesisError>(new AssetSynthesisError("Style profile file path cannot be empty."));
        }

        try
        {
            string? dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonSerializer.Serialize(profile, AssetJsonConfig.Options);
            await File.WriteAllTextAsync(filePath, json, ct).ConfigureAwait(false);
            return Result.Ok<Unit, AssetSynthesisError>(default);
        }
        catch (Exception ex)
        {
            return Result.Fail<Unit, AssetSynthesisError>(new AssetSynthesisError($"Failed to save style profile: {ex.Message}"));
        }
    }

    public async Task<Result<StyleProfile?, AssetSynthesisError>> LoadAsync(
        string filePath,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return Result.Ok<StyleProfile?, AssetSynthesisError>(null);
        }

        try
        {
            string json = await File.ReadAllTextAsync(filePath, ct).ConfigureAwait(false);
            var profile = JsonSerializer.Deserialize<StyleProfile>(json, AssetJsonConfig.Options);
            return Result.Ok<StyleProfile?, AssetSynthesisError>(profile);
        }
        catch (Exception ex)
        {
            return Result.Fail<StyleProfile?, AssetSynthesisError>(new AssetSynthesisError($"Failed to load style profile '{filePath}': {ex.Message}"));
        }
    }

    public async Task<Result<IReadOnlyList<StyleProfile>, AssetSynthesisError>> ListAsync(
        string stylesDirectory,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(stylesDirectory) || !Directory.Exists(stylesDirectory))
        {
            return Result.Ok<IReadOnlyList<StyleProfile>, AssetSynthesisError>(Array.Empty<StyleProfile>());
        }

        try
        {
            var list = new List<StyleProfile>();
            foreach (var file in Directory.GetFiles(stylesDirectory, "*.json", SearchOption.TopDirectoryOnly).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                string json = await File.ReadAllTextAsync(file, ct).ConfigureAwait(false);
                var profile = JsonSerializer.Deserialize<StyleProfile>(json, AssetJsonConfig.Options);
                if (profile != null)
                {
                    list.Add(profile);
                }
            }

            return Result.Ok<IReadOnlyList<StyleProfile>, AssetSynthesisError>(list);
        }
        catch (Exception ex)
        {
            return Result.Fail<IReadOnlyList<StyleProfile>, AssetSynthesisError>(new AssetSynthesisError($"Failed to list style profiles: {ex.Message}"));
        }
    }
}

internal sealed class JsonGameAssetProfileStoreAdapter : IGameAssetProfileStore
{
    public async Task<Result<Unit, AssetSynthesisError>> SaveAsync(
        GameAssetProfile profile,
        string filePath,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return Result.Fail<Unit, AssetSynthesisError>(new AssetSynthesisError("Asset profile file path cannot be empty."));
        }

        try
        {
            string? dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonSerializer.Serialize(profile, AssetJsonConfig.Options);
            await File.WriteAllTextAsync(filePath, json, ct).ConfigureAwait(false);
            return Result.Ok<Unit, AssetSynthesisError>(default);
        }
        catch (Exception ex)
        {
            return Result.Fail<Unit, AssetSynthesisError>(new AssetSynthesisError($"Failed to save asset profile: {ex.Message}"));
        }
    }

    public async Task<Result<GameAssetProfile?, AssetSynthesisError>> LoadAsync(
        string filePath,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return Result.Ok<GameAssetProfile?, AssetSynthesisError>(null);
        }

        try
        {
            string json = await File.ReadAllTextAsync(filePath, ct).ConfigureAwait(false);
            var profile = JsonSerializer.Deserialize<GameAssetProfile>(json, AssetJsonConfig.Options);
            return Result.Ok<GameAssetProfile?, AssetSynthesisError>(profile);
        }
        catch (Exception ex)
        {
            return Result.Fail<GameAssetProfile?, AssetSynthesisError>(new AssetSynthesisError($"Failed to load asset profile '{filePath}': {ex.Message}"));
        }
    }
}

internal sealed class JsonAssetJobStoreAdapter : IAssetJobStore
{
    private const string JobFileName = "job.json";

    public async Task<Result<Unit, AssetSynthesisError>> SaveAsync(
        AssetSynthesisJob job,
        string jobDirectory,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (string.IsNullOrWhiteSpace(jobDirectory))
        {
            return Result.Fail<Unit, AssetSynthesisError>(new AssetSynthesisError("Job directory cannot be empty."));
        }

        try
        {
            Directory.CreateDirectory(jobDirectory);
            string filePath = Path.Combine(jobDirectory, JobFileName);
            string json = JsonSerializer.Serialize(job, AssetJsonConfig.Options);
            await File.WriteAllTextAsync(filePath, json, ct).ConfigureAwait(false);
            return Result.Ok<Unit, AssetSynthesisError>(default);
        }
        catch (Exception ex)
        {
            return Result.Fail<Unit, AssetSynthesisError>(new AssetSynthesisError($"Failed to save asset job: {ex.Message}"));
        }
    }

    public async Task<Result<AssetSynthesisJob?, AssetSynthesisError>> LoadAsync(
        string jobDirectory,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(jobDirectory))
        {
            return Result.Ok<AssetSynthesisJob?, AssetSynthesisError>(null);
        }

        string filePath = Path.Combine(jobDirectory, JobFileName);
        if (!File.Exists(filePath))
        {
            return Result.Ok<AssetSynthesisJob?, AssetSynthesisError>(null);
        }

        try
        {
            string json = await File.ReadAllTextAsync(filePath, ct).ConfigureAwait(false);
            var job = JsonSerializer.Deserialize<AssetSynthesisJob>(json, AssetJsonConfig.Options);
            return Result.Ok<AssetSynthesisJob?, AssetSynthesisError>(job);
        }
        catch (Exception ex)
        {
            return Result.Fail<AssetSynthesisJob?, AssetSynthesisError>(new AssetSynthesisError($"Failed to load asset job '{filePath}': {ex.Message}"));
        }
    }

    public async Task<Result<IReadOnlyList<AssetSynthesisJob>, AssetSynthesisError>> ListAsync(
        string generatedRootDirectory,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(generatedRootDirectory) || !Directory.Exists(generatedRootDirectory))
        {
            return Result.Ok<IReadOnlyList<AssetSynthesisJob>, AssetSynthesisError>(Array.Empty<AssetSynthesisJob>());
        }

        try
        {
            var jobs = new List<AssetSynthesisJob>();
            foreach (var dir in Directory.GetDirectories(generatedRootDirectory))
            {
                string jobPath = Path.Combine(dir, JobFileName);
                if (!File.Exists(jobPath))
                {
                    continue;
                }

                string json = await File.ReadAllTextAsync(jobPath, ct).ConfigureAwait(false);
                var job = JsonSerializer.Deserialize<AssetSynthesisJob>(json, AssetJsonConfig.Options);
                if (job != null)
                {
                    jobs.Add(job);
                }
            }

            return Result.Ok<IReadOnlyList<AssetSynthesisJob>, AssetSynthesisError>(
                jobs.OrderByDescending(j => j.UpdatedAtUtc).ToList());
        }
        catch (Exception ex)
        {
            return Result.Fail<IReadOnlyList<AssetSynthesisJob>, AssetSynthesisError>(new AssetSynthesisError($"Failed to list asset jobs: {ex.Message}"));
        }
    }
}

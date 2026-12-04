using System;
using System.IO;
using System.Text.Json;

namespace Candied.Assets.Internal.Mesh3D;

internal sealed record ResolvedLocal3DProviderConfig(
    string? EndpointUrl,
    string? AuthHeader,
    int TimeoutSeconds
);

internal static class Local3DProviderConfig
{
    public static ResolvedLocal3DProviderConfig Resolve(string? endpointOverride = null)
    {
        string? fileEndpoint = null;
        string? fileAuth = null;
        int fileTimeout = 180;

        string configPath = GetDefaultConfigFilePath();
        if (File.Exists(configPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(configPath));
                var root = doc.RootElement;
                if (root.TryGetProperty("local3DEndpoint", out var ep) && ep.ValueKind == JsonValueKind.String)
                {
                    fileEndpoint = ep.GetString();
                }

                if (root.TryGetProperty("local3DAuthHeader", out var auth) && auth.ValueKind == JsonValueKind.String)
                {
                    fileAuth = auth.GetString();
                }

                if (root.TryGetProperty("local3DTimeoutSeconds", out var to) && to.TryGetInt32(out int sec) && sec > 0)
                {
                    fileTimeout = Math.Clamp(sec, 5, 1800);
                }
            }
            catch
            {
            }
        }

        string? envEndpoint = Environment.GetEnvironmentVariable("CANDIED_LOCAL_3D_ENDPOINT");
        string? envAuth = Environment.GetEnvironmentVariable("CANDIED_LOCAL_3D_AUTH");

        string? finalEndpoint = !string.IsNullOrWhiteSpace(endpointOverride)
            ? endpointOverride.Trim()
            : (!string.IsNullOrWhiteSpace(envEndpoint) ? envEndpoint.Trim() : fileEndpoint?.Trim());

        string? finalAuth = !string.IsNullOrWhiteSpace(envAuth) ? envAuth.Trim() : fileAuth?.Trim();

        return new ResolvedLocal3DProviderConfig(
            string.IsNullOrWhiteSpace(finalEndpoint) ? null : finalEndpoint,
            string.IsNullOrWhiteSpace(finalAuth) ? null : finalAuth,
            fileTimeout);
    }

    public static bool TryValidateEndpointUri(string? endpointUrl, out Uri? uri, out string? error)
    {
        uri = null;
        error = null;

        if (string.IsNullOrWhiteSpace(endpointUrl))
        {
            error = "No local 3D HTTP endpoint is configured.";
            return false;
        }

        if (!Uri.TryCreate(endpointUrl.Trim(), UriKind.Absolute, out var parsed) ||
            (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
        {
            error = $"Invalid local 3D HTTP endpoint URL: '{endpointUrl}'.";
            return false;
        }

        bool allowRemote = string.Equals(Environment.GetEnvironmentVariable("CANDIED_ALLOW_REMOTE_3D_ENDPOINT"), "1", StringComparison.Ordinal);
        bool isLoopback = parsed.IsLoopback ||
                          string.Equals(parsed.Host, "localhost", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(parsed.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(parsed.Host, "::1", StringComparison.OrdinalIgnoreCase);

        if (!isLoopback && !allowRemote)
        {
            error = $"Remote 3D endpoint '{parsed.Host}' is blocked by default (local-only mode). Run on localhost/127.0.0.1 or set CANDIED_ALLOW_REMOTE_3D_ENDPOINT=1.";
            return false;
        }

        uri = parsed;
        return true;
    }

    public static string GetDefaultConfigFilePath()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, "Candied", "asset_providers.json");
    }
}

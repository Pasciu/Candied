using System;
using System.Collections.Generic;
using System.Globalization;
using Candied.Core.Models;

namespace Candied.Core.Analysis;

/// <summary>
/// Pure deterministic chroma-key selector choosing a flat backdrop color maximally distant
/// from a style's extracted palette so flood-fill removal leaves the subject intact.
/// </summary>
public static class ChromaKeySelector
{
    private static readonly (string Hex, int R, int G, int B)[] CandidateBackdrops =
    [
        ("#FF00FF", 255, 0, 255),
        ("#00FF00", 0, 255, 0),
        ("#00FFFF", 0, 255, 255),
        ("#FFFF00", 255, 255, 0),
        ("#FF6600", 255, 102, 0)
    ];

    public static string? SelectBestChromaKeyHex(
        AlphaPolicy alphaMode,
        IReadOnlyList<string>? paletteHexColors)
    {
        if (alphaMode is AlphaPolicy.Opaque or AlphaPolicy.PreserveSource)
        {
            return null;
        }

        if (paletteHexColors == null || paletteHexColors.Count == 0)
        {
            return CandidateBackdrops[0].Hex;
        }

        var parsedPalette = new List<(int R, int G, int B)>(paletteHexColors.Count);
        foreach (var hex in paletteHexColors)
        {
            if (TryParseHexRgb(hex, out int r, out int g, out int b))
            {
                parsedPalette.Add((r, g, b));
            }
        }

        if (parsedPalette.Count == 0)
        {
            return CandidateBackdrops[0].Hex;
        }

        string bestHex = CandidateBackdrops[0].Hex;
        double bestMinDistanceSq = -1.0;

        foreach (var candidate in CandidateBackdrops)
        {
            double minDistSq = double.MaxValue;
            foreach (var p in parsedPalette)
            {
                double dr = candidate.R - p.R;
                double dg = candidate.G - p.G;
                double db = candidate.B - p.B;
                double distSq = (dr * dr) + (dg * dg) + (db * db);
                if (distSq < minDistSq)
                {
                    minDistSq = distSq;
                }
            }

            if (minDistSq > bestMinDistanceSq)
            {
                bestMinDistanceSq = minDistSq;
                bestHex = candidate.Hex;
            }
        }

        return bestHex;
    }

    public static bool TryParseHexRgb(string? hex, out int r, out int g, out int b)
    {
        r = g = b = 0;
        if (string.IsNullOrWhiteSpace(hex))
        {
            return false;
        }

        string clean = hex.Trim().TrimStart('#');
        if (clean.Length != 6 && clean.Length != 8)
        {
            return false;
        }

        return int.TryParse(clean.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out r) &&
               int.TryParse(clean.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out g) &&
               int.TryParse(clean.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b);
    }
}

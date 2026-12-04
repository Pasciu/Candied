using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Candied.Core.Models;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace Candied.Assets.Internal;

internal sealed record SalientRemovalResult(
    bool Succeeded,
    string? WarningMessage = null
);

internal interface ISalientBackgroundRemover
{
    Task<SalientRemovalResult> RemoveBackgroundAsync(
        SKBitmap image,
        AlphaPolicy alphaMode,
        string modelCacheDirectory,
        CancellationToken ct = default);
}

internal sealed class OnnxSalientBackgroundRemover : ISalientBackgroundRemover
{
    public const string DefaultModelFileName = "silueta.onnx";
    public const string DefaultModelUrl = "https://github.com/danielgatis/rembg/releases/download/v0.0.0/silueta.onnx";
    private const int ModelInputSize = 320;

    private static readonly float[] ImageNetMean = [0.485f, 0.456f, 0.406f];
    private static readonly float[] ImageNetStd = [0.229f, 0.224f, 0.225f];
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(45) };
    private static readonly SemaphoreSlim DownloadGate = new(1, 1);

    public async Task<SalientRemovalResult> RemoveBackgroundAsync(
        SKBitmap image,
        AlphaPolicy alphaMode,
        string modelCacheDirectory,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(image);

        string modelPath = ResolveModelPath(modelCacheDirectory);
        if (!File.Exists(modelPath))
        {
            string? dlError = await TryEnsureModelDownloadedAsync(modelPath, ct).ConfigureAwait(false);
            if (dlError != null)
            {
                return new SalientRemovalResult(false, dlError);
            }
        }

        try
        {
            var inputTensor = BuildInputTensor(image);
            using var session = new InferenceSession(modelPath);
            string inputName = session.InputMetadata.Keys.First();
            var inputs = new List<NamedOnnxValue>
            {
                NamedOnnxValue.CreateFromTensor(inputName, inputTensor)
            };

            using var results = session.Run(inputs);
            var outputTensor = results[0].AsTensor<float>();
            float[] mask320 = NormalizeMaskToUnitRange(outputTensor);
            ApplyMaskToImage(image, mask320, ModelInputSize, ModelInputSize, alphaMode);
            return new SalientRemovalResult(true);
        }
        catch (Exception ex)
        {
            return new SalientRemovalResult(false, $"ONNX salient background inference failed: {ex.Message}");
        }
    }

    internal static DenseTensor<float> BuildInputTensor(SKBitmap source)
    {
        using var resized = SkiaImageHelpers.ResizeRgba(
            source,
            ModelInputSize,
            ModelInputSize,
            new SKSamplingOptions(SKCubicResampler.Mitchell));

        var span = resized.GetPixelSpan();
        var tensor = new DenseTensor<float>([1, 3, ModelInputSize, ModelInputSize]);

        for (int y = 0; y < ModelInputSize; y++)
        {
            for (int x = 0; x < ModelInputSize; x++)
            {
                var p = SkiaImageHelpers.GetPixel(span, ModelInputSize, x, y);
                tensor[0, 0, y, x] = ((p.R / 255f) - ImageNetMean[0]) / ImageNetStd[0];
                tensor[0, 1, y, x] = ((p.G / 255f) - ImageNetMean[1]) / ImageNetStd[1];
                tensor[0, 2, y, x] = ((p.B / 255f) - ImageNetMean[2]) / ImageNetStd[2];
            }
        }

        return tensor;
    }

    internal static float[] NormalizeMaskToUnitRange(Tensor<float> outputTensor)
    {
        int count = ModelInputSize * ModelInputSize;
        var flat = new float[count];
        float min = float.MaxValue;
        float max = float.MinValue;

        int i = 0;
        foreach (float v in outputTensor)
        {
            if (i >= count)
            {
                break;
            }

            flat[i++] = v;
            if (v < min) min = v;
            if (v > max) max = v;
        }

        float span = max - min;
        if (span <= 1e-6f)
        {
            return flat;
        }

        for (int idx = 0; idx < i; idx++)
        {
            flat[idx] = Math.Clamp((flat[idx] - min) / span, 0f, 1f);
        }

        return flat;
    }

    internal static void ApplyMaskToImage(
        SKBitmap target,
        float[] mask,
        int maskW,
        int maskH,
        AlphaPolicy alphaMode)
    {
        using var maskBmp = SkiaImageHelpers.CreateRgbaBitmap(maskW, maskH);
        var mSpan = maskBmp.GetPixelSpan();
        for (int y = 0; y < maskH; y++)
        {
            for (int x = 0; x < maskW; x++)
            {
                byte mv = (byte)Math.Clamp((int)MathF.Round(mask[(y * maskW) + x] * 255f), 0, 255);
                SkiaImageHelpers.SetPixel(mSpan, maskW, x, y, new RgbaPixel(mv, mv, mv, 255));
            }
        }

        using var scaledMask = maskBmp.Width == target.Width && maskBmp.Height == target.Height
            ? SkiaImageHelpers.CloneRgbaBitmap(maskBmp)
            : SkiaImageHelpers.ResizeRgba(maskBmp, target.Width, target.Height, new SKSamplingOptions(SKFilterMode.Linear));

        var sSpan = scaledMask.GetPixelSpan();
        var tSpan = target.GetPixelSpan();

        for (int y = 0; y < target.Height; y++)
        {
            for (int x = 0; x < target.Width; x++)
            {
                float m = SkiaImageHelpers.GetPixel(sSpan, target.Width, x, y).R / 255f;
                var p = SkiaImageHelpers.GetPixel(tSpan, target.Width, x, y);

                byte newA;
                if (alphaMode == AlphaPolicy.BinaryCutout)
                {
                    newA = m >= 0.50f ? (byte)255 : (byte)0;
                }
                else
                {
                    if (m <= 0.05f)
                    {
                        newA = 0;
                    }
                    else if (m >= 0.95f)
                    {
                        newA = 255;
                    }
                    else
                    {
                        newA = (byte)Math.Clamp((int)MathF.Round(((m - 0.05f) / 0.90f) * 255f), 0, 255);
                    }
                }

                SkiaImageHelpers.SetPixel(
                    tSpan,
                    target.Width,
                    x,
                    y,
                    newA == 0 ? new RgbaPixel(0, 0, 0, 0) : p with { A = newA });
            }
        }
    }

    internal static string ResolveModelPath(string modelCacheDirectory)
    {
        string? envPath = Environment.GetEnvironmentVariable("CANDIED_ONNX_BG_MODEL_PATH");
        if (!string.IsNullOrWhiteSpace(envPath))
        {
            return envPath.Trim();
        }

        return Path.Combine(modelCacheDirectory, DefaultModelFileName);
    }

    private static async Task<string?> TryEnsureModelDownloadedAsync(string modelPath, CancellationToken ct)
    {
        string? envDisable = Environment.GetEnvironmentVariable("CANDIED_DISABLE_MODEL_DOWNLOAD");
        if (string.Equals(envDisable, "1", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(envDisable, "true", StringComparison.OrdinalIgnoreCase))
        {
            return $"ONNX background model not found at '{modelPath}' and automatic download is disabled.";
        }

        await DownloadGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (File.Exists(modelPath))
            {
                return null;
            }

            string? dir = Path.GetDirectoryName(modelPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string url = Environment.GetEnvironmentVariable("CANDIED_ONNX_BG_MODEL_URL") ?? DefaultModelUrl;
            using var resp = await SharedHttp.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return $"Failed to download ONNX background model from '{url}' (HTTP {(int)resp.StatusCode}).";
            }

            string tempPath = modelPath + ".tmp";
            await using (var netStream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await netStream.CopyToAsync(fs, ct).ConfigureAwait(false);
            }

            File.Move(tempPath, modelPath, overwrite: true);
            return null;
        }
        catch (Exception ex)
        {
            return $"ONNX background model unavailable (offline or download failed): {ex.Message}";
        }
        finally
        {
            DownloadGate.Release();
        }
    }
}

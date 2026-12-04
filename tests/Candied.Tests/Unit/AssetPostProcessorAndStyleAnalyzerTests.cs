using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Candied.Assets.Adapters;
using Candied.Assets.Internal;
using Candied.Assets.Internal.Mesh3D;
using Candied.Core.Analysis;
using Candied.Core.Models;
using SkiaSharp;
using Xunit;

namespace Candied.Tests.Unit;

public sealed class AssetPostProcessorAndStyleAnalyzerTests : IDisposable
{
    private readonly string _tempDir;

    public AssetPostProcessorAndStyleAnalyzerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "Candied_AssetPostTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
        }
    }

    [Fact]
    public void ChromaKeySelector_PicksColorDistantFromPalette()
    {
        // Magenta-heavy palette should avoid #FF00FF and pick e.g. #00FF00
        string? selected = ChromaKeySelector.SelectBestChromaKeyHex(
            AlphaPolicy.BinaryCutout,
            ["#FF00FF", "#EE11EE", "#CC00CC"]);

        Assert.NotNull(selected);
        Assert.NotEqual("#FF00FF", selected);
        Assert.Null(ChromaKeySelector.SelectBestChromaKeyHex(AlphaPolicy.Opaque, ["#FF0000"]));
    }

    [Fact]
    public async Task StyleAnalyzer_ExtractsPalettePixelArtAndOutlineDeterministically()
    {
        string refPath = Path.Combine(_tempDir, "ref_pixel.png");
        using (var bmp = SkiaImageHelpers.CreateRgbaBitmap(32, 32))
        {
            var span = bmp.GetPixelSpan();
            // Dark outline square filled with bright gold & red
            for (int y = 6; y < 26; y++)
            {
                for (int x = 6; x < 26; x++)
                {
                    bool border = x == 6 || x == 25 || y == 6 || y == 25;
                    var col = border
                        ? new RgbaPixel(20, 15, 25, 255)
                        : ((x + y) % 2 == 0 ? new RgbaPixel(230, 180, 40, 255) : new RgbaPixel(200, 50, 40, 255));
                    SkiaImageHelpers.SetPixel(span, 32, x, y, col);
                }
            }

            SkiaImageHelpers.SavePng(bmp, refPath);
        }

        var analyzer = new SkiaStyleAnalyzerAdapter();
        var res = await analyzer.AnalyzeReferencesAsync(new AssetStyleAnalysisInput(
            TargetName: "TestGame",
            StyleId: "pixel-items",
            DisplayName: "Pixel Items",
            Mode: StyleMode.Vanilla,
            ReferenceImagePaths: [refPath]));

        Assert.True(res.IsSuccess);
        Assert.True(res.Value.Grammar.IsPixelArt);
        Assert.True(res.Value.HasOutlineDetected);
        Assert.Equal(32, res.Value.TypicalWidth);
        Assert.NotEmpty(res.Value.PaletteHexColors);
    }

    [Fact]
    public async Task PostProcessor_HandlesChromaKeySvgCompositeDerivedMapsAndComparisonSheet()
    {
        string refPath = Path.Combine(_tempDir, "vanilla_ref.png");
        SaveRectPng(refPath, 48, 48, new RgbaPixel(220, 160, 40, 255), new RgbaPixel(0, 0, 0, 0));

        string overlayFramePath = Path.Combine(_tempDir, "frame_overlay.png");
        using (var frame = SkiaImageHelpers.CreateRgbaBitmap(64, 64))
        {
            var fSpan = frame.GetPixelSpan();
            for (int y = 0; y < 64; y++)
            {
                for (int x = 0; x < 64; x++)
                {
                    if (x < 3 || x >= 61 || y < 3 || y >= 61)
                    {
                        SkiaImageHelpers.SetPixel(fSpan, 64, x, y, new RgbaPixel(240, 210, 120, 255));
                    }
                }
            }

            SkiaImageHelpers.SavePng(frame, overlayFramePath);
        }

        string rawChromaPng = Path.Combine(_tempDir, "raw_chroma.png");
        SaveRectPng(rawChromaPng, 128, 128, new RgbaPixel(210, 150, 45, 255), new RgbaPixel(255, 0, 255, 255));

        string rawSvg = Path.Combine(_tempDir, "raw_icon.svg");
        await File.WriteAllTextAsync(rawSvg, """
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64">
  <circle cx="32" cy="32" r="22" fill="#E6A028" stroke="#181425" stroke-width="4" />
</svg>
""");

        string stagingDir = Path.Combine(_tempDir, "staging");
        var spec = new AssetTechnicalSpec(
            Kind: AssetKind.UiIcon,
            TargetWidth: 64,
            TargetHeight: 64,
            AlphaMode: AlphaPolicy.BinaryCutout,
            Sampling: SamplingPolicy.PixelNearest,
            PaletteEnforcement: PaletteEnforcementPolicy.StrictQuantize,
            AddOutlineThicknessPx: 1,
            AddOutlineColorHex: "#181425",
            CompositeLayers: [new AssetCompositeLayerSpec("overlay", overlayFramePath, 1.0f)],
            DerivedOutputs: new AssetDerivedOutputSpec(GenerateAlphaMask: true, GenerateNormalMap: true));

        var job = new AssetSynthesisJob(
            JobId: "job_test",
            TargetName: "TestGame",
            AssetId: "gold_orb",
            Status: AssetJobStatus.Prepared,
            Brief: new AssetSynthesisBrief(
                JobId: "job_test",
                AssetId: "gold_orb",
                SubjectPrompt: "Golden orb",
                Mode: StyleMode.Vanilla,
                Intent: AssetSynthesisIntent.GenerateNew,
                StyleId: "pixel-items",
                ArchetypeId: null,
                ReferenceImagePaths: [refPath],
                TemplateImagePath: null,
                RecommendedChromaKeyHex: "#FF00FF",
                TechnicalSpec: spec,
                StructuredPromptGuidance: "test",
                NegativeConstraints: []),
            StagingDirectory: stagingDir,
            CreatedAtUtc: DateTimeOffset.UtcNow,
            UpdatedAtUtc: DateTimeOffset.UtcNow);

        var style = new StyleProfile(
            StyleId: "pixel-items",
            DisplayName: "Pixel Items",
            Mode: StyleMode.Vanilla,
            TargetName: "TestGame",
            ReferenceImagePaths: [refPath],
            Grammar: new VisualGrammar("Pixel", "Cel", "Dark", "Front", true),
            PaletteHexColors: ["#DCA028", "#181425"],
            AverageOpaqueFillRatio: 0.5,
            TypicalWidth: 64,
            TypicalHeight: 64,
            HasOutlineDetected: true,
            UpdatedAtUtc: DateTimeOffset.UtcNow);

        var processor = new SkiaAssetPostProcessorAdapter(
            new FakeSalientRemover(shouldSucceed: false),
            new Mesh3DPostProcessor(new BlenderCliRunner()));
        var res = await processor.ProcessCandidatesAsync(new AssetPostProcessRequest(
            Job: job,
            RawCandidatePaths: [rawChromaPng, rawSvg],
            StyleProfile: style,
            ModelCacheDirectory: Path.Combine(_tempDir, "models")));

        Assert.True(res.IsSuccess);
        Assert.Equal(2, res.Value.Candidates.Count);
        Assert.True(File.Exists(res.Value.ComparisonSheetPath));
        Assert.True(File.Exists(res.Value.QcReportPath));

        foreach (var c in res.Value.Candidates)
        {
            Assert.True(c.PassedTechnicalGate);
            Assert.Equal(64, c.Width);
            Assert.Equal(64, c.Height);
            Assert.True(File.Exists(c.ProcessedImagePath));
            Assert.NotNull(c.DerivedOutputPaths);
            Assert.True(File.Exists(c.DerivedOutputPaths!["alpha_mask"]));
            Assert.True(File.Exists(c.DerivedOutputPaths!["normal_map"]));
        }
    }

    [Fact]
    public async Task PostProcessor_TriggersOnnxFallback_WhenBackdropIsNonUniform()
    {
        // Create a noisy/gradient backdrop that fails uniform chroma-key detection
        string noisyBgPng = Path.Combine(_tempDir, "noisy_bg.png");
        using (var bmp = SkiaImageHelpers.CreateRgbaBitmap(64, 64))
        {
            var span = bmp.GetPixelSpan();
            for (int y = 0; y < 64; y++)
            {
                for (int x = 0; x < 64; x++)
                {
                    bool center = x is >= 16 and < 48 && y is >= 16 and < 48;
                    var col = center
                        ? new RgbaPixel(200, 60, 60, 255)
                        : new RgbaPixel((byte)((x * 4) % 255), (byte)((y * 4) % 255), 120, 255);
                    SkiaImageHelpers.SetPixel(span, 64, x, y, col);
                }
            }

            SkiaImageHelpers.SavePng(bmp, noisyBgPng);
        }

        var fakeOnnx = new FakeSalientRemover(shouldSucceed: true);
        var processor = new SkiaAssetPostProcessorAdapter(fakeOnnx, new Mesh3DPostProcessor(new BlenderCliRunner()));

        string stagingDir = Path.Combine(_tempDir, "staging_onnx");
        var spec = new AssetTechnicalSpec(AssetKind.Sprite2D, 64, 64, AlphaPolicy.BinaryCutout);
        var job = new AssetSynthesisJob(
            "job_onnx",
            "TestGame",
            "ruby",
            AssetJobStatus.Prepared,
            new AssetSynthesisBrief("job_onnx", "ruby", "ruby", StyleMode.Free, AssetSynthesisIntent.GenerateNew, null, null, [], null, "#00FF00", spec, "test", []),
            stagingDir,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow);

        var res = await processor.ProcessCandidatesAsync(new AssetPostProcessRequest(
            job,
            [noisyBgPng],
            null,
            Path.Combine(_tempDir, "models")));

        Assert.True(res.IsSuccess);
        Assert.Equal(1, fakeOnnx.CallCount);
        Assert.True(res.Value.Candidates[0].UsedOnnxFallback);
        Assert.True(res.Value.Candidates[0].PassedTechnicalGate);
    }

    [Fact]
    public void OnnxSalientHelpers_BuildTensorAndApplyMaskCorrectly()
    {
        using var bmp = SkiaImageHelpers.CreateRgbaBitmap(16, 16);
        var span = bmp.GetPixelSpan();
        for (int i = 0; i < span.Length; i += 4)
        {
            span[i] = 255;
            span[i + 1] = 128;
            span[i + 2] = 0;
            span[i + 3] = 255;
        }

        var tensor = OnnxSalientBackgroundRemover.BuildInputTensor(bmp);
        Assert.Equal([1, 3, 320, 320], tensor.Dimensions.ToArray());

        var mask = new float[16 * 16];
        for (int y = 4; y < 12; y++)
        {
            for (int x = 4; x < 12; x++)
            {
                mask[(y * 16) + x] = 1.0f;
            }
        }

        OnnxSalientBackgroundRemover.ApplyMaskToImage(bmp, mask, 16, 16, AlphaPolicy.BinaryCutout);
        var outSpan = bmp.GetPixelSpan();
        Assert.Equal(0, SkiaImageHelpers.GetPixel(outSpan, 16, 0, 0).A);
        Assert.Equal(255, SkiaImageHelpers.GetPixel(outSpan, 16, 8, 8).A);
    }

    private static void SaveRectPng(string path, int w, int h, RgbaPixel fg, RgbaPixel bg)
    {
        using var bmp = SkiaImageHelpers.CreateRgbaBitmap(w, h);
        var span = bmp.GetPixelSpan();
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                bool inside = x >= w / 4 && x < (w * 3) / 4 && y >= h / 4 && y < (h * 3) / 4;
                SkiaImageHelpers.SetPixel(span, w, x, y, inside ? fg : bg);
            }
        }

        SkiaImageHelpers.SavePng(bmp, path);
    }

    private sealed class FakeSalientRemover(bool shouldSucceed) : ISalientBackgroundRemover
    {
        public int CallCount { get; private set; }

        public Task<SalientRemovalResult> RemoveBackgroundAsync(
            SKBitmap image,
            AlphaPolicy alphaMode,
            string modelCacheDirectory,
            CancellationToken ct = default)
        {
            CallCount++;
            if (!shouldSucceed)
            {
                return Task.FromResult(new SalientRemovalResult(false, "Offline test"));
            }

            // Cut out center square as salient foreground
            var mask = new float[image.Width * image.Height];
            for (int y = image.Height / 4; y < (image.Height * 3) / 4; y++)
            {
                for (int x = image.Width / 4; x < (image.Width * 3) / 4; x++)
                {
                    mask[(y * image.Width) + x] = 1.0f;
                }
            }

            OnnxSalientBackgroundRemover.ApplyMaskToImage(image, mask, image.Width, image.Height, alphaMode);
            return Task.FromResult(new SalientRemovalResult(true));
        }
    }
}

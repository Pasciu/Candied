using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Candied.Assets;
using Candied.Core.Capabilities;
using Candied.Core.Errors;
using Candied.Core.Models;
using Candied.Core.Ports;
using Candied.Core.UseCases;
using Candied.Primitives;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Xunit;

namespace Candied.Tests.Unit;

public sealed class AssetSynthesisUseCasesTests : IDisposable
{
    private readonly string _tempDir;
    private readonly CandiedStorageLayout _layout;
    private readonly ServiceProvider _sp;

    public AssetSynthesisUseCasesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "Candied_AssetUseCaseTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _layout = new CandiedStorageLayout(_tempDir);

        var services = new ServiceCollection();
        services.AddSingleton<ITargetPlatformRegistry>(new StubPlatformRegistry());
        services.AddCandiedAssetSynthesis();
        _sp = services.BuildServiceProvider();
    }

    public void Dispose()
    {
        _sp.Dispose();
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
    public async Task PrepareAssetBrief_EnforcesHardGuardrails_ForVanillaAndCustomModes()
    {
        var prepare = _sp.GetRequiredService<PrepareAssetBriefUseCase>();

        // 1. Vanilla without references or template must be BLOCKED
        var vanillaFail = await prepare.ExecuteAsync(
            "FakeGame.exe",
            null,
            _layout,
            "obsidian_sword",
            "An obsidian fantasy sword icon",
            StyleMode.Vanilla);

        Assert.True(vanillaFail.IsFailure);
        var err = Assert.IsType<AssetSynthesisError>(vanillaFail.Error);
        Assert.Contains("Vanilla style mode is blocked", err.Message);
        Assert.False(string.IsNullOrWhiteSpace(err.SuggestedAction));

        // 2. Custom without styleId/refs/guidance/palette must be BLOCKED
        var customFail = await prepare.ExecuteAsync(
            "FakeGame.exe",
            null,
            _layout,
            "steam_shield",
            "A brass steampunk shield",
            StyleMode.Custom);

        Assert.True(customFail.IsFailure);

        // 3. Free mode works without references while enforcing technical spec & chroma-key
        var freeOk = await prepare.ExecuteAsync(
            "FakeGame.exe",
            null,
            _layout,
            "neon_gem",
            "A glowing cyan crystal",
            StyleMode.Free);

        Assert.True(freeOk.IsSuccess);
        Assert.Equal(AssetJobStatus.Prepared, freeOk.Value.Status);
        Assert.False(string.IsNullOrWhiteSpace(freeOk.Value.Brief.RecommendedChromaKeyHex));
    }

    [Fact]
    public async Task ManageAssetProfile_And_CustomStyleFeedbackLoop_And_QcGateWorkEndToEnd()
    {
        var manageProfile = _sp.GetRequiredService<ManageAssetProfileUseCase>();
        var analyzeStyle = _sp.GetRequiredService<AnalyzeAssetStyleUseCase>();
        var prepareBrief = _sp.GetRequiredService<PrepareAssetBriefUseCase>();
        var ingest = _sp.GetRequiredService<IngestAssetCandidateUseCase>();
        var review = _sp.GetRequiredService<RecordAssetReviewUseCase>();
        var promote = _sp.GetRequiredService<PromoteAssetUseCase>();
        var styleStore = _sp.GetRequiredService<IStyleProfileStore>();

        // Create a real extracted reference PNG
        string refPng = Path.Combine(_tempDir, "vanilla_potion.png");
        CreateTestSpritePng(refPng, 32, 32, new SKColor(220, 40, 40, 255));

        var styleRes = await analyzeStyle.ExecuteAsync(
            "FakeGame.exe",
            null,
            _layout,
            "custom-alchemy",
            "Custom Alchemy Style",
            StyleMode.Custom,
            [refPng]);
        Assert.True(styleRes.IsSuccess);

        var archetype = new AssetArchetype(
            ArchetypeId: "ItemIcon",
            DisplayName: "Inventory Item Icon",
            Kind: AssetKind.UiIcon,
            DefaultStyleId: "custom-alchemy",
            TechnicalSpec: new AssetTechnicalSpec(
                Kind: AssetKind.UiIcon,
                TargetWidth: 32,
                TargetHeight: 32,
                AlphaMode: AlphaPolicy.BinaryCutout,
                Sampling: SamplingPolicy.PixelNearest),
            InjectionRecipeNotes: "Register in ItemDatabase.Icons");

        var profileRes = await manageProfile.UpsertArchetypeAsync(
            "FakeGame.exe",
            null,
            _layout,
            archetype,
            generalInjectionNotes: "Load via AssetLoader.LoadSprite");
        Assert.True(profileRes.IsSuccess);
        Assert.Single(profileRes.Value.Profile.Archetypes);

        var briefRes = await prepareBrief.ExecuteAsync(
            "FakeGame.exe",
            null,
            _layout,
            "void_flask",
            "A glowing purple void flask",
            StyleMode.Custom,
            archetypeId: "ItemIcon");
        Assert.True(briefRes.IsSuccess);
        Assert.Equal("custom-alchemy", briefRes.Value.Brief.StyleId);
        Assert.Equal(32, briefRes.Value.Brief.TechnicalSpec.TargetWidth);

        // Ingest an empty/solid-failed candidate (pure transparent -> fails NonEmptySubject QC gate)
        string emptyPng = Path.Combine(_tempDir, "empty.png");
        CreateSolidPng(emptyPng, 64, 64, SKColors.Transparent);

        var badIngest = await ingest.ExecuteAsync("FakeGame", briefRes.Value.JobId, _layout, [emptyPng]);
        Assert.True(badIngest.IsSuccess);
        Assert.False(badIngest.Value.Candidates![0].PassedTechnicalGate);

        string modDir = Path.Combine(_tempDir, "mods", "TestMod");
        Directory.CreateDirectory(modDir);

        // Promote must block failed QC gate
        var blockedPromote = await promote.ExecuteAsync("FakeGame.exe", null, _layout, briefRes.Value.JobId, modDir);
        Assert.True(blockedPromote.IsFailure);

        // Now ingest a valid chroma-keyed sprite
        string goodPng = Path.Combine(_tempDir, "good_flask.png");
        CreateTestSpritePng(goodPng, 64, 64, new SKColor(140, 40, 220, 255), new SKColor(0, 255, 0, 255));

        var goodIngest = await ingest.ExecuteAsync("FakeGame", briefRes.Value.JobId, _layout, [goodPng]);
        Assert.True(goodIngest.IsSuccess);
        Assert.True(goodIngest.Value.Candidates![0].PassedTechnicalGate);

        // Self-approval without human review source must be rejected
        var blockedSelfApprove = await review.ExecuteAsync(
            "FakeGame",
            briefRes.Value.JobId,
            _layout,
            AssetJobStatus.Approved,
            "cand_0",
            "Auto-approve attempt",
            addApprovedToStyleReferences: true,
            approvalSource: AssetApprovalSource.None);
        Assert.True(blockedSelfApprove.IsFailure);

        // Approve explicitly via StudioHuman & verify Custom style references automatically expand for mod-wide consistency
        var revRes = await review.ExecuteAsync(
            "FakeGame",
            briefRes.Value.JobId,
            _layout,
            AssetJobStatus.Approved,
            "cand_0",
            "Looks crisp",
            addApprovedToStyleReferences: true,
            approvalSource: AssetApprovalSource.StudioHuman);
        Assert.True(revRes.IsSuccess);
        Assert.Equal(AssetApprovalSource.StudioHuman, revRes.Value.ApprovalSource);

        var updatedStyle = await styleStore.LoadAsync(_layout.GetStyleProfilePath("FakeGame", "custom-alchemy"));
        Assert.True(updatedStyle.IsSuccess);
        Assert.Equal(2, updatedStyle.Value!.ReferenceImagePaths.Count);

        var okPromote = await promote.ExecuteAsync("FakeGame.exe", null, _layout, briefRes.Value.JobId, modDir);
        Assert.True(okPromote.IsSuccess);
        Assert.Equal(AssetJobStatus.Promoted, okPromote.Value.Job.Status);
        Assert.True(File.Exists(okPromote.Value.BakeReport.PrimaryAssetOutputPath));
    }

    [Fact]
    public async Task PrepareBrief_Ingest3DMesh_And_CustomReview_UsesTurnaroundPreviewForStyleReferences()
    {
        var analyzeStyle = _sp.GetRequiredService<AnalyzeAssetStyleUseCase>();
        var prepareBrief = _sp.GetRequiredService<PrepareAssetBriefUseCase>();
        var ingest = _sp.GetRequiredService<IngestAssetCandidateUseCase>();
        var review = _sp.GetRequiredService<RecordAssetReviewUseCase>();
        var styleStore = _sp.GetRequiredService<IStyleProfileStore>();

        string refPng = Path.Combine(_tempDir, "vanilla_prop.png");
        CreateTestSpritePng(refPng, 32, 32, new SKColor(90, 140, 220, 255));

        var styleRes = await analyzeStyle.ExecuteAsync(
            "FakeGame.exe",
            null,
            _layout,
            "custom-3d-props",
            "Custom 3D Props",
            StyleMode.Custom,
            [refPng]);
        Assert.True(styleRes.IsSuccess);

        var spec3D = new AssetTechnicalSpec(
            Kind: AssetKind.Mesh3D,
            TargetWidth: 512,
            TargetHeight: 512,
            AlphaMode: AlphaPolicy.Opaque,
            MeshSpec: new MeshTechnicalSpec(
                TargetScaleMeters: 1.5f,
                MaxTriangles: 1000,
                PreferredShaderHint: "Standard",
                UseBlenderCliIfAvailable: false));

        var briefRes = await prepareBrief.ExecuteAsync(
            "FakeGame.exe",
            null,
            _layout,
            "ancient_obelisk",
            "An ancient carved stone obelisk",
            StyleMode.Custom,
            styleId: "custom-3d-props",
            technicalSpecOverride: spec3D);

        Assert.True(briefRes.IsSuccess);
        Assert.Null(briefRes.Value.Brief.RecommendedChromaKeyHex);
        Assert.Contains("maxTriangles=1000", briefRes.Value.Brief.StructuredPromptGuidance);

        string rawObj = Path.Combine(_tempDir, "obelisk.obj");
        await File.WriteAllTextAsync(rawObj, """
v -0.5 0 -0.5
v 0.5 0 -0.5
v 0 2 0
vt 0 0
vt 1 0
vt 0.5 1
f 1/1 2/2 3/3
""");

        var ingestRes = await ingest.ExecuteAsync("FakeGame", briefRes.Value.JobId, _layout, [rawObj]);
        Assert.True(ingestRes.IsSuccess);
        var cand = ingestRes.Value.Candidates![0];
        Assert.NotNull(cand.PreviewImagePath);
        Assert.EndsWith(".png", cand.PreviewImagePath!, StringComparison.OrdinalIgnoreCase);

        var revRes = await review.ExecuteAsync(
            "FakeGame",
            briefRes.Value.JobId,
            _layout,
            AssetJobStatus.Approved,
            "cand_0",
            addApprovedToStyleReferences: true,
            approvalSource: AssetApprovalSource.ChatHuman);
        Assert.True(revRes.IsSuccess);
        Assert.Equal(AssetApprovalSource.ChatHuman, revRes.Value.ApprovalSource);

        var updatedStyle = await styleStore.LoadAsync(_layout.GetStyleProfilePath("FakeGame", "custom-3d-props"));
        Assert.True(updatedStyle.IsSuccess);
        Assert.Contains(cand.PreviewImagePath!, updatedStyle.Value!.ReferenceImagePaths);
        Assert.DoesNotContain(cand.ProcessedImagePath, updatedStyle.Value!.ReferenceImagePaths);
    }

    private static void CreateTestSpritePng(string path, int w, int h, SKColor fg, SKColor? bg = null)
    {
        using var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        bmp.Erase(bg ?? SKColors.Transparent);
        using (var canvas = new SKCanvas(bmp))
        using (var paint = new SKPaint { Color = fg, IsAntialias = false })
        {
            canvas.DrawRect(w / 4f, h / 4f, w / 2f, h / 2f, paint);
        }

        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        using var fs = File.Open(path, FileMode.Create, FileAccess.Write, FileShare.None);
        data.SaveTo(fs);
    }

    private static void CreateSolidPng(string path, int w, int h, SKColor color)
    {
        using var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        bmp.Erase(color);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        using var fs = File.Open(path, FileMode.Create, FileAccess.Write, FileShare.None);
        data.SaveTo(fs);
    }

    private sealed class StubPlatformRegistry : ITargetPlatformRegistry
    {
        private readonly StubPlatform _platform = new();

        public IReadOnlyList<ITargetPlatform> GetAllPlatforms() => [_platform];
        public ITargetPlatform? GetPlatformById(string platformId) => _platform;
        public ITargetPlatform ResolvePlatform(string targetPath, string? runnerPath = null) => _platform;
        public ITargetPlatform? ResolveModBuildPlatform(string projectOrManifestPath) => _platform;

        public Task<Result<TargetDescriptor, DetectionError>> InspectTargetAsync(
            string targetPath,
            string? runnerPath,
            CandiedStorageLayout storageLayout,
            CancellationToken ct = default) =>
            _platform.InspectAsync(targetPath, runnerPath, storageLayout, ct);
    }

    private sealed class StubPlatform : ITargetPlatform, IAssetIntegrationCapability
    {
        public string PlatformId => "test.stub";
        public string DisplayName => "Stub Platform";
        public int Priority => 1;
        public IEnvironmentSetupCapability? EnvironmentSetup => null;
        public ICodeKnowledgeCapability? CodeKnowledge => null;
        public IAssetPipelineCapability? AssetPipeline => null;
        public IAssetIntegrationCapability? AssetIntegration => this;
        public IModWorkspaceCapability? ModWorkspace => null;
        public IRuntimeLogCapability? RuntimeLogs => null;

        public bool CanHandle(string targetPath, string? runnerPath = null) => true;

        public Task<Result<TargetDescriptor, DetectionError>> InspectAsync(
            string targetPath,
            string? runnerPath,
            CandiedStorageLayout storageLayout,
            CancellationToken ct = default)
        {
            return Task.FromResult(Result.Ok<TargetDescriptor, DetectionError>(new TargetDescriptor(
                Id: new TargetId("FakeGame"),
                Name: "FakeGame",
                TargetPath: targetPath,
                RunnerPath: runnerPath,
                PlatformId: PlatformId,
                PlatformDisplayName: DisplayName,
                Architecture: "x64",
                EngineVersion: "1.0",
                RuntimeFramework: null,
                ModLoader: new ModLoaderStatus(true),
                Capabilities: [PlatformCapability.AssetIntegration],
                CodeModules: [],
                Metadata: new Dictionary<string, string>(),
                Warnings: [])));
        }

        public Task<Result<AssetInspectionSpec, AssetSynthesisError>> InspectAssetTechnicalSpecAsync(
            TargetDescriptor target,
            string assetNameOrPattern,
            string? assetType = null,
            long? assetKey = null,
            CancellationToken ct = default) =>
            Task.FromResult(Result.Fail<AssetInspectionSpec, AssetSynthesisError>(new AssetSynthesisError("Not needed")));

        public Task<Result<AssetBakeReport, AssetSynthesisError>> BakeAssetIntoModAsync(
            AssetBakeRequest request,
            CancellationToken ct = default)
        {
            Directory.CreateDirectory(request.ModProjectOrDirectory);
            string dest = Path.Combine(request.ModProjectOrDirectory, request.AssetId + ".png");
            File.Copy(request.ProcessedImagePath, dest, overwrite: true);
            return Task.FromResult(Result.Ok<AssetBakeReport, AssetSynthesisError>(
                new AssetBakeReport(request.ModProjectOrDirectory, dest + ".manifest.json", dest, [dest])));
        }
    }
}

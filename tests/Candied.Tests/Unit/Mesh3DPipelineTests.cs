using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Candied.Assets.Adapters;
using Candied.Assets.Internal;
using Candied.Assets.Internal.Mesh3D;
using Candied.Core.Errors;
using Candied.Core.Models;
using Candied.Core.Ports;
using Candied.Core.UseCases;
using Candied.Primitives;
using SkiaSharp;
using Xunit;

namespace Candied.Tests.Unit;

public sealed class Mesh3DPipelineTests : IDisposable
{
    private readonly string _tempDir;

    public Mesh3DPipelineTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "Candied_Mesh3DTests_" + Guid.NewGuid().ToString("N"));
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
    public void WavefrontObjCodec_ParsesQuadsNegativeIndicesAndRoundTripsCanonicalTriangles()
    {
        const string obj = """
o CubePanel
v -1 0 -1
v 1 0 -1
v 1 2 -1
v -1 2 -1
vt 0 0
vt 1 0
vt 1 1
vt 0 1
g front_panel
f -4/-4 -3/-3 -2/-2 -1/-1
""";

        var doc = WavefrontObjCodec.Parse(obj);
        Assert.Equal("CubePanel", doc.Name);
        Assert.Equal(4, doc.Positions.Count);
        Assert.Equal(4, doc.Uvs.Count);
        Assert.Equal(2, doc.Triangles.Count);
        Assert.Single(doc.SubMeshNames);

        string exported = WavefrontObjCodec.Write(doc);
        var reparsed = WavefrontObjCodec.Parse(exported);
        Assert.Equal(4, reparsed.Positions.Count);
        Assert.Equal(2, reparsed.Triangles.Count);
    }

    [Fact]
    public void GlbMeshCodec_DecodesBinaryGlbPositionsNormalsUvsIndicesAndEmbeddedTexture()
    {
        byte[] glbBytes = BuildMinimalPyramidGlb(includeTinyPng: true);
        var doc = GlbMeshCodec.Parse(glbBytes, "pyramid");

        Assert.Equal(4, doc.Positions.Count);
        Assert.Equal(4, doc.Normals.Count);
        Assert.Equal(4, doc.Uvs.Count);
        Assert.Equal(4, doc.Triangles.Count);
        Assert.NotNull(doc.EmbeddedAlbedoBytes);
        Assert.True(doc.EmbeddedAlbedoBytes!.Length > 8);
    }

    [Fact]
    public void Mesh3DNormalizer_CentersPivotScalesToMetersFlipsHandednessAndComputesNormals()
    {
        const string obj = """
v 10 20 10
v 14 20 10
v 12 24 10
vt 0 0
vt 1 0
vt 0.5 1
f 1/1 2/2 3/3
""";

        var doc = WavefrontObjCodec.Parse(obj, "Tri");
        var spec = new MeshTechnicalSpec(
            TargetScaleMeters: 2.0f,
            FlipHandednessX: true,
            RecalculateNormalsIfMissing: true,
            PivotPolicy: MeshPivotPolicy.BottomCenter);

        var metrics = Mesh3DNormalizer.Normalize(doc, spec, "OBJ", usedBlenderCli: false);

        Assert.Equal(3, metrics.VertexCount);
        Assert.Equal(1, metrics.TriangleCount);
        Assert.True(metrics.HasNormals);
        Assert.True(metrics.HasUvs);
        Assert.Equal(2.0f, MathF.Max(metrics.BoundsWidth, metrics.BoundsHeight), precision: 2);

        var bounds = Mesh3DBounds.Compute(doc.Positions);
        Assert.Equal(0f, bounds.Min.Y, precision: 3);
        Assert.Equal(0f, bounds.Center.X, precision: 3);
    }

    [Fact]
    public void MeshTurnaroundRenderer_RendersFourAngleTurnaroundSheet()
    {
        byte[] glbBytes = BuildMinimalPyramidGlb(includeTinyPng: true);
        var doc = GlbMeshCodec.Parse(glbBytes, "pyramid");
        var spec = new MeshTechnicalSpec(TargetScaleMeters: 1.5f);
        Mesh3DNormalizer.Normalize(doc, spec, "GLB", usedBlenderCli: false);

        string outPng = Path.Combine(_tempDir, "turnaround.png");
        MeshTurnaroundRenderer.RenderFourAngleTurnaround(doc, spec, null, outPng);

        Assert.True(File.Exists(outPng));
        using var bmp = SKBitmap.Decode(outPng);
        Assert.NotNull(bmp);
        Assert.Equal(512, bmp.Width);
        Assert.Equal(512, bmp.Height);
    }

    [Fact]
    public async Task PostProcessor_IngestsObjAndGlb3DCandidates_EnforcesTriangleBudgetAndRendersComparisonSheet()
    {
        string objPath = Path.Combine(_tempDir, "cand_mesh.obj");
        await File.WriteAllTextAsync(objPath, """
v -0.5 0 -0.5
v 0.5 0 -0.5
v 0 1 0.5
vt 0 0
vt 1 0
vt 0.5 1
f 1/1 2/2 3/3
f 1/1 3/3 2/2
""");

        string glbPath = Path.Combine(_tempDir, "cand_mesh.glb");
        await File.WriteAllBytesAsync(glbPath, BuildMinimalPyramidGlb(includeTinyPng: true));

        string refPng = Path.Combine(_tempDir, "vanilla_3d_ref.png");
        using (var refBmp = SkiaImageHelpers.CreateRgbaBitmap(64, 64))
        {
            refBmp.Erase(new SKColor(160, 180, 210, 255));
            SkiaImageHelpers.SavePng(refBmp, refPng);
        }

        string stagingDir = Path.Combine(_tempDir, "staging_3d");
        var spec = new AssetTechnicalSpec(
            Kind: AssetKind.Mesh3D,
            TargetWidth: 512,
            TargetHeight: 512,
            AlphaMode: AlphaPolicy.Opaque,
            MeshSpec: new MeshTechnicalSpec(
                TargetScaleMeters: 1.2f,
                MaxTriangles: 3, // OBJ has 2 tris (PASS), GLB has 4 tris (FAIL TriangleBudget)
                RequireUvs: true,
                BaseColorHex: "#E0C080",
                UseBlenderCliIfAvailable: false));

        var job = new AssetSynthesisJob(
            JobId: "job_3d_test",
            TargetName: "Test3DGame",
            AssetId: "crystal_relic",
            Status: AssetJobStatus.Prepared,
            Brief: new AssetSynthesisBrief(
                "job_3d_test",
                "crystal_relic",
                "A stylized crystal relic",
                StyleMode.Vanilla,
                AssetSynthesisIntent.GenerateNew,
                "style3d",
                null,
                [refPng],
                null,
                null,
                spec,
                "test",
                []),
            StagingDirectory: stagingDir,
            CreatedAtUtc: DateTimeOffset.UtcNow,
            UpdatedAtUtc: DateTimeOffset.UtcNow);

        var processor = new SkiaAssetPostProcessorAdapter(
            new FakeNoOpSalientRemover(),
            new Mesh3DPostProcessor(new StubMissingBlenderRunner()));

        var res = await processor.ProcessCandidatesAsync(new AssetPostProcessRequest(
            job,
            [objPath, glbPath],
            null,
            Path.Combine(_tempDir, "models"),
            ToolCacheDirectory: Path.Combine(_tempDir, "blender")));

        Assert.True(res.IsSuccess);
        Assert.Equal(2, res.Value.Candidates.Count);
        Assert.True(File.Exists(res.Value.ComparisonSheetPath));
        Assert.True(File.Exists(res.Value.QcReportPath));

        var cand0 = res.Value.Candidates[0];
        Assert.True(cand0.PassedTechnicalGate);
        Assert.EndsWith(".obj", cand0.ProcessedImagePath, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(cand0.PreviewImagePath);
        Assert.True(File.Exists(cand0.PreviewImagePath!));
        Assert.NotNull(cand0.MeshMetrics);
        Assert.Equal(2, cand0.MeshMetrics!.TriangleCount);

        var cand1 = res.Value.Candidates[1];
        Assert.False(cand1.PassedTechnicalGate); // 4 > MaxTriangles(3)
        Assert.NotNull(cand1.DerivedOutputPaths);
        Assert.True(File.Exists(cand1.DerivedOutputPaths!["albedo"]));
    }

    [Fact]
    public async Task BlenderCliRunner_RendersHeadlessScriptAndDegradesGracefullyWhenMissing()
    {
        var spec = new MeshTechnicalSpec(TargetScaleMeters: 1.8f, MaxTriangles: 12000, PivotPolicy: MeshPivotPolicy.CenterBounds);
        string script = BlenderScriptRenderer.RenderNormalizeAndExportScript(@"C:\in\sword.fbx", @"C:\out\sword.obj", spec);

        Assert.Contains("bpy.ops.import_scene.fbx", script);
        Assert.Contains("CenterBounds", script);
        Assert.Contains("CandiedDecimate", script);

        var runner = new BlenderCliRunner();
        string emptyCache = Path.Combine(_tempDir, "empty_blender_cache");
        Directory.CreateDirectory(emptyCache);

        // Unless CANDIED_BLENDER_PATH or system Blender is installed, Missing or Run cleanly without throwing
        var result = await runner.NormalizeAndConvertToObjAsync(
            Path.Combine(_tempDir, "missing.fbx"),
            Path.Combine(_tempDir, "out.obj"),
            spec,
            emptyCache);

        Assert.False(result.Succeeded);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
    }

    [Fact]
    public async Task Mesh3DStyleAnalyzer_ClassifiesFlatVsSmoothShading_AndStyleAnalyzerRendersObjTurnaroundAndStyleDna()
    {
        // Build a faceted wedge where each face has its own sharp normals aligned with face normal
        string objPath = Path.Combine(_tempDir, "vanilla_crystal.obj");
        await File.WriteAllTextAsync(objPath, """
v 0 0 0
v 1 0 0
v 0.5 0 1
v 0.5 1.5 0.5
vt 0 0
vt 1 0
vt 0.5 1
vn 0 0.5 -0.866
vn 0.8 0.4 0.4
vn -0.8 0.4 0.4
vn 0 -1 0
f 1/1/1 2/2/1 4/3/1
f 2/1/2 3/2/2 4/3/2
f 3/1/3 1/2/3 4/3/3
f 1/1/4 3/2/4 2/3/4
""");

        // Pair with sibling material JSON + texture PNG to verify palette & albedo linkage
        string albedoPath = Path.Combine(_tempDir, "crystal_tex.png");
        using (var bmp = SkiaImageHelpers.CreateRgbaBitmap(16, 16))
        {
            bmp.Erase(new SKColor(64, 210, 235, 255));
            SkiaImageHelpers.SavePng(bmp, albedoPath);
        }

        await File.WriteAllTextAsync(
            Path.Combine(_tempDir, "vanilla_crystal.json"),
            """{"name":"vanilla_crystal","textures":{"_BaseMap":{"textureName":"crystal_tex"}}}""");

        string previewDir = Path.Combine(_tempDir, "style_previews");
        var analyzer = new SkiaStyleAnalyzerAdapter();
        var res = await analyzer.AnalyzeReferencesAsync(new AssetStyleAnalysisInput(
            TargetName: "Test3D",
            StyleId: "vanilla-props",
            DisplayName: "Vanilla Props",
            Mode: StyleMode.Vanilla,
            ReferenceImagePaths: [objPath],
            RenderedPreviewOutputDirectory: previewDir));

        Assert.True(res.IsSuccess);
        var profile = res.Value;
        Assert.NotNull(profile.MeshStyleDna);
        Assert.Equal(4, profile.MeshStyleDna!.TypicalTriangleCount);
        Assert.Equal("FlatFaceted", profile.MeshStyleDna.ShadingMode);
        Assert.Equal(1.0, profile.MeshStyleDna.UvCoverageRatio);
        Assert.Single(profile.ReferenceImagePaths);
        Assert.EndsWith(".png", profile.ReferenceImagePaths[0], StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(profile.ReferenceImagePaths[0]));
        Assert.Contains(profile.PaletteHexColors, c => c.StartsWith('#'));
    }

    [Fact]
    public void BlenderScriptSafetyValidator_BlocksUnsafePythonAndAllowsPureBpyModeling()
    {
        const string safeBpy = """
# Comment with open( shouldn't trigger!
import math
import bpy
import bmesh
bpy.ops.mesh.primitive_ico_sphere_add(subdivisions=2, radius=0.6)
""";
        var safeRes = BlenderScriptSafetyValidator.Validate(safeBpy);
        Assert.True(safeRes.IsSafe);

        string[] dangerousScripts =
        [
            "import subprocess\nsubprocess.run(['calc'])",
            "import os\nos.system('whoami')",
            "eval('__import__(\"os\")')",
            "open('C:/secret.txt', 'r')",
            "from urllib import request"
        ];

        foreach (var bad in dangerousScripts)
        {
            var badRes = BlenderScriptSafetyValidator.Validate(bad);
            Assert.False(badRes.IsSafe, $"Expected script to be blocked: {bad}");
            Assert.False(string.IsNullOrWhiteSpace(badRes.Reason));
        }
    }

    [Fact]
    public void BlenderAuthoringScriptRenderer_GeneratesTemplateSmartUvShadingAndTextureHarness()
    {
        var job = new AssetSynthesisJob(
            JobId: "job_blend",
            TargetName: "TestGame",
            AssetId: "emerald_lantern",
            Status: AssetJobStatus.Prepared,
            Brief: new AssetSynthesisBrief(
                "job_blend", "emerald_lantern", "A stylized faceted emerald lantern", StyleMode.Vanilla,
                AssetSynthesisIntent.EditFromTemplate, "vanilla-props", null, [], null, null,
                new AssetTechnicalSpec(AssetKind.Mesh3D, 512, 512, MeshSpec: new MeshTechnicalSpec(TargetScaleMeters: 1.4f, MaxTriangles: 800)),
                "test", []),
            StagingDirectory: Path.Combine(_tempDir, "staging_blend"),
            CreatedAtUtc: DateTimeOffset.UtcNow,
            UpdatedAtUtc: DateTimeOffset.UtcNow);

        var style = new StyleProfile(
            "vanilla-props", "Vanilla Props", StyleMode.Vanilla, "TestGame", [],
            new VisualGrammar("3D", "Flat", "None", "Ortho", false), [], 1.0, 512, 512, false, DateTimeOffset.UtcNow,
            MeshStyleDna: new MeshStyleDna(400, 200, 600, "FlatFaceted", 1f, 1f, 1f, 1f, 1.0, []));

        string script = BlenderAuthoringScriptRenderer.RenderAuthoringHarnessScript(
            new MeshGenerationRequest(
                Job: job,
                Backend: "blender",
                StyleProfile: style,
                ToolCacheDirectory: Path.Combine(_tempDir, "tools"),
                BaseTemplateMeshPath: @"C:\Assets\lantern_base.obj",
                BlenderPythonScript: "bpy.ops.transform.resize(value=(1.0, 1.0, 1.2))",
                AlbedoTexturePath: @"C:\Assets\lantern_albedo.png",
                AutoSmartUv: true,
                MatchVanillaShading: true),
            Path.Combine(_tempDir, "out", "generated.obj"));

        Assert.Contains("bpy.ops.uv.smart_project", script);
        Assert.Contains("CANDIED_SHADING_MODE = \"FlatFaceted\"", script);
        Assert.Contains("ShaderNodeTexImage", script);
        Assert.Contains("CANDIED_MAX_TRIANGLES = 800", script);
        Assert.Contains("lantern_base.obj", script);
    }

    [Fact]
    public async Task LocalHttp3DGeneratorAdapter_PostsConceptImageAndDecodesBinaryGlbAndJsonResponses()
    {
        string conceptPng = Path.Combine(_tempDir, "concept_sword.png");
        using (var bmp = SkiaImageHelpers.CreateRgbaBitmap(32, 32))
        {
            bmp.Erase(new SKColor(180, 120, 40, 255));
            SkiaImageHelpers.SavePng(bmp, conceptPng);
        }

        byte[] glbResponseBytes = BuildMinimalPyramidGlb(includeTinyPng: true);
        var job = new AssetSynthesisJob(
            JobId: "job_local_http",
            TargetName: "TestGame",
            AssetId: "sun_pyramid",
            Status: AssetJobStatus.Prepared,
            Brief: new AssetSynthesisBrief(
                "job_local_http", "sun_pyramid", "Sun pyramid relic", StyleMode.Free,
                AssetSynthesisIntent.GenerateNew, null, null, [], null, null,
                new AssetTechnicalSpec(AssetKind.Mesh3D, 512, 512, MeshSpec: new MeshTechnicalSpec()),
                "test", []),
            StagingDirectory: Path.Combine(_tempDir, "staging_local_http"),
            CreatedAtUtc: DateTimeOffset.UtcNow,
            UpdatedAtUtc: DateTimeOffset.UtcNow);

        // Case 1: Raw binary GLB response
        var glbHandler = new StubHttpMessageHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(glbResponseBytes)
        });
        var adapterGlb = new LocalHttp3DGeneratorAdapter(new HttpClient(glbHandler));
        var glbRes = await adapterGlb.GenerateMeshAsync(new MeshGenerationRequest(
            job,
            "local_http",
            null,
            Path.Combine(_tempDir, "tools"),
            SourceConceptImagePath: conceptPng,
            LocalEndpointOverride: "http://127.0.0.1:8188/generate"));

        Assert.True(glbRes.IsSuccess);
        Assert.Single(glbRes.Value.GeneratedMeshPaths);
        Assert.EndsWith(".glb", glbRes.Value.GeneratedMeshPaths[0], StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(glbRes.Value.GeneratedMeshPaths[0]));

        // Case 2: JSON response with objText + albedoBase64
        byte[] tinyPngBytes = await File.ReadAllBytesAsync(conceptPng);
        string jsonBody = $"{{\"objText\":\"v 0 0 0\\nv 1 0 0\\nv 0 1 0\\nvt 0 0\\nvt 1 0\\nvt 0.5 1\\nf 1/1 2/2 3/3\\n\",\"albedoBase64\":\"{Convert.ToBase64String(tinyPngBytes)}\"}}";
        var jsonHandler = new StubHttpMessageHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
        });
        var adapterJson = new LocalHttp3DGeneratorAdapter(new HttpClient(jsonHandler));
        var jsonRes = await adapterJson.GenerateMeshAsync(new MeshGenerationRequest(
            job,
            "local_http",
            null,
            Path.Combine(_tempDir, "tools"),
            SourceConceptImagePath: conceptPng,
            LocalEndpointOverride: "http://localhost:8000/img2mesh"));

        Assert.True(jsonRes.IsSuccess);
        Assert.EndsWith(".obj", jsonRes.Value.GeneratedMeshPaths[0], StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(jsonRes.Value.GeneratedAlbedoPath);
        Assert.True(File.Exists(jsonRes.Value.GeneratedAlbedoPath!));
    }

    [Fact]
    public async Task LocalHttp3DGeneratorAdapter_RejectsNonLoopbackEndpointByDefault()
    {
        string conceptPng = Path.Combine(_tempDir, "concept.png");
        await File.WriteAllBytesAsync(conceptPng, [1, 2, 3, 4]);

        var job = new AssetSynthesisJob(
            "j1", "G", "a1", AssetJobStatus.Prepared,
            new AssetSynthesisBrief("j1", "a1", "prompt", StyleMode.Free, AssetSynthesisIntent.GenerateNew, null, null, [], null, null, new AssetTechnicalSpec(AssetKind.Mesh3D, 512, 512), "g", []),
            Path.Combine(_tempDir, "st"), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

        var adapter = new LocalHttp3DGeneratorAdapter();
        bool available = await adapter.IsAvailableAsync(_tempDir, "https://api.external-cloud-3d.example/v1");
        Assert.False(available);

        var res = await adapter.GenerateMeshAsync(new MeshGenerationRequest(
            job, "local_http", null, _tempDir, SourceConceptImagePath: conceptPng,
            LocalEndpointOverride: "https://api.external-cloud-3d.example/v1"));
        Assert.True(res.IsFailure);
        Assert.Contains("blocked by default", res.Error.Message);
    }

    [Fact]
    public async Task Generate3DAssetUseCase_RunsProviderAndAutoIngestsTurnaroundAndQc()
    {
        var layout = new CandiedStorageLayout(_tempDir);
        var jobStore = new JsonAssetJobStoreAdapter();
        var styleStore = new JsonStyleProfileStoreAdapter();
        var postProcessor = new SkiaAssetPostProcessorAdapter(new FakeNoOpSalientRemover(), new Mesh3DPostProcessor(new StubMissingBlenderRunner()));
        var ingestUseCase = new IngestAssetCandidateUseCase(jobStore, styleStore, postProcessor);

        string stagingDir = layout.GetAssetJobDir("Stub3D", "job_gen_auto");
        var spec = new AssetTechnicalSpec(AssetKind.Mesh3D, 512, 512, AlphaPolicy.Opaque, MeshSpec: new MeshTechnicalSpec(TargetScaleMeters: 1.5f, MaxTriangles: 100));
        var job = new AssetSynthesisJob(
            "job_gen_auto", "Stub3D", "emerald_relic", AssetJobStatus.Prepared,
            new AssetSynthesisBrief("job_gen_auto", "emerald_relic", "Faceted relic", StyleMode.Free, AssetSynthesisIntent.GenerateNew, null, null, [], null, null, spec, "guidance", []),
            stagingDir, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        await jobStore.SaveAsync(job, stagingDir);

        string rawGlb = Path.Combine(_tempDir, "provider_out.glb");
        await File.WriteAllBytesAsync(rawGlb, BuildMinimalPyramidGlb(includeTinyPng: true));

        var fakeBlenderProvider = new Stub3DProvider("blender", rawGlb);
        var useCase = new Generate3DAssetUseCase(jobStore, styleStore, [fakeBlenderProvider], ingestUseCase);

        var res = await useCase.ExecuteAsync(
            targetName: "Stub3D",
            jobId: "job_gen_auto",
            storageLayout: layout,
            backend: "blender",
            blenderPythonScript: "bpy.ops.mesh.primitive_cone_add()",
            autoIngest: true,
            allowToolDownload: false);

        Assert.True(res.IsSuccess);
        Assert.True(res.Value.AutoIngested);
        Assert.Equal(AssetJobStatus.CandidatesProcessed, res.Value.Job.Status);
        Assert.NotNull(res.Value.Job.ComparisonSheetPath);
        Assert.True(File.Exists(res.Value.Job.ComparisonSheetPath!));
        Assert.Single(res.Value.Job.Candidates!);
        Assert.True(res.Value.Job.Candidates![0].PassedTechnicalGate);
    }

    public static byte[] BuildMinimalPyramidGlb(bool includeTinyPng)
    {
        // 4 vertices * (12 pos + 12 norm + 8 uv) + 12 ushort indices (24 bytes) + optional PNG
        byte[]? pngBytes = null;
        if (includeTinyPng)
        {
            using var bmp = SkiaImageHelpers.CreateRgbaBitmap(4, 4);
            bmp.Erase(new SKColor(70, 180, 240, 255));
            using var img = SKImage.FromBitmap(bmp);
            using var data = img.Encode(SKEncodedImageFormat.Png, 100);
            pngBytes = data.ToArray();
        }

        int posLen = 4 * 12;
        int normLen = 4 * 12;
        int uvLen = 4 * 8;
        int idxLen = 12 * 2;
        int binOffsetIdx = posLen + normLen + uvLen;
        int binOffsetImg = binOffsetIdx + idxLen;
        int rawBinLen = binOffsetImg + (pngBytes?.Length ?? 0);
        int paddedBinLen = (rawBinLen + 3) & ~3;
        var bin = new byte[paddedBinLen];

        (float X, float Y, float Z)[] positions =
        [
            (-0.5f, 0f, -0.5f),
            (0.5f, 0f, -0.5f),
            (0f, 0f, 0.5f),
            (0f, 1f, 0f)
        ];
        (float X, float Y, float Z)[] normals =
        [
            (-0.5f, 0.5f, -0.5f),
            (0.5f, 0.5f, -0.5f),
            (0f, 0.5f, 0.7f),
            (0f, 1f, 0f)
        ];
        (float U, float V)[] uvs = [(0f, 0f), (1f, 0f), (0.5f, 1f), (0.5f, 0.5f)];
        ushort[] indices = [0, 1, 3, 1, 2, 3, 2, 0, 3, 0, 2, 1];

        for (int i = 0; i < 4; i++)
        {
            int pOff = i * 12;
            BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(pOff, 4), positions[i].X);
            BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(pOff + 4, 4), positions[i].Y);
            BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(pOff + 8, 4), positions[i].Z);

            int nOff = posLen + (i * 12);
            BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(nOff, 4), normals[i].X);
            BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(nOff + 4, 4), normals[i].Y);
            BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(nOff + 8, 4), normals[i].Z);

            int uOff = posLen + normLen + (i * 8);
            BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(uOff, 4), uvs[i].U);
            BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(uOff + 4, 4), uvs[i].V);
        }

        for (int i = 0; i < indices.Length; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(binOffsetIdx + (i * 2), 2), indices[i]);
        }

        if (pngBytes != null)
        {
            Buffer.BlockCopy(pngBytes, 0, bin, binOffsetImg, pngBytes.Length);
        }

        string imgBv = pngBytes != null ? $",{{\"buffer\":0,\"byteOffset\":{binOffsetImg},\"byteLength\":{pngBytes.Length}}}" : string.Empty;
        string extraMats = pngBytes != null
            ? ",\"images\":[{\"bufferView\":4,\"mimeType\":\"image/png\"}],\"textures\":[{\"source\":0}],\"materials\":[{\"pbrMetallicRoughness\":{\"baseColorTexture\":{\"index\":0}}}]"
            : string.Empty;
        string json = $"{{\"asset\":{{\"version\":\"2.0\"}},\"buffers\":[{{\"byteLength\":{rawBinLen}}}],\"bufferViews\":[{{\"buffer\":0,\"byteOffset\":0,\"byteLength\":{posLen}}},{{\"buffer\":0,\"byteOffset\":{posLen},\"byteLength\":{normLen}}},{{\"buffer\":0,\"byteOffset\":{posLen + normLen},\"byteLength\":{uvLen}}},{{\"buffer\":0,\"byteOffset\":{binOffsetIdx},\"byteLength\":{idxLen}}}{imgBv}],\"accessors\":[{{\"bufferView\":0,\"componentType\":5126,\"count\":4,\"type\":\"VEC3\"}},{{\"bufferView\":1,\"componentType\":5126,\"count\":4,\"type\":\"VEC3\"}},{{\"bufferView\":2,\"componentType\":5126,\"count\":4,\"type\":\"VEC2\"}},{{\"bufferView\":3,\"componentType\":5123,\"count\":12,\"type\":\"SCALAR\"}}],\"meshes\":[{{\"name\":\"Pyramid\",\"primitives\":[{{\"attributes\":{{\"POSITION\":0,\"NORMAL\":1,\"TEXCOORD_0\":2}},\"indices\":3}}]}}]{extraMats}}}";

        byte[] rawJson = Encoding.UTF8.GetBytes(json);
        int paddedJsonLen = (rawJson.Length + 3) & ~3;
        var paddedJson = new byte[paddedJsonLen];
        Array.Fill(paddedJson, (byte)' ');
        Buffer.BlockCopy(rawJson, 0, paddedJson, 0, rawJson.Length);

        int totalLen = 12 + 8 + paddedJsonLen + 8 + paddedBinLen;
        var glb = new byte[totalLen];
        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(0, 4), 0x46546C67); // glTF
        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(4, 4), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(8, 4), (uint)totalLen);

        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(12, 4), (uint)paddedJsonLen);
        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(16, 4), 0x4E4F534A); // JSON
        Buffer.BlockCopy(paddedJson, 0, glb, 20, paddedJsonLen);

        int binHeaderOffset = 20 + paddedJsonLen;
        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(binHeaderOffset, 4), (uint)paddedBinLen);
        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(binHeaderOffset + 4, 4), 0x004E4942); // BIN
        Buffer.BlockCopy(bin, 0, glb, binHeaderOffset + 8, paddedBinLen);
        return glb;
    }

    private sealed class FakeNoOpSalientRemover : ISalientBackgroundRemover
    {
        public Task<SalientRemovalResult> RemoveBackgroundAsync(
            SKBitmap image,
            AlphaPolicy alphaMode,
            string modelCacheDirectory,
            CancellationToken ct = default) =>
            Task.FromResult(new SalientRemovalResult(false, "Unused in 3D test"));
    }

    private sealed class StubMissingBlenderRunner : IBlenderCliRunner
    {
        public string? DetectBlenderExecutable(string? toolCacheDirectory) => null;

        public Task<BlenderRunResult> NormalizeAndConvertToObjAsync(
            string inputPath,
            string outputObjPath,
            MeshTechnicalSpec spec,
            string? toolCacheDirectory,
            CancellationToken ct = default) =>
            Task.FromResult(new BlenderRunResult(false, null, "Not installed"));

        public Task<string?> EnsureBlenderExecutableAsync(
            string? toolCacheDirectory,
            bool allowDownload,
            CancellationToken ct = default) =>
            Task.FromResult<string?>(null);

        public Task<BlenderRunResult> RunPythonScriptAsync(
            string scriptContent,
            string workingDirectory,
            string? toolCacheDirectory,
            bool allowDownload = false,
            int timeoutSeconds = 90,
            CancellationToken ct = default) =>
            Task.FromResult(new BlenderRunResult(false, null, "Not installed"));
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request, cancellationToken));
    }

    private sealed class Stub3DProvider(string providerId, string meshOutputPath) : I3DAssetGeneratorProvider
    {
        public string ProviderId => providerId;
        public string DisplayName => "Stub 3D Provider";

        public Task<bool> IsAvailableAsync(string toolCacheDirectory, string? endpointOverride = null, CancellationToken ct = default) =>
            Task.FromResult(true);

        public Task<Result<MeshGenerationResult, AssetSynthesisError>> GenerateMeshAsync(MeshGenerationRequest request, CancellationToken ct = default) =>
            Task.FromResult(Result.Ok<MeshGenerationResult, AssetSynthesisError>(
                new MeshGenerationResult(ProviderId, [meshOutputPath], null, "Generated in test stub.")));
    }
}

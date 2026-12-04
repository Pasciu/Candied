using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Candied.Agent;
using Candied.Agent.Mcp;
using Candied.Assets;
using Candied.Infrastructure;
using Candied.Platforms.Unity.Mono;
using Candied.Primitives;
using Candied.Vision;
using Candied.Vision.Analysis;
using Candied.Vision.Models;
using Candied.Vision.Ports;
using Candied.Vision.Protocol;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Candied.Tests.Unit;

public sealed class McpAndAgentWorkbenchTests : IDisposable
{
    private readonly string _tempDir;
    private readonly ServiceProvider _serviceProvider;
    private readonly McpServer _mcpServer;

    public McpAndAgentWorkbenchTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "Candied_McpTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);

        var services = new ServiceCollection();
        services.AddCandiedCoreAndInfrastructure(_tempDir);
        services.AddCandiedAssetSynthesis();
        services.AddVisionInfrastructure();
        services.AddUnityMonoPlatform();
        services.AddTransient<AgentWorkbenchService>();
        services.AddTransient<McpServer>();

        _serviceProvider = services.BuildServiceProvider();
        _mcpServer = _serviceProvider.GetRequiredService<McpServer>();
    }

    public void Dispose()
    {
        _serviceProvider.Dispose();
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
    public async Task McpServer_Initialize_And_ToolsList_ExposeAgnosticAndDynamicPlatformTools()
    {
        string? initResp = await _mcpServer.HandleMessageAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""");
        Assert.NotNull(initResp);
        using (var initDoc = JsonDocument.Parse(initResp))
        {
            var result = initDoc.RootElement.GetProperty("result");
            Assert.Equal("2.0.0", result.GetProperty("serverInfo").GetProperty("version").GetString());
            string instructions = result.GetProperty("instructions").GetString()!;
            Assert.Contains("extract-code", instructions);
            Assert.Contains("unity-add-reference", instructions);
            Assert.Contains("NEVER launch", instructions);
            Assert.Contains("game-close", instructions);
        }

        string? listResp = await _mcpServer.HandleMessageAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
        Assert.NotNull(listResp);
        using (var listDoc = JsonDocument.Parse(listResp))
        {
            var tools = listDoc.RootElement.GetProperty("result").GetProperty("tools");
            var names = new HashSet<string>();
            foreach (var t in tools.EnumerateArray())
            {
                names.Add(t.GetProperty("name").GetString()!);
            }

            // Agnostic v2.0 tools
            Assert.Contains("inspect", names);
            Assert.Contains("extract-code", names);
            Assert.Contains("send-input", names);
            Assert.Contains("capture-clip", names);
            Assert.Contains("request-human-action", names);
            Assert.Contains("get-controls", names);
            Assert.Contains("set-controls", names);
            Assert.Contains("trigger-action", names);
            Assert.Contains("inspect-scene", names);

            // Asset Synthesis tools
            Assert.Contains("analyze-asset-style", names);
            Assert.Contains("manage-asset-profile", names);
            Assert.Contains("prepare-asset-brief", names);
            Assert.Contains("generate-3d-asset", names);
            Assert.Contains("ingest-asset-candidate", names);
            Assert.Contains("review-asset-job", names);
            Assert.Contains("promote-asset", names);

            // Dynamic platform tools from IPlatformToolProvider
            Assert.Contains("unity-add-reference", names);
            Assert.Contains("unity-install-sensor", names);

            // Legacy Unity-coupled names must NOT exist
            Assert.DoesNotContain("decompile", names);
            Assert.DoesNotContain("register-game", names);
            Assert.DoesNotContain("install-bridge", names);
        }
    }

    [Fact]
    public async Task AgentWorkbench_DirectLaunch_SupportsTier1BaseWindowWithoutAllowlistOrSensor_AndAnnotatedClick()
    {
        string fakeRom = Path.Combine(_tempDir, "CrashBandicoot3.iso");
        string fakeEmu = Path.Combine(_tempDir, "pcsx2-qt.exe");
        await File.WriteAllTextAsync(fakeRom, "iso");
        await File.WriteAllTextAsync(fakeEmu, "exe");

        var fakeStudio = new FakeStudioHostClient();
        var controlStore = _serviceProvider.GetRequiredService<IGameControlProfileStore>();
        var workbench = new AgentWorkbenchService(
            storageLayout: new Candied.Core.Models.CandiedStorageLayout(_tempDir),
            studioClient: fakeStudio,
            controlProfileStore: controlStore);

        // 1. Direct launch of Emulator + ROM without any registration allowlist or in-game sensor!
        string launchJson = await workbench.LaunchInStudioAsync(fakeRom, fakeEmu, stabilityTimeoutSeconds: 4);
        using (var doc = JsonDocument.Parse(launchJson))
        {
            Assert.True(doc.RootElement.GetProperty("success").GetBoolean());
            Assert.Equal("BaseWindow", doc.RootElement.GetProperty("visionTier").GetString());
            Assert.Equal("CrashBandicoot3", doc.RootElement.GetProperty("targetName").GetString());
            Assert.Equal(1, fakeStudio.LaunchCallCount);
        }

        // 2. Second launch call for the same target is idempotent (0 additional Studio /launch calls)
        string secondLaunchJson = await workbench.LaunchInStudioAsync(fakeRom, fakeEmu, stabilityTimeoutSeconds: 4);
        using (var doc2 = JsonDocument.Parse(secondLaunchJson))
        {
            Assert.True(doc2.RootElement.GetProperty("success").GetBoolean());
            Assert.Equal(1, fakeStudio.LaunchCallCount);
        }

        // 3. Register semantic control action and trigger it via Tier 1 BaseWindow
        await workbench.SetControlsAsync(
        [
            new Candied.Vision.Controls.ControlActionEntry(
                "SpinAttack",
                "Spin Attack",
                "agent",
                [new Candied.Vision.Controls.InputBinding(Candied.Vision.Controls.InputChannel.Keyboard, Key: "X")])
        ], targetPath: fakeRom, runnerPath: fakeEmu);

        string triggerJson = await workbench.TriggerActionAsync("SpinAttack", fakeRom, fakeEmu);
        using (var trigDoc = JsonDocument.Parse(triggerJson))
        {
            Assert.True(trigDoc.RootElement.GetProperty("success").GetBoolean());
            Assert.Equal("keyboard", trigDoc.RootElement.GetProperty("channel").GetString());
        }

        // 4. Pointer click produces annotated PNG with red click crosshair
        string clickJson = await workbench.SendInputAsync(new VisionInputRequest
        {
            Channel = VisionConstants.ChannelPointer,
            Action = "click",
            X = 16,
            Y = 16
        });
        using (var clickDoc = JsonDocument.Parse(clickJson))
        {
            Assert.True(clickDoc.RootElement.GetProperty("success").GetBoolean());
            string savedMarked = clickDoc.RootElement.GetProperty("screenshotPath").GetString()!;
            Assert.True(File.Exists(savedMarked));
        }

        // 5. Capture multi-frame contact-sheet clip
        string clipJson = await workbench.CaptureClipAsync(mode: "recent_history", durationMs: 2000, frameCount: 4);
        using (var clipDoc = JsonDocument.Parse(clipJson))
        {
            Assert.True(clipDoc.RootElement.GetProperty("success").GetBoolean());
            string sheetPath = clipDoc.RootElement.GetProperty("contactSheetPath").GetString()!;
            Assert.True(File.Exists(sheetPath));
            Assert.Equal(4, clipDoc.RootElement.GetProperty("frameCount").GetInt32());
        }

        // 6. Request Human Co-Pilot verification action
        string humanJson = await workbench.RequestHumanActionAsync(
            title: "Test F8 Overlay",
            instructions: "Open shop with a customer and press F8.",
            checklist: ["Verify recipe match badge"]);
        using (var humanDoc = JsonDocument.Parse(humanJson))
        {
            Assert.True(humanDoc.RootElement.GetProperty("success").GetBoolean());
            Assert.Equal("Completed", humanDoc.RootElement.GetProperty("status").GetString());
            Assert.Equal("Overlay looks crisp at 60 FPS!", humanDoc.RootElement.GetProperty("userNotes").GetString());
            Assert.Equal(1, humanDoc.RootElement.GetProperty("screenshotPaths").GetArrayLength());
        }
    }

    [Fact]
    public async Task AgentWorkbench_AssetSynthesisWorkflow_WithStudioVisualReview_PromotesToUnityMod()
    {
        string gameRoot = Path.Combine(_tempDir, "DemoUnityGame");
        string managedDir = Path.Combine(gameRoot, "DemoUnityGame_Data", "Managed");
        Directory.CreateDirectory(managedDir);
        await File.WriteAllBytesAsync(Path.Combine(managedDir, "Assembly-CSharp.dll"), await File.ReadAllBytesAsync(typeof(Result<,>).Assembly.Location));

        string refPng = Path.Combine(_tempDir, "vanilla_gem.png");
        await File.WriteAllBytesAsync(refPng, new FakeStudioHostClient().NonUniformPngBytes);

        string candidateSvg = Path.Combine(_tempDir, "candidate_gem.svg");
        await File.WriteAllTextAsync(candidateSvg, """
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64">
  <polygon points="32,8 54,32 32,56 10,32" fill="#38BDF8" stroke="#181425" stroke-width="4" />
</svg>
""");

        var fakeStudio = new FakeStudioHostClient();
        var layout = new Candied.Core.Models.CandiedStorageLayout(_tempDir);
        var workbench = new AgentWorkbenchService(
            inspectTargetUseCase: _serviceProvider.GetRequiredService<Candied.Core.UseCases.InspectTargetUseCase>(),
            scaffoldModUseCase: _serviceProvider.GetRequiredService<Candied.Core.UseCases.ScaffoldModUseCase>(),
            platformRegistry: _serviceProvider.GetRequiredService<Candied.Core.Ports.ITargetPlatformRegistry>(),
            storageLayout: layout,
            studioClient: fakeStudio,
            controlProfileStore: _serviceProvider.GetRequiredService<IGameControlProfileStore>(),
            analyzeAssetStyleUseCase: _serviceProvider.GetRequiredService<Candied.Core.UseCases.AnalyzeAssetStyleUseCase>(),
            manageAssetProfileUseCase: _serviceProvider.GetRequiredService<Candied.Core.UseCases.ManageAssetProfileUseCase>(),
            prepareAssetBriefUseCase: _serviceProvider.GetRequiredService<Candied.Core.UseCases.PrepareAssetBriefUseCase>(),
            ingestAssetCandidateUseCase: _serviceProvider.GetRequiredService<Candied.Core.UseCases.IngestAssetCandidateUseCase>(),
            recordAssetReviewUseCase: _serviceProvider.GetRequiredService<Candied.Core.UseCases.RecordAssetReviewUseCase>(),
            promoteAssetUseCase: _serviceProvider.GetRequiredService<Candied.Core.UseCases.PromoteAssetUseCase>(),
            assetJobStore: _serviceProvider.GetRequiredService<Candied.Core.Ports.IAssetJobStore>());

        string scaffoldJson = await workbench.ScaffoldModAsync("GemMod", targetPath: gameRoot);
        string csprojPath;
        using (var scDoc = JsonDocument.Parse(scaffoldJson))
        {
            Assert.True(scDoc.RootElement.GetProperty("success").GetBoolean());
            csprojPath = scDoc.RootElement.GetProperty("manifest").GetProperty("projectFilePath").GetString()!;
        }

        string styleJson = await workbench.AnalyzeAssetStyleAsync(
            "vanilla-gems",
            "Vanilla Gems",
            Candied.Core.Models.StyleMode.Vanilla,
            [refPng],
            targetPath: gameRoot);
        using (var stDoc = JsonDocument.Parse(styleJson))
        {
            Assert.True(stDoc.RootElement.GetProperty("success").GetBoolean());
        }

        string briefJson = await workbench.PrepareAssetBriefAsync(
            "frost_diamond",
            "A faceted frost diamond",
            Candied.Core.Models.StyleMode.Vanilla,
            styleId: "vanilla-gems",
            targetPath: gameRoot);
        string jobId;
        using (var brDoc = JsonDocument.Parse(briefJson))
        {
            Assert.True(brDoc.RootElement.GetProperty("success").GetBoolean());
            jobId = brDoc.RootElement.GetProperty("jobId").GetString()!;
        }

        string ingestJson = await workbench.IngestAssetCandidateAsync(jobId, [candidateSvg], targetPath: gameRoot);
        using (var inDoc = JsonDocument.Parse(ingestJson))
        {
            Assert.True(inDoc.RootElement.GetProperty("success").GetBoolean());
            Assert.True(File.Exists(inDoc.RootElement.GetProperty("comparisonSheetPath").GetString()!));
        }

        string reviewJson = await workbench.ReviewAssetJobAsync(jobId, reviewMode: "studio", targetPath: gameRoot);
        using (var rvDoc = JsonDocument.Parse(reviewJson))
        {
            Assert.True(rvDoc.RootElement.GetProperty("success").GetBoolean());
            Assert.Equal("studio_human", rvDoc.RootElement.GetProperty("reviewChannel").GetString());
            Assert.Equal("cand_0", rvDoc.RootElement.GetProperty("selectedChoiceId").GetString());
        }

        string promoteJson = await workbench.PromoteAssetAsync(jobId, csprojPath, targetPath: gameRoot);
        using (var prDoc = JsonDocument.Parse(promoteJson))
        {
            Assert.True(prDoc.RootElement.GetProperty("success").GetBoolean());
            string outPng = prDoc.RootElement.GetProperty("bakeReport").GetProperty("primaryAssetOutputPath").GetString()!;
            Assert.True(File.Exists(outPng));
        }
    }

    [Fact]
    public async Task AgentWorkbench_3DMeshAssetWorkflow_WithStudioVisualReview_PromotesObjToUnityMod()
    {
        string gameRoot = Path.Combine(_tempDir, "Demo3DGame");
        string managedDir = Path.Combine(gameRoot, "Demo3DGame_Data", "Managed");
        Directory.CreateDirectory(managedDir);
        await File.WriteAllBytesAsync(Path.Combine(managedDir, "Assembly-CSharp.dll"), await File.ReadAllBytesAsync(typeof(Result<,>).Assembly.Location));

        string glbPath = Path.Combine(_tempDir, "candidate_relic.glb");
        await File.WriteAllBytesAsync(glbPath, Mesh3DPipelineTests.BuildMinimalPyramidGlb(includeTinyPng: true));

        var fakeStudio = new FakeStudioHostClient();
        var layout = new Candied.Core.Models.CandiedStorageLayout(_tempDir);
        var workbench = new AgentWorkbenchService(
            inspectTargetUseCase: _serviceProvider.GetRequiredService<Candied.Core.UseCases.InspectTargetUseCase>(),
            scaffoldModUseCase: _serviceProvider.GetRequiredService<Candied.Core.UseCases.ScaffoldModUseCase>(),
            platformRegistry: _serviceProvider.GetRequiredService<Candied.Core.Ports.ITargetPlatformRegistry>(),
            storageLayout: layout,
            studioClient: fakeStudio,
            controlProfileStore: _serviceProvider.GetRequiredService<IGameControlProfileStore>(),
            analyzeAssetStyleUseCase: _serviceProvider.GetRequiredService<Candied.Core.UseCases.AnalyzeAssetStyleUseCase>(),
            manageAssetProfileUseCase: _serviceProvider.GetRequiredService<Candied.Core.UseCases.ManageAssetProfileUseCase>(),
            prepareAssetBriefUseCase: _serviceProvider.GetRequiredService<Candied.Core.UseCases.PrepareAssetBriefUseCase>(),
            ingestAssetCandidateUseCase: _serviceProvider.GetRequiredService<Candied.Core.UseCases.IngestAssetCandidateUseCase>(),
            recordAssetReviewUseCase: _serviceProvider.GetRequiredService<Candied.Core.UseCases.RecordAssetReviewUseCase>(),
            promoteAssetUseCase: _serviceProvider.GetRequiredService<Candied.Core.UseCases.PromoteAssetUseCase>(),
            assetJobStore: _serviceProvider.GetRequiredService<Candied.Core.Ports.IAssetJobStore>());

        string scaffoldJson = await workbench.ScaffoldModAsync("Relic3DMod", targetPath: gameRoot);
        string csprojPath;
        using (var scDoc = JsonDocument.Parse(scaffoldJson))
        {
            Assert.True(scDoc.RootElement.GetProperty("success").GetBoolean());
            csprojPath = scDoc.RootElement.GetProperty("manifest").GetProperty("projectFilePath").GetString()!;
        }

        var spec3D = new Candied.Core.Models.AssetTechnicalSpec(
            Kind: Candied.Core.Models.AssetKind.Mesh3D,
            TargetWidth: 512,
            TargetHeight: 512,
            AlphaMode: Candied.Core.Models.AlphaPolicy.Opaque,
            MeshSpec: new Candied.Core.Models.MeshTechnicalSpec(
                TargetScaleMeters: 1.5f,
                PreferredShaderHint: "Universal Render Pipeline/Lit",
                UseBlenderCliIfAvailable: false));

        string briefJson = await workbench.PrepareAssetBriefAsync(
            "crystal_pyramid",
            "A faceted glowing crystal pyramid relic",
            Candied.Core.Models.StyleMode.Free,
            technicalSpecOverride: spec3D,
            targetPath: gameRoot);
        string jobId;
        using (var brDoc = JsonDocument.Parse(briefJson))
        {
            Assert.True(brDoc.RootElement.GetProperty("success").GetBoolean());
            jobId = brDoc.RootElement.GetProperty("jobId").GetString()!;
        }

        string ingestJson = await workbench.IngestAssetCandidateAsync(jobId, [glbPath], targetPath: gameRoot);
        using (var inDoc = JsonDocument.Parse(ingestJson))
        {
            Assert.True(inDoc.RootElement.GetProperty("success").GetBoolean());
            Assert.True(File.Exists(inDoc.RootElement.GetProperty("comparisonSheetPath").GetString()!));
        }

        string reviewJson = await workbench.ReviewAssetJobAsync(jobId, reviewMode: "studio", targetPath: gameRoot);
        using (var rvDoc = JsonDocument.Parse(reviewJson))
        {
            Assert.True(rvDoc.RootElement.GetProperty("success").GetBoolean());
            Assert.Equal("studio_human", rvDoc.RootElement.GetProperty("reviewChannel").GetString());
        }

        string promoteJson = await workbench.PromoteAssetAsync(jobId, csprojPath, targetPath: gameRoot);
        using (var prDoc = JsonDocument.Parse(promoteJson))
        {
            Assert.True(prDoc.RootElement.GetProperty("success").GetBoolean());
            string outObj = prDoc.RootElement.GetProperty("bakeReport").GetProperty("primaryAssetOutputPath").GetString()!;
            Assert.EndsWith(".obj", outObj, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(outObj));
        }
    }

    [Fact]
    public async Task AgentWorkbench_Vanilla3DObservation_ToLocalHttpGeneration_Review_AndPromote_WorksEndToEnd()
    {
        string gameRoot = Path.Combine(_tempDir, "DemoVanilla3D");
        string managedDir = Path.Combine(gameRoot, "DemoVanilla3D_Data", "Managed");
        Directory.CreateDirectory(managedDir);
        await File.WriteAllBytesAsync(Path.Combine(managedDir, "Assembly-CSharp.dll"), await File.ReadAllBytesAsync(typeof(Result<,>).Assembly.Location));

        // 1. Extracted vanilla 3D .obj asset + concept 2D PNG
        string vanillaObj = Path.Combine(_tempDir, "vanilla_totem.obj");
        await File.WriteAllTextAsync(vanillaObj, """
v -0.5 0 -0.5
v 0.5 0 -0.5
v 0 2 0.5
vt 0 0
vt 1 0
vt 0.5 1
vn 0 0.4 -0.9
vn 0 0.4 -0.9
vn 0 0.4 -0.9
f 1/1/1 2/2/2 3/3/3
""");
        string conceptPng = Path.Combine(_tempDir, "concept_totem.png");
        await File.WriteAllBytesAsync(conceptPng, new FakeStudioHostClient().NonUniformPngBytes);

        // Spin up a real localhost loopback HTTP listener mocking a local GPU Hunyuan3D/ComfyUI endpoint
        using var listener = new System.Net.HttpListener();
        int port = GetFreeLoopbackPort();
        string endpoint = $"http://127.0.0.1:{port}/generate";
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        byte[] glbResponse = Mesh3DPipelineTests.BuildMinimalPyramidGlb(includeTinyPng: true);
        _ = Task.Run(async () =>
        {
            var ctx = await listener.GetContextAsync();
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "model/gltf-binary";
            ctx.Response.ContentLength64 = glbResponse.Length;
            await ctx.Response.OutputStream.WriteAsync(glbResponse);
            ctx.Response.Close();
        });

        var fakeStudio = new FakeStudioHostClient();
        var layout = new Candied.Core.Models.CandiedStorageLayout(_tempDir);
        var workbench = new AgentWorkbenchService(
            inspectTargetUseCase: _serviceProvider.GetRequiredService<Candied.Core.UseCases.InspectTargetUseCase>(),
            scaffoldModUseCase: _serviceProvider.GetRequiredService<Candied.Core.UseCases.ScaffoldModUseCase>(),
            platformRegistry: _serviceProvider.GetRequiredService<Candied.Core.Ports.ITargetPlatformRegistry>(),
            storageLayout: layout,
            studioClient: fakeStudio,
            controlProfileStore: _serviceProvider.GetRequiredService<IGameControlProfileStore>(),
            analyzeAssetStyleUseCase: _serviceProvider.GetRequiredService<Candied.Core.UseCases.AnalyzeAssetStyleUseCase>(),
            manageAssetProfileUseCase: _serviceProvider.GetRequiredService<Candied.Core.UseCases.ManageAssetProfileUseCase>(),
            prepareAssetBriefUseCase: _serviceProvider.GetRequiredService<Candied.Core.UseCases.PrepareAssetBriefUseCase>(),
            ingestAssetCandidateUseCase: _serviceProvider.GetRequiredService<Candied.Core.UseCases.IngestAssetCandidateUseCase>(),
            recordAssetReviewUseCase: _serviceProvider.GetRequiredService<Candied.Core.UseCases.RecordAssetReviewUseCase>(),
            promoteAssetUseCase: _serviceProvider.GetRequiredService<Candied.Core.UseCases.PromoteAssetUseCase>(),
            assetJobStore: _serviceProvider.GetRequiredService<Candied.Core.Ports.IAssetJobStore>(),
            generate3DAssetUseCase: _serviceProvider.GetRequiredService<Candied.Core.UseCases.Generate3DAssetUseCase>());

        string scaffoldJson = await workbench.ScaffoldModAsync("Totem3DMod", targetPath: gameRoot);
        string csprojPath = JsonDocument.Parse(scaffoldJson).RootElement.GetProperty("manifest").GetProperty("projectFilePath").GetString()!;

        // 2. Analyze extracted vanilla 3D .obj -> renders turnaround PNG + extracts MeshStyleDna!
        string styleJson = await workbench.AnalyzeAssetStyleAsync(
            "vanilla-totems",
            "Vanilla Totems",
            Candied.Core.Models.StyleMode.Vanilla,
            [vanillaObj],
            targetPath: gameRoot);
        using (var stDoc = JsonDocument.Parse(styleJson))
        {
            Assert.True(stDoc.RootElement.GetProperty("success").GetBoolean());
            var sp = stDoc.RootElement.GetProperty("styleProfile");
            Assert.Equal(1, sp.GetProperty("meshStyleDna").GetProperty("typicalTriangleCount").GetInt32());
            Assert.True(File.Exists(sp.GetProperty("referenceImagePaths")[0].GetString()!));
        }

        // 3. Prepare Mesh3D Vanilla brief (inherits scale & budget from MeshStyleDna)
        var spec3D = new Candied.Core.Models.AssetTechnicalSpec(
            Kind: Candied.Core.Models.AssetKind.Mesh3D,
            TargetWidth: 512,
            TargetHeight: 512,
            AlphaMode: Candied.Core.Models.AlphaPolicy.Opaque);
        string briefJson = await workbench.PrepareAssetBriefAsync(
            "frost_totem",
            "A carved frost pyramid totem",
            Candied.Core.Models.StyleMode.Vanilla,
            styleId: "vanilla-totems",
            technicalSpecOverride: spec3D,
            targetPath: gameRoot);
        string jobId;
        using (var brDoc = JsonDocument.Parse(briefJson))
        {
            Assert.True(brDoc.RootElement.GetProperty("success").GetBoolean());
            jobId = brDoc.RootElement.GetProperty("jobId").GetString()!;
            Assert.Contains("3D Vanilla Style DNA", brDoc.RootElement.GetProperty("brief").GetProperty("structuredPromptGuidance").GetString()!);
        }

        // 4. Single-step generate-3d-asset with autoIngest=true against local_http
        string genJson = await workbench.Generate3DAssetAsync(
            jobId: jobId,
            backend: "local_http",
            sourceConceptImagePath: conceptPng,
            localEndpoint: endpoint,
            autoIngest: true,
            targetPath: gameRoot);
        using (var genDoc = JsonDocument.Parse(genJson))
        {
            Assert.True(genDoc.RootElement.GetProperty("success").GetBoolean());
            Assert.Equal("local_http", genDoc.RootElement.GetProperty("backendUsed").GetString());
            Assert.True(genDoc.RootElement.GetProperty("autoIngested").GetBoolean());
            Assert.True(File.Exists(genDoc.RootElement.GetProperty("comparisonSheetPath").GetString()!));
        }

        // 5. Self-approval without humanConfirmedInChat is rejected, and unapproved promote is blocked
        string deniedSelfApprove = await workbench.ReviewAssetJobAsync(jobId, decision: "approve", targetPath: gameRoot);
        Assert.False(JsonDocument.Parse(deniedSelfApprove).RootElement.GetProperty("success").GetBoolean());

        string blockedPromote = await workbench.PromoteAssetAsync(jobId, csprojPath, targetPath: gameRoot);
        Assert.False(JsonDocument.Parse(blockedPromote).RootElement.GetProperty("success").GetBoolean());

        // Studio human review + Promote
        string reviewJson = await workbench.ReviewAssetJobAsync(jobId, reviewMode: "studio", targetPath: gameRoot);
        Assert.True(JsonDocument.Parse(reviewJson).RootElement.GetProperty("success").GetBoolean());

        string promoteJson = await workbench.PromoteAssetAsync(jobId, csprojPath, targetPath: gameRoot);
        using (var prDoc = JsonDocument.Parse(promoteJson))
        {
            Assert.True(prDoc.RootElement.GetProperty("success").GetBoolean());
            Assert.EndsWith(".obj", prDoc.RootElement.GetProperty("bakeReport").GetProperty("primaryAssetOutputPath").GetString()!, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static int GetFreeLoopbackPort()
    {
        using var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        return ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
    }

    private sealed class FakeStudioHostClient : IStudioHostClient
    {
        private readonly byte[] _nonUniformPng;
        public byte[] NonUniformPngBytes => _nonUniformPng;
        public int LaunchCallCount { get; private set; }
        public WindowLaunchSpec? ActiveSpec { get; private set; }

        public FakeStudioHostClient()
        {
            byte[] rgba = new byte[32 * 32 * 4];
            for (int i = 0; i < rgba.Length; i += 4)
            {
                rgba[i] = (byte)(i % 251);
                rgba[i + 1] = 100;
                rgba[i + 2] = 180;
                rgba[i + 3] = 255;
            }

            _nonUniformPng = PurePngDecoder.EncodeRgbaToPng(rgba, 32, 32);
        }

        public Task<StudioSessionInfo?> GetCurrentSessionAsync(CancellationToken ct = default) =>
            Task.FromResult<StudioSessionInfo?>(new StudioSessionInfo(Environment.ProcessId, 19000, "tok", ActiveSpec?.TargetName, 555, null, null));

        public Task<Result<StudioSessionInfo, string>> EnsureStudioRunningAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Ok<StudioSessionInfo, string>(new StudioSessionInfo(Environment.ProcessId, 19000, "tok", ActiveSpec?.TargetName, 555, null, null)));

        public Task<Result<StudioStatusInfo, string>> GetStatusAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Ok<StudioStatusInfo, string>(BuildStatus()));

        public Task<Result<StudioStatusInfo, string>> LaunchTargetAsync(WindowLaunchSpec spec, CancellationToken ct = default)
        {
            LaunchCallCount++;
            ActiveSpec = spec;
            return Task.FromResult(Result.Ok<StudioStatusInfo, string>(BuildStatus()));
        }

        public Task<Result<bool, string>> CloseTargetAsync(CancellationToken ct = default)
        {
            ActiveSpec = null;
            return Task.FromResult(Result.Ok<bool, string>(true));
        }

        public Task<Result<VisionFrame, VisionError>> CaptureScreenshotAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Ok<VisionFrame, VisionError>(new VisionFrame(_nonUniformPng, false, 32, 32, VisionTier.BaseWindow)));

        public Task<Result<VisionInputResponse, VisionError>> SendInputAsync(VisionInputRequest request, CancellationToken ct = default) =>
            Task.FromResult(Result.Ok<VisionInputResponse, VisionError>(new VisionInputResponse
            {
                Success = true,
                Channel = request.Channel,
                Action = request.Action,
                HitPointX = request.X ?? 0,
                HitPointY = request.Y ?? 0,
                Message = "[BaseWindow] Dispatched"
            }));

        public Task<Result<HumanTaskResult, VisionError>> RequestHumanActionAsync(HumanTaskRequest request, CancellationToken ct = default) =>
            Task.FromResult(Result.Ok<HumanTaskResult, VisionError>(new HumanTaskResult(
                Status: HumanTaskOutcomeStatus.Completed,
                UserNotes: "Overlay looks crisp at 60 FPS!",
                CapturedScreenshotsPng: [_nonUniformPng],
                ActiveVisionTier: VisionTier.BaseWindow,
                ElapsedMs: 4200)));

        public Task<Result<VisualReviewResult, VisionError>> RequestVisualReviewAsync(VisualReviewRequest request, CancellationToken ct = default) =>
            Task.FromResult(Result.Ok<VisualReviewResult, VisionError>(new VisualReviewResult(
                Status: VisualReviewOutcomeStatus.Selected,
                SelectedChoiceId: request.Choices.Count > 0 ? request.Choices[0].Id : "cand_0",
                SelectedChoiceLabel: request.Choices.Count > 0 ? request.Choices[0].Label : "Approva 1",
                UserNotes: "Looks cohesive with vanilla gems",
                ElapsedMs: 1200)));

        public Task<Result<ClipCaptureResult, VisionError>> CaptureClipAsync(ClipCaptureRequest request, CancellationToken ct = default)
        {
            var frames = new List<ClipFrameEntry>
            {
                new(_nonUniformPng, -1500, "#1 -1.5S"),
                new(_nonUniformPng, -1000, "#2 -1.0S"),
                new(_nonUniformPng, -500, "#3 -0.5S"),
                new(_nonUniformPng, 0, "#4 0.0S")
            };
            byte[] sheet = PurePngContactSheetBuilder.BuildContactSheet(
                frames.ConvertAll(f => (f.PngBytes, f.Label)),
                out int w,
                out int h,
                maxTileWidth: 120,
                columns: 2);
            return Task.FromResult(Result.Ok<ClipCaptureResult, VisionError>(new ClipCaptureResult(
                sheet,
                frames,
                2,
                w,
                h,
                VisionTier.BaseWindow,
                1500)));
        }

        private StudioStatusInfo BuildStatus() => new(
            StudioPid: Environment.ProcessId,
            IsRunning: ActiveSpec != null,
            ActiveTargetName: ActiveSpec?.TargetName,
            ActiveTargetPath: ActiveSpec?.TargetPath,
            ActiveRunnerPath: ActiveSpec?.RunnerPath,
            TargetPid: ActiveSpec != null ? 555 : null,
            SensorPort: null,
            EmbeddingMode: "SetParent (Win32)",
            ActiveVisionTier: ActiveSpec != null ? VisionTier.BaseWindow : VisionTier.None,
            IsSensorConnected: false,
            Window: new StudioWindowInfo(1001, true, "Normal", "Visible", 10, 10, 1290, 730, 1280, 720, true, true));
    }
}

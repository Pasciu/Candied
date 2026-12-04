using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Candied.Core.Models;
using Candied.Core.Ports;
using Candied.Infrastructure;
using Candied.Platforms.Unity.Mono;
using Candied.Platforms.Unity.Shared.Internal.Assets;
using Candied.Primitives;
using Candied.Vision;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Xunit;

namespace Candied.Tests.Integration;

public sealed class UnityAssetIntegrationTests : IDisposable
{
    private readonly string _tempDir;
    private readonly ServiceProvider _sp;
    private readonly CandiedStorageLayout _layout;

    public UnityAssetIntegrationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "Candied_UnityAssetInt_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _layout = new CandiedStorageLayout(_tempDir);

        var services = new ServiceCollection();
        services.AddCandiedCoreAndInfrastructure(_tempDir);
        services.AddVisionInfrastructure();
        services.AddUnityMonoPlatform();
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
    public async Task BakeAssetIntoScaffoldedUnityMonoMod_WritesManifestCsprojAndZeroDepAssetLoader()
    {
        string gameRoot = Path.Combine(_tempDir, "TestGame");
        string managedDir = Path.Combine(gameRoot, "TestGame_Data", "Managed");
        Directory.CreateDirectory(managedDir);
        await File.WriteAllBytesAsync(Path.Combine(managedDir, "Assembly-CSharp.dll"), await File.ReadAllBytesAsync(typeof(Result<,>).Assembly.Location));
        await File.WriteAllBytesAsync(Path.Combine(managedDir, "UnityEngine.ImageConversionModule.dll"), [0, 1, 2]);

        var registry = _sp.GetRequiredService<ITargetPlatformRegistry>();
        var inspectRes = await registry.InspectTargetAsync(gameRoot, null, _layout);
        Assert.True(inspectRes.IsSuccess);
        var target = inspectRes.Value;

        var platform = registry.GetPlatformById("unity.mono")!;
        Assert.NotNull(platform.AssetIntegration);
        Assert.Contains(PlatformCapability.AssetIntegration, target.Capabilities);

        string modOutput = _layout.GetModProjectDir("AlchemyAssetsMod");
        var scaffoldRes = await platform.ModWorkspace!.ScaffoldModAsync(new ModScaffoldSpec(
            ModName: "AlchemyAssetsMod",
            ModId: new ModId("com.candied.alchemyassets"),
            Version: "1.0.0",
            OutputDirectory: modOutput,
            Target: target,
            IncludeAssetPipeline: false));

        Assert.True(scaffoldRes.IsSuccess);

        string primaryPng = Path.Combine(_tempDir, "processed_0.png");
        string normalPng = Path.Combine(_tempDir, "cand_0_normal_map.png");
        SaveTinyPng(primaryPng, 64, 64);
        SaveTinyPng(normalPng, 64, 64);

        var spec = new AssetTechnicalSpec(
            Kind: AssetKind.UiNineSlice,
            TargetWidth: 64,
            TargetHeight: 64,
            AlphaMode: AlphaPolicy.SmoothAlpha,
            Sampling: SamplingPolicy.PixelNearest,
            Framing: new AssetFramingSpec(
                PaddingRatio: 0.05f,
                PivotX: 0.25f,
                PivotY: 0.75f,
                NineSliceLeft: 6f,
                NineSliceBottom: 6f,
                NineSliceRight: 6f,
                NineSliceTop: 6f),
            EngineMetadata: new Dictionary<string, string>
            {
                ["pixelsPerUnit"] = "32",
                ["filterMode"] = "Point",
                ["wrapMode"] = "Clamp",
                ["colorSpace"] = "sRGB"
            });

        var bakeRes = await platform.AssetIntegration.BakeAssetIntoModAsync(new AssetBakeRequest(
            Target: target,
            ModProjectOrDirectory: scaffoldRes.Value.ProjectFilePath,
            AssetId: "ornate_panel",
            ProcessedImagePath: primaryPng,
            TechnicalSpec: spec,
            InjectionMode: AssetInjectionMode.ReplaceExisting,
            ReplaceTargetAssetName: "VanillaPanel",
            DerivedOutputPaths: new Dictionary<string, string> { ["normal_map"] = normalPng }));

        Assert.True(bakeRes.IsSuccess);
        Assert.True(File.Exists(bakeRes.Value.PrimaryAssetOutputPath));
        Assert.True(File.Exists(bakeRes.Value.ManifestPath));
        Assert.NotNull(bakeRes.Value.LoaderHelperPath);

        string manifestJson = await File.ReadAllTextAsync(bakeRes.Value.ManifestPath);
        using (var doc = JsonDocument.Parse(manifestJson))
        {
            var entry = doc.RootElement.GetProperty("entries")[0];
            Assert.Equal("ornate_panel", entry.GetProperty("id").GetString());
            Assert.Equal(32f, entry.GetProperty("pixelsPerUnit").GetSingle());
            Assert.Equal(0.25f, entry.GetProperty("pivotX").GetSingle());
            Assert.Equal(6f, entry.GetProperty("borderLeft").GetSingle());
            Assert.Equal("Point", entry.GetProperty("filterMode").GetString());
            Assert.Equal("ReplaceExisting", entry.GetProperty("injectionMode").GetString());
            Assert.Equal("VanillaPanel", entry.GetProperty("replaceTargetAssetName").GetString());
        }

        string csprojXml = await File.ReadAllTextAsync(scaffoldRes.Value.ProjectFilePath);
        Assert.Contains(@"Assets\**", csprojXml);
        Assert.Contains("UnityEngine.ImageConversionModule", csprojXml);

        string loaderCode = await File.ReadAllTextAsync(bakeRes.Value.LoaderHelperPath!);
        Assert.DoesNotContain("System.Text.Json", loaderCode);
        Assert.DoesNotContain("JsonUtility", loaderCode);
        Assert.Contains("LoadSprite", loaderCode);
        Assert.Contains("LoadTexture", loaderCode);
        Assert.Contains("LoadDerivedTexture", loaderCode);
        Assert.Contains("GetReplacementEntries", loaderCode);
        Assert.Contains("LoadMesh", loaderCode);
        Assert.Contains("LoadMaterial", loaderCode);
        Assert.Contains("CreateMeshObject", loaderCode);
    }

    [Fact]
    public void UnityMeshBinaryDecoder_DecodesVertexStreamsAndSubMeshesToWavefrontObj()
    {
        // 3 vertices: Pos(Float32x3 @ off 0) + Norm(Float32x3 @ off 12) + UV(Float32x2 @ off 24) => stride 32 bytes
        var channels = new List<UnityVertexChannelInfo>
        {
            new(0, 0, 0, 3),  // Position
            new(0, 12, 0, 3), // Normal
            new(0, 0, 0, 0),  // Tangent
            new(0, 0, 0, 0),  // Color
            new(0, 24, 0, 2)  // TexCoord0
        };

        var vBytes = new byte[3 * 32];
        void WriteVert(int idx, float px, float py, float pz, float nx, float ny, float nz, float u, float v)
        {
            int o = idx * 32;
            BinaryPrimitives.WriteSingleLittleEndian(vBytes.AsSpan(o + 0, 4), px);
            BinaryPrimitives.WriteSingleLittleEndian(vBytes.AsSpan(o + 4, 4), py);
            BinaryPrimitives.WriteSingleLittleEndian(vBytes.AsSpan(o + 8, 4), pz);
            BinaryPrimitives.WriteSingleLittleEndian(vBytes.AsSpan(o + 12, 4), nx);
            BinaryPrimitives.WriteSingleLittleEndian(vBytes.AsSpan(o + 16, 4), ny);
            BinaryPrimitives.WriteSingleLittleEndian(vBytes.AsSpan(o + 20, 4), nz);
            BinaryPrimitives.WriteSingleLittleEndian(vBytes.AsSpan(o + 24, 4), u);
            BinaryPrimitives.WriteSingleLittleEndian(vBytes.AsSpan(o + 28, 4), v);
        }

        WriteVert(0, 0f, 0f, 0f, 0f, 1f, 0f, 0f, 0f);
        WriteVert(1, 1f, 0f, 0f, 0f, 1f, 0f, 1f, 0f);
        WriteVert(2, 0.5f, 1f, 0f, 0f, 1f, 0f, 0.5f, 1f);

        var idxBytes = new byte[6];
        BinaryPrimitives.WriteUInt16LittleEndian(idxBytes.AsSpan(0, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(idxBytes.AsSpan(2, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(idxBytes.AsSpan(4, 2), 2);

        var decoded = UnityMeshBinaryDecoder.DecodeMesh(
            "RuneShard",
            3,
            channels,
            vBytes,
            idxBytes,
            indexFormat: 0,
            [new UnitySubMeshSlice(0u, 3u, 0)]);

        Assert.Equal(3, decoded.Positions.Count);
        Assert.Equal(3, decoded.Normals.Count);
        Assert.Equal(3, decoded.Uvs.Count);
        Assert.Single(decoded.Triangles);

        string obj = UnityMeshBinaryDecoder.WriteWavefrontObj(decoded);
        Assert.Contains("o RuneShard", obj);
        Assert.Contains("f 1/1/1 2/2/2 3/3/3", obj);
    }

    [Fact]
    public async Task Bake3DMeshAssetIntoScaffoldedUnityMonoMod_WritesObjDerivedTexturesAndManifestV2()
    {
        string gameRoot = Path.Combine(_tempDir, "Test3DGame");
        string managedDir = Path.Combine(gameRoot, "Test3DGame_Data", "Managed");
        Directory.CreateDirectory(managedDir);
        await File.WriteAllBytesAsync(Path.Combine(managedDir, "Assembly-CSharp.dll"), await File.ReadAllBytesAsync(typeof(Result<,>).Assembly.Location));

        var registry = _sp.GetRequiredService<ITargetPlatformRegistry>();
        var target = (await registry.InspectTargetAsync(gameRoot, null, _layout)).Value;
        var platform = registry.GetPlatformById("unity.mono")!;

        var scaffold = (await platform.ModWorkspace!.ScaffoldModAsync(new ModScaffoldSpec(
            "Props3DMod",
            new ModId("com.candied.props3d"),
            "1.0.0",
            _layout.GetModProjectDir("Props3DMod"),
            target))).Value;

        string objPath = Path.Combine(_tempDir, "processed_0.obj");
        await File.WriteAllTextAsync(objPath, "v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
        string albedoPath = Path.Combine(_tempDir, "cand_0_albedo.png");
        SaveTinyPng(albedoPath, 32, 32);

        var spec = new AssetTechnicalSpec(
            Kind: AssetKind.Mesh3D,
            TargetWidth: 512,
            TargetHeight: 512,
            AlphaMode: AlphaPolicy.Opaque,
            Sampling: SamplingPolicy.Mipmapped,
            MeshSpec: new MeshTechnicalSpec(
                TargetScaleMeters: 1.75f,
                PreferredShaderHint: "Universal Render Pipeline/Lit",
                BaseColorHex: "#D4AF37",
                Metallic: 0.8f,
                Smoothness: 0.65f));

        var bakeRes = await platform.AssetIntegration!.BakeAssetIntoModAsync(new AssetBakeRequest(
            target,
            scaffold.ProjectFilePath,
            "golden_chalice",
            objPath,
            spec,
            DerivedOutputPaths: new Dictionary<string, string> { ["albedo"] = albedoPath }));

        Assert.True(bakeRes.IsSuccess);
        Assert.EndsWith(".obj", bakeRes.Value.PrimaryAssetOutputPath, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(bakeRes.Value.PrimaryAssetOutputPath));

        string manifestJson = await File.ReadAllTextAsync(bakeRes.Value.ManifestPath);
        using var doc = JsonDocument.Parse(manifestJson);
        Assert.Equal(2, doc.RootElement.GetProperty("schemaVersion").GetInt32());
        var entry = doc.RootElement.GetProperty("entries")[0];
        Assert.Equal("Mesh3D", entry.GetProperty("kind").GetString());
        Assert.Equal("golden_chalice/golden_chalice.obj", entry.GetProperty("relativePath").GetString());
        Assert.Equal("Universal Render Pipeline/Lit", entry.GetProperty("shaderHint").GetString());
        Assert.Equal("#D4AF37", entry.GetProperty("baseColorHex").GetString());
        Assert.Equal(1.75f, entry.GetProperty("scaleMeters").GetSingle());
    }

    [Fact]
    public void UnityMeshBinaryDecoder_DecodesUnity6PackedChannelDimensionsAndFloat16Attributes()
    {
        // Unity 6 packs extra flags into upper bits of channel.dimension (e.g. normal dimension = 52 -> 52 & 0x0F = 4).
        // Layout per vertex (32 bytes): pos Float32x3 @0 (12B), norm Float16x4 @12 (8B), tangent Float16x4 @20 (8B), uv0 Float16x2 @28 (4B).
        const int stride = 32;
        byte[] vtxBytes = new byte[stride * 3];

        void WriteVert(int idx, float px, float py, float pz, float nx, float ny, float nz, float u, float v)
        {
            int o = idx * stride;
            BinaryPrimitives.WriteSingleLittleEndian(vtxBytes.AsSpan(o + 0, 4), px);
            BinaryPrimitives.WriteSingleLittleEndian(vtxBytes.AsSpan(o + 4, 4), py);
            BinaryPrimitives.WriteSingleLittleEndian(vtxBytes.AsSpan(o + 8, 4), pz);
            BinaryPrimitives.WriteUInt16LittleEndian(vtxBytes.AsSpan(o + 12, 2), BitConverter.HalfToUInt16Bits((Half)nx));
            BinaryPrimitives.WriteUInt16LittleEndian(vtxBytes.AsSpan(o + 14, 2), BitConverter.HalfToUInt16Bits((Half)ny));
            BinaryPrimitives.WriteUInt16LittleEndian(vtxBytes.AsSpan(o + 16, 2), BitConverter.HalfToUInt16Bits((Half)nz));
            BinaryPrimitives.WriteUInt16LittleEndian(vtxBytes.AsSpan(o + 28, 2), BitConverter.HalfToUInt16Bits((Half)u));
            BinaryPrimitives.WriteUInt16LittleEndian(vtxBytes.AsSpan(o + 30, 2), BitConverter.HalfToUInt16Bits((Half)v));
        }

        WriteVert(0, 0f, 0f, 0f, 0f, 1f, 0f, 0f, 0f);
        WriteVert(1, 1f, 0f, 0f, 0f, 1f, 0f, 1f, 0f);
        WriteVert(2, 0f, 1f, 0f, 0f, 1f, 0f, 0f, 1f);

        byte[] idxBytes = new byte[6];
        BinaryPrimitives.WriteUInt16LittleEndian(idxBytes.AsSpan(0, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(idxBytes.AsSpan(2, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(idxBytes.AsSpan(4, 2), 2);

        var channels = new[]
        {
            new UnityVertexChannelInfo(0, 0, 0, 3),
            new UnityVertexChannelInfo(0, 12, 1, 52),
            new UnityVertexChannelInfo(0, 20, 1, 4),
            new UnityVertexChannelInfo(0, 0, 0, 0),
            new UnityVertexChannelInfo(0, 28, 1, 2)
        };

        var decoded = UnityMeshBinaryDecoder.DecodeMesh(
            "Unity6Doll",
            3,
            channels,
            vtxBytes,
            idxBytes,
            indexFormat: 0,
            [new UnitySubMeshSlice(0, 3, 0)]);

        Assert.Equal(3, decoded.Positions.Count);
        Assert.Equal(3, decoded.Normals.Count);
        Assert.Equal(3, decoded.Uvs.Count);
        Assert.Single(decoded.Triangles);
        Assert.Equal(1f, decoded.Normals[0].Y, precision: 2);
        Assert.Equal(1f, decoded.Uvs[1].U, precision: 2);
    }

    private static void SaveTinyPng(string path, int w, int h)
    {
        using var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        bmp.Erase(new SKColor(180, 90, 40, 255));
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        using var fs = File.Open(path, FileMode.Create, FileAccess.Write, FileShare.None);
        data.SaveTo(fs);
    }
}

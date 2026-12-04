# Modules: Unity Platform Family (`Unity.Shared`, `Unity.Mono`, `VisionSensors.UnityMono`)

## 1. Vertical Platform Slice Overview

In Candied's multi-platform architecture, all Unity-specific logic is isolated inside dedicated platform and sensor assemblies so `Candied.Core`, `Candied.Infrastructure`, `Candied.Vision`, and `Candied.Studio` remain 100% engine-agnostic:

1. **`src/Platforms/Candied.Platforms.Unity.Shared`** (`net9.0`): Reusable Unity inspection, asset extraction, input binding extraction, and BepInEx log parsing shared between `Unity.Mono` and future `Unity.Il2Cpp`.
2. **`src/Platforms/Candied.Platforms.Unity.Mono`** (`net9.0`): Complete `ITargetPlatform` (`"unity.mono"`) implementing ILSpy decompilation, BepInEx 5 provisioning, C# Harmony mod scaffolding/building, and the dynamic `unity-add-reference` tool.
3. **`src/VisionSensors/Candied.VisionSensors.UnityMono`** (`net35;net472`): Lightweight in-game BepInEx 5 HTTP Vision sensor speaking `Candied.Vision.Protocol` v2.0.

---

## 2. `Candied.Platforms.Unity.Shared`

Exposes `AddUnitySharedServices()` and clean contracts (`Candied.Platforms.Unity.Shared.Contracts`) reusable by any Unity runtime backend:

* **`IUnitySharedInspector` (`UnitySharedInspector`):** Detects `<Game>_Data` layouts, parses Unity engine versions from `globalgamemanagers` / `data.unity3d`, distinguishes **Mono** (`Managed/Assembly-CSharp.dll` or MonoBleedingEdge) from **IL2CPP** (`GameAssembly.dll` + `il2cpp_data/Metadata/global-metadata.dat`), inspects PE headers (`x64`/`x86`), and detects BepInEx installations.
* **`IUnityAssetPipeline` (`UnityAssetsPipelineCapability`):** Offline `AssetsTools.NET` scanner and extractor supporting `.assets`, `resources.assets`, and UnityFS AssetBundles (`.bundle`), with embedded `classdata.tpk`, `Texture2D` decoding (`RGBA32`, `ARGB32`, `RGB24`, `BGRA32`, `DXT1`, `DXT5`, `BC7`), `Sprite` rect cropping, `Mesh` binary vertex/submesh `.obj` extraction (`UnityMeshBinaryDecoder`, including `.resS` streaming buffers, nested `m_IndexBuffer["Array"]` / `m_DataSize` layouts, Unity 6 packed `VertexChannel.dimension & 0x0F` channel widths, and 16-byte aligned multi-stream offsets), `Material` shader/property `.json` extraction, and collision-safe filename disambiguation.
* **`IUnityAssetSpecInspector` (`UnityAssetSpecInspector`):** Inspects `Sprite` (`m_PixelsToUnits`, `m_Pivot`, `m_Border`, `m_Extrude`, `m_RD.settingsRaw`), `Texture2D` (`m_FilterMode`, `m_WrapU`, `m_ColorSpace`, `m_TextureFormat`, `m_MipCount`), `Mesh` (`m_VertexData`, `m_SubMeshes`, `m_LocalAABB` bounds), and `Material` (shader name, `_MainTex`/`_BaseMap`, `_Color`/`_BaseColor`, `_Metallic`, `_Smoothness`/`_Glossiness`) fields via `AssetsTools.NET` to populate `AssetTechnicalSpec` accurately.
* **`IUnityAssetManifestWriter` (`UnityAssetManifestWriter`):** Reads and deterministically upserts schema v2 `Assets/candied_assets.manifest.json` inside Zone 2 mod projects (storing 2D sprite/texture settings plus optional `ShaderHint`, `BaseColorHex`, `Metallic`, `Smoothness`, and `ScaleMeters`).
* **`IUnityRuntimeLogReader` (`BepInExRuntimeLogCapability`):** Non-locking `FileShare.ReadWrite` reader and multi-line stack-trace parser (`BepInExLogParser`) for `BepInEx/LogOutput.log`.
* **`IUnityInputExtractor` (`UnityInputProfileExtractor`):** Offline parser for legacy `InputManager.asset` and Unity `.inputactions` JSON files to seed `GameControlProfile` (`controls.json`) automatically.

---

## 3. `Candied.Platforms.Unity.Mono` (`platformId: "unity.mono"`)

Registered via `services.AddUnityMonoPlatform()`, binding `UnityMonoTargetPlatform` (`Priority: 100`), `UnityMonoToolProvider`, and `UnityMonoGuideProvider`:

* **`UnityMonoTargetPlatform`:** Matches Unity directories where `RuntimeVariant == Mono`. Classifies managed `.dll` assemblies into `CoreLogic`, `ModularLogic`, and `AuxiliaryOrThirdParty` (`UnityAssemblyFilter`) and detects target runtime framework (`net35`, `net472`, `netstandard2.0`, `netstandard2.1`).
* **`ILSpyCodeKnowledgeCapability` (`ICodeKnowledgeCapability`):** Decompiles individual managed modules (`extract-code(moduleName)`) into Zone 3 (`extracted/<ModuleName>/`) with `.cache` metadata validation, then indexes AST symbols and FTS5 source bodies via `ISymbolIndex`.
* **`BepInEx5EnvironmentSetupCapability` (`IEnvironmentSetupCapability`):** Downloads/caches architecture-matched BepInEx 5 archives (defaulting to `5.4.23.6` with Doorstop 4.5.x for Unity 6 Mono compatibility, trying `BepInEx_win_{arch}_{ver}.zip` first with `BepInEx_{arch}_{ver}.zip` fallback in `.candied/cache/bepinex-mono/`), writes/updates `BepInEx.cfg` (defaulting `[Logging.Console] Enabled = false` so no redundant OS terminal window spawns while keeping `[Logging.Disk] Enabled = true, WriteUnityLog = true` for streaming into Studio's `Log` tab), deploys `Candied.VisionSensors.UnityMono.dll` + `Candied.Vision.Protocol.dll` into `BepInEx/plugins/Candied.VisionSensor/`, and records every file in `.candied_manifest.json` for deterministic `rollback`.
* **`BepInEx5ModWorkspaceCapability` (`IModWorkspaceCapability`):**
  * Scaffolds clean SDK-style BepInEx 5 + HarmonyX C# projects in Zone 2 (`mods/<ModName>/`) with `BepInEx.AssemblyPublicizer.MSBuild`, `<TreatWarningsAsErrors>false</TreatWarningsAsErrors>` + `<EnforceCodeStyleInBuild>false</EnforceCodeStyleInBuild>` (isolating mods from Candied's repo-level `Directory.Build.props` analyzers), `Internal/Polyfills.cs` (`IsExternalInit` for C# records on `netstandard2.1`), and optional `AssetLoader.cs` (`includeAssetPipeline: true`).
  * Runs `dotnet build`, deduplicates MSBuild diagnostics (`MsBuildDiagnosticParser`), detects missing/forwarded Unity module references (`CS0012`, `CS1069`, `CS0234`, `CS0246`), and emits actionable `unity-add-reference` resolution hints.
* **`UnityMonoAssetIntegrationCapability` (`IAssetIntegrationCapability`):** Bakes approved Zone 3 2D textures/sprites and 3D `.obj` meshes + paired albedo/normal/roughness maps into `mods/<ModName>/Assets/<assetId>/`, writes schema v2 `candied_assets.manifest.json`, ensures `Assets\**` copy/deploy targets + `UnityEngine.ImageConversionModule` via `CsprojAssetPipelineMutator`, and generates a zero-dependency `AssetLoader.cs` (with span-sliced `MiniJsonReader`, `MiniObjMeshReader`, GPU texture/sprite/mesh/material caching, `LoadSprite`, `LoadTexture`, `LoadDerivedTexture`, `LoadMesh`, `SanitizeClonedTemplateMaterial` inside `LoadMaterial` with explicit missing-albedo fallback logging, `CreateMeshObject`, and `GetReplacementEntries`).
* **Dynamic Platform Tools (`UnityMonoPlatformToolProvider` -> `unity-add-reference`, `unity-install-sensor`):**
  * Dynamically advertised via `IPlatformToolProvider` (never hardcoded in `Candied.Core`). `unity-add-reference` injects verified `<Reference>` items into a mod `.csproj`; `unity-install-sensor` deploys/updates `Candied.VisionSensors.UnityMono` (and cleans up legacy `Candied.VisionBridge` files) without overwriting an existing BepInEx 5 installation.

---

## 4. `Candied.VisionSensors.UnityMono`

Multi-targeted (`net35;net472`) BepInEx 5 plugin (`com.candied.visionsensor.unitymono`) implementing `Candied.Vision.Protocol` v2.0 inside running Unity Mono games:

* Starts `VisionHttpServer` on `127.0.0.1:{CANDIED_PORT}` with token validation (`X-Candied-Token`), locates both top-level and `-parentHWND` (`WS_CHILD`) `UnityWndClass` windows via `EnumWindows` + `EnumChildWindows`, keeps the Unity player active at full **60 FPS** (`WM_ACTIVATE`, `Application.runInBackground = true`, and `Application.isFocused` Harmony postfix), and enforces windowed containment plus input-device retention via `HostedWindowGuard` (blocking `Screen.SetResolution(..., FullScreenWindow/ExclusiveFullScreen)`, `Screen.fullScreen = true`, non-`Windowed` `Screen.fullScreenMode`, and non-`IgnoreFocus` `InputSystem.settings.backgroundBehavior` transitions).
* Captures frames (`ScreenshotCapturer` via `ScreenCapture` or depth-sorted offscreen `Camera` render), enumerates uGUI `Selectable` elements (`UguiProvider`), inspects cameras and generic `VisionSceneNodeDto` renderers with cached active renderer counts (`SceneObjectsInspector`), and inspects loaded AssetBundles/Resources (`RuntimeAssetsInspector`).
* Dispatches 3-channel input (`InputDispatcher` + `VirtualInputDeviceManager`) with mutual exclusion matching Studio's **`Umano | Agente`** switch: in **Human (`Umano`) Mode**, virtual devices are unpaired/disabled and physical `Mouse`, `Keyboard`, and `Gamepad` devices are restored as `.current`; in **Agent (`Agente`) Isolation Mode**, all 3 physical device categories are cleanly disabled while `CandiedVirtualMouse`, `CandiedVirtualKeyboard`, and `CandiedVirtualGamepad` run exclusively (plus Harmony postfixes on legacy `UnityEngine.Input` and `WM_CANDIED_SYNTH_*` Win32 support).

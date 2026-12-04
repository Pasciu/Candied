# Project State & Roadmap

## 1. Current Architecture Status (Phase 1 + Asset Synthesis Phase A & Phase B Complete)

Candied has completed **Phase 1: Multi-Platform Architectural Foundation**, **Asset Synthesis Phase A** (controlled 4-layer 2D asset synthesis, deterministic `SkiaSharp`/`Svg.Skia` post-processing, on-demand local `OnnxRuntime` salient background fallback, `Candied.Studio` visual candidate review, and runtime-manifest Unity mod baking), **Asset Synthesis Phase B / B.2** (automatic turnaround previews + 3D `MeshStyleDna` extraction from vanilla meshes, local Blender Authoring/Kitbashing harness with static safety validation/Smart UV/shading matching/on-demand portable Blender download, localhost HTTP Image-to-3D connector, `generate-3d-asset` tool, pure-C# `.obj`/`.glb` normalization, 4-angle z-buffered turnaround preview rendering, Unity `Mesh`/`Material` offline extraction & inspection, schema v2 manifest, and zero-dependency `LoadMesh`/`LoadMaterial`/`CreateMeshObject` runtime helpers), and **HITL Reliability & Unity 6 Extraction Hardening** (detached `Candied.Studio` process hosting, persistent 90s-chunked `Waiting` Co-Pilot & Visual Asset Review loops, `F12` instant in-game screenshot hotkey preserving `Ctrl+Alt`, mandatory `AssetApprovalSource` anti-self-approval + standalone visual review stage, Unity 6 `.resS`/packed vertex channel mesh extraction, hardened headless `BlenderCliRunner`, and sanitized cloned-material/analyzer-isolated mod templates):

* **All verification gates (`./check.ps1`):** PASSING
  - `dotnet format --verify-no-changes`: 0 formatting violations
  - `dotnet build --configuration Release /p:TreatWarningsAsErrors=true`: 0 warnings, 0 errors across all 13 projects + native `Candied.ViewportShim64.dll` / `Candied.ViewportShim32.dll` / `Candied.ShimInjector32.exe`
  - `dotnet test --configuration Release`: **136 passing automated tests** (`10` `ArchUnitNET` boundary invariants in `Candied.ArchitectureTests` + `126` unit, SQLite FTS5 & schema-migration integration, 2D & 3D asset observation/generation/post-processing/turnaround/QC/Unity-baking integration, Unity 6 packed mesh `.resS`/material sanitization tests, Unity Mono platform integration, native viewport shim injection/IPC/architecture validation, Win32 topmost/popup child containment, interactive desktop guard, input ownership/`Ctrl+Alt`/`F12` hotkey/persistent `Waiting` task tests, log streaming/window isolation, security, and full vertical-slice E2E tests in `Candied.Tests`)
  - **40 MCP tools advertised** (`38` engine-agnostic Core, Asset Synthesis & Vision v2.0 tools including `request-human-action`, `capture-clip`, and the 7 controlled Asset Synthesis tools `analyze-asset-style`, `manage-asset-profile`, `prepare-asset-brief`, `generate-3d-asset`, `ingest-asset-candidate`, `review-asset-job`, `promote-asset` + `2` dynamically discovered `unity.mono` tools: `unity-add-reference` and `unity-install-sensor`)

---

## 2. Active Solution Layout (13 Projects)

| Project | Target Framework(s) | Architectural Role | Status |
|---|---|---|---|
| `src/Candied.Primitives` | `net9.0` | Zero-dependency `Result<T,E>`, `Unit`, and agnostic IDs (`TargetId`, `SymbolId`, `ModId`, `ProcessId`, `SceneNodeId`). | Complete |
| `src/Candied.Core` | `net9.0` | 100% engine-agnostic domain models (`TargetDescriptor`, `AssetSynthesisModels`, `AssetApprovalSource`), `ChromaKeySelector`, composable `ITargetPlatform` capability traits (`IAssetIntegrationCapability`), shared ports, and pure use cases (including `PromoteAssetUseCase` anti-self-approval). | Complete |
| `src/Candied.Infrastructure` | `net9.0` | Shared SQLite symbol + FTS5 code index, SQLite asset index, 3-Zone storage helper, Knowledge Hub generator, and universal `generic.target` fallback platform. | Complete |
| `src/Candied.Assets` | `net9.0` | Engine-agnostic 2D & 3D Asset Synthesis pipeline (`SkiaSharp` + `Svg.Skia` compositor, CIE-Lab style/palette + 3D `MeshStyleDna` analyzer, chroma-key + defringe, on-demand local `Microsoft.ML.OnnxRuntime` salient background fallback, derived alpha/normal maps, pure-C# `.obj`/`.glb` normalizer, 4-angle z-buffered turnaround renderer, hardened `BlenderCliRunner`, Blender Authoring harness + on-demand portable Blender provisioner, localhost HTTP Image-to-3D connector, and Vanilla Comparison Contact Sheet renderer). | Complete (Phase A + B/B.2) |
| `src/Candied.Vision.Protocol` | `net35;net472;netstandard2.0;net9.0` | Zero-dependency Vision v2.0 HTTP wire DTOs, `JsonLite`, `CoordinateConverter`, `MainThreadDispatcher`, and `VirtualInputStateTracker`. | Complete |
| `src/Candied.Vision` | `net9.0` | Detached `Candied.Studio` process hosting (`DetachedStudioProcessLauncher`), host-side 2-Tier Vision ports/adapters, `InteractiveDesktopGuard` (`WinSta0\Default`), `InputOwnershipMode` (`Human`/`Agent`), `WindowLaunchProfileBuilder` (PC + Emulator `runnerPath`), 3-channel input & `GameControlProfile` (`controls.json`), persistent 90s-chunked `HumanTaskRequest`/`VisualReviewRequest` (`Waiting` continuation), and `PurePngDecoder`. | Complete |
| `src/Candied.Studio` | `net9.0-windows` | **100% pure standalone 2-Tier Live Vision & Window Host** with tear-free `CandiedViewportHost` Win32 embedding, `WinSta0\Default` startup guard, `Umano | Agente` input ownership (`AttachThreadInput/SetFocus`, `Ctrl+Alt` focus release, `F12` instant screenshot capture via `ScreenshotHotkeyDetector`), in-process `1920×1080` Virtual Viewport (`Candied.ViewportShim64/32`), dark obsidian theme (`StudioTheme.xaml`), persistent `Sessione` Co-Pilot & standalone expanded Visual Asset Review stage (`POST /visual-review`, `Waiting` continuation). Zero references to `Core`, `Assets`, decompilers, or mod compilers. | Complete |
| `src/Platforms/Candied.Platforms.Unity.Shared` | `net9.0` | Shared Unity inspector (Mono vs IL2CPP detection, PE headers, engine version), `AssetsTools.NET` offline asset pipeline (`Sprite`, `Texture2D`, Unity 6 `.resS`/packed `VertexChannel.dimension` `Mesh` `.obj`, `Material` `.json`, `TextAsset`, `MonoBehaviour`) & `IUnityAssetSpecInspector` (`PPU`, `pivot`, `9-slice`, `FilterMode`, `WrapMode`, `sRGB`, 3D bounds/shader/PBR params), `IUnityAssetManifestWriter` (schema v2), `InputManager`/`.inputactions` control extractor, and BepInEx log parser. | Complete |
| `src/Platforms/Candied.Platforms.Unity.Mono` | `net9.0` | `unity.mono` platform implementation: ILSpy `extract-code`, BepInEx 5 (`5.4.23.6` default for Unity 6 Mono) `setup`/`rollback`, Harmony C# `scaffold`/`build` (with mod `.csproj` analyzer isolation), `UnityMonoAssetIntegrationCapability` (2D & 3D manifest v2 baking + zero-dependency `AssetLoader.cs` with `SanitizeClonedTemplateMaterial`, `LoadSprite`, `LoadTexture`, `LoadMesh`, `LoadMaterial`, `CreateMeshObject`), and dynamic tools. | Complete |
| `src/VisionSensors/Candied.VisionSensors.UnityMono` | `net35;net472` | In-game BepInEx 5 HTTP Vision v2.0 sensor with isolated virtual mouse/keyboard/gamepad, uGUI inspection, generic scene graph nodes, and `HostedWindowGuard`. | Complete |
| `src/Candied.Agent` | `net9.0` | Composition root, JSON-RPC 2.0 MCP stdio server (with universal `initialize` operational guardrails, 90s `Waiting` continuation, and `humanConfirmedInChat` review gate), and CLI dispatcher. | Complete |
| `tests/Candied.ArchitectureTests` | `net9.0` / `net9.0-windows` | `ArchUnitNET` structural boundary, purity, agnosticism, Studio/Assets isolation, and single-port adapter enforcement. | Complete (10/10) |
| `tests/Candied.Tests` | `net9.0` / `net9.0-windows` | Unit, integration, security, and vertical-slice E2E test suite. | Complete (126/126) |

---

## 3. Key Capabilities Delivered in Phase 1

1. **Universal Target & Emulator Support (`targetPath` + optional `runnerPath`):**
   - Replaces legacy `gameDirectory` and eliminates the blocking `registered_games.json` allowlist. Any PC game directory/executable or ROM/ISO + Emulator can be inspected (`inspect`) and launched directly (`game-launch`), with non-blocking recent history (`recent-targets`).
2. **2-Tier Live Vision (`BaseWindow` + `SensorBridge`), In-Process Virtual Viewport, Co-Pilot Testing & Rolling Clips:**
   - **Tier 1 (`BaseWindow` + `Candied.ViewportShim`):** Keeps the hosted process inside a single embedded `WS_CHILD` viewport locked internally at `1920 × 1080` (hot-switchable across 16:9 / 4:3 presets) via `Candied.ViewportShim64/32` (`DXGI_SCALING_STRETCH`, `GetClientRect`/`WM_SIZE` virtualization, 2D/3D mouse coordinate mapping, and on-demand GPU frame capture over `Local\CandiedViewport_<pid>`), with automatic deferred-resize fallback for non-DXGI legacy executables and non-hijacking 3-channel Win32 input dispatch (`WM_CANDIED_SYNTH_MOUSE`, `WM_KEYDOWN/UP`).
   - **Tier 2 (`SensorBridge`):** Automatic upgrade when an engine sensor connects over `Candied.Vision.Protocol` v2.0, keeping embedded `WS_CHILD` windows active at full **60 FPS** (`EnumChildWindows` + `WM_ACTIVATE` + `Application.isFocused` override) and providing non-destructive shared virtual `Mouse`, `Keyboard`, and `Gamepad` devices on `UnityEngine.InputSystem` alongside physical user controls.
   - **Human-in-the-Loop Session Panel (`request-human-action`):** Opens a non-intrusive verification card and text composer inside `Candied.Studio`'s right-hand `Sessione` panel (never overlaid on gameplay, with explicit Win32-to-WPF keyboard focus handoff) so the user can test at 60 FPS and send comments + screenshots back to the agent.
   - **Temporal Clip Capture (`capture-clip`):** Host-side `FrameRingBuffer` + `PurePngContactSheetBuilder` composes labeled multi-frame PNG contact-sheets from the last N seconds of gameplay with zero game render-thread overhead.
3. **3-Channel Input & Hybrid Semantic Control Mapping (`controls.json`):**
   - Native support for `Mouse` (`pointer`), `Keyboard`, and `Gamepad` (`send-input`), plus semantic control profiles (`get-controls`, `set-controls`, `trigger-action`) editable from both MCP/CLI and Studio's **🎮 Comandi** tab.
4. **Clean Cut on MCP/CLI Contracts:**
   - Agnostic `extract-code(moduleName)` replaces `decompile(assemblyName)`; `inspect-scene` returns generic `VisionSceneNodeDto` records; engine-specific tools (`unity-add-reference`) are dynamically provided by `IPlatformToolProvider`.

---

## 4. Roadmap (Next Phases)

* **Phase 2 — `Candied.Platforms.Unity.Il2Cpp` + `Candied.VisionSensors.UnityIl2Cpp`:**
  - Plug into `Candied.Platforms.Unity.Shared` (reusing Unity detection, offline `AssetsTools.NET` extraction, input extraction, and BepInEx log parsing).
  - Implement BepInEx 6 Bleeding Edge (`Unity.IL2CPP`) provisioning, `Cpp2IL` / `Il2CppInterop` dummy assembly code extraction into `ISymbolIndex`, and `Il2CppInterop` Harmony mod scaffolding.
* **Phase 3 — Scripted & Native Engines (`Godot`, `Lua`, Custom C++/Emulators):**
  - Add `Candied.Platforms.Godot` (`.pck` extraction & GDScript symbol indexing via `ISymbolIndex.IndexExtractedSymbolsAsync`) and emulator memory/Lua bridge sensors.

# Module: Candied.Assets

## 1. Overview
`Candied.Assets` (`net9.0`) implements Candied's **engine-agnostic 2D & 3D Asset Synthesis, Style Analysis, Deterministic Post-Processing, ONNX Salient Background Fallback, 4-Angle 3D Turnaround Rendering, Optional Portable Blender CLI Bridge, and Visual QC** layer.

* **Namespace:** `Candied.Assets`
* **Target Framework:** `net9.0`
* **Dependencies:** `Candied.Primitives`, `Candied.Core` ONLY (`SkiaSharp 4.151.1` via `Svg.Skia 5.2.4`, `Microsoft.ML.OnnxRuntime 1.32.0`, `Microsoft.Extensions.DependencyInjection.Abstractions`).
* **Architectural Invariants (Enforced by `Candied.ArchitectureTests`):**
  1. Must NEVER depend on `Candied.Infrastructure`, `Candied.Vision*`, `Candied.Platforms.*`, `Candied.Studio`, or `Candied.Agent`.
  2. Never referenced by `Candied.Core`, `Candied.Vision*`, `Candied.Studio`, `Candied.Infrastructure`, or `Candied.Platforms.*` (referenced only by `Candied.Agent` and test suites).
  3. All adapter and internal types (`Candied.Assets.Adapters.*`, `Candied.Assets.Internal.*`) are `internal`, exposing only `AddCandiedAssetSynthesis()`.
  4. Each adapter implements at most one port from `Candied.Core.Ports`.

---

## 2. Four-Layer Separation

Candied separates asset synthesis into four orthogonal layers:

1. **Artistic Direction & Human-in-the-Loop Guardrails (`Candied.Core`):**
   * **Explicit Style Choice + No Agent Self-Approval:** Agents must ask the user to choose `Vanilla`, `Custom`, or `Free` before preparing briefs, and `PromoteAssetUseCase` enforces `Status == Approved && ApprovalSource != None` (`StudioHuman` via `Candied.Studio` or `ChatHuman` via explicit `humanConfirmedInChat: true`).
   * **`StyleMode.Vanilla`:** Hard-blocked unless anchored to at least 1 real extracted game asset (`StyleProfile.ReferenceImagePaths` or `TemplateImagePath`). Prevents generic "make it look like Game X" prompt drift.
   * **`StyleMode.Custom`:** Requires explicit style guidance, palette, or reference images; approved assets can automatically feed back into `StyleProfile.ReferenceImagePaths` so every asset in a mod stays cohesive.
   * **`StyleMode.Free`:** Unconstrained artistic direction while still enforcing engine technical bounds (`AssetTechnicalSpec`).
2. **Synthesis + Deterministic 2D Post-Processing (`Candied.Assets`):**
   * Supports any zero-cost host-agent generator (`ExternalAgentPassthroughProviderAdapter` for Antigravity `image-generator` or SVG generation) via `IAssetGeneratorProvider`.
   * Rasterizes `.svg` candidates crisply via `Svg.Skia` (`SkiaImageHelpers`) and decodes raster `.png`/`.jpg`/`.webp`/`.bmp` into unpremultiplied `RGBA8888` `SKBitmap` buffers.
   * Performs deterministic style analysis (`SkiaStyleAnalyzerAdapter` + `ColorAndPaletteAnalyzer`: CIE-Lab k-means palette extraction, pixel-art detection, outline detection, fill ratio).
3. **Engine Integration (`IAssetIntegrationCapability` on `ITargetPlatform`):**
   * Extracts real engine technical parameters (e.g., Unity `PPU`, `pivot`, `9-slice border`, `FilterMode`, `WrapMode`, `sRGB`) and bakes approved Zone 3 candidates into Zone 2 (`mods/<ModName>/Assets/`) with manifest & loader helper updates.
4. **Game-Specific Archetypes (`asset_profile.json` in Zone 3):**
   * Persists reusable per-game archetypes (`AssetArchetype`), multi-layer compositing recipes (`underlay`, `overlay`, `mask` for vanilla frames/containers), derived output flags (`alpha_mask`, `normal_map`), and reverse-engineered injection notes.

---

## 3. Post-Processing, ONNX Fallback & QC Pipeline

`SkiaAssetPostProcessorAdapter` transforms raw candidates inside isolated Zone 3 staging (`.candied/games/<Target>/generated/<jobId>/`):

1. **Backdrop Removal & Defringe:**
   * `ChromaKeySelector` picks a backdrop hex color (`#FF00FF`, `#00FF00`, `#00FFFF`, `#FFFF00`, `#FF6600`) maximally distant in RGB from the style palette.
   * `ChromaKeyBackgroundRemover` runs border-seeded BFS flood-fill (RGB + CIE-Lab distance) plus semi-transparent edge spill suppression (defringe).
   * **On-Demand Local ONNX Fallback (`OnnxSalientBackgroundRemover`):** In `BackgroundRemovalStrategy.Auto`, if the raw candidate has a non-uniform/complex backdrop or remains ≥96% opaque after chroma-keying, Candied lazily downloads/caches `silueta.onnx` into `.candied/cache/models/` (overrideable via `CANDIED_ONNX_BG_MODEL_PATH`, `CANDIED_ONNX_BG_MODEL_URL`, or `CANDIED_DISABLE_MODEL_DOWNLOAD=1`) and runs CPU `InferenceSession` segmentation (`1x3x320x320` NCHW). If offline or unavailable, it degrades gracefully with a QC warning rather than failing the pipeline.
2. **Normalization, Compositing & Derived Maps (`SpriteNormalizerAndCompositor`):**
   * Trims opaque bounds and scales (`SKFilterMode.Nearest` for `PixelNearest`, `SKCubicResampler.Mitchell` for smooth sprites) into `TargetWidth × TargetHeight` with configurable `PaddingRatio` and `PivotX/PivotY`.
   * Supports strict CIE-Lab palette quantization (`PaletteEnforcementPolicy.StrictQuantize`), automatic pixel outline addition, and multi-layer compositing (`underlay`, `overlay`, `mask`).
   * Optionally writes `<candidateId>_alpha_mask.png` and Sobel `<candidateId>_normal_map.png`.
3. **Technical QC Gate & Comparison Sheet (`ComparisonContactSheetRenderer`):**
   * Evaluates `Dimensions`, `NonEmptySubject`, `BackgroundRemoval`, and `PaletteHarmony` (mean CIE-Lab Delta-E vs reference palette), writing `qc_report.json`.
   * Renders `comparison_sheet.png` on a dark obsidian checkerboard canvas placing `CAND 0..N` directly beneath up to 4 `VANILLA 1..4` reference tiles with color-coded pass/warn/fail bars.

---

## 4. Phase B: 3D Mesh & Material Synthesis (`Internal.Mesh3D`)

When `AssetTechnicalSpec.Kind == AssetKind.Mesh3D`, `SkiaAssetPostProcessorAdapter` delegates to `Mesh3DPostProcessor`:

1. **Zero-Dependency Pure-C# 3D Codecs & Normalization:**
   * **`WavefrontObjCodec` & `GlbMeshCodec`:** Native pure-C# decoders for `.obj` (supporting quads/n-gons fan-triangulation, negative indices, submesh groups) and binary glTF 2.0 `.glb` (extracting `POSITION`, `NORMAL`, `TEXCOORD_0`, indices, node TRS world transforms, and embedded `baseColorTexture` PNG/JPEG payloads).
   * **`Mesh3DNormalizer`:** Centers pivots (`BottomCenter`, `CenterBounds`, `KeepSource`), scales uniformly to `MeshTechnicalSpec.TargetScaleMeters`, optionally mirrors `FlipHandednessX` with winding reversal, recalculates area-weighted smooth normals if missing, and records vertex/triangle/bounds metrics (`MeshMetricsSnapshot`).
2. **Optional Portable Blender CLI Bridge (`BlenderCliRunner`):**
   * Auto-detects Blender in bounded depth (`FindExecutableBounded`, max depth 3) in order: `CANDIED_BLENDER_PATH` -> `.candied/cache/tools/blender/` -> `Program Files\Blender Foundation\` -> `PATH`.
   * Hardened against headless MCP hangs: passes `-noaudio`, detaches stdin (`RedirectStandardInput = true` + immediate `Close()`), strips inherited host Python variables (`PYTHONHOME`, `PYTHONPATH`, `PYTHONSTARTUP`, `VIRTUAL_ENV`, `CONDA_PREFIX`), normalizes script/argument paths, and captures stdout/stderr asynchronously via process events.
   * Required when importing `.fbx` or `.gltf`; optional enhancement for `.obj`/`.glb` (runs `bpy` headless triangulation, `DECIMATE` over-budget reduction, scale/pivot normalization, and clean `.obj` export).
   * If portable Blender is absent on `.obj`/`.glb`, `Mesh3DPostProcessor` seamlessly uses the pure-C# pipeline and records an informative QC entry; if `.fbx`/`.gltf` is passed without Blender, it fails cleanly with an actionable install hint.
3. **4-Angle Z-Buffered Turnaround Preview (`MeshTurnaroundRenderer`) & 3D QC Gate:**
   * Renders `cand_<i>_turnaround.png` (`512×512` `2×2` orthographic grid: `FRONT (0°)`, `RIGHT (90°)`, `BACK (180°)`, `LEFT (270°)`) using a pure-C# z-buffered barycentric rasterizer with UV-mapped albedo sampling, PBR tint fallback, and dimmed backface shading.
   * Feeds the turnaround preview into `ComparisonContactSheetRenderer` alongside vanilla reference tiles, enforces `NonEmptyMesh`, `ValidBounds`, `TriangleBudget` (`MaxTriangles`), and `UvCoordinates` (`RequireUvs`), and copies paired `albedo`, `normal_map`, and `roughness_map` textures alongside `processed_<i>.obj`.
4. **Full-Bleed PBR Material Textures (`AssetKind.Material3D`):**
   * Processes 3D material textures via the 2D normalizer with full-bleed framing (`TrimAndCenter = false`, seamless repeat wrap metadata) and optional derived normal maps, pairing shader/metallic/smoothness hints into `MeshTechnicalSpec`.

---

## 5. Phase B.2: Local 3D Asset Generation Factory (`generate-3d-asset` & Vanilla 3D Observation)

To close the upstream 3D creation loop without external paid cloud APIs:

1. **Vanilla 3D Observation (`SkiaMeshReferenceRendererAdapter` & `Mesh3DStyleAnalyzer`):**
   * `ExtractAssetsUseCase` automatically invokes `IMeshReferenceRenderer` (`SkiaMeshReferenceRendererAdapter`) on extracted `.obj`/`.glb` meshes to render `<name>_preview.png` turnaround previews alongside extracted files.
   * `SkiaStyleAnalyzerAdapter` accepts both 2D PNGs and 3D `.obj`/`.glb` meshes: it resolves paired material albedo textures (including extracted Unity `<name>.json` material descriptors), renders turnaround PNG references into `.candied/games/<Target>/styles/<styleId>_refs/`, extracts a **3D Style DNA (`MeshStyleDna`)** measuring typical triangle counts, `FlatFaceted` vs `Smooth` polygon shading, real meter bounds, and UV coverage, and populates `PrepareAssetBriefUseCase` 3D constraints automatically.
2. **Blender Authoring & Kitbashing Harness (`BlenderAuthoring3DProviderAdapter`):**
   * Supports starting from an extracted vanilla mesh (`baseTemplateMeshPath` imported as `base_obj`) and/or executing procedural `bpy`/`bmesh`/`mathutils` scripts (`blenderPythonScript`) inside a static safety validator (`BlenderScriptSafetyValidator`).
   * Automatically wraps scripts with **Smart UV Project** (if no UV layer exists), **Vanilla flat/smooth shading matching** from `MeshStyleDna`, 2D Vanilla `albedoTexturePath` Principled BSDF binding, triangulation, conditional `DECIMATE` to stay within `MaxTriangles`, and pivot/meter-scale normalization.
   * **`EnsureBlenderExecutableAsync`:** Resolves `CANDIED_BLENDER_PATH` -> `.candied/cache/tools/blender/` -> `Program Files\Blender Foundation\` -> `PATH`, and supports one-time on-demand portable Blender ZIP download & Zip-Slip-verified extraction into `.candied/cache/tools/blender/` (disableable with `CANDIED_DISABLE_TOOL_DOWNLOAD=1`).
3. **Local HTTP Image-to-3D Provider (`LocalHttp3DGeneratorAdapter`):**
   * Sends a generated 2D Vanilla/Custom concept PNG (`sourceConceptImagePath`) + prompt/budget to a local GPU image-to-3D server (e.g. Hunyuan3D, ComfyUI, TripoSR, TRELLIS) configured via `CANDIED_LOCAL_3D_ENDPOINT` or `%APPDATA%/Candied/asset_providers.json`, enforcing loopback-only endpoints by default (`CANDIED_ALLOW_REMOTE_3D_ENDPOINT=1` to opt into LAN hosts) and accepting raw binary `.glb`, `.obj` text, or JSON payloads (`glbBase64`/`objBase64`/`objText` + optional `albedoBase64`).
4. **Unified Orchestration (`Generate3DAssetUseCase`):**
   * With `autoIngest = true` (default), generates -> normalizes -> runs 3D QC -> renders 4-angle turnaround (`SkiaSharp` fast software default, or optional `useBlenderTurnaroundRender = true` Blender Workbench) -> updates `comparison_sheet.png` ready for `review-asset-job` and `promote-asset`.

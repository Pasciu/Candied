# Module: Candied.Core

## 1. Overview
`Candied.Core` contains the 100% engine-agnostic domain model, composable platform capability traits, shared infrastructure ports, domain error records, and application use cases.

* **Namespace:** `Candied.Core`
* **Target Framework:** `net9.0`
* **Dependencies:** `Candied.Primitives` ONLY
* **Architectural Invariants (Enforced by `Candied.ArchitectureTests`):**
  1. Must NEVER reference `Candied.Infrastructure`, `Candied.Vision`, `Candied.Platforms.*`, `Candied.Studio`, or `Candied.Agent`.
  2. Zero side effects: prohibited from using `System.IO.*` (`File`, `Directory`, `FileStream`) or `System.Diagnostics.Process`.
  3. Completely engine-agnostic: zero domain types named after `Unity`, `BepInEx`, `Mono`, `Il2Cpp`, or `Dll`.

---

## 2. Target Abstraction (`TargetDescriptor`)

Every game—whether a compiled PC directory, a scripted game, or a console ROM/ISO paired with an emulator (`RunnerPath`)—is represented uniformly by `TargetDescriptor`:

```csharp
public sealed record TargetDescriptor(
    TargetId Id,
    string Name,
    string TargetPath,
    string? RunnerPath,
    string PlatformId,
    string PlatformDisplayName,
    string Architecture,
    string? EngineVersion,
    string? RuntimeFramework,
    ModLoaderStatus ModLoader,
    IReadOnlyList<PlatformCapability> Capabilities,
    IReadOnlyList<DiscoveredCodeModule> CodeModules,
    IReadOnlyDictionary<string, string> Metadata,
    IReadOnlyList<string> Warnings
);
```

* **`PlatformCapability` flags:** `EnvironmentSetup`, `CodeKnowledge`, `AssetPipeline`, `AssetIntegration`, `ModWorkspace`, `RuntimeLogs`, `InputProfileExtraction`, `LiveVisionSensor`.
* **`CodeModuleTier`:** Categorizes discovered code modules (`CoreLogic`, `ModularLogic`, `AuxiliaryOrThirdParty`) whether they are managed `.dll` modules, IL2CPP metadata dumps, `.pck` script packs, or Lua archives.
* **`CandiedStorageLayout`:** Pure string-only path calculator implementing the **Three-Zone Storage Architecture**:
  * **Zone 1:** Target game/ROM location (kept clean; any loader files tracked in `.candied_manifest.json`).
  * **Zone 2:** Mod source workspaces (`<WorkspaceRoot>/mods/<ModName>/`).
  * **Zone 3:** Reverse-engineering & perception artifacts (`<WorkspaceRoot>/.candied/games/<TargetName>/` containing `extracted/`, `index.db`, `docs/`, `assets/`, `styles/`, `asset_profile.json`, `generated/<jobId>/`, `screenshots/`, `controls.json`, plus shared caches in `.candied/cache/<loaderId>/`, `.candied/cache/models/`, and `.candied/cache/tools/`).

---

## 3. Composable Platform Capability Traits (`Candied.Core.Capabilities`)

Instead of forcing every engine into a rigid monolithic interface, each `ITargetPlatform` exposes only the capabilities supported by that engine:

```mermaid
classDiagram
    class ITargetPlatform {
        +string PlatformId
        +string DisplayName
        +int Priority
        +CanHandle(string targetPath, string? runnerPath) bool
        +InspectAsync(string targetPath, string? runnerPath, CandiedStorageLayout layout)
        +IEnvironmentSetupCapability? EnvironmentSetup
        +ICodeKnowledgeCapability? CodeKnowledge
        +IAssetPipelineCapability? AssetPipeline
        +IAssetIntegrationCapability? AssetIntegration
        +IModWorkspaceCapability? ModWorkspace
        +IRuntimeLogCapability? RuntimeLogs
    }
    ITargetPlatform --> IEnvironmentSetupCapability
    ITargetPlatform --> ICodeKnowledgeCapability
    ITargetPlatform --> IAssetPipelineCapability
    ITargetPlatform --> IAssetIntegrationCapability
    ITargetPlatform --> IModWorkspaceCapability
    ITargetPlatform --> IRuntimeLogCapability
```

* **`IEnvironmentSetupCapability`:** Reversibly provisions and rolls back mod loaders and in-game Vision sensors (`ProvisionAsync`, `RollbackAsync`).
* **`ICodeKnowledgeCapability`:** Extracts/decompiles/dumps a named `moduleName` into Zone 3 (`extracted/<ModuleName>/`) and populates `ISymbolIndex`.
* **`IAssetPipelineCapability`:** Discovers and extracts sprites, textures, text, or data containers offline into Zone 3 (`assets/`).
* **`IAssetIntegrationCapability`:** Inspects real engine technical specs (`InspectAssetTechnicalSpecAsync`) and bakes approved synthesized assets into Zone 2 mod projects (`BakeAssetIntoModAsync`).
* **`IModWorkspaceCapability`:** Scaffolds mod projects in Zone 2 (`ScaffoldModAsync` with extensible `PlatformOptions`) and builds/packages/deploys them (`BuildModAsync`).
* **`IRuntimeLogCapability`:** Resolves default runtime log paths and parses structured `LogEntry` records (`ReadRecentLogsAsync`).
* **`IPlatformToolProvider` & `IPlatformGuideProvider`:** Allow platform plugins to dynamically register engine-specific MCP/CLI tools (e.g., `unity-add-reference` for `unity.mono`) and markdown modding playbooks without polluting `Candied.Core`.

---

## 4. Shared Outbound Ports (`Candied.Core.Ports`)

* **`ITargetPlatformRegistry`:** Resolves the highest-priority `ITargetPlatform` matching `(targetPath, runnerPath)` (falling back to `generic.window` for unknown games/emulators) and resolves build platforms for mod projects.
* **`ISymbolIndex`:** Universal symbol and source code index supporting both Roslyn C# AST trees (`IndexCSharpSourceTreeAsync`) and pre-extracted symbols from non-C# platforms (`IndexExtractedSymbolsAsync`), plus `SearchSymbolsAsync`, FTS5 `SearchCodeAsync`, and `GetTypeDetailAsync`.
* **`IAssetIndex`:** Paginated offline catalog for discovered game assets (`IndexAssetsAsync`, `SearchAssetsPageAsync`).
* **`IDocumentationGenerator`:** Renders Zone 3 Knowledge Hub documents (`GAME_OVERVIEW.md`, `NAMESPACES.md`, `SYMBOLS_INDEX.json`, `RESEARCH.md`).
* **`ITargetProcessManager`:** OS process inspection, launch, and graceful termination.
* **Asset Synthesis Ports (`IAssetSynthesisPorts.cs`):** `IStyleProfileStore`, `IGameAssetProfileStore`, `IAssetJobStore`, `IStyleAnalyzer`, `IAssetPostProcessor`, `IAssetGeneratorProvider`, `IMeshReferenceRenderer`, and `I3DAssetGeneratorProvider`.

---

## 5. Pure Domain Analysis & Use Cases

* **`TypeMemberSourceExtractor`:** Pure brace-balanced source extractor enabling `type(..., memberFilter: "...")` to return only matching methods/fields/properties without flooding LLM context windows.
* **`ChromaKeySelector`:** Pure RGB-distance backdrop selector maximizing separation from a style's palette for clean cutout extraction.
* **`AssetSynthesisModels.cs` & `AssetSynthesisUseCases.cs`:** Defines `StyleMode` (`Vanilla`/`Custom`/`Free`), `AssetApprovalSource` (`None`, `StudioHuman`, `ChatHuman`), `AssetKind` (2D sprites/textures/UI 9-slice/masks + `Mesh3D`/`Material3D`), `MeshPivotPolicy`, `MeshTechnicalSpec` (scale in meters, triangle budget, UV requirement, handedness flip, PBR texture/shader hints, Blender CLI toggle), `MeshMetricsSnapshot`, `AssetTechnicalSpec`, `AssetArchetype`, `GameAssetProfile`, `AssetSynthesisBrief`, `AssetSynthesisJob`, and `AssetCandidateQcReport`. `RecordAssetReviewUseCase` rejects `Approved` unless backed by `StudioHuman` or `ChatHuman`, and `PromoteAssetUseCase` blocks baking unapproved or self-approved assets into Zone 2 mods.
* **Use Cases (`Candied.Core.UseCases`):**
  * *Target & Environment:* `InspectTargetUseCase`, `SetupTargetEnvironmentUseCase`, `RollbackTargetEnvironmentUseCase`, `SaveResearchNotesUseCase`.
  * *Code & Symbols:* `ExtractCodeModuleUseCase` (extracts module -> updates SQLite -> regenerates Knowledge Hub), `SearchSymbolsUseCase`, `SearchCodeUseCase`, `GetTypeDetailUseCase`.
  * *Assets, Modding & Logs:* `IndexAssetsUseCase`, `DiscoverAssetsUseCase`, `ExtractAssetsUseCase` (with optional `IMeshReferenceRenderer` turnaround previewing for extracted 3D meshes), `ScaffoldModUseCase`, `BuildModUseCase`, `ReadRuntimeLogsUseCase`.
  * *Asset Synthesis:* `AnalyzeAssetStyleUseCase` (2D palettes + 3D `MeshStyleDna`), `ManageAssetProfileUseCase`, `PrepareAssetBriefUseCase` (enforcing `Vanilla`/`Custom`/`Free` guardrails), `Generate3DAssetUseCase` (3D local generation + optional `autoIngest`), `IngestAssetCandidateUseCase`, `RecordAssetReviewUseCase`, and `PromoteAssetUseCase` (enforcing technical QC gate before `BakeAssetIntoModAsync`).

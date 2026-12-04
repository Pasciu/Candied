using System.Collections.Generic;
using Candied.Core.Models;

namespace Candied.Agent.Mcp;

internal static class McpToolDefinitions
{
    private static readonly string[] ReqTargetPath = ["targetPath"];
    private static readonly string[] ReqModuleName = ["moduleName"];
    private static readonly string[] ReqSearchTerm = ["searchTerm"];
    private static readonly string[] ReqPattern = ["pattern"];
    private static readonly string[] ReqFullTypeName = ["fullTypeName"];
    private static readonly string[] ReqNotes = ["notes"];
    private static readonly string[] ReqModName = ["modName"];
    private static readonly string[] ReqProjectFilePath = ["projectFilePath"];
    private static readonly string[] ReqActions = ["actions"];
    private static readonly string[] ReqActionAndChannel = ["actionName", "channel"];
    private static readonly string[] ReqActionName = ["actionName"];
    private static readonly string[] ReqInstructions = ["instructions"];
    private static readonly string[] ReqStyleId = ["styleId"];
    private static readonly string[] ReqAssetIdAndPrompt = ["assetId", "subjectPrompt", "mode"];
    private static readonly string[] ReqJobIdAndRaw = ["jobId", "rawCandidatePaths"];
    private static readonly string[] ReqJobId = ["jobId"];
    private static readonly string[] ReqJobIdAndMod = ["jobId", "modProjectOrDirectory"];

    private static readonly string[] SymbolKindEnum = ["all", "types", "members", "class", "struct", "interface", "enum", "method", "field", "property", "event"];
    private static readonly string[] BuildConfigEnum = ["Debug", "Release"];
    private static readonly string[] LogLevelEnum = ["Debug", "Info", "Warning", "Error", "Fatal"];
    private static readonly string[] InputChannelWireEnum = ["pointer", "keyboard", "gamepad"];
    private static readonly string[] InputActionWireEnum = ["click", "move", "down", "up", "press", "stick", "isolate", "release_isolation"];
    private static readonly string[] StickEnum = ["left", "right"];
    private static readonly string[] ControlChannelEnum = ["Mouse", "Keyboard", "Gamepad"];
    private static readonly string[] ClipModeEnum = ["recent_history", "live_burst"];
    private static readonly string[] StyleModeEnum = ["Vanilla", "Custom", "Free"];
    private static readonly string[] AssetKindEnum = ["Sprite2D", "Texture2D", "UiIcon", "UiNineSlice", "TileableTexture", "Mask2D", "Mesh3D", "Material3D"];
    private static readonly string[] AlphaPolicyEnum = ["Opaque", "BinaryCutout", "SmoothAlpha", "PreserveSource"];
    private static readonly string[] SamplingPolicyEnum = ["PixelNearest", "SmoothBilinear", "Mipmapped"];
    private static readonly string[] PalettePolicyEnum = ["None", "SoftGuide", "StrictQuantize"];
    private static readonly string[] SynthesisIntentEnum = ["GenerateNew", "EditFromTemplate", "CompositeOnly"];
    private static readonly string[] BgRemovalEnum = ["Auto", "ChromaKeyOnly", "SalientOnnxOnly", "None"];
    private static readonly string[] InjectionModeEnum = ["AddNew", "ReplaceExisting"];
    private static readonly string[] ReviewModeEnum = ["auto", "studio", "chat"];
    private static readonly string[] ReviewDecisionEnum = ["approve", "regenerate", "reject"];
    private static readonly string[] ProfileActionEnum = ["get", "upsert"];
    private static readonly string[] PivotPolicyEnum = ["KeepSource", "CenterBounds", "BottomCenter"];
    private static readonly string[] MeshGenBackendEnum = ["auto", "blender", "local_http"];

    private static readonly object[] CoreTools =
    [
        new
        {
            name = "inspect",
            description = "[Step 1] Non-destructively audits any PC game installation or emulated ROM + Runner. Detects target platform, architecture, runtime/engine version, mod loader status, active capabilities, and discovered code modules.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    targetPath = new { type = "string", description = "Path to the target game directory, PC executable, or ROM/ISO file." },
                    runnerPath = new { type = "string", description = "Optional path to an emulator or script runner executable (e.g. pcsx2-qt.exe, dolphin.exe)." },
                    includeAuxiliaryModules = new { type = "boolean", description = "Include third-party/engine runtime libraries in 'modules'. Defaults to false to keep payloads compact." }
                },
                required = ReqTargetPath
            }
        },
        new
        {
            name = "setup",
            description = "[Step 1.5] Provisions the appropriate mod loader and in-game Vision sensor for the detected target platform.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    targetPath = new { type = "string", description = "Optional target path. Uses active session if omitted." },
                    runnerPath = new { type = "string", description = "Optional runner/emulator executable path." },
                    forceReinstall = new { type = "boolean", description = "Force re-provisioning even if already installed." },
                    enableConsoleLogging = new { type = "boolean", description = "Enable external OS console window in addition to runtime log file streaming. Defaults to false." }
                }
            }
        },
        new
        {
            name = "rollback",
            description = "Restores the target directory to its clean state using .candied_manifest.json.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    targetPath = new { type = "string", description = "Optional target path. Uses active session if omitted." },
                    runnerPath = new { type = "string", description = "Optional runner path." }
                }
            }
        },
        new
        {
            name = "extract-code",
            description = "[Step 2] Extracts, decompiles, or dumps a single specified code module and indexes all symbols and source into SQLite (with FTS5 and Knowledge Hub docs).",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    moduleName = new { type = "string", description = "Name of the code module to extract (e.g. 'Assembly-CSharp', '<Game>.Core', or binary/script module)." },
                    targetPath = new { type = "string", description = "Optional target path. Uses active session if omitted." },
                    runnerPath = new { type = "string", description = "Optional runner path." }
                },
                required = ReqModuleName
            }
        },
        new
        {
            name = "query",
            description = "[Step 3] Queries indexed symbols (types, classes, structs, enums, methods, fields, properties) from SQLite.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    searchTerm = new { type = "string", description = "Symbol name substring to query." },
                    kind = new { type = "string", @enum = SymbolKindEnum, description = "Optional symbol kind filter. Defaults to 'all'." },
                    namespacePrefix = new { type = "string", description = "Optional namespace/scope prefix filter." },
                    moduleFilter = new { type = "string", description = "Optional code module name filter." },
                    limit = new { type = "integer", description = "Maximum results (1-200). Defaults to 25." },
                    targetPath = new { type = "string", description = "Optional target path or SQLite .db path." }
                },
                required = ReqSearchTerm
            }
        },
        new
        {
            name = "search-code",
            description = "[Step 3.2] Full-text search (FTS5) across extracted code modules to find call sites, constants, and implementation details.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    pattern = new { type = "string", description = "Code substring or token to search for." },
                    namespacePrefix = new { type = "string", description = "Optional namespace prefix filter." },
                    moduleFilter = new { type = "string", description = "Optional module name filter." },
                    maxResults = new { type = "integer", description = "Maximum matching types (1-200). Defaults to 25." },
                    targetPath = new { type = "string", description = "Optional target path." }
                },
                required = ReqPattern
            }
        },
        new
        {
            name = "type",
            description = "[Step 3.5] Retrieves extracted type definition details (inheritance, fields, methods, source file path, and optional source code).",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    fullTypeName = new { type = "string", description = "Fully qualified type name." },
                    signaturesOnly = new { type = "boolean", description = "Omit raw source body and return signatures only." },
                    memberFilter = new { type = "string", description = "Substring filter for members and source blocks." },
                    targetPath = new { type = "string", description = "Optional target path." }
                },
                required = ReqFullTypeName
            }
        },
        new
        {
            name = "notes",
            description = "Saves structured reverse-engineering notes to RESEARCH.md in Zone 3.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    notes = new { type = "string", description = "Markdown research notes." },
                    targetPath = new { type = "string", description = "Optional target path." }
                },
                required = ReqNotes
            }
        },
        new
        {
            name = "index-assets",
            description = "[Asset Pipeline] Scans and indexes target game assets into SQLite in Zone 3 for instant offline queries.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    targetPath = new { type = "string", description = "Optional target path." },
                    forceReindex = new { type = "boolean", description = "Clear and rebuild asset index." }
                }
            }
        },
        new
        {
            name = "discover-assets",
            description = "[Asset Pipeline] Queries indexed or on-disk target assets with pagination and filtering.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    searchPattern = new { type = "string", description = "Optional asset name substring." },
                    assetType = new { type = "string", description = "Optional asset type filter (e.g. Sprite, Texture2D, Mesh, Material, TextAsset, All)." },
                    maxResults = new { type = "integer", description = "Page size (1-500). Defaults to 50." },
                    offset = new { type = "integer", description = "Pagination offset. Defaults to 0." },
                    containerName = new { type = "string", description = "Optional archive/container filter." },
                    assetKey = new { type = "string", description = "Optional exact asset key/ID filter." },
                    targetPath = new { type = "string", description = "Optional target path." }
                }
            }
        },
        new
        {
            name = "extract-assets",
            description = "[Asset Pipeline] Extracts target assets offline (Sprite/Texture2D as PNG, Mesh as .obj, Material as .json, TextAsset) into Zone 3 (.candied/games/<Target>/assets/).",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    searchPattern = new { type = "string", description = "Optional asset name substring." },
                    assetType = new { type = "string", description = "Optional asset type filter ('Sprite', 'Texture2D', 'Mesh', 'Material', 'TextAsset', 'MonoBehaviour', or 'All')." },
                    maxResults = new { type = "integer", description = "Maximum assets to extract. Defaults to 50." },
                    outputDirectory = new { type = "string", description = "Optional custom output directory." },
                    containerName = new { type = "string", description = "Optional container filter." },
                    assetKey = new { type = "string", description = "Optional exact asset key/ID." },
                    disambiguateCollisions = new { type = "boolean", description = "Disambiguate duplicate asset filenames. Defaults to true." },
                    targetPath = new { type = "string", description = "Optional target path." }
                }
            }
        },
        new
        {
            name = "scaffold",
            description = "[Step 4] Scaffolds a ready-to-build mod workspace in Zone 2 (mods/<ModName>) using the active platform's ModWorkspace capability.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    modName = new { type = "string", description = "PascalCase mod name (e.g. FastCraftMod)." },
                    modId = new { type = "string", description = "Optional reverse-domain mod identifier (e.g. com.author.fastcraft)." },
                    version = new { type = "string", description = "Semantic version. Defaults to '1.0.0'." },
                    outputDirectory = new { type = "string", description = "Optional output directory. Defaults to mods/<ModName>." },
                    targetPath = new { type = "string", description = "Optional target path. Uses active session if omitted." },
                    runnerPath = new { type = "string", description = "Optional runner path." },
                    includeAssetPipeline = new { type = "boolean", description = "Include loose asset loading scaffold. Defaults to false." },
                    platformOptions = new
                    {
                        type = "object",
                        additionalProperties = new { type = "string" },
                        description = "Optional platform-specific key/value options (e.g. {\"publicizedModules\": \"Assembly-CSharp\"})."
                    }
                },
                required = ReqModName
            }
        },
        new
        {
            name = "build",
            description = "[Step 5] Compiles and deploys a mod project, returning structured diagnostics and resolution hints.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    projectFilePath = new { type = "string", description = "Path to the mod project or manifest file." },
                    configuration = new { type = "string", @enum = BuildConfigEnum, description = "Build configuration. Defaults to 'Debug'." }
                },
                required = ReqProjectFilePath
            }
        },
        new
        {
            name = "logs",
            description = "[Step 6] Reads structured runtime logs from the target's mod loader or log file.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    logFilePath = new { type = "string", description = "Optional explicit log file path." },
                    targetPath = new { type = "string", description = "Optional target path." },
                    maxLines = new { type = "integer", description = "Maximum recent lines to tail. Defaults to 200." },
                    minLevel = new { type = "string", @enum = LogLevelEnum, description = "Optional minimum log severity." }
                }
            }
        },
        new
        {
            name = "game-launch",
            description = "[Live Vision Host] Directly launches and embeds any PC game or Emulator + ROM inside Candied Studio (Tier 1 Win32 BaseWindow immediately active; auto-upgrades to Tier 2 SensorBridge if an in-game sensor connects).",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    targetPath = new { type = "string", description = "Path to the PC game directory/executable or ROM/ISO file. Uses active session if omitted." },
                    runnerPath = new { type = "string", description = "Optional path to an emulator or runner executable." },
                    extraArguments = new { type = "string", description = "Optional extra CLI arguments." },
                    waitForLog = new { type = "string", description = "Optional log substring to wait for during startup." },
                    stabilityTimeoutSeconds = new { type = "integer", description = "Maximum seconds to wait for frame stability (2-120). Defaults to 30." }
                }
            }
        },
        new
        {
            name = "game-close",
            description = "[Live Vision Host] Stops the currently hosted game or emulator window in Candied Studio.",
            inputSchema = new
            {
                type = "object",
                properties = new { }
            }
        },
        new
        {
            name = "recent-targets",
            description = "Lists recently launched games and ROMs in Candied Studio.",
            inputSchema = new
            {
                type = "object",
                properties = new { }
            }
        },
        new
        {
            name = "status",
            description = "[Live Vision] Returns current Studio window host status, active Vision tier (BaseWindow vs SensorBridge), and target process state.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    targetPath = new { type = "string", description = "Optional target path." }
                }
            }
        },
        new
        {
            name = "capabilities",
            description = "[Live Vision] Queries active Vision & Input capabilities (works in both Tier 2 SensorBridge and Tier 1 BaseWindow).",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    port = new { type = "integer", description = "Optional explicit sensor port." },
                    token = new { type = "string", description = "Optional explicit sensor token." }
                }
            }
        },
        new
        {
            name = "screenshot",
            description = "[Live Vision] Captures a PNG frame of the running target (via Tier 2 SensorBridge or Tier 1 Win32 BaseWindow) and saves it to Zone 3.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    savePath = new { type = "string", description = "Optional custom output PNG path." },
                    targetPath = new { type = "string", description = "Optional target path." },
                    port = new { type = "integer", description = "Optional explicit sensor port." },
                    token = new { type = "string", description = "Optional explicit sensor token." }
                }
            }
        },
        new
        {
            name = "capture-clip",
            description = "[Live Vision - Temporal Clip] Captures a multi-frame timestamped visual contact-sheet PNG either instantly from Candied Studio's rolling background ring-buffer ('recent_history', zero FPS impact) or over a live interval ('live_burst') to inspect animations, transitions, and transient UI.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    mode = new { type = "string", @enum = ClipModeEnum, description = "Capture mode: 'recent_history' (instant replay of last N ms) or 'live_burst' (records over next N ms). Defaults to 'recent_history'." },
                    durationMs = new { type = "integer", description = "Time window in milliseconds (400-10000). Defaults to 3000." },
                    frameCount = new { type = "integer", description = "Number of frames in the contact-sheet (2-9). Defaults to 6." },
                    saveIndividualFrames = new { type = "boolean", description = "Also save individual full-resolution PNG frames alongside the contact-sheet. Defaults to false." }
                }
            }
        },
        new
        {
            name = "request-human-action",
            description = "[Human-in-the-Loop] Opens a persistent verification card inside Candied Studio's right-hand 'Sessione' panel (never closes Studio if a chunk expires). Players can press F12 in-game to attach screenshots without leaving the game. If status is 'Waiting', call again with the returned 'requestId' to resume waiting.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    title = new { type = "string", description = "Short verification headline shown in Studio's Sessione panel." },
                    instructions = new { type = "string", description = "Concise instructions telling the user what to check." },
                    checklist = new
                    {
                        type = "array",
                        items = new { type = "string" },
                        description = "Optional verification checklist items displayed in the Sessione panel."
                    },
                    timeoutSeconds = new { type = "integer", description = "Wait chunk duration in seconds per MCP call (5-90). Defaults to 90; if 'Waiting' is returned, call again with 'requestId'." },
                    autoCaptureOnComplete = new { type = "boolean", description = "Automatically capture a final screenshot when the user submits. Defaults to true." },
                    requestId = new { type = "string", description = "Existing Co-Pilot requestId returned by a previous 'Waiting' response to resume waiting without resetting the card." }
                },
                required = ReqInstructions
            }
        },
        new
        {
            name = "send-input",
            description = "[Live Interaction - 3-Channel] Sends input across Pointer (click/move/isolate), Keyboard (press/down/up), or Gamepad (press/down/up/stick). Pointer clicks automatically return an annotated screenshot showing the hit point.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    channel = new { type = "string", @enum = InputChannelWireEnum, description = "Input channel ('pointer', 'keyboard', or 'gamepad'). Defaults to 'pointer'." },
                    action = new { type = "string", @enum = InputActionWireEnum, description = "Input action. Defaults to 'click' for pointer or 'press' for keyboard/gamepad." },
                    x = new { type = "number", description = "Pointer X coordinate in screenshot space (origin top-left)." },
                    y = new { type = "number", description = "Pointer Y coordinate in screenshot space (origin top-left)." },
                    button = new { type = "integer", description = "Mouse button (0=left, 1=right, 2=middle)." },
                    key = new { type = "string", description = "Keyboard key name (e.g. 'Enter', 'Escape', 'Space', 'W', 'UpArrow', 'F1')." },
                    gamepadButton = new { type = "string", description = "Gamepad button (e.g. 'South', 'East', 'West', 'North', 'Start', 'Select', 'DPadUp', 'LeftShoulder')." },
                    stick = new { type = "string", @enum = StickEnum, description = "Analog stick selector." },
                    stickX = new { type = "number", description = "Analog stick horizontal axis (-1.0 to 1.0)." },
                    stickY = new { type = "number", description = "Analog stick vertical axis (-1.0 to 1.0)." },
                    holdFrames = new { type = "integer", description = "Number of frames to hold the input. Defaults to 6." },
                    method = new { type = "string", description = "Optional sensor-specific injection method override." },
                    port = new { type = "integer", description = "Optional explicit sensor port." },
                    token = new { type = "string", description = "Optional explicit sensor token." }
                }
            }
        },
        new
        {
            name = "get-controls",
            description = "[Control Mapping] Reads the active GameControlProfile (controls.json) and semantic action bindings for the target.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    targetPath = new { type = "string", description = "Optional target path." }
                }
            }
        },
        new
        {
            name = "set-controls",
            description = "[Control Mapping] Registers or updates semantic game control bindings (e.g. 'Inventory' -> Key 'I' / Gamepad 'North') in controls.json.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    actions = new
                    {
                        type = "array",
                        description = "List of semantic actions to save.",
                        items = new
                        {
                            type = "object",
                            properties = new
                            {
                                actionName = new { type = "string", description = "Semantic identifier (e.g. 'Confirm', 'Jump', 'Inventory')." },
                                displayName = new { type = "string", description = "Human-readable label." },
                                channel = new { type = "string", @enum = ControlChannelEnum, description = "Input channel." },
                                key = new { type = "string", description = "Keyboard key if channel is Keyboard." },
                                gamepadButton = new { type = "string", description = "Gamepad button if channel is Gamepad." },
                                mouseButton = new { type = "integer", description = "Mouse button if channel is Mouse." },
                                normalizedX = new { type = "number", description = "Optional normalized X (0..1) for fixed UI screen tap." },
                                normalizedY = new { type = "number", description = "Optional normalized Y (0..1) for fixed UI screen tap." },
                                holdFrames = new { type = "integer", description = "Hold duration in frames. Defaults to 6." }
                            },
                            required = ReqActionAndChannel
                        }
                    },
                    targetPath = new { type = "string", description = "Optional target path." }
                },
                required = ReqActions
            }
        },
        new
        {
            name = "trigger-action",
            description = "[Control Mapping] Triggers a semantic game action (e.g. 'Confirm', 'Cancel', 'Pause', or custom actions from controls.json) using the optimal active input channel.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    actionName = new { type = "string", description = "Semantic action name to trigger." },
                    targetPath = new { type = "string", description = "Optional target path." },
                    port = new { type = "integer", description = "Optional explicit sensor port." },
                    token = new { type = "string", description = "Optional explicit sensor token." }
                },
                required = ReqActionName
            }
        },
        new
        {
            name = "wait-idle",
            description = "[Live Interaction] Waits for visual rendering stabilization (via Tier 2 SensorBridge or Tier 1 frame-diff).",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    maxFrames = new { type = "integer", description = "Max frames to wait. Defaults to 10." },
                    timeoutMs = new { type = "integer", description = "Timeout in ms. Defaults to 3000." },
                    port = new { type = "integer", description = "Optional explicit sensor port." },
                    token = new { type = "string", description = "Optional explicit sensor token." }
                }
            }
        },
        new
        {
            name = "list-ui",
            description = "[Live Perception - Tier 2] Lists interactive UI elements exposed by the connected in-game Vision sensor.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    port = new { type = "integer", description = "Optional explicit sensor port." },
                    token = new { type = "string", description = "Optional explicit sensor token." }
                }
            }
        },
        new
        {
            name = "scene-info",
            description = "[Live Perception - Tier 2] Retrieves active scene metadata from the connected in-game Vision sensor.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    port = new { type = "integer", description = "Optional explicit sensor port." },
                    token = new { type = "string", description = "Optional explicit sensor token." }
                }
            }
        },
        new
        {
            name = "inspect-scene",
            description = "[Live Perception - Tier 2] Inspects active cameras and generic scene graph nodes (hierarchy, bounds, components, engine attributes) via the connected Vision sensor.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    nameFilter = new { type = "string", description = "Optional node/camera name substring filter." },
                    includeInactive = new { type = "boolean", description = "Include inactive scene nodes. Defaults to false." },
                    visibleOnly = new { type = "boolean", description = "Return only visible nodes. Defaults to false." },
                    attributeFilter = new { type = "string", description = "Optional attribute substring filter (e.g. sorting layer or shader)." },
                    maxResults = new { type = "integer", description = "Maximum nodes to return (1-1000). Defaults to 100." },
                    port = new { type = "integer", description = "Optional explicit sensor port." },
                    token = new { type = "string", description = "Optional explicit sensor token." }
                }
            }
        },
        new
        {
            name = "inspect-runtime-assets",
            description = "[Live Perception - Tier 2] Inspects runtime-loaded asset containers and in-memory assets via the connected Vision sensor.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    nameFilter = new { type = "string", description = "Optional asset name substring filter." },
                    assetType = new { type = "string", description = "Optional asset type filter. Defaults to 'All'." },
                    maxResults = new { type = "integer", description = "Maximum loaded assets to return (1-500). Defaults to 50." },
                    port = new { type = "integer", description = "Optional explicit sensor port." },
                    token = new { type = "string", description = "Optional explicit sensor token." }
                }
            }
        },
        new
        {
            name = "analyze-asset-style",
            description = "[Asset Synthesis - Step 1] Analyzes extracted vanilla (or custom) 2D PNGs or 3D .obj/.glb meshes + engine metadata to create/update a reusable StyleProfile in Zone 3 (.candied/games/<Target>/styles/). Automatically renders 4-angle turnaround PNG previews and extracts 3D Style DNA (triangle budget, flat vs smooth shading, bounds, UV coverage) for 3D meshes.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    styleId = new { type = "string", description = "Identifier for this style profile (e.g. 'vanilla-icons', 'mod-steampunk')." },
                    displayName = new { type = "string", description = "Human-readable style title." },
                    mode = new { type = "string", @enum = StyleModeEnum, description = "Style mode ('Vanilla', 'Custom', or 'Free'). Defaults to 'Vanilla'." },
                    referenceImagePaths = new
                    {
                        type = "array",
                        items = new { type = "string" },
                        description = "Paths to extracted vanilla PNGs or 3D .obj/.glb meshes (auto-rendered to turnaround PNGs + 3D Style DNA). Required for Vanilla mode."
                    },
                    sampleAssetName = new { type = "string", description = "Optional game asset name to inspect real engine metadata (PPU/pivot/9-slice/FilterMode or 3D vertex/triangle/bounds/shader)." },
                    sampleAssetType = new { type = "string", description = "Optional asset type filter ('Sprite', 'Texture2D', 'Mesh', or 'Material')." },
                    sampleAssetKey = new { type = "string", description = "Optional exact asset key/PathID." },
                    medium = new { type = "string", description = "Optional visual medium override (e.g. '16-bit pixel art', 'watercolor ink')." },
                    shadingStyle = new { type = "string", description = "Optional shading style override." },
                    outlineStyle = new { type = "string", description = "Optional outline style override." },
                    perspective = new { type = "string", description = "Optional perspective/framing override." },
                    isPixelArt = new { type = "boolean", description = "Optional explicit pixel-art flag." },
                    lightingDirection = new { type = "string", description = "Optional key light direction." },
                    negativeConstraints = new { type = "array", items = new { type = "string" }, description = "Extra things to avoid." },
                    notes = new { type = "string", description = "Optional style notes." },
                    targetPath = new { type = "string", description = "Optional target path." }
                },
                required = ReqStyleId
            }
        },
        new
        {
            name = "manage-asset-profile",
            description = "[Asset Synthesis - Game Specifics] Reads or updates game-specific asset archetypes (dimensions, compositing layers/frames/masks, derived maps, injection recipes) in .candied/games/<Target>/asset_profile.json.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    action = new { type = "string", @enum = ProfileActionEnum, description = "'get' (default) or 'upsert'." },
                    archetypeId = new { type = "string", description = "Archetype identifier (e.g. 'ItemIcon', 'CardArt', 'PotionMask') when upserting." },
                    displayName = new { type = "string", description = "Display name for the archetype." },
                    kind = new { type = "string", @enum = AssetKindEnum, description = "Asset kind." },
                    defaultStyleId = new { type = "string", description = "Default styleId linked to this archetype." },
                    targetWidth = new { type = "integer", description = "Target width in pixels." },
                    targetHeight = new { type = "integer", description = "Target height in pixels." },
                    alphaMode = new { type = "string", @enum = AlphaPolicyEnum, description = "Alpha channel policy." },
                    sampling = new { type = "string", @enum = SamplingPolicyEnum, description = "Resampling / engine filter policy." },
                    paletteEnforcement = new { type = "string", @enum = PalettePolicyEnum, description = "Palette quantization policy." },
                    paddingRatio = new { type = "number", description = "Normalized padding around trimmed subject (0.0-0.4)." },
                    pivotX = new { type = "number", description = "Normalized pivot X (0.0-1.0)." },
                    pivotY = new { type = "number", description = "Normalized pivot Y (0.0-1.0)." },
                    addOutlineThicknessPx = new { type = "integer", description = "Optional outline thickness in pixels (0-6)." },
                    addOutlineColorHex = new { type = "string", description = "Optional outline hex color." },
                    compositeLayers = new
                    {
                        type = "array",
                        description = "Optional composite layers (role='underlay'|'overlay'|'mask', imagePath, opacity).",
                        items = new
                        {
                            type = "object",
                            properties = new
                            {
                                role = new { type = "string" },
                                imagePath = new { type = "string" },
                                opacity = new { type = "number" }
                            }
                        }
                    },
                    generateAlphaMask = new { type = "boolean", description = "Derive grayscale alpha mask PNG." },
                    generateNormalMap = new { type = "boolean", description = "Derive tangent-space normal map PNG." },
                    targetScaleMeters = new { type = "number", description = "Optional 3D mesh target scale (max bounding dimension in meters)." },
                    maxTriangles = new { type = "integer", description = "Optional 3D mesh maximum triangle budget." },
                    pivotPolicy = new { type = "string", @enum = PivotPolicyEnum, description = "3D mesh pivot placement ('KeepSource', 'CenterBounds', 'BottomCenter')." },
                    requireUvs = new { type = "boolean", description = "Require UV coordinates on 3D meshes." },
                    flipHandednessX = new { type = "boolean", description = "Mirror X axis & flip winding when converting right-handed to left-handed coordinates." },
                    albedoTexturePath = new { type = "string", description = "Optional paired 3D albedo texture PNG path." },
                    normalMapPath = new { type = "string", description = "Optional paired 3D normal map PNG path." },
                    roughnessMapPath = new { type = "string", description = "Optional paired 3D roughness/metallic gloss map PNG path." },
                    shaderHint = new { type = "string", description = "Preferred engine shader name (e.g. 'Universal Render Pipeline/Lit', 'Standard')." },
                    baseColorHex = new { type = "string", description = "Material base color hex tint." },
                    metallic = new { type = "number", description = "PBR metallic factor (0.0-1.0)." },
                    smoothness = new { type = "number", description = "PBR smoothness/glossiness factor (0.0-1.0)." },
                    useBlenderCli = new { type = "boolean", description = "Use portable Blender CLI if installed in .candied/cache/tools/blender/ (defaults to true)." },
                    sampleAssetNameForSpec = new { type = "string", description = "Optional vanilla asset name to auto-populate size/sampling/pivot/border or 3D bounds/shader from engine." },
                    sampleAssetType = new { type = "string", description = "Optional asset type filter." },
                    injectionRecipeNotes = new { type = "string", description = "Game-specific notes on how to wire/inject this archetype." },
                    generalInjectionNotes = new { type = "string", description = "Target-wide asset injection notes." },
                    targetPath = new { type = "string", description = "Optional target path." }
                }
            }
        },
        new
        {
            name = "prepare-asset-brief",
            description = "[Asset Synthesis - Step 2] Enforces Vanilla/Custom/Free style guardrails, creates an isolated staging job in Zone 3, selects an optimal chroma-key backdrop color, and returns a structured brief. If the user has not explicitly specified a style mode ('Vanilla', 'Custom', or 'Free'), ask the user first instead of guessing.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    assetId = new { type = "string", description = "Unique asset identifier (e.g. 'obsidian_blade')." },
                    subjectPrompt = new { type = "string", description = "Detailed description of the asset subject to synthesize." },
                    mode = new { type = "string", @enum = StyleModeEnum, description = "Style control mode ('Vanilla', 'Custom', or 'Free')." },
                    intent = new { type = "string", @enum = SynthesisIntentEnum, description = "'GenerateNew', 'EditFromTemplate', or 'CompositeOnly'. Defaults to 'GenerateNew'." },
                    styleId = new { type = "string", description = "Saved StyleProfile identifier." },
                    archetypeId = new { type = "string", description = "Saved GameAssetProfile archetype identifier." },
                    additionalReferenceImagePaths = new { type = "array", items = new { type = "string" }, description = "Extra reference PNG paths." },
                    templateImagePath = new { type = "string", description = "Optional extracted vanilla image used as structural template for EditFromTemplate." },
                    targetWidth = new { type = "integer", description = "Optional target width override." },
                    targetHeight = new { type = "integer", description = "Optional target height override." },
                    kind = new { type = "string", @enum = AssetKindEnum, description = "Optional asset kind override." },
                    alphaMode = new { type = "string", @enum = AlphaPolicyEnum, description = "Optional alpha policy override." },
                    sampling = new { type = "string", @enum = SamplingPolicyEnum, description = "Optional sampling policy override." },
                    paletteEnforcement = new { type = "string", @enum = PalettePolicyEnum, description = "Optional palette enforcement override." },
                    addOutlineThicknessPx = new { type = "integer", description = "Optional outline thickness in px." },
                    generateAlphaMask = new { type = "boolean", description = "Generate derived alpha mask." },
                    generateNormalMap = new { type = "boolean", description = "Generate derived normal map." },
                    targetScaleMeters = new { type = "number", description = "Optional 3D mesh target scale (max dimension in meters)." },
                    maxTriangles = new { type = "integer", description = "Optional 3D mesh max triangle budget." },
                    pivotPolicy = new { type = "string", @enum = PivotPolicyEnum, description = "3D mesh pivot placement ('KeepSource', 'CenterBounds', 'BottomCenter')." },
                    requireUvs = new { type = "boolean", description = "Require UV coordinates on 3D meshes." },
                    flipHandednessX = new { type = "boolean", description = "Flip X handedness and triangle winding." },
                    albedoTexturePath = new { type = "string", description = "Optional paired 3D albedo texture PNG path." },
                    normalMapPath = new { type = "string", description = "Optional paired 3D normal map PNG path." },
                    roughnessMapPath = new { type = "string", description = "Optional paired 3D roughness/metallic map PNG path." },
                    shaderHint = new { type = "string", description = "Preferred engine shader name." },
                    baseColorHex = new { type = "string", description = "Material base color hex tint." },
                    metallic = new { type = "number", description = "PBR metallic factor (0.0-1.0)." },
                    smoothness = new { type = "number", description = "PBR smoothness factor (0.0-1.0)." },
                    useBlenderCli = new { type = "boolean", description = "Use portable Blender CLI if available." },
                    customStyleGuidance = new { type = "string", description = "Explicit style guide text for Custom mode." },
                    customPaletteHex = new { type = "array", items = new { type = "string" }, description = "Explicit hex palette for Custom mode." },
                    targetPath = new { type = "string", description = "Optional target path." }
                },
                required = ReqAssetIdAndPrompt
            }
        },
        new
        {
            name = "generate-3d-asset",
            description = "[Asset Synthesis - Step 2.5 (3D Factory)] Generates a new 3D mesh candidate directly inside job staging using 100% local zero-cost backends: (1) 'blender' headless authoring/kitbashing harness (from an extracted vanilla baseTemplateMeshPath and/or procedural bpy/bmesh script with automatic Smart UV Project, Vanilla flat/smooth shading matching, 2D albedo texture binding, triangle budget decimate, and on-demand portable Blender download into .candied/cache/tools/blender/), or (2) 'local_http' local GPU image-to-3D server (Hunyuan3D / ComfyUI / TripoSR via CANDIED_LOCAL_3D_ENDPOINT or asset_providers.json). With autoIngest=true (default), immediately normalizes, runs 3D QC, and renders comparison_sheet.png.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    jobId = new { type = "string", description = "Mesh3D staging job ID returned by prepare-asset-brief." },
                    backend = new { type = "string", @enum = MeshGenBackendEnum, description = "'auto' (default), 'blender', or 'local_http'." },
                    baseTemplateMeshPath = new { type = "string", description = "Optional extracted vanilla .obj/.glb mesh to import into Blender as 'base_obj' for kitbashing/editing." },
                    blenderPythonScript = new { type = "string", description = "Python authoring script using bpy/bmesh/mathutils (executed inside Candied's static safety validator & post-normalization harness)." },
                    sourceConceptImagePath = new { type = "string", description = "2D Vanilla/Custom concept PNG path used as input for 'local_http' image-to-3D servers." },
                    albedoTexturePath = new { type = "string", description = "Optional 2D Vanilla/Custom albedo texture PNG to bind onto the generated mesh." },
                    localEndpoint = new { type = "string", description = "Optional localhost HTTP endpoint override for local_http image-to-3D." },
                    autoSmartUv = new { type = "boolean", description = "Run Smart UV Project automatically in Blender when mesh lacks UVs. Defaults to true." },
                    matchVanillaShading = new { type = "boolean", description = "Match flat/smooth polygon shading to StyleProfile.MeshStyleDna. Defaults to true." },
                    autoIngest = new { type = "boolean", description = "Automatically run ingest-asset-candidate (QC + turnaround + comparison_sheet.png). Defaults to true." },
                    useBlenderTurnaroundRender = new { type = "boolean", description = "Render 4-angle turnaround via Blender Workbench instead of fast SkiaSharp software renderer. Defaults to false." },
                    allowToolDownload = new { type = "boolean", description = "Allow one-time portable Blender download into .candied/cache/tools/blender/ if missing. Defaults to true." },
                    targetPath = new { type = "string", description = "Optional target path." }
                },
                required = ReqJobId
            }
        },
        new
        {
            name = "ingest-asset-candidate",
            description = "[Asset Synthesis - Step 3] Imports 1-4 raw candidate files (2D PNG/SVG or 3D .obj/.glb, plus .fbx/.gltf with portable Blender CLI), runs 2D background removal/normalization or 3D pivot/scale normalization + 4-angle turnaround rendering, computes QC metrics, and builds comparison_sheet.png.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    jobId = new { type = "string", description = "Staging job ID returned by prepare-asset-brief." },
                    rawCandidatePaths = new { type = "array", items = new { type = "string" }, description = "Paths to generated PNG/SVG (2D) or OBJ/GLB/FBX/glTF (3D) candidate files." },
                    backgroundRemovalOverride = new { type = "string", @enum = BgRemovalEnum, description = "Optional 2D background removal strategy override." },
                    useBlenderTurnaroundRender = new { type = "boolean", description = "Use Blender Workbench for 3D 4-angle turnaround rendering instead of fast SkiaSharp rasterizer. Defaults to false." },
                    allowToolDownload = new { type = "boolean", description = "Allow one-time portable Blender download if required for .fbx/.gltf conversion. Defaults to false." },
                    targetPath = new { type = "string", description = "Optional target path." }
                },
                required = ReqJobIdAndRaw
            }
        },
        new
        {
            name = "review-asset-job",
            description = "[Asset Synthesis - Step 4 (Mandatory Human-in-the-Loop)] Auto-launches Candied Studio's standalone Asset Visual Review stage (or presents comparison_sheet.png in chat) for explicit human approval before 'promote-asset' is allowed. Agents cannot self-approve.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    jobId = new { type = "string", description = "Staging job ID." },
                    reviewMode = new { type = "string", @enum = ReviewModeEnum, description = "'auto' (launches/uses Studio visual review card, else chat human review), 'studio', or 'chat'. Defaults to 'auto'." },
                    decision = new { type = "string", @enum = ReviewDecisionEnum, description = "Optional decision ('approve', 'regenerate', 'reject'). 'approve' requires humanConfirmedInChat=true after showing the preview to the user." },
                    candidateId = new { type = "string", description = "Candidate ID to approve (e.g. 'cand_0')." },
                    notes = new { type = "string", description = "Optional review notes." },
                    addApprovedToStyleReferences = new { type = "boolean", description = "Append approved asset preview/image to Custom StyleProfile references for mod-wide consistency. Defaults to true." },
                    timeoutSeconds = new { type = "integer", description = "Wait chunk duration in seconds per MCP call (5-90). Defaults to 90; if 'Waiting' is returned, call again with 'reviewId'." },
                    reviewId = new { type = "string", description = "Existing reviewId returned by a previous 'Waiting' response to resume waiting without resetting Studio's review card." },
                    humanConfirmedInChat = new { type = "boolean", description = "Set true ONLY when the user explicitly approved the presented asset preview in chat. Required when passing decision='approve'." },
                    targetPath = new { type = "string", description = "Optional target path." }
                },
                required = ReqJobId
            }
        },
        new
        {
            name = "promote-asset",
            description = "[Asset Synthesis - Step 5] Enforces human review approval + the technical QC gate and delegates to the active target platform's IAssetIntegrationCapability to bake the approved 2D sprite/texture or 3D mesh/material into mods/<ModName>/Assets/, update candied_assets.manifest.json, and upgrade AssetLoader.cs (LoadSprite, LoadTexture, LoadMesh, LoadMaterial, CreateMeshObject).",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    jobId = new { type = "string", description = "Staging job ID." },
                    modProjectOrDirectory = new { type = "string", description = "Path to the mod .csproj or mod directory under mods/<ModName>/." },
                    candidateId = new { type = "string", description = "Optional candidate ID override (defaults to approved candidate or first passing candidate)." },
                    injectionMode = new { type = "string", @enum = InjectionModeEnum, description = "'AddNew' (default) or 'ReplaceExisting'." },
                    replaceTargetAssetName = new { type = "string", description = "Original game asset name when injectionMode is 'ReplaceExisting'." },
                    forceBypassQc = new { type = "boolean", description = "Bypass failed technical QC checks (only when intentionally overriding). Defaults to false." },
                    targetPath = new { type = "string", description = "Optional target path." }
                },
                required = ReqJobIdAndMod
            }
        }
    ];

    public static object GetAllTools(IReadOnlyList<PlatformToolDefinition>? platformTools = null)
    {
        var tools = new List<object>(CoreTools);

        if (platformTools != null)
        {
            foreach (var pt in platformTools)
            {
                var props = new Dictionary<string, object>();
                var reqs = new List<string>();

                foreach (var param in pt.Parameters)
                {
                    props[param.Name] = new
                    {
                        type = param.Type,
                        description = param.Description
                    };
                    if (param.Required)
                    {
                        reqs.Add(param.Name);
                    }
                }

                tools.Add(new
                {
                    name = pt.Name,
                    description = pt.Description,
                    inputSchema = new
                    {
                        type = "object",
                        properties = props,
                        required = reqs.ToArray()
                    }
                });
            }
        }

        return new { tools };
    }
}

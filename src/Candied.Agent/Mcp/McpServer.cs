using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Candied.Core.Models;
using Candied.Vision.Controls;
using Candied.Vision.Protocol;

namespace Candied.Agent.Mcp;

internal sealed class McpServer
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        WriteIndented = false
    };

    private readonly AgentWorkbenchService _workbench;

    public McpServer(AgentWorkbenchService workbench)
    {
        _workbench = workbench ?? throw new ArgumentNullException(nameof(workbench));
    }

    public async Task RunAsync(TextReader input, TextWriter output, CancellationToken ct = default)
    {
        string? line;
        var activeTasks = new List<Task>();
        using var writeLock = new SemaphoreSlim(1, 1);

        while (!ct.IsCancellationRequested && (line = await input.ReadLineAsync(ct).ConfigureAwait(false)) != null)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            string currentLine = line;
            var task = Task.Run(async () =>
            {
                string? responseJson = await HandleMessageAsync(currentLine, ct).ConfigureAwait(false);
                if (responseJson != null)
                {
                    await writeLock.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        await output.WriteLineAsync(responseJson).ConfigureAwait(false);
                        await output.FlushAsync(ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        writeLock.Release();
                    }
                }
            }, ct);

            activeTasks.Add(task);
        }

        await Task.WhenAll(activeTasks).ConfigureAwait(false);
    }

    public async Task<string?> HandleMessageAsync(string requestJson, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(requestJson))
        {
            return null;
        }

        requestJson = requestJson.TrimStart('\uFEFF').Trim();
        if (string.IsNullOrWhiteSpace(requestJson))
        {
            return null;
        }

        JsonRpcRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<JsonRpcRequest>(requestJson, JsonOptions);
        }
        catch (JsonException)
        {
            var parseErrorResponse = JsonRpcResponse.CreateError(
                null,
                JsonRpcErrorCodes.ParseError,
                "Parse error: invalid JSON received.");
            return JsonSerializer.Serialize(parseErrorResponse, JsonOptions);
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Method))
        {
            var invalidRequest = JsonRpcResponse.CreateError(
                null,
                JsonRpcErrorCodes.InvalidRequest,
                "Invalid Request: missing method name.");
            return JsonSerializer.Serialize(invalidRequest, JsonOptions);
        }

        if (request.Method.Equals("notifications/initialized", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        try
        {
            return request.Method switch
            {
                "initialize" => HandleInitialize(request),
                "ping" => HandlePing(request),
                "tools/list" => HandleToolsList(request),
                "tools/call" => await HandleToolsCallAsync(request, ct).ConfigureAwait(false),
                _ => HandleMethodNotFound(request)
            };
        }
        catch (Exception ex)
        {
            var internalError = JsonRpcResponse.CreateError(
                request.Id,
                JsonRpcErrorCodes.InternalError,
                $"Internal server error: {ex.Message}");
            return JsonSerializer.Serialize(internalError, JsonOptions);
        }
    }

    private string HandleInitialize(JsonRpcRequest request)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Candied is a multi-platform autonomous reverse-engineering, live vision, and modding workbench for PC and emulated games.");
        sb.AppendLine("Standard Modding & Live Perception Pipeline:");
        sb.AppendLine("1. Call 'inspect(targetPath, runnerPath?)' to detect platform capabilities, mod loader status, and code modules.");
        sb.AppendLine("2. If EnvironmentSetup is supported and modLoader.isInstalled is false, call 'setup()'.");
        sb.AppendLine("3. Call 'extract-code(moduleName)' on the primary CoreLogic module, then query symbols/code via 'query', 'search-code', and 'type'.");
        sb.AppendLine("4. Launch any game or emulator directly in Candied Studio via 'game-launch(targetPath, runnerPath?)' — Tier 1 BaseWindow screenshot & input work immediately; Tier 2 SensorBridge connects automatically when a sensor is present.");
        sb.AppendLine("5. Interact via 'screenshot', 'capture-clip' (temporal contact-sheet), 'send-input' (pointer, keyboard, gamepad — physical input stays active by default), 'trigger-action', or delegate complex in-game navigation/verification to the player via 'request-human-action' (Co-Pilot banner in Studio; players can press F12 in-game for instant screenshots and if status=='Waiting' call again with returned requestId).");
        sb.AppendLine("6. Call 'scaffold(modName)', author your mod code in 'mods/<ModName>/', compile via 'build(projectFilePath)', and verify via 'logs' and 'screenshot'.");
        sb.AppendLine("7. For custom/vanilla 2D or 3D mod assets, follow the controlled Human-in-the-Loop Asset Synthesis pipeline: FIRST ask the user which style ('Vanilla', 'Custom', or 'Free') they prefer if not already specified, then run 'extract-assets' -> 'analyze-asset-style' -> 'prepare-asset-brief' -> generate 2D PNG/SVG or call 'generate-3d-asset' -> 'ingest-asset-candidate' -> 'review-asset-job' (NEVER self-approve; opens Candied Studio Asset Review or waits for explicit chat confirmation) -> 'promote-asset'.");
        sb.AppendLine();
        sb.AppendLine("Operational Guardrails:");
        sb.AppendLine("- NEVER launch 'Candied.Studio.exe', 'Candied.Agent.exe game-launch', or target games through a shell/terminal command. Sandboxed AI shells run on hidden Windows desktops (e.g. 'exebox-*') invisible to the user and Candied blocks non-interactive Studio launches. Always invoke 'game-launch' via MCP; if the MCP server is disconnected (for example right after running setup.ps1), STOP and ask the user to reload/reconnect it.");
        sb.AppendLine("- Always call 'game-close' before 'build' to release file locks on deployed mod binaries.");
        sb.AppendLine("- Pause and ask for explicit user confirmation before modifying multiplayer or anti-cheat-protected game installations.");

        foreach (var guide in _workbench.GetPlatformGuides())
        {
            sb.AppendLine();
            sb.AppendLine(guide.MarkdownContent);
        }

        var result = new
        {
            protocolVersion = "2024-11-05",
            capabilities = new
            {
                tools = new { }
            },
            serverInfo = new
            {
                name = "Candied-workbench",
                version = "2.0.0"
            },
            instructions = sb.ToString()
        };

        var response = JsonRpcResponse.Success(request.Id, result);
        return JsonSerializer.Serialize(response, JsonOptions);
    }

    private static string HandlePing(JsonRpcRequest request)
    {
        var response = JsonRpcResponse.Success(request.Id, new { });
        return JsonSerializer.Serialize(response, JsonOptions);
    }

    private string HandleToolsList(JsonRpcRequest request)
    {
        var tools = McpToolDefinitions.GetAllTools(_workbench.GetPlatformTools());
        var response = JsonRpcResponse.Success(request.Id, tools);
        return JsonSerializer.Serialize(response, JsonOptions);
    }

    private async Task<string> HandleToolsCallAsync(JsonRpcRequest request, CancellationToken ct)
    {
        if (request.Params is null || request.Params.Value.ValueKind != JsonValueKind.Object)
        {
            var invalidParams = JsonRpcResponse.CreateError(
                request.Id,
                JsonRpcErrorCodes.InvalidParams,
                "Missing parameters object for tools/call.");
            return JsonSerializer.Serialize(invalidParams, JsonOptions);
        }

        var paramsObj = request.Params.Value;
        if (!paramsObj.TryGetProperty("name", out var nameProp) || nameProp.ValueKind != JsonValueKind.String)
        {
            var invalidParams = JsonRpcResponse.CreateError(
                request.Id,
                JsonRpcErrorCodes.InvalidParams,
                "Missing 'name' property in tools/call parameters.");
            return JsonSerializer.Serialize(invalidParams, JsonOptions);
        }

        string toolName = nameProp.GetString()!;
        JsonElement arguments = paramsObj.TryGetProperty("arguments", out var argsProp) && argsProp.ValueKind == JsonValueKind.Object
            ? argsProp
            : default;

        string? toolOutputJson = await DispatchCoreToolAsync(toolName, arguments, ct).ConfigureAwait(false);
        if (toolOutputJson == null)
        {
            bool isPlatformTool = _workbench.GetPlatformTools()
                .Any(t => string.Equals(t.Name, toolName, StringComparison.OrdinalIgnoreCase));

            if (!isPlatformTool)
            {
                var unknownTool = JsonRpcResponse.CreateError(
                    request.Id,
                    JsonRpcErrorCodes.MethodNotFound,
                    $"Unknown tool name: '{toolName}'.");
                return JsonSerializer.Serialize(unknownTool, JsonOptions);
            }

            var dictArgs = ExtractStringDictionary(arguments);
            toolOutputJson = await _workbench.ExecutePlatformToolAsync(toolName, dictArgs, ct).ConfigureAwait(false);
        }

        bool isError = false;
        try
        {
            using var doc = JsonDocument.Parse(toolOutputJson);
            if (doc.RootElement.TryGetProperty("success", out var successProp) &&
                (successProp.ValueKind == JsonValueKind.True || successProp.ValueKind == JsonValueKind.False))
            {
                isError = !successProp.GetBoolean();
            }
        }
        catch (JsonException)
        {
        }

        var mcpResult = new
        {
            content = new object[]
            {
                new
                {
                    type = "text",
                    text = toolOutputJson
                }
            },
            isError
        };

        var response = JsonRpcResponse.Success(request.Id, mcpResult);
        return JsonSerializer.Serialize(response, JsonOptions);
    }

    private async Task<string?> DispatchCoreToolAsync(string toolName, JsonElement arguments, CancellationToken ct)
    {
        switch (toolName)
        {
            case "inspect":
                return await _workbench.InspectTargetAsync(
                    GetStringArg(arguments, "targetPath", "target_path") ?? string.Empty,
                    GetStringArg(arguments, "runnerPath", "runner_path"),
                    GetBoolArg(arguments, "includeAuxiliaryModules", "include_auxiliary_modules") ?? false,
                    ct).ConfigureAwait(false);

            case "setup":
                return await _workbench.SetupEnvironmentAsync(
                    GetStringArg(arguments, "targetPath", "target_path"),
                    GetStringArg(arguments, "runnerPath", "runner_path"),
                    GetBoolArg(arguments, "forceReinstall", "force_reinstall") ?? false,
                    GetBoolArg(arguments, "enableConsoleLogging", "enable_console_logging") ?? false,
                    ct).ConfigureAwait(false);

            case "rollback":
                return await _workbench.RollbackEnvironmentAsync(
                    GetStringArg(arguments, "targetPath", "target_path"),
                    GetStringArg(arguments, "runnerPath", "runner_path"),
                    ct).ConfigureAwait(false);

            case "extract-code":
            case "extract_code":
                return await _workbench.ExtractCodeAsync(
                    GetStringArg(arguments, "moduleName", "module_name") ?? string.Empty,
                    GetStringArg(arguments, "targetPath", "target_path"),
                    GetStringArg(arguments, "runnerPath", "runner_path"),
                    ct).ConfigureAwait(false);

            case "query":
                return await _workbench.QuerySymbolsAsync(
                    GetStringArg(arguments, "searchTerm", "search_term", "query") ?? string.Empty,
                    GetStringArg(arguments, "targetPath", "target_path"),
                    GetStringArg(arguments, "runnerPath", "runner_path"),
                    GetStringArg(arguments, "kind"),
                    GetStringArg(arguments, "namespacePrefix", "namespace_prefix"),
                    GetStringArg(arguments, "moduleFilter", "module_filter"),
                    GetIntArg(arguments, "limit", "maxResults", "max_results") ?? 25,
                    ct).ConfigureAwait(false);

            case "search-code":
            case "search_code":
                return await _workbench.SearchCodeAsync(
                    GetStringArg(arguments, "pattern", "query") ?? string.Empty,
                    GetStringArg(arguments, "targetPath", "target_path"),
                    GetStringArg(arguments, "runnerPath", "runner_path"),
                    GetStringArg(arguments, "namespacePrefix", "namespace_prefix"),
                    GetStringArg(arguments, "moduleFilter", "module_filter"),
                    GetIntArg(arguments, "maxResults", "max_results", "limit") ?? 25,
                    ct).ConfigureAwait(false);

            case "type":
                return await _workbench.GetTypeDetailAsync(
                    GetStringArg(arguments, "fullTypeName", "full_type_name") ?? string.Empty,
                    GetStringArg(arguments, "targetPath", "target_path"),
                    GetStringArg(arguments, "runnerPath", "runner_path"),
                    GetBoolArg(arguments, "signaturesOnly", "signatures_only") ?? false,
                    GetStringArg(arguments, "memberFilter", "member_filter"),
                    ct).ConfigureAwait(false);

            case "notes":
                return await _workbench.SaveResearchNotesAsync(
                    GetStringArg(arguments, "notes") ?? string.Empty,
                    GetStringArg(arguments, "targetPath", "target_path"),
                    GetStringArg(arguments, "runnerPath", "runner_path"),
                    ct).ConfigureAwait(false);

            case "index-assets":
            case "index_assets":
                return await _workbench.IndexAssetsAsync(
                    GetStringArg(arguments, "targetPath", "target_path"),
                    GetStringArg(arguments, "runnerPath", "runner_path"),
                    GetBoolArg(arguments, "forceReindex", "force_reindex") ?? false,
                    ct).ConfigureAwait(false);

            case "discover-assets":
            case "discover_assets":
                return await _workbench.DiscoverAssetsAsync(
                    GetStringArg(arguments, "searchPattern", "search_pattern"),
                    GetStringArg(arguments, "assetType", "asset_type"),
                    GetIntArg(arguments, "maxResults", "max_results", "limit") ?? 50,
                    GetStringArg(arguments, "targetPath", "target_path"),
                    GetStringArg(arguments, "runnerPath", "runner_path"),
                    GetStringArg(arguments, "containerName", "container_name"),
                    GetStringArg(arguments, "assetKey", "asset_key"),
                    GetIntArg(arguments, "offset") ?? 0,
                    ct).ConfigureAwait(false);

            case "extract-assets":
            case "extract_assets":
                return await _workbench.ExtractAssetsAsync(
                    GetStringArg(arguments, "searchPattern", "search_pattern"),
                    GetStringArg(arguments, "assetType", "asset_type"),
                    GetIntArg(arguments, "maxResults", "max_results", "limit") ?? 50,
                    GetStringArg(arguments, "outputDirectory", "output_directory"),
                    GetStringArg(arguments, "targetPath", "target_path"),
                    GetStringArg(arguments, "runnerPath", "runner_path"),
                    GetStringArg(arguments, "containerName", "container_name"),
                    GetStringArg(arguments, "assetKey", "asset_key"),
                    GetBoolArg(arguments, "disambiguateCollisions", "disambiguate_collisions") ?? true,
                    ct).ConfigureAwait(false);

            case "scaffold":
                return await ExecuteScaffoldToolAsync(arguments, ct).ConfigureAwait(false);

            case "build":
                return await _workbench.BuildModAsync(
                    GetStringArg(arguments, "projectFilePath", "project_file_path") ?? string.Empty,
                    GetStringArg(arguments, "configuration", "config") ?? "Debug",
                    ct).ConfigureAwait(false);

            case "logs":
                LogLevel? minLevel = null;
                string? levelStr = GetStringArg(arguments, "minLevel", "min_level");
                if (!string.IsNullOrWhiteSpace(levelStr) && Enum.TryParse<LogLevel>(levelStr, ignoreCase: true, out var parsedLevel))
                {
                    minLevel = parsedLevel;
                }

                return await _workbench.ReadLogsAsync(
                    GetStringArg(arguments, "logFilePath", "log_file_path"),
                    GetIntArg(arguments, "maxLines", "max_lines") ?? 200,
                    minLevel,
                    GetStringArg(arguments, "targetPath", "target_path"),
                    GetStringArg(arguments, "runnerPath", "runner_path"),
                    ct).ConfigureAwait(false);

            case "game-launch":
            case "game_launch":
                return await _workbench.LaunchInStudioAsync(
                    GetStringArg(arguments, "targetPath", "target_path"),
                    GetStringArg(arguments, "runnerPath", "runner_path"),
                    GetStringArg(arguments, "extraArguments", "extra_arguments"),
                    GetStringArg(arguments, "waitForLog", "wait_for_log"),
                    GetIntArg(arguments, "stabilityTimeoutSeconds", "stability_timeout_seconds") ?? 30,
                    ct).ConfigureAwait(false);

            case "game-close":
            case "game_close":
                return await _workbench.CloseStudioTargetAsync(ct).ConfigureAwait(false);

            case "recent-targets":
            case "recent_targets":
                return await _workbench.ListRecentTargetsAsync(ct).ConfigureAwait(false);

            case "status":
                return await _workbench.GetTargetStatusAsync(
                    GetStringArg(arguments, "targetPath", "target_path"),
                    GetStringArg(arguments, "runnerPath", "runner_path"),
                    ct).ConfigureAwait(false);

            case "capabilities":
                return await _workbench.GetCapabilitiesAsync(
                    GetIntArg(arguments, "port"),
                    GetStringArg(arguments, "token"),
                    ct).ConfigureAwait(false);

            case "screenshot":
                return await _workbench.CaptureScreenshotAsync(
                    GetStringArg(arguments, "savePath", "save_path"),
                    GetStringArg(arguments, "targetPath", "target_path"),
                    GetIntArg(arguments, "port"),
                    GetStringArg(arguments, "token"),
                    ct).ConfigureAwait(false);

            case "send-input":
            case "send_input":
                return await ExecuteSendInputToolAsync(arguments, ct).ConfigureAwait(false);

            case "get-controls":
            case "get_controls":
                return await _workbench.GetControlsAsync(
                    GetStringArg(arguments, "targetPath", "target_path"),
                    GetStringArg(arguments, "runnerPath", "runner_path"),
                    ct).ConfigureAwait(false);

            case "set-controls":
            case "set_controls":
                return await ExecuteSetControlsToolAsync(arguments, ct).ConfigureAwait(false);

            case "trigger-action":
            case "trigger_action":
                return await _workbench.TriggerActionAsync(
                    GetStringArg(arguments, "actionName", "action_name") ?? string.Empty,
                    GetStringArg(arguments, "targetPath", "target_path"),
                    GetStringArg(arguments, "runnerPath", "runner_path"),
                    GetIntArg(arguments, "port"),
                    GetStringArg(arguments, "token"),
                    ct).ConfigureAwait(false);

            case "wait-idle":
            case "wait_idle":
                return await _workbench.WaitIdleAsync(
                    GetIntArg(arguments, "maxFrames", "max_frames") ?? 10,
                    GetIntArg(arguments, "timeoutMs", "timeout_ms") ?? 3000,
                    GetIntArg(arguments, "port"),
                    GetStringArg(arguments, "token"),
                    ct).ConfigureAwait(false);

            case "list-ui":
            case "list_ui":
                return await _workbench.ListUiElementsAsync(
                    GetIntArg(arguments, "port"),
                    GetStringArg(arguments, "token"),
                    ct).ConfigureAwait(false);

            case "scene-info":
            case "scene_info":
                return await _workbench.GetSceneInfoAsync(
                    GetIntArg(arguments, "port"),
                    GetStringArg(arguments, "token"),
                    ct).ConfigureAwait(false);

            case "inspect-scene":
            case "inspect_scene":
                return await _workbench.InspectSceneAsync(
                    GetStringArg(arguments, "nameFilter", "name_filter"),
                    GetBoolArg(arguments, "includeInactive", "include_inactive") ?? false,
                    GetBoolArg(arguments, "visibleOnly", "visible_only") ?? false,
                    GetStringArg(arguments, "attributeFilter", "attribute_filter"),
                    GetIntArg(arguments, "maxResults", "max_results", "limit") ?? 100,
                    GetIntArg(arguments, "port"),
                    GetStringArg(arguments, "token"),
                    ct).ConfigureAwait(false);

            case "inspect-runtime-assets":
            case "inspect_runtime_assets":
                return await _workbench.InspectRuntimeAssetsAsync(
                    GetStringArg(arguments, "nameFilter", "name_filter"),
                    GetStringArg(arguments, "assetType", "asset_type"),
                    GetIntArg(arguments, "maxResults", "max_results", "limit") ?? 50,
                    GetIntArg(arguments, "port"),
                    GetStringArg(arguments, "token"),
                    ct).ConfigureAwait(false);

            case "capture-clip":
            case "capture_clip":
                return await _workbench.CaptureClipAsync(
                    GetStringArg(arguments, "mode"),
                    GetIntArg(arguments, "durationMs", "duration_ms") ?? 3000,
                    GetIntArg(arguments, "frameCount", "frame_count") ?? 6,
                    GetBoolArg(arguments, "saveIndividualFrames", "save_individual_frames") ?? false,
                    ct).ConfigureAwait(false);

            case "request-human-action":
            case "request_human_action":
                return await ExecuteRequestHumanActionToolAsync(arguments, ct).ConfigureAwait(false);

            case "analyze-asset-style":
            case "analyze_asset_style":
                return await ExecuteAnalyzeAssetStyleToolAsync(arguments, ct).ConfigureAwait(false);

            case "manage-asset-profile":
            case "manage_asset_profile":
                return await ExecuteManageAssetProfileToolAsync(arguments, ct).ConfigureAwait(false);

            case "prepare-asset-brief":
            case "prepare_asset_brief":
                return await ExecutePrepareAssetBriefToolAsync(arguments, ct).ConfigureAwait(false);

            case "generate-3d-asset":
            case "generate_3d_asset":
                return await ExecuteGenerate3DAssetToolAsync(arguments, ct).ConfigureAwait(false);

            case "ingest-asset-candidate":
            case "ingest_asset_candidate":
                return await ExecuteIngestAssetCandidateToolAsync(arguments, ct).ConfigureAwait(false);

            case "review-asset-job":
            case "review_asset_job":
                return await ExecuteReviewAssetJobToolAsync(arguments, ct).ConfigureAwait(false);

            case "promote-asset":
            case "promote_asset":
                return await ExecutePromoteAssetToolAsync(arguments, ct).ConfigureAwait(false);

            default:
                return null;
        }
    }

    private async Task<string> ExecuteRequestHumanActionToolAsync(JsonElement arguments, CancellationToken ct)
    {
        var checklist = new List<string>();
        if (arguments.ValueKind == JsonValueKind.Object &&
            arguments.TryGetProperty("checklist", out var cl) &&
            cl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in cl.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                {
                    checklist.Add(item.GetString()!.Trim());
                }
            }
        }

        return await _workbench.RequestHumanActionAsync(
            title: GetStringArg(arguments, "title") ?? "Verifica Mod in Gioco",
            instructions: GetStringArg(arguments, "instructions", "prompt") ?? string.Empty,
            checklist: checklist.Count > 0 ? checklist : null,
            timeoutSeconds: GetIntArg(arguments, "timeoutSeconds", "timeout_seconds") ?? 90,
            autoCaptureOnComplete: GetBoolArg(arguments, "autoCaptureOnComplete", "auto_capture_on_complete") ?? true,
            requestId: GetStringArg(arguments, "requestId", "request_id"),
            ct: ct).ConfigureAwait(false);
    }

    private async Task<string> ExecuteAnalyzeAssetStyleToolAsync(JsonElement arguments, CancellationToken ct)
    {
        var styleMode = ParseEnumArg(GetStringArg(arguments, "mode"), StyleMode.Vanilla);
        var refs = GetStringArrayArg(arguments, "referenceImagePaths", "reference_image_paths");
        var negatives = GetStringArrayArg(arguments, "negativeConstraints", "negative_constraints");

        string? medium = GetStringArg(arguments, "medium");
        string? shading = GetStringArg(arguments, "shadingStyle", "shading_style");
        string? outline = GetStringArg(arguments, "outlineStyle", "outline_style");
        string? perspective = GetStringArg(arguments, "perspective");
        bool? isPixelArt = GetBoolArg(arguments, "isPixelArt", "is_pixel_art");
        string? lighting = GetStringArg(arguments, "lightingDirection", "lighting_direction");

        VisualGrammar? grammarOverrides = null;
        if (medium != null || shading != null || outline != null || perspective != null || isPixelArt.HasValue || lighting != null || negatives.Count > 0)
        {
            grammarOverrides = new VisualGrammar(
                Medium: medium ?? string.Empty,
                ShadingStyle: shading ?? string.Empty,
                OutlineStyle: outline ?? string.Empty,
                Perspective: perspective ?? string.Empty,
                IsPixelArt: isPixelArt ?? false,
                PixelScale: 1,
                LightingDirection: lighting,
                NegativeConstraints: negatives.Count > 0 ? negatives : null);
        }

        long? sampleKey = long.TryParse(GetStringArg(arguments, "sampleAssetKey", "sample_asset_key"), out long k) ? k : null;

        return await _workbench.AnalyzeAssetStyleAsync(
            styleId: GetStringArg(arguments, "styleId", "style_id") ?? string.Empty,
            displayName: GetStringArg(arguments, "displayName", "display_name"),
            mode: styleMode,
            referenceImagePaths: refs,
            sampleAssetName: GetStringArg(arguments, "sampleAssetName", "sample_asset_name"),
            sampleAssetType: GetStringArg(arguments, "sampleAssetType", "sample_asset_type"),
            sampleAssetKey: sampleKey,
            grammarOverrides: grammarOverrides,
            notes: GetStringArg(arguments, "notes"),
            targetPath: GetStringArg(arguments, "targetPath", "target_path"),
            runnerPath: GetStringArg(arguments, "runnerPath", "runner_path"),
            ct: ct).ConfigureAwait(false);
    }

    private async Task<string> ExecuteManageAssetProfileToolAsync(JsonElement arguments, CancellationToken ct)
    {
        string action = GetStringArg(arguments, "action") ?? "get";
        AssetArchetype? archetype = null;

        string? archetypeId = GetStringArg(arguments, "archetypeId", "archetype_id");
        if (string.Equals(action, "upsert", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(archetypeId))
        {
            var kind = ParseEnumArg(GetStringArg(arguments, "kind"), AssetKind.Sprite2D);
            var alpha = ParseEnumArg(GetStringArg(arguments, "alphaMode", "alpha_mode"), AlphaPolicy.SmoothAlpha);
            var sampling = ParseEnumArg(GetStringArg(arguments, "sampling"), SamplingPolicy.SmoothBilinear);
            var palettePolicy = ParseEnumArg(GetStringArg(arguments, "paletteEnforcement", "palette_enforcement"), PaletteEnforcementPolicy.None);

            var layers = new List<AssetCompositeLayerSpec>();
            if ((arguments.TryGetProperty("compositeLayers", out var cl) || arguments.TryGetProperty("composite_layers", out cl)) &&
                cl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in cl.EnumerateArray())
                {
                    string? imgPath = GetStringArg(item, "imagePath", "image_path");
                    if (!string.IsNullOrWhiteSpace(imgPath))
                    {
                        layers.Add(new AssetCompositeLayerSpec(
                            Role: GetStringArg(item, "role") ?? "overlay",
                            ImagePath: imgPath,
                            Opacity: GetFloatArg(item, "opacity") ?? 1.0f));
                    }
                }
            }

            bool genAlpha = GetBoolArg(arguments, "generateAlphaMask", "generate_alpha_mask") ?? false;
            bool genNormal = GetBoolArg(arguments, "generateNormalMap", "generate_normal_map") ?? false;
            var meshSpec = ParseMeshSpecArgs(arguments, forceWhenKindIs3D: kind is AssetKind.Mesh3D or AssetKind.Material3D);

            var spec = new AssetTechnicalSpec(
                Kind: kind,
                TargetWidth: GetIntArg(arguments, "targetWidth", "target_width") ?? 0,
                TargetHeight: GetIntArg(arguments, "targetHeight", "target_height") ?? 0,
                AlphaMode: alpha,
                Sampling: sampling,
                PaletteEnforcement: palettePolicy,
                Framing: new AssetFramingSpec(
                    PaddingRatio: GetFloatArg(arguments, "paddingRatio", "padding_ratio") ?? 0.08f,
                    PivotX: GetFloatArg(arguments, "pivotX", "pivot_x") ?? 0.5f,
                    PivotY: GetFloatArg(arguments, "pivotY", "pivot_y") ?? 0.5f),
                AddOutlineThicknessPx: GetIntArg(arguments, "addOutlineThicknessPx", "add_outline_thickness_px") ?? 0,
                AddOutlineColorHex: GetStringArg(arguments, "addOutlineColorHex", "add_outline_color_hex") ?? "#181425",
                CompositeLayers: layers.Count > 0 ? layers : null,
                DerivedOutputs: (genAlpha || genNormal) ? new AssetDerivedOutputSpec(genAlpha, genNormal) : null,
                MeshSpec: meshSpec);

            archetype = new AssetArchetype(
                ArchetypeId: archetypeId,
                DisplayName: GetStringArg(arguments, "displayName", "display_name") ?? archetypeId,
                Kind: kind,
                DefaultStyleId: GetStringArg(arguments, "defaultStyleId", "default_style_id"),
                TechnicalSpec: spec,
                InjectionRecipeNotes: GetStringArg(arguments, "injectionRecipeNotes", "injection_recipe_notes"));
        }

        return await _workbench.ManageAssetProfileAsync(
            action: action,
            archetype: archetype,
            sampleAssetNameForSpec: GetStringArg(arguments, "sampleAssetNameForSpec", "sample_asset_name_for_spec"),
            sampleAssetType: GetStringArg(arguments, "sampleAssetType", "sample_asset_type"),
            generalInjectionNotes: GetStringArg(arguments, "generalInjectionNotes", "general_injection_notes"),
            targetPath: GetStringArg(arguments, "targetPath", "target_path"),
            runnerPath: GetStringArg(arguments, "runnerPath", "runner_path"),
            ct: ct).ConfigureAwait(false);
    }

    private async Task<string> ExecutePrepareAssetBriefToolAsync(JsonElement arguments, CancellationToken ct)
    {
        var mode = ParseEnumArg(GetStringArg(arguments, "mode"), StyleMode.Vanilla);
        var intent = ParseEnumArg(GetStringArg(arguments, "intent"), AssetSynthesisIntent.GenerateNew);

        AssetTechnicalSpec? specOverride = null;
        int? tw = GetIntArg(arguments, "targetWidth", "target_width");
        int? th = GetIntArg(arguments, "targetHeight", "target_height");
        string? kindStr = GetStringArg(arguments, "kind");
        string? alphaStr = GetStringArg(arguments, "alphaMode", "alpha_mode");
        string? samplingStr = GetStringArg(arguments, "sampling");
        string? paletteStr = GetStringArg(arguments, "paletteEnforcement", "palette_enforcement");
        int? outlinePx = GetIntArg(arguments, "addOutlineThicknessPx", "add_outline_thickness_px");
        bool? genAlpha = GetBoolArg(arguments, "generateAlphaMask", "generate_alpha_mask");
        bool? genNormal = GetBoolArg(arguments, "generateNormalMap", "generate_normal_map");
        var parsedKind = ParseEnumArg(kindStr, AssetKind.Sprite2D);
        var meshSpec = ParseMeshSpecArgs(arguments, forceWhenKindIs3D: false);

        if (tw.HasValue || th.HasValue || kindStr != null || alphaStr != null || samplingStr != null || paletteStr != null || outlinePx.HasValue || genAlpha.HasValue || genNormal.HasValue || meshSpec != null)
        {
            specOverride = new AssetTechnicalSpec(
                Kind: parsedKind,
                TargetWidth: tw ?? 128,
                TargetHeight: th ?? 128,
                AlphaMode: ParseEnumArg(alphaStr, AlphaPolicy.BinaryCutout),
                Sampling: ParseEnumArg(samplingStr, SamplingPolicy.SmoothBilinear),
                PaletteEnforcement: ParseEnumArg(paletteStr, mode == StyleMode.Vanilla ? PaletteEnforcementPolicy.SoftGuide : PaletteEnforcementPolicy.None),
                Framing: new AssetFramingSpec(),
                AddOutlineThicknessPx: outlinePx ?? 0,
                DerivedOutputs: (genAlpha == true || genNormal == true) ? new AssetDerivedOutputSpec(genAlpha == true, genNormal == true) : null,
                MeshSpec: meshSpec);
        }

        return await _workbench.PrepareAssetBriefAsync(
            assetId: GetStringArg(arguments, "assetId", "asset_id") ?? string.Empty,
            subjectPrompt: GetStringArg(arguments, "subjectPrompt", "subject_prompt") ?? string.Empty,
            mode: mode,
            intent: intent,
            styleId: GetStringArg(arguments, "styleId", "style_id"),
            archetypeId: GetStringArg(arguments, "archetypeId", "archetype_id"),
            additionalReferenceImagePaths: GetStringArrayArg(arguments, "additionalReferenceImagePaths", "additional_reference_image_paths"),
            templateImagePath: GetStringArg(arguments, "templateImagePath", "template_image_path"),
            technicalSpecOverride: specOverride,
            customStyleGuidance: GetStringArg(arguments, "customStyleGuidance", "custom_style_guidance"),
            customPaletteHex: GetStringArrayArg(arguments, "customPaletteHex", "custom_palette_hex"),
            targetPath: GetStringArg(arguments, "targetPath", "target_path"),
            runnerPath: GetStringArg(arguments, "runnerPath", "runner_path"),
            ct: ct).ConfigureAwait(false);
    }

    private async Task<string> ExecuteIngestAssetCandidateToolAsync(JsonElement arguments, CancellationToken ct)
    {
        BackgroundRemovalStrategy? bgOverride = null;
        string? bgStr = GetStringArg(arguments, "backgroundRemovalOverride", "background_removal_override");
        if (!string.IsNullOrWhiteSpace(bgStr) && Enum.TryParse<BackgroundRemovalStrategy>(bgStr, ignoreCase: true, out var parsedBg))
        {
            bgOverride = parsedBg;
        }

        return await _workbench.IngestAssetCandidateAsync(
            jobId: GetStringArg(arguments, "jobId", "job_id") ?? string.Empty,
            rawCandidatePaths: GetStringArrayArg(arguments, "rawCandidatePaths", "raw_candidate_paths"),
            backgroundRemovalOverride: bgOverride,
            targetPath: GetStringArg(arguments, "targetPath", "target_path"),
            runnerPath: GetStringArg(arguments, "runnerPath", "runner_path"),
            useBlenderTurnaroundRender: GetBoolArg(arguments, "useBlenderTurnaroundRender", "use_blender_turnaround_render") ?? false,
            allowToolDownload: GetBoolArg(arguments, "allowToolDownload", "allow_tool_download") ?? false,
            ct: ct).ConfigureAwait(false);
    }

    private async Task<string> ExecuteGenerate3DAssetToolAsync(JsonElement arguments, CancellationToken ct)
    {
        return await _workbench.Generate3DAssetAsync(
            jobId: GetStringArg(arguments, "jobId", "job_id") ?? string.Empty,
            backend: GetStringArg(arguments, "backend") ?? "auto",
            baseTemplateMeshPath: GetStringArg(arguments, "baseTemplateMeshPath", "base_template_mesh_path"),
            blenderPythonScript: GetStringArg(arguments, "blenderPythonScript", "blender_python_script"),
            sourceConceptImagePath: GetStringArg(arguments, "sourceConceptImagePath", "source_concept_image_path"),
            albedoTexturePath: GetStringArg(arguments, "albedoTexturePath", "albedo_texture_path"),
            localEndpoint: GetStringArg(arguments, "localEndpoint", "local_endpoint"),
            autoSmartUv: GetBoolArg(arguments, "autoSmartUv", "auto_smart_uv") ?? true,
            matchVanillaShading: GetBoolArg(arguments, "matchVanillaShading", "match_vanilla_shading") ?? true,
            autoIngest: GetBoolArg(arguments, "autoIngest", "auto_ingest") ?? true,
            useBlenderTurnaroundRender: GetBoolArg(arguments, "useBlenderTurnaroundRender", "use_blender_turnaround_render") ?? false,
            allowToolDownload: GetBoolArg(arguments, "allowToolDownload", "allow_tool_download") ?? true,
            targetPath: GetStringArg(arguments, "targetPath", "target_path"),
            runnerPath: GetStringArg(arguments, "runnerPath", "runner_path"),
            ct: ct).ConfigureAwait(false);
    }

    private async Task<string> ExecuteReviewAssetJobToolAsync(JsonElement arguments, CancellationToken ct)
    {
        return await _workbench.ReviewAssetJobAsync(
            jobId: GetStringArg(arguments, "jobId", "job_id") ?? string.Empty,
            reviewMode: GetStringArg(arguments, "reviewMode", "review_mode") ?? "auto",
            decision: GetStringArg(arguments, "decision"),
            candidateId: GetStringArg(arguments, "candidateId", "candidate_id"),
            notes: GetStringArg(arguments, "notes"),
            addApprovedToStyleReferences: GetBoolArg(arguments, "addApprovedToStyleReferences", "add_approved_to_style_references") ?? true,
            timeoutSeconds: GetIntArg(arguments, "timeoutSeconds", "timeout_seconds") ?? 90,
            targetPath: GetStringArg(arguments, "targetPath", "target_path"),
            runnerPath: GetStringArg(arguments, "runnerPath", "runner_path"),
            reviewId: GetStringArg(arguments, "reviewId", "review_id"),
            humanConfirmedInChat: GetBoolArg(arguments, "humanConfirmedInChat", "human_confirmed_in_chat") ?? false,
            ct: ct).ConfigureAwait(false);
    }

    private async Task<string> ExecutePromoteAssetToolAsync(JsonElement arguments, CancellationToken ct)
    {
        var injMode = ParseEnumArg(GetStringArg(arguments, "injectionMode", "injection_mode"), AssetInjectionMode.AddNew);
        return await _workbench.PromoteAssetAsync(
            jobId: GetStringArg(arguments, "jobId", "job_id") ?? string.Empty,
            modProjectOrDirectory: GetStringArg(arguments, "modProjectOrDirectory", "mod_project_or_directory") ?? string.Empty,
            candidateId: GetStringArg(arguments, "candidateId", "candidate_id"),
            injectionMode: injMode,
            replaceTargetAssetName: GetStringArg(arguments, "replaceTargetAssetName", "replace_target_asset_name"),
            forceBypassQc: GetBoolArg(arguments, "forceBypassQc", "force_bypass_qc") ?? false,
            targetPath: GetStringArg(arguments, "targetPath", "target_path"),
            runnerPath: GetStringArg(arguments, "runnerPath", "runner_path"),
            ct: ct).ConfigureAwait(false);
    }

    private static List<string> GetStringArrayArg(JsonElement arguments, params string[] propertyNames)
    {
        var list = new List<string>();
        if (arguments.ValueKind != JsonValueKind.Object)
        {
            return list;
        }

        foreach (var name in propertyNames)
        {
            if (arguments.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in prop.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                    {
                        list.Add(item.GetString()!.Trim());
                    }
                }

                break;
            }
        }

        return list;
    }

    private static MeshTechnicalSpec? ParseMeshSpecArgs(JsonElement arguments, bool forceWhenKindIs3D)
    {
        float? scale = GetFloatArg(arguments, "targetScaleMeters", "target_scale_meters");
        int? maxTris = GetIntArg(arguments, "maxTriangles", "max_triangles");
        string? pivotStr = GetStringArg(arguments, "pivotPolicy", "pivot_policy");
        bool? requireUvs = GetBoolArg(arguments, "requireUvs", "require_uvs");
        bool? flipX = GetBoolArg(arguments, "flipHandednessX", "flip_handedness_x");
        string? albedo = GetStringArg(arguments, "albedoTexturePath", "albedo_texture_path");
        string? normal = GetStringArg(arguments, "normalMapPath", "normal_map_path");
        string? rough = GetStringArg(arguments, "roughnessMapPath", "roughness_map_path");
        string? shader = GetStringArg(arguments, "shaderHint", "shader_hint");
        string? colorHex = GetStringArg(arguments, "baseColorHex", "base_color_hex");
        float? metallic = GetFloatArg(arguments, "metallic");
        float? smoothness = GetFloatArg(arguments, "smoothness");
        bool? useBlender = GetBoolArg(arguments, "useBlenderCli", "use_blender_cli");

        bool anyMeshArg = forceWhenKindIs3D ||
                          scale.HasValue || maxTris.HasValue || pivotStr != null ||
                          requireUvs.HasValue || flipX.HasValue || albedo != null ||
                          normal != null || rough != null || shader != null ||
                          colorHex != null || metallic.HasValue || smoothness.HasValue || useBlender.HasValue;

        if (!anyMeshArg)
        {
            return null;
        }

        return new MeshTechnicalSpec(
            TargetScaleMeters: scale ?? 1.0f,
            MaxTriangles: maxTris ?? 25000,
            RequireUvs: requireUvs ?? true,
            FlipHandednessX: flipX ?? false,
            PivotPolicy: ParseEnumArg(pivotStr, MeshPivotPolicy.BottomCenter),
            AlbedoTexturePath: albedo,
            NormalMapPath: normal,
            RoughnessOrMaskMapPath: rough,
            PreferredShaderHint: shader,
            BaseColorHex: colorHex,
            Metallic: metallic ?? 0f,
            Smoothness: smoothness ?? 0.5f,
            UseBlenderCliIfAvailable: useBlender ?? true);
    }

    private static TEnum ParseEnumArg<TEnum>(string? value, TEnum fallback) where TEnum : struct, Enum =>
        !string.IsNullOrWhiteSpace(value) && Enum.TryParse<TEnum>(value.Trim(), ignoreCase: true, out var parsed)
            ? parsed
            : fallback;

    private async Task<string> ExecuteScaffoldToolAsync(JsonElement arguments, CancellationToken ct)
    {
        var platformOptions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if ((arguments.TryGetProperty("platformOptions", out var po) || arguments.TryGetProperty("platform_options", out po)) &&
            po.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in po.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.String)
                {
                    platformOptions[prop.Name] = prop.Value.GetString() ?? string.Empty;
                }
            }
        }

        return await _workbench.ScaffoldModAsync(
            modName: GetStringArg(arguments, "modName", "mod_name") ?? string.Empty,
            modId: GetStringArg(arguments, "modId", "mod_id"),
            version: GetStringArg(arguments, "version") ?? "1.0.0",
            outputDirectory: GetStringArg(arguments, "outputDirectory", "output_directory"),
            targetPath: GetStringArg(arguments, "targetPath", "target_path"),
            runnerPath: GetStringArg(arguments, "runnerPath", "runner_path"),
            includeAssetPipeline: GetBoolArg(arguments, "includeAssetPipeline", "include_asset_pipeline") ?? false,
            platformOptions: platformOptions.Count > 0 ? platformOptions : null,
            ct: ct).ConfigureAwait(false);
    }

    private async Task<string> ExecuteSendInputToolAsync(JsonElement arguments, CancellationToken ct)
    {
        string channel = GetStringArg(arguments, "channel") ?? VisionConstants.ChannelPointer;
        string defaultAction = string.Equals(channel, VisionConstants.ChannelPointer, StringComparison.OrdinalIgnoreCase)
            ? "click"
            : "press";

        var modifiers = new List<string>();
        if (arguments.ValueKind == JsonValueKind.Object &&
            arguments.TryGetProperty("modifiers", out var modsArr) &&
            modsArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var m in modsArr.EnumerateArray())
            {
                if (m.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(m.GetString()))
                {
                    modifiers.Add(m.GetString()!.Trim());
                }
            }
        }

        var req = new VisionInputRequest
        {
            Channel = channel,
            Action = GetStringArg(arguments, "action") ?? defaultAction,
            X = GetFloatArg(arguments, "x"),
            Y = GetFloatArg(arguments, "y"),
            Button = GetIntArg(arguments, "button") ?? 0,
            Key = GetStringArg(arguments, "key"),
            Modifiers = modifiers,
            GamepadButton = GetStringArg(arguments, "gamepadButton", "gamepad_button"),
            Stick = GetStringArg(arguments, "stick"),
            StickX = GetFloatArg(arguments, "stickX", "stick_x"),
            StickY = GetFloatArg(arguments, "stickY", "stick_y"),
            HoldFrames = GetIntArg(arguments, "holdFrames", "hold_frames") ?? 6,
            Method = GetStringArg(arguments, "method")
        };

        return await _workbench.SendInputAsync(
            req,
            GetIntArg(arguments, "port"),
            GetStringArg(arguments, "token"),
            ct).ConfigureAwait(false);
    }

    private async Task<string> ExecuteSetControlsToolAsync(JsonElement arguments, CancellationToken ct)
    {
        var entries = new List<ControlActionEntry>();
        if (arguments.ValueKind == JsonValueKind.Object &&
            arguments.TryGetProperty("actions", out var arr) &&
            arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                string? actionName = GetStringArg(item, "actionName", "action_name");
                if (string.IsNullOrWhiteSpace(actionName))
                {
                    continue;
                }

                string displayName = GetStringArg(item, "displayName", "display_name") ?? actionName;
                string channelStr = GetStringArg(item, "channel") ?? "Keyboard";
                if (!Enum.TryParse<InputChannel>(channelStr, ignoreCase: true, out var parsedChannel))
                {
                    parsedChannel = InputChannel.Keyboard;
                }

                var binding = new InputBinding(
                    Channel: parsedChannel,
                    Key: GetStringArg(item, "key"),
                    GamepadButton: GetStringArg(item, "gamepadButton", "gamepad_button"),
                    MouseButton: GetIntArg(item, "mouseButton", "mouse_button") ?? 0,
                    NormalizedX: GetFloatArg(item, "normalizedX", "normalized_x"),
                    NormalizedY: GetFloatArg(item, "normalizedY", "normalized_y"),
                    HoldFrames: GetIntArg(item, "holdFrames", "hold_frames") ?? 6,
                    Description: GetStringArg(item, "description"));

                entries.Add(new ControlActionEntry(actionName, displayName, "agent", [binding]));
            }
        }

        return await _workbench.SetControlsAsync(
            entries,
            overwriteUserBindings: GetBoolArg(arguments, "overwriteUserBindings", "overwrite_user_bindings") ?? false,
            targetPath: GetStringArg(arguments, "targetPath", "target_path"),
            runnerPath: GetStringArg(arguments, "runnerPath", "runner_path"),
            ct: ct).ConfigureAwait(false);
    }

    private static Dictionary<string, string?> ExtractStringDictionary(JsonElement arguments)
    {
        var dict = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (arguments.ValueKind != JsonValueKind.Object)
        {
            return dict;
        }

        foreach (var prop in arguments.EnumerateObject())
        {
            dict[prop.Name] = prop.Value.ValueKind switch
            {
                JsonValueKind.String => prop.Value.GetString(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                JsonValueKind.Number => prop.Value.GetRawText(),
                _ => null
            };
        }

        return dict;
    }

    private static string? GetStringArg(JsonElement arguments, params string[] propertyNames)
    {
        if (arguments.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var name in propertyNames)
        {
            if (arguments.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
            {
                string? val = prop.GetString();
                if (!string.IsNullOrWhiteSpace(val))
                {
                    return val;
                }
            }
        }

        return null;
    }

    private static int? GetIntArg(JsonElement arguments, params string[] propertyNames)
    {
        if (arguments.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var name in propertyNames)
        {
            if (arguments.TryGetProperty(name, out var prop) && prop.TryGetInt32(out int val))
            {
                return val;
            }
        }

        return null;
    }

    private static bool? GetBoolArg(JsonElement arguments, params string[] propertyNames)
    {
        if (arguments.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var name in propertyNames)
        {
            if (arguments.TryGetProperty(name, out var prop) &&
                (prop.ValueKind == JsonValueKind.True || prop.ValueKind == JsonValueKind.False))
            {
                return prop.GetBoolean();
            }
        }

        return null;
    }

    private static float? GetFloatArg(JsonElement arguments, params string[] propertyNames)
    {
        if (arguments.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var name in propertyNames)
        {
            if (arguments.TryGetProperty(name, out var prop) && prop.TryGetDouble(out double val))
            {
                return (float)val;
            }
        }

        return null;
    }

    private static string HandleMethodNotFound(JsonRpcRequest request)
    {
        var errorResponse = JsonRpcResponse.CreateError(
            request.Id,
            JsonRpcErrorCodes.MethodNotFound,
            $"Method not found: '{request.Method}'.");
        return JsonSerializer.Serialize(errorResponse, JsonOptions);
    }
}

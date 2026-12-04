using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Candied.Core.Analysis;
using Candied.Core.Capabilities;
using Candied.Core.Errors;
using Candied.Core.Models;
using Candied.Core.Ports;
using Candied.Core.UseCases;
using Candied.Primitives;
using Candied.Vision.Analysis;
using Candied.Vision.Controls;
using Candied.Vision.Hosting;
using Candied.Vision.Models;
using Candied.Vision.Ports;
using Candied.Vision.Protocol;

namespace Candied.Agent;

public sealed class AgentWorkbenchService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        WriteIndented = false
    };

    private static readonly string[] BaseWindowCapabilityList =
    [
        VisionConstants.CapScreenshot,
        VisionConstants.CapPointer,
        VisionConstants.CapKeyboard,
        VisionConstants.CapGamepad
    ];

    private static readonly string[] BuiltInFallbackActionList =
    [
        "Confirm",
        "Cancel",
        "Pause",
        "MoveUp",
        "MoveDown",
        "MoveLeft",
        "MoveRight"
    ];

    private readonly InspectTargetUseCase? _inspectTargetUseCase;
    private readonly SetupTargetEnvironmentUseCase? _setupTargetUseCase;
    private readonly RollbackTargetEnvironmentUseCase? _rollbackTargetUseCase;
    private readonly ExtractCodeModuleUseCase? _extractCodeUseCase;
    private readonly SearchSymbolsUseCase? _searchSymbolsUseCase;
    private readonly SearchCodeUseCase? _searchCodeUseCase;
    private readonly GetTypeDetailUseCase? _getTypeDetailUseCase;
    private readonly SaveResearchNotesUseCase? _saveResearchNotesUseCase;
    private readonly IndexAssetsUseCase? _indexAssetsUseCase;
    private readonly DiscoverAssetsUseCase? _discoverAssetsUseCase;
    private readonly ExtractAssetsUseCase? _extractAssetsUseCase;
    private readonly ScaffoldModUseCase? _scaffoldModUseCase;
    private readonly BuildModUseCase? _buildModUseCase;
    private readonly ReadRuntimeLogsUseCase? _readLogsUseCase;
    private readonly ManageTargetProcessUseCase? _manageProcessUseCase;
    private readonly ITargetPlatformRegistry? _platformRegistry;
    private readonly CandiedStorageLayout _storageLayout;
    private readonly IStudioHostClient? _studioClient;
    private readonly IVisionSensorClient? _visionSensorClient;
    private readonly IGameControlProfileStore? _controlProfileStore;
    private readonly IRecentTargetsStore? _recentTargetsStore;
    private readonly IReadOnlyList<IPlatformToolProvider> _platformToolProviders;
    private readonly IReadOnlyList<IPlatformGuideProvider> _platformGuideProviders;
    private readonly AnalyzeAssetStyleUseCase? _analyzeAssetStyleUseCase;
    private readonly ManageAssetProfileUseCase? _manageAssetProfileUseCase;
    private readonly PrepareAssetBriefUseCase? _prepareAssetBriefUseCase;
    private readonly IngestAssetCandidateUseCase? _ingestAssetCandidateUseCase;
    private readonly RecordAssetReviewUseCase? _recordAssetReviewUseCase;
    private readonly PromoteAssetUseCase? _promoteAssetUseCase;
    private readonly IAssetJobStore? _assetJobStore;
    private readonly Generate3DAssetUseCase? _generate3DAssetUseCase;

    private string? _activeTargetPath;
    private string? _activeRunnerPath;
    private TargetDescriptor? _activeTarget;
    private string? _activeDatabasePath;

    public AgentWorkbenchService(
        InspectTargetUseCase? inspectTargetUseCase = null,
        SetupTargetEnvironmentUseCase? setupTargetUseCase = null,
        RollbackTargetEnvironmentUseCase? rollbackTargetUseCase = null,
        ExtractCodeModuleUseCase? extractCodeUseCase = null,
        SearchSymbolsUseCase? searchSymbolsUseCase = null,
        SearchCodeUseCase? searchCodeUseCase = null,
        GetTypeDetailUseCase? getTypeDetailUseCase = null,
        SaveResearchNotesUseCase? saveResearchNotesUseCase = null,
        IndexAssetsUseCase? indexAssetsUseCase = null,
        DiscoverAssetsUseCase? discoverAssetsUseCase = null,
        ExtractAssetsUseCase? extractAssetsUseCase = null,
        ScaffoldModUseCase? scaffoldModUseCase = null,
        BuildModUseCase? buildModUseCase = null,
        ReadRuntimeLogsUseCase? readLogsUseCase = null,
        ManageTargetProcessUseCase? manageProcessUseCase = null,
        ITargetPlatformRegistry? platformRegistry = null,
        CandiedStorageLayout? storageLayout = null,
        IStudioHostClient? studioClient = null,
        IVisionSensorClient? visionSensorClient = null,
        IGameControlProfileStore? controlProfileStore = null,
        IRecentTargetsStore? recentTargetsStore = null,
        IEnumerable<IPlatformToolProvider>? platformToolProviders = null,
        IEnumerable<IPlatformGuideProvider>? platformGuideProviders = null,
        AnalyzeAssetStyleUseCase? analyzeAssetStyleUseCase = null,
        ManageAssetProfileUseCase? manageAssetProfileUseCase = null,
        PrepareAssetBriefUseCase? prepareAssetBriefUseCase = null,
        IngestAssetCandidateUseCase? ingestAssetCandidateUseCase = null,
        RecordAssetReviewUseCase? recordAssetReviewUseCase = null,
        PromoteAssetUseCase? promoteAssetUseCase = null,
        IAssetJobStore? assetJobStore = null,
        Generate3DAssetUseCase? generate3DAssetUseCase = null)
    {
        _inspectTargetUseCase = inspectTargetUseCase;
        _setupTargetUseCase = setupTargetUseCase;
        _rollbackTargetUseCase = rollbackTargetUseCase;
        _extractCodeUseCase = extractCodeUseCase;
        _searchSymbolsUseCase = searchSymbolsUseCase;
        _searchCodeUseCase = searchCodeUseCase;
        _getTypeDetailUseCase = getTypeDetailUseCase;
        _saveResearchNotesUseCase = saveResearchNotesUseCase;
        _indexAssetsUseCase = indexAssetsUseCase;
        _discoverAssetsUseCase = discoverAssetsUseCase;
        _extractAssetsUseCase = extractAssetsUseCase;
        _scaffoldModUseCase = scaffoldModUseCase;
        _buildModUseCase = buildModUseCase;
        _readLogsUseCase = readLogsUseCase;
        _manageProcessUseCase = manageProcessUseCase;
        _platformRegistry = platformRegistry;
        _storageLayout = storageLayout ?? new CandiedStorageLayout(ResolveDefaultWorkspaceRoot());
        _studioClient = studioClient;
        _visionSensorClient = visionSensorClient;
        _controlProfileStore = controlProfileStore;
        _recentTargetsStore = recentTargetsStore;
        _platformToolProviders = platformToolProviders?.ToList() ?? [];
        _platformGuideProviders = platformGuideProviders?.ToList() ?? [];
        _analyzeAssetStyleUseCase = analyzeAssetStyleUseCase;
        _manageAssetProfileUseCase = manageAssetProfileUseCase;
        _prepareAssetBriefUseCase = prepareAssetBriefUseCase;
        _ingestAssetCandidateUseCase = ingestAssetCandidateUseCase;
        _recordAssetReviewUseCase = recordAssetReviewUseCase;
        _promoteAssetUseCase = promoteAssetUseCase;
        _assetJobStore = assetJobStore;
        _generate3DAssetUseCase = generate3DAssetUseCase;
    }

    public CandiedStorageLayout StorageLayout => _storageLayout;

    public IReadOnlyList<PlatformToolDefinition> GetPlatformTools() =>
        _platformToolProviders.SelectMany(p => p.GetTools()).ToList();

    public IReadOnlyList<PlatformModdingGuide> GetPlatformGuides() =>
        _platformGuideProviders.Select(p => p.GetGuide()).ToList();

    public async Task<string> InspectTargetAsync(
        string targetPath,
        string? runnerPath = null,
        bool includeAuxiliaryModules = false,
        CancellationToken ct = default)
    {
        var inspectRes = await ResolveAndInspectAsync(targetPath, runnerPath, ct).ConfigureAwait(false);
        if (inspectRes.IsFailure)
        {
            return SerializeDomainError(inspectRes.Error);
        }

        var target = inspectRes.Value;
        SetActiveTarget(target);

        var guide = _platformGuideProviders.FirstOrDefault(g =>
            string.Equals(g.PlatformId, target.PlatformId, StringComparison.OrdinalIgnoreCase))?.GetGuide();

        bool missingSensorWithInstalledLoader =
            target.ModLoader.IsInstalled &&
            target.Metadata.TryGetValue("hasVisionSensor", out var hasSensorVal) &&
            string.Equals(hasSensorVal, "false", StringComparison.OrdinalIgnoreCase);

        string nextStep;
        if (target.Capabilities.Contains(PlatformCapability.EnvironmentSetup) && !target.ModLoader.IsInstalled)
        {
            nextStep = "Mod loader is not installed. Call 'setup' to provision the runtime loader and Vision sensor.";
        }
        else if (missingSensorWithInstalledLoader && string.Equals(target.PlatformId, "unity.mono", StringComparison.OrdinalIgnoreCase))
        {
            nextStep = "Mod loader is already installed, but the Tier 2 Vision sensor is missing. Call 'unity-install-sensor' to deploy it without overwriting BepInEx.";
        }
        else if (target.Capabilities.Contains(PlatformCapability.CodeKnowledge) && target.CodeModules.Count > 0)
        {
            var primary = target.CodeModules.FirstOrDefault(m => m.Tier == CodeModuleTier.CoreLogic) ?? target.CodeModules[0];
            nextStep = $"Call 'extract-code(moduleName=\"{primary.Name}\")' to extract and index symbols into SQLite.";
        }
        else
        {
            nextStep = "Call 'game-launch' to host the window in Candied Studio and inspect it via 'screenshot' and 'send-input'.";
        }

        var relevantModules = includeAuxiliaryModules
            ? target.CodeModules
            : target.CodeModules.Where(m => m.Tier != CodeModuleTier.AuxiliaryOrThirdParty).ToList();

        if (relevantModules.Count == 0 && target.CodeModules.Count > 0)
        {
            relevantModules = target.CodeModules;
        }

        int omittedAuxiliaryCount = Math.Max(0, target.CodeModules.Count - relevantModules.Count);

        return JsonSerializer.Serialize(new
        {
            success = true,
            targetId = target.Id.Value,
            name = target.Name,
            targetPath = target.TargetPath,
            runnerPath = target.RunnerPath,
            platformId = target.PlatformId,
            platformDisplayName = target.PlatformDisplayName,
            architecture = target.Architecture,
            engineVersion = target.EngineVersion,
            runtimeFramework = target.RuntimeFramework,
            modLoader = target.ModLoader,
            capabilities = target.Capabilities.Select(c => c.ToString()),
            modules = relevantModules.Select(m => new
            {
                name = m.Name,
                fullPath = m.FullPath,
                sizeBytes = m.SizeBytes,
                tier = m.Tier.ToString(),
                reason = m.Reason,
                isExtracted = m.IsExtracted
            }),
            auxiliaryModulesOmittedCount = omittedAuxiliaryCount,
            metadata = target.Metadata,
            warnings = target.Warnings,
            platformGuide = guide?.MarkdownContent,
            nextSuggestedStep = nextStep
        }, JsonOptions);
    }

    public async Task<string> SetupEnvironmentAsync(
        string? targetPath = null,
        string? runnerPath = null,
        bool forceReinstall = false,
        bool enableConsoleLogging = false,
        CancellationToken ct = default)
    {
        var loc = await ResolveTargetLocationAsync(targetPath, runnerPath, ct).ConfigureAwait(false);
        if (loc.IsFailure)
        {
            return SerializeDomainError(loc.Error);
        }

        if (_setupTargetUseCase == null)
        {
            return SerializeError("SetupTargetEnvironmentUseCase is not configured.");
        }

        var spec = new ProvisioningSpec(ForceReinstall: forceReinstall, EnableConsoleLogging: enableConsoleLogging);
        var res = await _setupTargetUseCase.ExecuteAsync(loc.Value.TargetPath, loc.Value.RunnerPath, spec, _storageLayout, ct).ConfigureAwait(false);
        if (res.IsFailure)
        {
            return SerializeDomainError(res.Error);
        }

        var refreshed = await ResolveAndInspectAsync(loc.Value.TargetPath, loc.Value.RunnerPath, ct).ConfigureAwait(false);
        if (refreshed.IsSuccess)
        {
            SetActiveTarget(refreshed.Value);
        }

        return JsonSerializer.Serialize(new
        {
            success = true,
            report = res.Value,
            nextSuggestedStep = "Environment provisioned. Call 'extract-code' to inspect logic or 'game-launch' to start live perception."
        }, JsonOptions);
    }

    public async Task<string> RollbackEnvironmentAsync(
        string? targetPath = null,
        string? runnerPath = null,
        CancellationToken ct = default)
    {
        var loc = await ResolveTargetLocationAsync(targetPath, runnerPath, ct).ConfigureAwait(false);
        if (loc.IsFailure)
        {
            return SerializeDomainError(loc.Error);
        }

        if (_rollbackTargetUseCase == null)
        {
            return SerializeError("RollbackTargetEnvironmentUseCase is not configured.");
        }

        var res = await _rollbackTargetUseCase.ExecuteAsync(loc.Value.TargetPath, loc.Value.RunnerPath, _storageLayout, ct).ConfigureAwait(false);
        if (res.IsFailure)
        {
            return SerializeDomainError(res.Error);
        }

        return JsonSerializer.Serialize(new
        {
            success = true,
            report = res.Value
        }, JsonOptions);
    }

    public async Task<string> ExtractCodeAsync(
        string moduleName,
        string? targetPath = null,
        string? runnerPath = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(moduleName))
        {
            return SerializeError("Module name cannot be empty.");
        }

        var loc = await ResolveTargetLocationAsync(targetPath, runnerPath, ct).ConfigureAwait(false);
        if (loc.IsFailure)
        {
            return SerializeDomainError(loc.Error);
        }

        if (_extractCodeUseCase == null)
        {
            return SerializeError("ExtractCodeModuleUseCase is not configured.");
        }

        string cleanModule = StripKnownBinaryExtension(moduleName.Trim());
        var res = await _extractCodeUseCase.ExecuteAsync(
            loc.Value.TargetPath,
            loc.Value.RunnerPath,
            cleanModule,
            _storageLayout,
            null,
            ct).ConfigureAwait(false);

        if (res.IsFailure)
        {
            return SerializeDomainError(res.Error);
        }

        var inspected = await ResolveAndInspectAsync(loc.Value.TargetPath, loc.Value.RunnerPath, ct).ConfigureAwait(false);
        string targetName = inspected.IsSuccess ? inspected.Value.Name : Path.GetFileNameWithoutExtension(loc.Value.TargetPath);
        if (inspected.IsSuccess)
        {
            SetActiveTarget(inspected.Value);
        }

        string dbPath = _storageLayout.GetDatabasePath(targetName);
        _activeDatabasePath = dbPath;

        return JsonSerializer.Serialize(new
        {
            success = true,
            moduleName = res.Value.ModuleName,
            sourceDirectory = res.Value.OutputDirectory,
            sourceFileCount = res.Value.SourceFileCount,
            artifacts = new
            {
                extractedDirectory = res.Value.OutputDirectory,
                databasePath = dbPath,
                docsDirectory = _storageLayout.GetDocsDir(targetName),
                overviewDoc = _storageLayout.GetOverviewDocPath(targetName),
                namespacesDoc = _storageLayout.GetNamespacesDocPath(targetName),
                symbolsIndexJson = _storageLayout.GetSymbolsIndexJsonPath(targetName)
            },
            nextSuggestedStep = $"Module '{res.Value.ModuleName}' extracted and indexed ({res.Value.SourceFileCount} files). Call 'query', 'search-code', or 'type' to inspect symbols."
        }, JsonOptions);
    }

    public async Task<string> QuerySymbolsAsync(
        string searchTerm,
        string? targetPath = null,
        string? runnerPath = null,
        string? kind = null,
        string? namespacePrefix = null,
        string? moduleFilter = null,
        int limit = 25,
        CancellationToken ct = default)
    {
        string? dbPath = await ResolveDatabasePathAsync(targetPath, runnerPath, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                error = "Symbol database not found or not yet indexed.",
                suggestion = "Run 'extract-code(moduleName)' on the primary code module first to populate the SQLite index."
            }, JsonOptions);
        }

        if (_searchSymbolsUseCase == null)
        {
            return SerializeError("SearchSymbolsUseCase is not configured.");
        }

        var query = BuildSymbolQuery(searchTerm, kind, namespacePrefix, moduleFilter, limit);
        var res = await _searchSymbolsUseCase.ExecuteAsync(query, dbPath, ct).ConfigureAwait(false);
        if (res.IsFailure)
        {
            return SerializeDomainError(res.Error);
        }

        return JsonSerializer.Serialize(new
        {
            success = true,
            count = res.Value.Count,
            filter = new { kind = kind ?? "all", namespacePrefix, moduleFilter, limit = query.Limit },
            symbols = res.Value,
            databasePath = dbPath,
            suggestion = res.Value.Count == 0
                ? $"No symbols matched '{searchTerm}'. If the symbol belongs to another module, run 'extract-code(moduleName)'."
                : null
        }, JsonOptions);
    }

    public async Task<string> SearchCodeAsync(
        string pattern,
        string? targetPath = null,
        string? runnerPath = null,
        string? namespacePrefix = null,
        string? moduleFilter = null,
        int maxResults = 25,
        CancellationToken ct = default)
    {
        string? dbPath = await ResolveDatabasePathAsync(targetPath, runnerPath, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                error = "Symbol database not found or not yet indexed.",
                suggestion = "Run 'extract-code(moduleName)' on the primary code module first to populate the SQLite FTS5 index."
            }, JsonOptions);
        }

        if (_searchCodeUseCase == null)
        {
            return SerializeError("SearchCodeUseCase is not configured.");
        }

        int clampedLimit = Math.Clamp(maxResults <= 0 ? 25 : maxResults, 1, 200);
        var query = new CodeSearchQuery(
            SearchTerm: pattern,
            NamespacePrefix: namespacePrefix,
            ModuleFilter: moduleFilter,
            Limit: clampedLimit);

        var res = await _searchCodeUseCase.ExecuteAsync(query, dbPath, ct).ConfigureAwait(false);
        if (res.IsFailure)
        {
            return SerializeDomainError(res.Error);
        }

        string? targetName = _activeTarget?.Name;
        var matches = res.Value.Select(m => new
        {
            fullTypeName = m.FullName,
            @namespace = m.Namespace,
            moduleName = m.ModuleName,
            lineNumber = m.LineNumber,
            snippet = m.Snippet,
            sourceFilePath = ResolveExtractedSourcePath(targetName, m.ModuleName, m.RelativeSourcePath)
        }).ToList();

        return JsonSerializer.Serialize(new
        {
            success = true,
            pattern,
            count = matches.Count,
            matches,
            databasePath = dbPath
        }, JsonOptions);
    }

    public async Task<string> GetTypeDetailAsync(
        string fullTypeName,
        string? targetPath = null,
        string? runnerPath = null,
        bool signaturesOnly = false,
        string? memberFilter = null,
        CancellationToken ct = default)
    {
        string? dbPath = await ResolveDatabasePathAsync(targetPath, runnerPath, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                error = "Symbol database not found or not yet indexed.",
                suggestion = "Run 'extract-code(moduleName)' first to index target types."
            }, JsonOptions);
        }

        if (_getTypeDetailUseCase == null)
        {
            return SerializeError("GetTypeDetailUseCase is not configured.");
        }

        var res = await _getTypeDetailUseCase.ExecuteAsync(fullTypeName, dbPath, ct).ConfigureAwait(false);
        if (res.IsFailure)
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                error = res.Error.Message,
                detail = res.Error.Detail,
                suggestion = $"Type '{fullTypeName}' was not found in the index. Run 'extract-code(moduleName)' on the module declaring it."
            }, JsonOptions);
        }

        var detail = res.Value;
        string? sourceFilePath = ResolveExtractedSourcePath(_activeTarget?.Name, detail.ModuleName, detail.RelativeSourcePath);

        IReadOnlyList<string> fieldSignatures = detail.FieldSignatures;
        IReadOnlyList<string> propertySignatures = detail.PropertySignatures ?? Array.Empty<string>();
        IReadOnlyList<string> methodSignatures = detail.MethodSignatures;
        string? rawSourceCode = detail.RawSourceCode;
        bool matchedInMethodBody = false;

        if (!string.IsNullOrWhiteSpace(memberFilter))
        {
            string trimmed = memberFilter.Trim();
            fieldSignatures = fieldSignatures.Where(f => f.Contains(trimmed, StringComparison.OrdinalIgnoreCase)).ToList();
            propertySignatures = propertySignatures.Where(p => p.Contains(trimmed, StringComparison.OrdinalIgnoreCase)).ToList();
            methodSignatures = methodSignatures.Where(m => m.Contains(trimmed, StringComparison.OrdinalIgnoreCase)).ToList();

            if (!signaturesOnly && !string.IsNullOrEmpty(rawSourceCode))
            {
                var (extracted, bodyFallback) = TypeMemberSourceExtractor.ExtractMatchingMembersWithScope(rawSourceCode, trimmed);
                rawSourceCode = extracted;
                matchedInMethodBody = bodyFallback;
            }
        }

        if (signaturesOnly)
        {
            rawSourceCode = null;
        }

        return JsonSerializer.Serialize(new
        {
            success = true,
            type = new
            {
                fullName = detail.FullName,
                kind = detail.Kind.ToString().ToLowerInvariant(),
                @namespace = detail.Namespace,
                baseType = detail.BaseType,
                interfaces = detail.Interfaces,
                fieldSignatures,
                propertySignatures,
                methodSignatures,
                rawSourceCode,
                moduleName = detail.ModuleName,
                relativeSourcePath = detail.RelativeSourcePath
            },
            sourceFilePath,
            signaturesOnly,
            memberFilter,
            matchedInMethodBody
        }, JsonOptions);
    }

    public async Task<string> SaveResearchNotesAsync(
        string notes,
        string? targetPath = null,
        string? runnerPath = null,
        CancellationToken ct = default)
    {
        var loc = await ResolveTargetLocationAsync(targetPath, runnerPath, ct).ConfigureAwait(false);
        if (loc.IsFailure)
        {
            return SerializeDomainError(loc.Error);
        }

        if (_saveResearchNotesUseCase == null)
        {
            return SerializeError("SaveResearchNotesUseCase is not configured.");
        }

        var res = await _saveResearchNotesUseCase.ExecuteAsync(
            loc.Value.TargetPath,
            loc.Value.RunnerPath,
            notes,
            _storageLayout,
            ct).ConfigureAwait(false);

        if (res.IsFailure)
        {
            return SerializeDomainError(res.Error);
        }

        return JsonSerializer.Serialize(new
        {
            success = true,
            savedPath = res.Value
        }, JsonOptions);
    }

    public async Task<string> IndexAssetsAsync(
        string? targetPath = null,
        string? runnerPath = null,
        bool forceReindex = false,
        CancellationToken ct = default)
    {
        var loc = await ResolveTargetLocationAsync(targetPath, runnerPath, ct).ConfigureAwait(false);
        if (loc.IsFailure)
        {
            return SerializeDomainError(loc.Error);
        }

        if (_indexAssetsUseCase == null)
        {
            return SerializeError("IndexAssetsUseCase is not configured.");
        }

        var res = await _indexAssetsUseCase.ExecuteAsync(
            loc.Value.TargetPath,
            loc.Value.RunnerPath,
            _storageLayout,
            forceReindex,
            ct).ConfigureAwait(false);

        if (res.IsFailure)
        {
            return SerializeDomainError(res.Error);
        }

        return JsonSerializer.Serialize(new
        {
            success = true,
            totalIndexed = res.Value,
            message = $"Indexed {res.Value} target assets into SQLite."
        }, JsonOptions);
    }

    public async Task<string> DiscoverAssetsAsync(
        string? searchPattern = null,
        string? assetType = null,
        int maxResults = 50,
        string? targetPath = null,
        string? runnerPath = null,
        string? containerName = null,
        string? assetKey = null,
        int offset = 0,
        CancellationToken ct = default)
    {
        var loc = await ResolveTargetLocationAsync(targetPath, runnerPath, ct).ConfigureAwait(false);
        if (loc.IsFailure)
        {
            return SerializeDomainError(loc.Error);
        }

        if (_discoverAssetsUseCase == null)
        {
            return SerializeError("DiscoverAssetsUseCase is not configured.");
        }

        int clampedMax = Math.Clamp(maxResults <= 0 ? 50 : maxResults, 1, 500);
        int clampedOffset = Math.Max(0, offset);

        long? parsedAssetKey = long.TryParse(assetKey, out long dak) ? dak : null;
        var filter = new AssetDiscoveryFilter(
            SearchPattern: searchPattern,
            AssetType: assetType,
            MaxResults: clampedMax,
            ContainerName: containerName,
            AssetKey: parsedAssetKey,
            Offset: clampedOffset);

        var res = await _discoverAssetsUseCase.ExecutePageAsync(
            loc.Value.TargetPath,
            loc.Value.RunnerPath,
            filter,
            _storageLayout,
            ct).ConfigureAwait(false);

        if (res.IsFailure)
        {
            return SerializeDomainError(res.Error);
        }

        var page = res.Value;
        var containers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in page.Assets)
        {
            if (!string.IsNullOrEmpty(a.SourceContainer) && !containers.ContainsKey(a.SourceContainer))
            {
                containers[a.SourceContainer] = a.SourceContainerPath;
            }
        }

        return JsonSerializer.Serialize(new
        {
            success = true,
            totalMatches = page.TotalMatches,
            returnedCount = page.Assets.Count,
            offset = clampedOffset,
            hasMore = clampedOffset + page.Assets.Count < page.TotalMatches,
            containers,
            assets = page.Assets.Select(a => new
            {
                name = a.Name,
                assetType = a.AssetType,
                container = a.SourceContainer,
                assetKey = a.AssetKey,
                width = a.Width,
                height = a.Height,
                byteSize = a.ByteSize,
                extension = a.Extension
            })
        }, JsonOptions);
    }

    public async Task<string> ExtractAssetsAsync(
        string? searchPattern = null,
        string? assetType = null,
        int maxResults = 50,
        string? outputDirectory = null,
        string? targetPath = null,
        string? runnerPath = null,
        string? containerName = null,
        string? assetKey = null,
        bool disambiguateCollisions = true,
        CancellationToken ct = default)
    {
        var loc = await ResolveTargetLocationAsync(targetPath, runnerPath, ct).ConfigureAwait(false);
        if (loc.IsFailure)
        {
            return SerializeDomainError(loc.Error);
        }

        if (_extractAssetsUseCase == null)
        {
            return SerializeError("ExtractAssetsUseCase is not configured.");
        }

        string? resolvedOut = !string.IsNullOrWhiteSpace(outputDirectory)
            ? ResolveWorkspacePath(outputDirectory)
            : null;

        long? parsedAssetKey = long.TryParse(assetKey, out long eak) ? eak : null;
        var filter = new AssetExtractionFilter(
            SearchPattern: searchPattern,
            AssetType: assetType,
            MaxResults: Math.Clamp(maxResults <= 0 ? 50 : maxResults, 1, 500),
            ContainerName: containerName,
            AssetKey: parsedAssetKey,
            DisambiguateCollisions: disambiguateCollisions);

        var res = await _extractAssetsUseCase.ExecuteAsync(
            loc.Value.TargetPath,
            loc.Value.RunnerPath,
            filter,
            _storageLayout,
            resolvedOut,
            ct).ConfigureAwait(false);

        if (res.IsFailure)
        {
            return SerializeDomainError(res.Error);
        }

        return JsonSerializer.Serialize(new
        {
            success = true,
            totalExtracted = res.Value.Count,
            extractedAssets = res.Value
        }, JsonOptions);
    }

    public async Task<string> ScaffoldModAsync(
        string modName,
        string? modId = null,
        string version = "1.0.0",
        string? outputDirectory = null,
        string? targetPath = null,
        string? runnerPath = null,
        bool includeAssetPipeline = false,
        IReadOnlyDictionary<string, string>? platformOptions = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(modName))
        {
            return SerializeError("Mod name cannot be empty.");
        }

        var loc = await ResolveTargetLocationAsync(targetPath, runnerPath, ct).ConfigureAwait(false);
        if (loc.IsFailure)
        {
            return SerializeDomainError(loc.Error);
        }

        var inspectRes = await ResolveAndInspectAsync(loc.Value.TargetPath, loc.Value.RunnerPath, ct).ConfigureAwait(false);
        if (inspectRes.IsFailure)
        {
            return SerializeDomainError(inspectRes.Error);
        }

        if (_scaffoldModUseCase == null)
        {
            return SerializeError("ScaffoldModUseCase is not configured.");
        }

        SetActiveTarget(inspectRes.Value);

        string resolvedModId = string.IsNullOrWhiteSpace(modId)
            ? $"com.candied.{CandiedStorageLayout.Sanitize(modName).ToLowerInvariant()}"
            : modId.Trim();

        string resolvedOutDir = !string.IsNullOrWhiteSpace(outputDirectory)
            ? ResolveWorkspacePath(outputDirectory)
            : _storageLayout.GetModProjectDir(modName);

        var spec = new ModScaffoldSpec(
            ModName: modName,
            ModId: new ModId(resolvedModId),
            Version: string.IsNullOrWhiteSpace(version) ? "1.0.0" : version,
            OutputDirectory: resolvedOutDir,
            Target: inspectRes.Value,
            IncludeAssetPipeline: includeAssetPipeline,
            PlatformOptions: platformOptions);

        var res = await _scaffoldModUseCase.ExecuteAsync(spec, ct).ConfigureAwait(false);
        if (res.IsFailure)
        {
            return SerializeDomainError(res.Error);
        }

        return JsonSerializer.Serialize(new
        {
            success = true,
            manifest = res.Value,
            nextSuggestedStep = $"Mod scaffolded at '{res.Value.ProjectFilePath}'. Implement your mod logic and call 'build'."
        }, JsonOptions);
    }

    public async Task<string> BuildModAsync(
        string projectFilePath,
        string configuration = "Debug",
        CancellationToken ct = default)
    {
        if (_buildModUseCase == null)
        {
            return SerializeError("BuildModUseCase is not configured.");
        }

        string resolvedPath = ResolveProjectPath(projectFilePath);
        var res = await _buildModUseCase.ExecuteAsync(resolvedPath, configuration, _activeTarget, ct).ConfigureAwait(false);
        if (res.IsFailure)
        {
            return SerializeDomainError(res.Error);
        }

        var hints = res.Value.ResolutionHints;
        int errorCount = res.Value.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error);
        int warningCount = res.Value.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Warning);

        string nextStep;
        if (res.Value.IsSuccess)
        {
            nextStep = "Build succeeded and artifacts deployed! Launch via 'game-launch' and verify with 'screenshot', 'capture-clip', or 'request-human-action'.";
        }
        else if (hints != null && hints.Count > 0)
        {
            nextStep = $"Build reported missing reference(s): {string.Join(", ", hints.Select(h => h.MissingItem))}. Suggested fix: {hints[0].SuggestedCommand}";
        }
        else
        {
            nextStep = $"Build failed with {errorCount} error(s). Fix the reported diagnostics and run 'build' again.";
        }

        string? failureOutputTail = null;
        if (!res.Value.IsSuccess && !string.IsNullOrWhiteSpace(res.Value.RawOutput))
        {
            var outLines = res.Value.RawOutput.Split(["\r\n", "\r", "\n"], StringSplitOptions.RemoveEmptyEntries);
            failureOutputTail = string.Join(Environment.NewLine, outLines.TakeLast(30));
        }

        return JsonSerializer.Serialize(new
        {
            success = true,
            report = new
            {
                isSuccess = res.Value.IsSuccess,
                exitCode = res.Value.ExitCode,
                errorCount,
                warningCount,
                diagnostics = res.Value.Diagnostics,
                resolutionHints = hints,
                rawOutputTail = failureOutputTail
            },
            nextSuggestedStep = nextStep
        }, JsonOptions);
    }

    public async Task<string> ReadLogsAsync(
        string? logFilePath = null,
        int maxLines = 200,
        LogLevel? minLevel = null,
        string? targetPath = null,
        string? runnerPath = null,
        CancellationToken ct = default)
    {
        if (_readLogsUseCase == null)
        {
            return SerializeError("ReadRuntimeLogsUseCase is not configured.");
        }

        TargetDescriptor? target = _activeTarget;
        if (!string.IsNullOrWhiteSpace(targetPath))
        {
            var inspectRes = await ResolveAndInspectAsync(targetPath, runnerPath, ct).ConfigureAwait(false);
            if (inspectRes.IsSuccess)
            {
                target = inspectRes.Value;
                SetActiveTarget(target);
            }
        }

        string? effectiveLogPath = logFilePath;
        if (string.IsNullOrWhiteSpace(effectiveLogPath) && target != null && _platformRegistry != null)
        {
            var platform = _platformRegistry.GetPlatformById(target.PlatformId);
            effectiveLogPath = platform?.RuntimeLogs?.ResolveDefaultLogPath(target);
        }

        if (string.IsNullOrWhiteSpace(effectiveLogPath))
        {
            return SerializeError("Log file path was not provided and could not be resolved from active target.");
        }

        var res = await _readLogsUseCase.ExecuteAsync(effectiveLogPath, maxLines, target, ct).ConfigureAwait(false);
        if (res.IsFailure)
        {
            return SerializeDomainError(res.Error);
        }

        IEnumerable<LogEntry> entries = res.Value;
        if (minLevel.HasValue)
        {
            entries = entries.Where(e => e.Level >= minLevel.Value);
        }

        var list = entries.ToList();
        return JsonSerializer.Serialize(new
        {
            success = true,
            logFilePath = effectiveLogPath,
            count = list.Count,
            entries = list
        }, JsonOptions);
    }

    public async Task<string> ExecutePlatformToolAsync(
        string toolName,
        IReadOnlyDictionary<string, string?> arguments,
        CancellationToken ct = default)
    {
        var provider = _platformToolProviders.FirstOrDefault(p =>
            p.GetTools().Any(t => string.Equals(t.Name, toolName, StringComparison.OrdinalIgnoreCase)));

        if (provider == null)
        {
            return SerializeError($"Unknown platform tool: '{toolName}'.");
        }

        var normalizedArgs = new Dictionary<string, string?>(arguments, StringComparer.OrdinalIgnoreCase);
        if (normalizedArgs.TryGetValue("projectFilePath", out var pfp) && !string.IsNullOrWhiteSpace(pfp))
        {
            normalizedArgs["projectFilePath"] = ResolveProjectPath(pfp);
        }

        var result = await provider.ExecuteToolAsync(toolName, normalizedArgs, _activeTarget, _storageLayout, ct).ConfigureAwait(false);
        return result.PayloadJson;
    }

    public async Task<string> GetTargetStatusAsync(
        string? targetPath = null,
        string? runnerPath = null,
        CancellationToken ct = default)
    {
        StudioStatusInfo? studioStatus = null;
        if (_studioClient != null)
        {
            var stRes = await _studioClient.GetStatusAsync(ct).ConfigureAwait(false);
            if (stRes.IsSuccess)
            {
                studioStatus = stRes.Value;
            }
        }

        TargetProcessInfo? standaloneProc = null;
        if (_manageProcessUseCase != null && (!string.IsNullOrWhiteSpace(targetPath) || !string.IsNullOrWhiteSpace(_activeTargetPath)))
        {
            string resolvedPath = !string.IsNullOrWhiteSpace(targetPath) ? targetPath : _activeTargetPath!;
            var procRes = await _manageProcessUseCase.GetStatusAsync(resolvedPath, runnerPath ?? _activeRunnerPath, _storageLayout, ct).ConfigureAwait(false);
            if (procRes.IsSuccess)
            {
                standaloneProc = procRes.Value;
            }
        }

        bool isRunning = (studioStatus?.IsRunning ?? false) || standaloneProc != null;
        var visionTier = studioStatus?.ActiveVisionTier ?? VisionTier.None;

        return JsonSerializer.Serialize(new
        {
            success = true,
            isRunning,
            visionTier = visionTier.ToString(),
            studio = studioStatus,
            standaloneProcess = standaloneProc
        }, JsonOptions);
    }

    public async Task<string> LaunchInStudioAsync(
        string? targetPath = null,
        string? runnerPath = null,
        string? extraArguments = null,
        string? waitForLog = null,
        int stabilityTimeoutSeconds = 30,
        CancellationToken ct = default)
    {
        if (_studioClient == null)
        {
            return SerializeError("Studio host client is not configured.");
        }

        var loc = await ResolveTargetLocationAsync(targetPath, runnerPath, ct).ConfigureAwait(false);
        if (loc.IsFailure)
        {
            return SerializeDomainError(loc.Error);
        }

        var specRes = WindowLaunchProfileBuilder.Build(loc.Value.TargetPath, loc.Value.RunnerPath, extraArguments);
        if (specRes.IsFailure)
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                error = specRes.Error,
                suggestion = "Provide a valid PC game executable/directory in 'targetPath', or a ROM path with 'runnerPath'."
            }, JsonOptions);
        }

        var launchSpec = specRes.Value;
        _activeTargetPath = launchSpec.TargetPath;
        _activeRunnerPath = launchSpec.RunnerPath;

        if (_platformRegistry != null)
        {
            var inspected = await _platformRegistry.InspectTargetAsync(launchSpec.TargetPath, launchSpec.RunnerPath, _storageLayout, ct).ConfigureAwait(false);
            if (inspected.IsSuccess)
            {
                SetActiveTarget(inspected.Value);
            }
        }

        var ensureRes = await _studioClient.EnsureStudioRunningAsync(ct).ConfigureAwait(false);
        if (ensureRes.IsFailure)
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                error = $"Failed to launch Candied Studio: {ensureRes.Error}"
            }, JsonOptions);
        }

        StudioStatusInfo activeStatus;
        var currentStatus = await _studioClient.GetStatusAsync(ct).ConfigureAwait(false);
        if (currentStatus.IsSuccess &&
            currentStatus.Value.IsRunning &&
            (string.Equals(currentStatus.Value.ActiveTargetPath, launchSpec.TargetPath, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(currentStatus.Value.ActiveTargetName, launchSpec.TargetName, StringComparison.OrdinalIgnoreCase)))
        {
            activeStatus = currentStatus.Value;
        }
        else
        {
            var launchRes = await _studioClient.LaunchTargetAsync(launchSpec, ct).ConfigureAwait(false);
            if (launchRes.IsFailure)
            {
                return JsonSerializer.Serialize(new
                {
                    success = false,
                    error = $"Studio target launch failed: {launchRes.Error}"
                }, JsonOptions);
            }

            activeStatus = launchRes.Value;
        }

        if (_recentTargetsStore != null)
        {
            await _recentTargetsStore.RecordRecentAsync(new RecentTargetEntry(
                launchSpec.TargetName,
                launchSpec.TargetPath,
                launchSpec.RunnerPath,
                launchSpec.ExtraArguments,
                DateTimeOffset.UtcNow), ct).ConfigureAwait(false);
        }

        var win = activeStatus.Window;
        if (win != null && (win.Handle == 0 || !win.IsVisible || !win.IsWithinMonitor))
        {
            string logPath = VisionConfigPaths.GetStudioLogPath();
            return JsonSerializer.Serialize(new
            {
                success = false,
                error = "Candied Studio is running, but the main window is hidden, invalid, or outside monitor bounds.",
                logPath,
                suggestion = $"Inspect Studio diagnostics in '{logPath}'."
            }, JsonOptions);
        }

        // Stability loop supporting BOTH Tier 2 (SensorBridge) and Tier 1 (BaseWindow)
        const double stabilityDiffThreshold = 0.25;
        const int requiredStableWindows = 2;
        int timeoutMs = Math.Clamp(stabilityTimeoutSeconds, 2, 120) * 1000;
        var sw = Stopwatch.StartNew();
        int consecutiveStable = 0;
        string lastStatus = "Waiting for initial rendered frames...";
        string activeSceneName = "Unknown";
        int activeNodeCount = 0;
        VisionTier observedTier = activeStatus.ActiveVisionTier;
        int frameW = activeStatus.TargetWidth;
        int frameH = activeStatus.TargetHeight;

        while (sw.ElapsedMilliseconds < timeoutMs && !ct.IsCancellationRequested)
        {
            var frame1Res = await CaptureFrameInternalAsync(null, null, ct).ConfigureAwait(false);
            if (frame1Res.IsFailure || frame1Res.Value.IsUniform)
            {
                consecutiveStable = 0;
                lastStatus = frame1Res.IsFailure
                    ? $"Initial frame capture pending: {frame1Res.Error.Message}"
                    : "Uniform loading screen detected.";
                await Task.Delay(500, ct).ConfigureAwait(false);
                continue;
            }

            await Task.Delay(600, ct).ConfigureAwait(false);

            var frame2Res = await CaptureFrameInternalAsync(null, null, ct).ConfigureAwait(false);
            if (frame2Res.IsFailure || frame2Res.Value.IsUniform)
            {
                consecutiveStable = 0;
                continue;
            }

            observedTier = frame2Res.Value.SourceTier;
            frameW = frame2Res.Value.Width > 0 ? frame2Res.Value.Width : frameW;
            frameH = frame2Res.Value.Height > 0 ? frame2Res.Value.Height : frameH;

            bool sceneStable = true;
            var sensorConn = await TryResolveSensorConnectionAsync(null, null, ct).ConfigureAwait(false);
            if (sensorConn.BaseUrl != null && _visionSensorClient != null)
            {
                var sceneRes = await _visionSensorClient.GetSceneInfoAsync(sensorConn.BaseUrl, sensorConn.Token, ct).ConfigureAwait(false);
                if (sceneRes.IsSuccess)
                {
                    observedTier = VisionTier.SensorBridge;
                    activeSceneName = sceneRes.Value.ActiveSceneName;
                    activeNodeCount = sceneRes.Value.ActiveNodeCount;
                }
            }

            bool logMarkerFound = true;
            if (!string.IsNullOrWhiteSpace(waitForLog) && !string.IsNullOrWhiteSpace(launchSpec.LogFilePath))
            {
                logMarkerFound = ContainsLogMarker(launchSpec.LogFilePath, waitForLog.Trim());
                if (!logMarkerFound)
                {
                    lastStatus = $"Waiting for log marker '{waitForLog}'...";
                }
            }

            double diff = PurePngDecoder.CalculateDiffPercentage(frame1Res.Value.PngBytes, frame2Res.Value.PngBytes);
            if (diff < stabilityDiffThreshold && sceneStable && logMarkerFound)
            {
                consecutiveStable++;
                if (consecutiveStable >= requiredStableWindows)
                {
                    var refreshedStatus = await _studioClient.GetStatusAsync(ct).ConfigureAwait(false);
                    var finalWin = refreshedStatus.IsSuccess ? refreshedStatus.Value.Window : win;

                    return JsonSerializer.Serialize(new
                    {
                        success = true,
                        status = "Running",
                        targetName = launchSpec.TargetName,
                        targetPath = launchSpec.TargetPath,
                        runnerPath = launchSpec.RunnerPath,
                        visionTier = observedTier.ToString(),
                        activeSceneName,
                        activeNodeCount,
                        resolution = new { width = frameW, height = frameH },
                        window = finalWin != null ? new
                        {
                            mainWindowHandle = finalWin.Handle,
                            isWindowVisible = finalWin.IsVisible,
                            windowState = finalWin.WindowState,
                            isWithinMonitor = finalWin.IsWithinMonitor,
                            isResponding = finalWin.IsResponding
                        } : null,
                        waitOutcome = $"Stable ({consecutiveStable} consecutive windows, diff: {diff:F2}% < {stabilityDiffThreshold:F2}%)",
                        elapsedSeconds = sw.Elapsed.TotalSeconds,
                        nextSuggestedStep = "Use 'screenshot' to inspect the window and 'send-input' or 'trigger-action' to interact."
                    }, JsonOptions);
                }

                continue;
            }

            consecutiveStable = 0;
            lastStatus = $"Frame delta {diff:F2}% >= {stabilityDiffThreshold:F2}%.";
            await Task.Delay(400, ct).ConfigureAwait(false);
        }

        // Even if dynamic animation kept diff >= 0.25%, if window is running and non-uniform, return running status with note!
        return JsonSerializer.Serialize(new
        {
            success = true,
            status = "Running",
            targetName = launchSpec.TargetName,
            targetPath = launchSpec.TargetPath,
            runnerPath = launchSpec.RunnerPath,
            visionTier = observedTier.ToString(),
            activeSceneName,
            activeNodeCount,
            resolution = new { width = frameW, height = frameH },
            waitOutcome = $"Target running (dynamic animation or transition active after {sw.Elapsed.TotalSeconds:F1}s: {lastStatus})",
            nextSuggestedStep = "Capture a frame with 'screenshot' to inspect the current visual state."
        }, JsonOptions);
    }

    public async Task<string> CloseStudioTargetAsync(CancellationToken ct = default)
    {
        if (_studioClient == null)
        {
            return SerializeError("Studio host client is not configured.");
        }

        var res = await _studioClient.CloseTargetAsync(ct).ConfigureAwait(false);
        if (res.IsFailure)
        {
            return SerializeError(res.Error);
        }

        return JsonSerializer.Serialize(new
        {
            success = true,
            status = "Closed",
            message = "Target window closed in Candied Studio."
        }, JsonOptions);
    }

    public async Task<string> ListRecentTargetsAsync(CancellationToken ct = default)
    {
        if (_recentTargetsStore == null)
        {
            return JsonSerializer.Serialize(new { success = true, count = 0, targets = Array.Empty<object>() }, JsonOptions);
        }

        var items = await _recentTargetsStore.ListRecentAsync(ct).ConfigureAwait(false);
        return JsonSerializer.Serialize(new
        {
            success = true,
            count = items.Count,
            targets = items
        }, JsonOptions);
    }

    public async Task<string> GetCapabilitiesAsync(
        int? port = null,
        string? token = null,
        CancellationToken ct = default)
    {
        var sensorConn = await TryResolveSensorConnectionAsync(port, token, ct).ConfigureAwait(false);
        if (sensorConn.BaseUrl != null && _visionSensorClient != null)
        {
            var capRes = await _visionSensorClient.GetCapabilitiesAsync(sensorConn.BaseUrl, sensorConn.Token, ct).ConfigureAwait(false);
            if (capRes.IsSuccess)
            {
                return JsonSerializer.Serialize(new
                {
                    success = true,
                    visionTier = VisionTier.SensorBridge.ToString(),
                    capabilities = capRes.Value.Capabilities,
                    screenshotMethod = capRes.Value.ScreenshotMethod,
                    screenshotLimitations = capRes.Value.ScreenshotLimitations,
                    pointerMethod = capRes.Value.PointerMethod,
                    metadata = capRes.Value.Metadata
                }, JsonOptions);
            }
        }

        if (_studioClient != null)
        {
            var statusRes = await _studioClient.GetStatusAsync(ct).ConfigureAwait(false);
            if (statusRes.IsSuccess && statusRes.Value.IsRunning)
            {
                return JsonSerializer.Serialize(new
                {
                    success = true,
                    visionTier = VisionTier.BaseWindow.ToString(),
                    capabilities = BaseWindowCapabilityList,
                    screenshotMethod = "Win32.PrintWindow+BitBlt",
                    pointerMethod = "Win32.SendInput",
                    metadata = new Dictionary<string, string>
                    {
                        ["mode"] = "BaseWindow (Tier 1 Win32 fallback — no in-game sensor required)"
                    }
                }, JsonOptions);
            }
        }

        return JsonSerializer.Serialize(new
        {
            success = false,
            error = "No active target window or Vision sensor connection found.",
            suggestion = "Launch any game or emulator via 'game-launch(targetPath)' first."
        }, JsonOptions);
    }

    public async Task<string> CaptureScreenshotAsync(
        string? savePath = null,
        string? targetPath = null,
        int? port = null,
        string? token = null,
        CancellationToken ct = default)
    {
        var frameRes = await CaptureFrameInternalAsync(port, token, ct).ConfigureAwait(false);
        if (frameRes.IsFailure)
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                error = frameRes.Error.Message,
                code = frameRes.Error.Code,
                suggestion = frameRes.Error.Suggestion
            }, JsonOptions);
        }

        var frame = frameRes.Value;
        string outputFilePath = ResolveScreenshotSavePath(savePath, targetPath);
        string? parentDir = Path.GetDirectoryName(outputFilePath);
        if (!string.IsNullOrEmpty(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        await File.WriteAllBytesAsync(outputFilePath, frame.PngBytes, ct).ConfigureAwait(false);

        return JsonSerializer.Serialize(new
        {
            success = true,
            filePath = outputFilePath,
            width = frame.Width,
            height = frame.Height,
            isUniform = frame.IsUniform,
            visionTier = frame.SourceTier.ToString(),
            fileSizeBytes = frame.PngBytes.Length,
            nextSuggestedStep = "Inspect the saved PNG and interact via 'send-input' or 'trigger-action'."
        }, JsonOptions);
    }

    public async Task<string> SendInputAsync(
        VisionInputRequest request,
        int? port = null,
        string? token = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        Result<VisionInputResponse, VisionError> dispatchRes;
        VisionTier usedTier = VisionTier.SensorBridge;

        var sensorConn = await TryResolveSensorConnectionAsync(port, token, ct).ConfigureAwait(false);
        if (sensorConn.BaseUrl != null && _visionSensorClient != null)
        {
            var sensorTry = await _visionSensorClient.SendInputAsync(sensorConn.BaseUrl, sensorConn.Token, request, ct).ConfigureAwait(false);
            if (sensorTry.IsSuccess || port.HasValue)
            {
                dispatchRes = sensorTry;
            }
            else if (_studioClient != null)
            {
                usedTier = VisionTier.BaseWindow;
                dispatchRes = await _studioClient.SendInputAsync(request, ct).ConfigureAwait(false);
            }
            else
            {
                dispatchRes = sensorTry;
            }
        }
        else if (_studioClient != null)
        {
            var stRes = await _studioClient.GetStatusAsync(ct).ConfigureAwait(false);
            usedTier = stRes.IsSuccess && stRes.Value.ActiveVisionTier != VisionTier.None
                ? stRes.Value.ActiveVisionTier
                : VisionTier.BaseWindow;
            dispatchRes = await _studioClient.SendInputAsync(request, ct).ConfigureAwait(false);
            if (dispatchRes.IsSuccess && dispatchRes.Value.Message.Contains("CandiedVirtual", StringComparison.OrdinalIgnoreCase))
            {
                usedTier = VisionTier.SensorBridge;
            }
        }
        else
        {
            return SerializeError("Neither Vision sensor nor Studio host client is connected.");
        }

        if (dispatchRes.IsFailure)
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                error = dispatchRes.Error.Message,
                code = dispatchRes.Error.Code,
                suggestion = dispatchRes.Error.Suggestion
            }, JsonOptions);
        }

        string? markedScreenshotPath = null;
        if (string.Equals(request.Channel, VisionConstants.ChannelPointer, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(request.Action, "click", StringComparison.OrdinalIgnoreCase) &&
            request.X.HasValue && request.Y.HasValue)
        {
            try
            {
                var followUp = await CaptureFrameInternalAsync(port, token, ct).ConfigureAwait(false);
                if (followUp.IsSuccess && followUp.Value.PngBytes.Length > 0)
                {
                    byte[] marked = PurePngDecoder.DrawClickMarker(
                        followUp.Value.PngBytes,
                        (int)Math.Round(request.X.Value),
                        (int)Math.Round(request.Y.Value));
                    markedScreenshotPath = ResolveScreenshotSavePath(null, null, prefix: "screenshot_click");
                    string? dir = Path.GetDirectoryName(markedScreenshotPath);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    await File.WriteAllBytesAsync(markedScreenshotPath, marked, ct).ConfigureAwait(false);
                }
            }
            catch
            {
            }
        }

        return JsonSerializer.Serialize(new
        {
            success = dispatchRes.Value.Success,
            visionTier = usedTier.ToString(),
            channel = dispatchRes.Value.Channel,
            action = dispatchRes.Value.Action,
            hitPointX = dispatchRes.Value.HitPointX,
            hitPointY = dispatchRes.Value.HitPointY,
            screenshotPath = markedScreenshotPath,
            message = dispatchRes.Value.Message
        }, JsonOptions);
    }

    public async Task<string> GetControlsAsync(
        string? targetPath = null,
        string? runnerPath = null,
        CancellationToken ct = default)
    {
        string targetName = await ResolveTargetNameForControlsAsync(targetPath, runnerPath, ct).ConfigureAwait(false);
        string profilePath = Path.GetFullPath(_storageLayout.GetControlProfilePath(targetName));

        GameControlProfile? profile = null;
        if (_controlProfileStore != null)
        {
            profile = await _controlProfileStore.LoadProfileAsync(profilePath, ct).ConfigureAwait(false);
            if (profile == null && (!string.IsNullOrWhiteSpace(targetPath) || !string.IsNullOrWhiteSpace(_activeTargetPath)))
            {
                string effectiveTarget = !string.IsNullOrWhiteSpace(targetPath) ? targetPath! : _activeTargetPath!;
                var inspected = await ResolveAndInspectAsync(effectiveTarget, runnerPath ?? _activeRunnerPath, ct).ConfigureAwait(false);
                if (inspected.IsSuccess)
                {
                    SetActiveTarget(inspected.Value);
                    targetName = inspected.Value.Name;
                    profilePath = Path.GetFullPath(_storageLayout.GetControlProfilePath(targetName));
                    profile = await _controlProfileStore.LoadProfileAsync(profilePath, ct).ConfigureAwait(false);
                }
            }
        }

        return JsonSerializer.Serialize(new
        {
            success = true,
            targetName,
            profilePath,
            hasCustomProfile = profile != null,
            actions = profile?.Actions ?? Array.Empty<ControlActionEntry>(),
            builtInFallbacks = BuiltInFallbackActionList,
            nextSuggestedStep = "Call 'trigger-action(actionName)' to execute a semantic action or 'set-controls' to register discovered bindings."
        }, JsonOptions);
    }

    public async Task<string> SetControlsAsync(
        IReadOnlyList<ControlActionEntry> actions,
        bool overwriteUserBindings = false,
        string? targetPath = null,
        string? runnerPath = null,
        CancellationToken ct = default)
    {
        if (_controlProfileStore == null)
        {
            return SerializeError("IGameControlProfileStore is not configured.");
        }

        if (actions == null || actions.Count == 0)
        {
            return SerializeError("At least one control action entry is required.");
        }

        string targetName = await ResolveTargetNameForControlsAsync(targetPath, runnerPath, ct).ConfigureAwait(false);
        string profilePath = Path.GetFullPath(_storageLayout.GetControlProfilePath(targetName));

        var updated = await _controlProfileStore.MergeAndSaveActionsAsync(
            profilePath,
            targetName,
            targetName,
            actions,
            overwriteHigherPrioritySources: overwriteUserBindings,
            ct).ConfigureAwait(false);

        return JsonSerializer.Serialize(new
        {
            success = true,
            targetName,
            profilePath,
            totalActions = updated.Actions.Count,
            actions = updated.Actions
        }, JsonOptions);
    }

    public async Task<string> TriggerActionAsync(
        string actionName,
        string? targetPath = null,
        string? runnerPath = null,
        int? port = null,
        string? token = null,
        CancellationToken ct = default)
    {
        string targetName = await ResolveTargetNameForControlsAsync(targetPath, runnerPath, ct).ConfigureAwait(false);
        string profilePath = _storageLayout.GetControlProfilePath(targetName);

        GameControlProfile? profile = _controlProfileStore != null
            ? await _controlProfileStore.LoadProfileAsync(profilePath, ct).ConfigureAwait(false)
            : null;

        IReadOnlyCollection<string>? activeCaps = null;
        int screenW = 1280;
        int screenH = 720;

        var sensorConn = await TryResolveSensorConnectionAsync(port, token, ct).ConfigureAwait(false);
        if (sensorConn.BaseUrl != null && _visionSensorClient != null)
        {
            var capsRes = await _visionSensorClient.GetCapabilitiesAsync(sensorConn.BaseUrl, sensorConn.Token, ct).ConfigureAwait(false);
            if (capsRes.IsSuccess)
            {
                activeCaps = capsRes.Value.Capabilities;
            }

            var helloRes = await _visionSensorClient.GetHelloAsync(sensorConn.BaseUrl, sensorConn.Token, ct).ConfigureAwait(false);
            if (helloRes.IsSuccess && helloRes.Value.ScreenWidth > 0 && helloRes.Value.ScreenHeight > 0)
            {
                screenW = helloRes.Value.ScreenWidth;
                screenH = helloRes.Value.ScreenHeight;
            }
        }

        var resolvedReq = ControlActionResolver.ResolveAction(actionName, profile, activeCaps, screenW, screenH);
        if (resolvedReq.IsFailure)
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                code = resolvedReq.Error.Code,
                error = resolvedReq.Error.Message,
                suggestion = resolvedReq.Error.Suggestion
            }, JsonOptions);
        }

        return await SendInputAsync(resolvedReq.Value, port, token, ct).ConfigureAwait(false);
    }

    public async Task<string> WaitIdleAsync(
        int maxFrames = 10,
        int timeoutMs = 3000,
        int? port = null,
        string? token = null,
        CancellationToken ct = default)
    {
        var sensorConn = await TryResolveSensorConnectionAsync(port, token, ct).ConfigureAwait(false);
        if (sensorConn.BaseUrl != null && _visionSensorClient != null)
        {
            var res = await _visionSensorClient.WaitForIdleAsync(sensorConn.BaseUrl, sensorConn.Token, maxFrames, timeoutMs, ct).ConfigureAwait(false);
            if (res.IsSuccess)
            {
                return JsonSerializer.Serialize(new
                {
                    success = true,
                    visionTier = VisionTier.SensorBridge.ToString(),
                    idleReached = res.Value.IdleReached,
                    elapsedFrames = res.Value.ElapsedFrames,
                    elapsedMs = res.Value.ElapsedMs
                }, JsonOptions);
            }
        }

        // Tier 1 BaseWindow visual frame-diff idle wait (strictly bounded by clampedTimeout)
        var sw = Stopwatch.StartNew();
        int clampedTimeout = Math.Clamp(timeoutMs, 200, 15000);
        using var boundedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        boundedCts.CancelAfter(clampedTimeout);

        try
        {
            while (sw.ElapsedMilliseconds < clampedTimeout && !boundedCts.IsCancellationRequested)
            {
                var f1 = await CaptureFrameInternalAsync(port, token, boundedCts.Token).ConfigureAwait(false);
                if (f1.IsFailure)
                {
                    if (boundedCts.IsCancellationRequested && !ct.IsCancellationRequested)
                    {
                        break;
                    }

                    return JsonSerializer.Serialize(new
                    {
                        success = false,
                        error = f1.Error.Message,
                        suggestion = f1.Error.Suggestion
                    }, JsonOptions);
                }

                long remainingMs = clampedTimeout - sw.ElapsedMilliseconds;
                if (remainingMs <= 40)
                {
                    break;
                }

                await Task.Delay((int)Math.Min(160, remainingMs), boundedCts.Token).ConfigureAwait(false);
                if (sw.ElapsedMilliseconds >= clampedTimeout)
                {
                    break;
                }

                var f2 = await CaptureFrameInternalAsync(port, token, boundedCts.Token).ConfigureAwait(false);
                if (f2.IsSuccess && PurePngDecoder.CalculateDiffPercentage(f1.Value.PngBytes, f2.Value.PngBytes) < 0.25)
                {
                    return JsonSerializer.Serialize(new
                    {
                        success = true,
                        visionTier = VisionTier.BaseWindow.ToString(),
                        idleReached = true,
                        elapsedMs = sw.ElapsedMilliseconds
                    }, JsonOptions);
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
        }

        return JsonSerializer.Serialize(new
        {
            success = true,
            visionTier = VisionTier.BaseWindow.ToString(),
            idleReached = false,
            elapsedMs = Math.Min(sw.ElapsedMilliseconds, clampedTimeout)
        }, JsonOptions);
    }

    public async Task<string> RequestHumanActionAsync(
        string title,
        string instructions,
        IReadOnlyList<string>? checklist = null,
        int timeoutSeconds = 90,
        bool autoCaptureOnComplete = true,
        string? requestId = null,
        CancellationToken ct = default)
    {
        if (_studioClient == null)
        {
            return SerializeError("Studio host client is not configured.");
        }

        if (string.IsNullOrWhiteSpace(instructions))
        {
            return SerializeError("Parameter 'instructions' cannot be empty.");
        }

        string effectiveTitle = string.IsNullOrWhiteSpace(title) ? "Verifica Mod in Gioco" : title.Trim();
        var req = new HumanTaskRequest(
            Title: effectiveTitle,
            Instructions: instructions.Trim(),
            Checklist: checklist,
            TimeoutSeconds: Math.Clamp(timeoutSeconds <= 0 ? 90 : timeoutSeconds, 5, 90),
            AutoCaptureOnComplete: autoCaptureOnComplete,
            RequestId: string.IsNullOrWhiteSpace(requestId) ? null : requestId.Trim());

        var res = await _studioClient.RequestHumanActionAsync(req, ct).ConfigureAwait(false);
        if (res.IsFailure)
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                code = res.Error.Code,
                error = res.Error.Message,
                suggestion = res.Error.Suggestion
            }, JsonOptions);
        }

        var savedPaths = new List<string>(res.Value.CapturedScreenshotsPng.Count);
        for (int i = 0; i < res.Value.CapturedScreenshotsPng.Count; i++)
        {
            byte[] png = res.Value.CapturedScreenshotsPng[i];
            if (png.Length == 0) continue;
            string path = ResolveScreenshotSavePath(null, null, prefix: $"copilot_{i + 1}");
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            await File.WriteAllBytesAsync(path, png, ct).ConfigureAwait(false);
            savedPaths.Add(Path.GetFullPath(path));
        }

        if (res.Value.Status == HumanTaskOutcomeStatus.Waiting)
        {
            return JsonSerializer.Serialize(new
            {
                success = true,
                status = res.Value.Status.ToString(),
                requestId = res.Value.RequestId,
                userNotes = res.Value.UserNotes,
                screenshotPaths = savedPaths,
                visionTier = res.Value.ActiveVisionTier.ToString(),
                elapsedSeconds = Math.Round(res.Value.ElapsedMs / 1000.0, 1),
                nextSuggestedStep = $"The user is still testing inside Candied Studio (Co-Pilot card remains open without timeout). Call 'request-human-action' with requestId='{res.Value.RequestId}' to keep waiting for their submission, or inspect the attached screenshots."
            }, JsonOptions);
        }

        string? activeSceneName = null;
        var sensorConn = await TryResolveSensorConnectionAsync(null, null, ct).ConfigureAwait(false);
        if (sensorConn.BaseUrl != null && _visionSensorClient != null)
        {
            var sceneRes = await _visionSensorClient.GetSceneInfoAsync(sensorConn.BaseUrl, sensorConn.Token, ct).ConfigureAwait(false);
            if (sceneRes.IsSuccess)
            {
                activeSceneName = sceneRes.Value.ActiveSceneName;
            }
        }

        IReadOnlyList<LogEntry>? recentIssues = null;
        if (_readLogsUseCase != null && _activeTarget != null && _platformRegistry != null)
        {
            var platform = _platformRegistry.GetPlatformById(_activeTarget.PlatformId);
            string? logPath = platform?.RuntimeLogs?.ResolveDefaultLogPath(_activeTarget);
            if (!string.IsNullOrWhiteSpace(logPath) && File.Exists(logPath))
            {
                var logRes = await _readLogsUseCase.ExecuteAsync(logPath, 50, _activeTarget, ct).ConfigureAwait(false);
                if (logRes.IsSuccess)
                {
                    recentIssues = logRes.Value.Where(e => e.Level >= LogLevel.Warning).TakeLast(15).ToList();
                }
            }
        }

        return JsonSerializer.Serialize(new
        {
            success = res.Value.Status != HumanTaskOutcomeStatus.Cancelled,
            status = res.Value.Status.ToString(),
            requestId = res.Value.RequestId,
            userNotes = res.Value.UserNotes,
            screenshotPaths = savedPaths,
            activeSceneName,
            visionTier = res.Value.ActiveVisionTier.ToString(),
            elapsedSeconds = Math.Round(res.Value.ElapsedMs / 1000.0, 1),
            recentWarningsAndErrors = recentIssues,
            nextSuggestedStep = savedPaths.Count > 0
                ? $"Inspect '{savedPaths[^1]}' and userNotes to evaluate the human playtest outcome."
                : "Review userNotes and logs."
        }, JsonOptions);
    }

    public async Task<string> CaptureClipAsync(
        string? mode = null,
        int durationMs = 3000,
        int frameCount = 6,
        bool saveIndividualFrames = false,
        CancellationToken ct = default)
    {
        if (_studioClient == null)
        {
            return SerializeError("Studio host client is not configured.");
        }

        var parsedMode = string.Equals(mode, "live_burst", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(mode, "liveBurst", StringComparison.OrdinalIgnoreCase)
            ? ClipCaptureMode.LiveBurst
            : ClipCaptureMode.RecentHistory;

        var req = new ClipCaptureRequest(
            Mode: parsedMode,
            DurationMs: Math.Clamp(durationMs <= 0 ? 3000 : durationMs, 400, 10000),
            FrameCount: Math.Clamp(frameCount <= 0 ? 6 : frameCount, 2, 9));

        var res = await _studioClient.CaptureClipAsync(req, ct).ConfigureAwait(false);
        if (res.IsFailure)
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                code = res.Error.Code,
                error = res.Error.Message,
                suggestion = res.Error.Suggestion
            }, JsonOptions);
        }

        string sheetPath = Path.GetFullPath(ResolveScreenshotSavePath(null, null, prefix: "clip_sheet"));
        string? sheetDir = Path.GetDirectoryName(sheetPath);
        if (!string.IsNullOrEmpty(sheetDir))
        {
            Directory.CreateDirectory(sheetDir);
        }

        await File.WriteAllBytesAsync(sheetPath, res.Value.ContactSheetPng, ct).ConfigureAwait(false);

        var framePaths = new List<string>();
        if (saveIndividualFrames)
        {
            for (int i = 0; i < res.Value.Frames.Count; i++)
            {
                string fp = Path.GetFullPath(ResolveScreenshotSavePath(null, null, prefix: $"clip_f{i + 1}"));
                await File.WriteAllBytesAsync(fp, res.Value.Frames[i].PngBytes, ct).ConfigureAwait(false);
                framePaths.Add(fp);
            }
        }

        return JsonSerializer.Serialize(new
        {
            success = true,
            mode = parsedMode.ToString(),
            contactSheetPath = sheetPath,
            width = res.Value.Width,
            height = res.Value.Height,
            frameCount = res.Value.Frames.Count,
            spanMs = res.Value.SpanMs,
            visionTier = res.Value.SourceTier.ToString(),
            individualFramePaths = saveIndividualFrames ? framePaths : null,
            nextSuggestedStep = $"Read '{sheetPath}' to inspect motion, UI transitions, and temporal behavior across the {res.Value.Frames.Count} frames."
        }, JsonOptions);
    }

    public async Task<string> ListUiElementsAsync(
        int? port = null,
        string? token = null,
        CancellationToken ct = default)
    {
        var sensorConn = await TryResolveSensorConnectionAsync(port, token, ct).ConfigureAwait(false);
        if (sensorConn.BaseUrl == null || _visionSensorClient == null)
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                error = "Tier 2 Vision sensor is not connected.",
                suggestion = "UI tree enumeration requires a Tier 2 sensor. In Tier 1 BaseWindow mode, use 'screenshot' + 'send-input' or 'trigger-action'."
            }, JsonOptions);
        }

        var res = await _visionSensorClient.GetUiElementsAsync(sensorConn.BaseUrl, sensorConn.Token, ct).ConfigureAwait(false);
        if (res.IsFailure)
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                error = res.Error.Message,
                suggestion = res.Error.Suggestion
            }, JsonOptions);
        }

        return JsonSerializer.Serialize(new
        {
            success = true,
            count = res.Value.Count,
            elements = res.Value
        }, JsonOptions);
    }

    public async Task<string> GetSceneInfoAsync(
        int? port = null,
        string? token = null,
        CancellationToken ct = default)
    {
        var sensorConn = await TryResolveSensorConnectionAsync(port, token, ct).ConfigureAwait(false);
        if (sensorConn.BaseUrl == null || _visionSensorClient == null)
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                error = "Tier 2 Vision sensor is not connected.",
                suggestion = "Scene telemetry requires a Tier 2 sensor. Use 'screenshot' in Tier 1 BaseWindow mode."
            }, JsonOptions);
        }

        var res = await _visionSensorClient.GetSceneInfoAsync(sensorConn.BaseUrl, sensorConn.Token, ct).ConfigureAwait(false);
        if (res.IsFailure)
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                error = res.Error.Message,
                suggestion = res.Error.Suggestion
            }, JsonOptions);
        }

        return JsonSerializer.Serialize(new
        {
            success = true,
            scene = res.Value
        }, JsonOptions);
    }

    public async Task<string> InspectSceneAsync(
        string? nameFilter = null,
        bool includeInactive = false,
        bool visibleOnly = false,
        string? attributeFilter = null,
        int maxResults = 100,
        int? port = null,
        string? token = null,
        CancellationToken ct = default)
    {
        var sensorConn = await TryResolveSensorConnectionAsync(port, token, ct).ConfigureAwait(false);
        if (sensorConn.BaseUrl == null || _visionSensorClient == null)
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                error = "Tier 2 Vision sensor is not connected.",
                suggestion = "Scene graph inspection requires an active Tier 2 sensor."
            }, JsonOptions);
        }

        var query = new SceneGraphQuery(
            NameFilter: nameFilter,
            IncludeInactive: includeInactive,
            VisibleOnly: visibleOnly,
            AttributeFilter: attributeFilter,
            MaxResults: Math.Clamp(maxResults <= 0 ? 100 : maxResults, 1, 1000));

        var res = await _visionSensorClient.InspectSceneAsync(sensorConn.BaseUrl, sensorConn.Token, query, ct).ConfigureAwait(false);
        if (res.IsFailure)
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                error = res.Error.Message,
                suggestion = res.Error.Suggestion
            }, JsonOptions);
        }

        return JsonSerializer.Serialize(new
        {
            success = res.Value.Success,
            totalCameras = res.Value.TotalCameras,
            totalNodes = res.Value.TotalNodes,
            totalMatched = res.Value.TotalMatched,
            truncated = res.Value.Truncated,
            cameras = res.Value.Cameras,
            nodes = res.Value.Nodes,
            message = res.Value.Message
        }, JsonOptions);
    }

    public async Task<string> InspectRuntimeAssetsAsync(
        string? nameFilter = null,
        string? assetType = null,
        int maxResults = 50,
        int? port = null,
        string? token = null,
        CancellationToken ct = default)
    {
        var sensorConn = await TryResolveSensorConnectionAsync(port, token, ct).ConfigureAwait(false);
        if (sensorConn.BaseUrl == null || _visionSensorClient == null)
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                error = "Tier 2 Vision sensor is not connected.",
                suggestion = "Runtime asset inspection requires an active Tier 2 sensor."
            }, JsonOptions);
        }

        var query = new RuntimeAssetsQuery(
            NameFilter: nameFilter,
            AssetType: string.IsNullOrWhiteSpace(assetType) ? "All" : assetType.Trim(),
            MaxResults: Math.Clamp(maxResults <= 0 ? 50 : maxResults, 1, 500));

        var res = await _visionSensorClient.InspectRuntimeAssetsAsync(sensorConn.BaseUrl, sensorConn.Token, query, ct).ConfigureAwait(false);
        if (res.IsFailure)
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                error = res.Error.Message,
                suggestion = res.Error.Suggestion
            }, JsonOptions);
        }

        return JsonSerializer.Serialize(new
        {
            success = res.Value.Success,
            totalContainers = res.Value.TotalContainers,
            totalLoadedAssets = res.Value.TotalLoadedAssets,
            truncated = res.Value.Truncated,
            containers = res.Value.Containers,
            loadedAssets = res.Value.LoadedAssets,
            message = res.Value.Message
        }, JsonOptions);
    }

    private async Task<Result<VisionFrame, VisionError>> CaptureFrameInternalAsync(
        int? port,
        string? token,
        CancellationToken ct)
    {
        var sensorConn = await TryResolveSensorConnectionAsync(port, token, ct).ConfigureAwait(false);
        if (sensorConn.BaseUrl != null && _visionSensorClient != null)
        {
            var sensorFrame = await _visionSensorClient.CaptureScreenshotAsync(sensorConn.BaseUrl, sensorConn.Token, ct).ConfigureAwait(false);
            if (sensorFrame.IsSuccess || port.HasValue)
            {
                return sensorFrame;
            }
        }

        if (_studioClient != null)
        {
            return await _studioClient.CaptureScreenshotAsync(ct).ConfigureAwait(false);
        }

        return Result.Fail<VisionFrame, VisionError>(new VisionError(
            "NO_VISION_SOURCE",
            "Neither a Tier 2 Vision sensor nor Candied Studio is active.",
            "Launch a game or emulator via 'game-launch(targetPath)' first."));
    }

    private async Task<(string? BaseUrl, string Token)> TryResolveSensorConnectionAsync(
        int? explicitPort,
        string? explicitToken,
        CancellationToken ct)
    {
        if (explicitPort.HasValue && explicitPort.Value > 0 && !string.IsNullOrWhiteSpace(explicitToken))
        {
            return ($"http://127.0.0.1:{explicitPort.Value}", explicitToken);
        }

        if (_studioClient != null)
        {
            var session = await _studioClient.GetCurrentSessionAsync(ct).ConfigureAwait(false);
            if (session?.SensorPort != null && !string.IsNullOrWhiteSpace(session.SensorToken))
            {
                string url = $"http://127.0.0.1:{session.SensorPort.Value}";
                if (_visionSensorClient != null)
                {
                    var hello = await _visionSensorClient.GetHelloAsync(url, session.SensorToken, ct).ConfigureAwait(false);
                    if (hello.IsSuccess)
                    {
                        return (url, session.SensorToken);
                    }
                }
            }
        }

        if (int.TryParse(Environment.GetEnvironmentVariable("CANDIED_PORT"), out int envPort) && envPort > 0)
        {
            string? envToken = Environment.GetEnvironmentVariable("CANDIED_TOKEN");
            if (!string.IsNullOrWhiteSpace(envToken))
            {
                return ($"http://127.0.0.1:{envPort}", envToken);
            }
        }

        return (null, string.Empty);
    }

    private async Task<Result<TargetDescriptor, DomainError>> ResolveAndInspectAsync(
        string targetPath,
        string? runnerPath,
        CancellationToken ct)
    {
        if (_inspectTargetUseCase != null)
        {
            return await _inspectTargetUseCase.ExecuteAsync(targetPath, runnerPath, _storageLayout, ct).ConfigureAwait(false);
        }

        if (_platformRegistry != null)
        {
            var res = await _platformRegistry.InspectTargetAsync(targetPath, runnerPath, _storageLayout, ct).ConfigureAwait(false);
            return res.IsSuccess
                ? Result.Ok<TargetDescriptor, DomainError>(res.Value)
                : Result.Fail<TargetDescriptor, DomainError>(res.Error);
        }

        return Result.Fail<TargetDescriptor, DomainError>(new DetectionError("No target inspector or platform registry configured."));
    }

    private async Task<Result<(string TargetPath, string? RunnerPath), DomainError>> ResolveTargetLocationAsync(
        string? explicitTargetPath,
        string? explicitRunnerPath,
        CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(explicitTargetPath))
        {
            _activeTargetPath = explicitTargetPath;
            _activeRunnerPath = explicitRunnerPath;
            return Result.Ok<(string, string?), DomainError>((explicitTargetPath, explicitRunnerPath));
        }

        if (!string.IsNullOrWhiteSpace(_activeTargetPath))
        {
            return Result.Ok<(string, string?), DomainError>((_activeTargetPath, explicitRunnerPath ?? _activeRunnerPath));
        }

        if (_studioClient != null)
        {
            var st = await _studioClient.GetStatusAsync(ct).ConfigureAwait(false);
            if (st.IsSuccess && !string.IsNullOrWhiteSpace(st.Value.ActiveTargetPath))
            {
                _activeTargetPath = st.Value.ActiveTargetPath;
                _activeRunnerPath = st.Value.ActiveRunnerPath;
                return Result.Ok<(string, string?), DomainError>((_activeTargetPath, _activeRunnerPath));
            }
        }

        if (_recentTargetsStore != null)
        {
            var recent = await _recentTargetsStore.ListRecentAsync(ct).ConfigureAwait(false);
            if (recent.Count == 1)
            {
                _activeTargetPath = recent[0].TargetPath;
                _activeRunnerPath = recent[0].RunnerPath;
                return Result.Ok<(string, string?), DomainError>((_activeTargetPath, _activeRunnerPath));
            }
        }

        return Result.Fail<(string, string?), DomainError>(
            new DetectionError("No active target session. Provide 'targetPath' (and optional 'runnerPath')."));
    }

    private async Task<string?> ResolveDatabasePathAsync(
        string? targetPath,
        string? runnerPath,
        CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(targetPath))
        {
            if (targetPath.EndsWith(".db", StringComparison.OrdinalIgnoreCase) && File.Exists(targetPath))
            {
                return targetPath;
            }

            var inspected = await ResolveAndInspectAsync(targetPath, runnerPath, ct).ConfigureAwait(false);
            if (inspected.IsSuccess)
            {
                SetActiveTarget(inspected.Value);
                return _storageLayout.GetDatabasePath(inspected.Value.Name);
            }
        }

        return _activeDatabasePath;
    }

    private async Task<string> ResolveTargetNameForControlsAsync(
        string? targetPath,
        string? runnerPath,
        CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(targetPath))
        {
            var inspected = await ResolveAndInspectAsync(targetPath, runnerPath, ct).ConfigureAwait(false);
            if (inspected.IsSuccess)
            {
                SetActiveTarget(inspected.Value);
                return inspected.Value.Name;
            }

            return Path.GetFileNameWithoutExtension(targetPath.TrimEnd('/', '\\'));
        }

        if (_activeTarget != null)
        {
            return _activeTarget.Name;
        }

        if (_studioClient != null)
        {
            var st = await _studioClient.GetStatusAsync(ct).ConfigureAwait(false);
            if (st.IsSuccess && !string.IsNullOrWhiteSpace(st.Value.ActiveTargetName))
            {
                return st.Value.ActiveTargetName;
            }
        }

        return "Default";
    }

    private void SetActiveTarget(TargetDescriptor target)
    {
        _activeTarget = target;
        _activeTargetPath = target.TargetPath;
        _activeRunnerPath = target.RunnerPath;
        _activeDatabasePath = _storageLayout.GetDatabasePath(target.Name);
    }

    private string ResolveScreenshotSavePath(string? savePath, string? targetPath, string prefix = "screenshot")
    {
        if (!string.IsNullOrWhiteSpace(savePath))
        {
            return ResolveWorkspacePath(savePath);
        }

        string targetName = _activeTarget?.Name
            ?? (!string.IsNullOrWhiteSpace(targetPath) ? Path.GetFileNameWithoutExtension(targetPath.TrimEnd('/', '\\')) : "Default");
        string dir = _storageLayout.GetScreenshotsDir(targetName);
        return Path.Combine(dir, $"{prefix}_{DateTime.UtcNow:yyyyMMdd_HHmmssfff}.png");
    }

    private string? ResolveExtractedSourcePath(string? targetName, string? moduleName, string? relativeSourcePath)
    {
        if (string.IsNullOrWhiteSpace(targetName) ||
            string.IsNullOrWhiteSpace(moduleName) ||
            string.IsNullOrWhiteSpace(relativeSourcePath))
        {
            return null;
        }

        string normalizedRel = relativeSourcePath
            .Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar);
        return Path.Combine(_storageLayout.GetExtractedCodeDir(targetName, moduleName), normalizedRel);
    }

    private string ResolveProjectPath(string projectFilePath)
    {
        if (string.IsNullOrWhiteSpace(projectFilePath) || Path.IsPathRooted(projectFilePath))
        {
            return projectFilePath;
        }

        string candidate = ResolveWorkspacePath(projectFilePath);
        return File.Exists(candidate) || !File.Exists(Path.GetFullPath(projectFilePath))
            ? candidate
            : Path.GetFullPath(projectFilePath);
    }

    private string ResolveWorkspacePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return _storageLayout.WorkspaceRoot;
        }

        string trimmed = path.Trim();
        return Path.IsPathRooted(trimmed)
            ? Path.GetFullPath(trimmed)
            : Path.GetFullPath(Path.Combine(_storageLayout.WorkspaceRoot, trimmed));
    }

    public static string ResolveDefaultWorkspaceRoot(string? currentDirectory = null, string? baseDirectory = null)
    {
        string? envRoot = Environment.GetEnvironmentVariable("CANDIED_WORKSPACE_ROOT");
        if (!string.IsNullOrWhiteSpace(envRoot) && Directory.Exists(envRoot))
        {
            return Path.GetFullPath(envRoot);
        }

        string cwd = !string.IsNullOrWhiteSpace(currentDirectory) ? currentDirectory : Directory.GetCurrentDirectory();
        string appBase = !string.IsNullOrWhiteSpace(baseDirectory) ? baseDirectory : AppContext.BaseDirectory;

        return FindAncestorWithRepoMarker(cwd)
            ?? FindAncestorWithRepoMarker(appBase)
            ?? Path.GetFullPath(cwd);
    }

    private static string? FindAncestorWithRepoMarker(string? startPath)
    {
        if (string.IsNullOrWhiteSpace(startPath))
        {
            return null;
        }

        try
        {
            var dir = new DirectoryInfo(startPath);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "Candied.sln")) ||
                    Directory.Exists(Path.Combine(dir.FullName, ".git")))
                {
                    return dir.FullName;
                }

                dir = dir.Parent;
            }
        }
        catch
        {
        }

        return null;
    }

    private static SymbolQuery BuildSymbolQuery(
        string searchTerm,
        string? kind,
        string? namespacePrefix,
        string? moduleFilter,
        int limit)
    {
        int clampedLimit = Math.Clamp(limit <= 0 ? 25 : limit, 1, 200);
        string normalized = (kind ?? "all").Trim().ToLowerInvariant();

        return normalized switch
        {
            "types" or "type" => new SymbolQuery(searchTerm, SymbolKindFilter.TypeOnly, namespacePrefix, clampedLimit, ModuleFilter: moduleFilter),
            "members" or "member" => new SymbolQuery(searchTerm, SymbolKindFilter.MemberOnly, namespacePrefix, clampedLimit, ModuleFilter: moduleFilter),
            "class" => new SymbolQuery(searchTerm, SymbolKindFilter.TypeOnly, namespacePrefix, clampedLimit, ExactKind: SymbolKind.Class, ModuleFilter: moduleFilter),
            "struct" => new SymbolQuery(searchTerm, SymbolKindFilter.TypeOnly, namespacePrefix, clampedLimit, ExactKind: SymbolKind.Struct, ModuleFilter: moduleFilter),
            "interface" => new SymbolQuery(searchTerm, SymbolKindFilter.TypeOnly, namespacePrefix, clampedLimit, ExactKind: SymbolKind.Interface, ModuleFilter: moduleFilter),
            "enum" => new SymbolQuery(searchTerm, SymbolKindFilter.TypeOnly, namespacePrefix, clampedLimit, EnumOnly: true, ModuleFilter: moduleFilter),
            "method" => new SymbolQuery(searchTerm, SymbolKindFilter.MemberOnly, namespacePrefix, clampedLimit, ExactKind: SymbolKind.Method, ModuleFilter: moduleFilter),
            "field" => new SymbolQuery(searchTerm, SymbolKindFilter.MemberOnly, namespacePrefix, clampedLimit, ExactKind: SymbolKind.Field, ModuleFilter: moduleFilter),
            "property" => new SymbolQuery(searchTerm, SymbolKindFilter.MemberOnly, namespacePrefix, clampedLimit, ExactKind: SymbolKind.Property, ModuleFilter: moduleFilter),
            "event" => new SymbolQuery(searchTerm, SymbolKindFilter.MemberOnly, namespacePrefix, clampedLimit, ExactKind: SymbolKind.Event, ModuleFilter: moduleFilter),
            _ => new SymbolQuery(searchTerm, SymbolKindFilter.All, namespacePrefix, clampedLimit, ModuleFilter: moduleFilter)
        };
    }

    private static bool ContainsLogMarker(string logFilePath, string marker)
    {
        try
        {
            if (!File.Exists(logFilePath))
            {
                return false;
            }

            using var stream = new FileStream(logFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            string content = reader.ReadToEnd();
            return content.Contains(marker, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static string StripKnownBinaryExtension(string moduleName)
    {
        foreach (string ext in new[] { ".dll", ".exe", ".so", ".dylib" })
        {
            if (moduleName.EndsWith(ext, StringComparison.OrdinalIgnoreCase) && moduleName.Length > ext.Length)
            {
                return moduleName[..^ext.Length];
            }
        }

        return moduleName;
    }

    private static string SerializeDomainError(DomainError error) =>
        JsonSerializer.Serialize(new
        {
            success = false,
            error = error.Message,
            detail = error.Detail,
            suggestedAction = (error as AssetSynthesisError)?.SuggestedAction
        }, JsonOptions);

    public async Task<string> AnalyzeAssetStyleAsync(
        string styleId,
        string? displayName = null,
        StyleMode mode = StyleMode.Vanilla,
        IReadOnlyList<string>? referenceImagePaths = null,
        string? sampleAssetName = null,
        string? sampleAssetType = null,
        long? sampleAssetKey = null,
        VisualGrammar? grammarOverrides = null,
        string? notes = null,
        string? targetPath = null,
        string? runnerPath = null,
        CancellationToken ct = default)
    {
        if (_analyzeAssetStyleUseCase == null)
        {
            return SerializeError("Asset synthesis service is not configured.");
        }

        var locRes = await ResolveTargetLocationAsync(targetPath, runnerPath, ct).ConfigureAwait(false);
        if (locRes.IsFailure)
        {
            return SerializeDomainError(locRes.Error);
        }

        var resolvedRefs = (referenceImagePaths ?? Array.Empty<string>())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(ResolveWorkspacePath)
            .ToList();

        var res = await _analyzeAssetStyleUseCase.ExecuteAsync(
            locRes.Value.TargetPath,
            locRes.Value.RunnerPath,
            _storageLayout,
            styleId,
            displayName ?? styleId,
            mode,
            resolvedRefs,
            sampleAssetName,
            sampleAssetType,
            sampleAssetKey,
            grammarOverrides,
            notes,
            ct).ConfigureAwait(false);

        if (res.IsFailure)
        {
            return SerializeDomainError(res.Error);
        }

        return JsonSerializer.Serialize(new
        {
            success = true,
            styleProfile = res.Value.StyleProfile,
            sampledAssetSpec = res.Value.SampledAssetSpec,
            savedPath = res.Value.SavedPath
        }, JsonOptions);
    }

    public async Task<string> ManageAssetProfileAsync(
        string action = "get",
        AssetArchetype? archetype = null,
        string? sampleAssetNameForSpec = null,
        string? sampleAssetType = null,
        string? generalInjectionNotes = null,
        string? targetPath = null,
        string? runnerPath = null,
        CancellationToken ct = default)
    {
        if (_manageAssetProfileUseCase == null)
        {
            return SerializeError("Asset synthesis service is not configured.");
        }

        var locRes = await ResolveTargetLocationAsync(targetPath, runnerPath, ct).ConfigureAwait(false);
        if (locRes.IsFailure)
        {
            return SerializeDomainError(locRes.Error);
        }

        if (string.Equals(action, "upsert", StringComparison.OrdinalIgnoreCase))
        {
            if (archetype == null)
            {
                return SerializeError("Upsert action requires an 'archetype' definition.");
            }

            if (archetype.TechnicalSpec.MeshSpec != null)
            {
                archetype = archetype with
                {
                    TechnicalSpec = archetype.TechnicalSpec with
                    {
                        MeshSpec = ResolveMeshSpecPaths(archetype.TechnicalSpec.MeshSpec)
                    }
                };
            }

            var upsertRes = await _manageAssetProfileUseCase.UpsertArchetypeAsync(
                locRes.Value.TargetPath,
                locRes.Value.RunnerPath,
                _storageLayout,
                archetype,
                sampleAssetNameForSpec,
                sampleAssetType,
                generalInjectionNotes,
                ct).ConfigureAwait(false);

            if (upsertRes.IsFailure)
            {
                return SerializeDomainError(upsertRes.Error);
            }

            return JsonSerializer.Serialize(new
            {
                success = true,
                profile = upsertRes.Value.Profile,
                savedPath = upsertRes.Value.SavedPath
            }, JsonOptions);
        }

        var getRes = await _manageAssetProfileUseCase.GetProfileAsync(
            locRes.Value.TargetPath,
            locRes.Value.RunnerPath,
            _storageLayout,
            ct).ConfigureAwait(false);

        if (getRes.IsFailure)
        {
            return SerializeDomainError(getRes.Error);
        }

        return JsonSerializer.Serialize(new
        {
            success = true,
            profile = getRes.Value.Profile,
            savedPath = getRes.Value.SavedPath
        }, JsonOptions);
    }

    public async Task<string> PrepareAssetBriefAsync(
        string assetId,
        string subjectPrompt,
        StyleMode mode = StyleMode.Vanilla,
        AssetSynthesisIntent intent = AssetSynthesisIntent.GenerateNew,
        string? styleId = null,
        string? archetypeId = null,
        IReadOnlyList<string>? additionalReferenceImagePaths = null,
        string? templateImagePath = null,
        AssetTechnicalSpec? technicalSpecOverride = null,
        string? customStyleGuidance = null,
        IReadOnlyList<string>? customPaletteHex = null,
        string? targetPath = null,
        string? runnerPath = null,
        CancellationToken ct = default)
    {
        if (_prepareAssetBriefUseCase == null)
        {
            return SerializeError("Asset synthesis service is not configured.");
        }

        var locRes = await ResolveTargetLocationAsync(targetPath, runnerPath, ct).ConfigureAwait(false);
        if (locRes.IsFailure)
        {
            return SerializeDomainError(locRes.Error);
        }

        var resolvedAdditionalRefs = additionalReferenceImagePaths?
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(ResolveWorkspacePath)
            .ToList();

        string? resolvedTemplate = !string.IsNullOrWhiteSpace(templateImagePath)
            ? ResolveWorkspacePath(templateImagePath)
            : null;

        var resolvedSpecOverride = technicalSpecOverride?.MeshSpec != null
            ? technicalSpecOverride with { MeshSpec = ResolveMeshSpecPaths(technicalSpecOverride.MeshSpec) }
            : technicalSpecOverride;

        var res = await _prepareAssetBriefUseCase.ExecuteAsync(
            locRes.Value.TargetPath,
            locRes.Value.RunnerPath,
            _storageLayout,
            assetId,
            subjectPrompt,
            mode,
            intent,
            styleId,
            archetypeId,
            resolvedAdditionalRefs,
            resolvedTemplate,
            resolvedSpecOverride,
            customStyleGuidance,
            customPaletteHex,
            ct).ConfigureAwait(false);

        if (res.IsFailure)
        {
            return SerializeDomainError(res.Error);
        }

        var job = res.Value;
        string nextStep = job.Brief.TechnicalSpec.Kind == AssetKind.Mesh3D
            ? "Generate 1-4 raw candidate .obj/.glb (or .fbx/.gltf if portable Blender CLI is installed) 3D mesh files using the brief's structuredPromptGuidance, then call 'ingest-asset-candidate'."
            : "Generate 1-4 raw candidate PNG/SVG files using the brief's referenceImagePaths, recommendedChromaKeyHex, and structuredPromptGuidance, then call 'ingest-asset-candidate'.";

        return JsonSerializer.Serialize(new
        {
            success = true,
            jobId = job.JobId,
            targetName = job.TargetName,
            stagingDirectory = job.StagingDirectory,
            brief = job.Brief,
            nextStep
        }, JsonOptions);
    }

    public async Task<string> IngestAssetCandidateAsync(
        string jobId,
        IReadOnlyList<string> rawCandidatePaths,
        BackgroundRemovalStrategy? backgroundRemovalOverride = null,
        string? targetPath = null,
        string? runnerPath = null,
        bool useBlenderTurnaroundRender = false,
        bool allowToolDownload = false,
        CancellationToken ct = default)
    {
        if (_ingestAssetCandidateUseCase == null)
        {
            return SerializeError("Asset synthesis service is not configured.");
        }

        string targetName = await ResolveTargetNameForControlsAsync(targetPath, runnerPath, ct).ConfigureAwait(false);
        var resolvedPaths = (rawCandidatePaths ?? Array.Empty<string>())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(ResolveWorkspacePath)
            .ToList();

        var res = await _ingestAssetCandidateUseCase.ExecuteAsync(
            targetName,
            jobId,
            _storageLayout,
            resolvedPaths,
            backgroundRemovalOverride,
            useBlenderTurnaroundRender,
            allowToolDownload,
            ct).ConfigureAwait(false);

        if (res.IsFailure)
        {
            return SerializeDomainError(res.Error);
        }

        var job = res.Value;
        return JsonSerializer.Serialize(new
        {
            success = true,
            jobId = job.JobId,
            targetName = job.TargetName,
            status = job.Status,
            comparisonSheetPath = job.ComparisonSheetPath,
            candidates = job.Candidates,
            nextStep = "Inspect comparisonSheetPath visually and call 'review-asset-job' (which can also prompt the user inside Candied Studio if open) before calling 'promote-asset'."
        }, JsonOptions);
    }

    public async Task<string> Generate3DAssetAsync(
        string jobId,
        string backend = "auto",
        string? baseTemplateMeshPath = null,
        string? blenderPythonScript = null,
        string? sourceConceptImagePath = null,
        string? albedoTexturePath = null,
        string? localEndpoint = null,
        bool autoSmartUv = true,
        bool matchVanillaShading = true,
        bool autoIngest = true,
        bool useBlenderTurnaroundRender = false,
        bool allowToolDownload = true,
        string? targetPath = null,
        string? runnerPath = null,
        CancellationToken ct = default)
    {
        if (_generate3DAssetUseCase == null)
        {
            return SerializeError("3D asset generation service is not configured.");
        }

        string targetName = await ResolveTargetNameForControlsAsync(targetPath, runnerPath, ct).ConfigureAwait(false);
        string? resolvedBaseMesh = !string.IsNullOrWhiteSpace(baseTemplateMeshPath) ? ResolveWorkspacePath(baseTemplateMeshPath) : null;
        string? resolvedConcept = !string.IsNullOrWhiteSpace(sourceConceptImagePath) ? ResolveWorkspacePath(sourceConceptImagePath) : null;
        string? resolvedAlbedo = !string.IsNullOrWhiteSpace(albedoTexturePath) ? ResolveWorkspacePath(albedoTexturePath) : null;

        var res = await _generate3DAssetUseCase.ExecuteAsync(
            targetName: targetName,
            jobId: jobId,
            storageLayout: _storageLayout,
            backend: backend,
            baseTemplateMeshPath: resolvedBaseMesh,
            blenderPythonScript: blenderPythonScript,
            sourceConceptImagePath: resolvedConcept,
            albedoTexturePath: resolvedAlbedo,
            localEndpointOverride: localEndpoint,
            autoSmartUv: autoSmartUv,
            matchVanillaShading: matchVanillaShading,
            autoIngest: autoIngest,
            useBlenderTurnaroundRender: useBlenderTurnaroundRender,
            allowToolDownload: allowToolDownload,
            ct: ct).ConfigureAwait(false);

        if (res.IsFailure)
        {
            return SerializeDomainError(res.Error);
        }

        var result = res.Value;
        return JsonSerializer.Serialize(new
        {
            success = true,
            jobId = result.Job.JobId,
            targetName = result.Job.TargetName,
            backendUsed = result.GenerationResult.ProviderId,
            autoIngested = result.AutoIngested,
            generatedMeshPaths = result.GenerationResult.GeneratedMeshPaths,
            generatedAlbedoPath = result.GenerationResult.GeneratedAlbedoPath,
            generationMessage = result.GenerationResult.Message,
            status = result.Job.Status,
            comparisonSheetPath = result.Job.ComparisonSheetPath,
            candidates = result.Job.Candidates,
            nextStep = result.AutoIngested
                ? "Inspect comparisonSheetPath visually and call 'review-asset-job' before calling 'promote-asset'."
                : "Pass generatedMeshPaths to 'ingest-asset-candidate'."
        }, JsonOptions);
    }

    public async Task<string> ReviewAssetJobAsync(
        string jobId,
        string reviewMode = "auto",
        string? decision = null,
        string? candidateId = null,
        string? notes = null,
        bool addApprovedToStyleReferences = true,
        int timeoutSeconds = 90,
        string? targetPath = null,
        string? runnerPath = null,
        string? reviewId = null,
        bool humanConfirmedInChat = false,
        CancellationToken ct = default)
    {
        if (_recordAssetReviewUseCase == null || _assetJobStore == null)
        {
            return SerializeError("Asset synthesis service is not configured.");
        }

        string targetName = await ResolveTargetNameForControlsAsync(targetPath, runnerPath, ct).ConfigureAwait(false);
        string jobDir = _storageLayout.GetAssetJobDir(targetName, jobId);
        var loadRes = await _assetJobStore.LoadAsync(jobDir, ct).ConfigureAwait(false);
        if (loadRes.IsFailure)
        {
            return SerializeDomainError(loadRes.Error);
        }

        var job = loadRes.Value;
        if (job == null)
        {
            return SerializeError($"Asset synthesis job '{jobId}' not found for target '{targetName}'.");
        }

        if (!string.IsNullOrWhiteSpace(decision))
        {
            var mappedDecision = ParseReviewDecision(decision);
            if (mappedDecision == null)
            {
                return SerializeError($"Invalid review decision '{decision}'. Use 'approve', 'regenerate', or 'reject'.");
            }

            if (mappedDecision.Value == AssetJobStatus.Approved && !humanConfirmedInChat)
            {
                return SerializeError(
                    "Agents cannot self-approve synthesized assets without human review.",
                    "Call 'review-asset-job' without 'decision' (default reviewMode='auto' opens Candied Studio's Asset Review card), or show comparison_sheet.png to the user in chat and set humanConfirmedInChat=true ONLY after explicit user approval.");
            }

            var recRes = await _recordAssetReviewUseCase.ExecuteAsync(
                targetName,
                jobId,
                _storageLayout,
                mappedDecision.Value,
                candidateId,
                notes,
                addApprovedToStyleReferences,
                approvalSource: mappedDecision.Value == AssetJobStatus.Approved ? AssetApprovalSource.ChatHuman : AssetApprovalSource.None,
                ct: ct).ConfigureAwait(false);

            if (recRes.IsFailure)
            {
                return SerializeDomainError(recRes.Error);
            }

            return JsonSerializer.Serialize(new
            {
                success = true,
                reviewChannel = mappedDecision.Value == AssetJobStatus.Approved ? "chat_human" : "agent",
                job = recRes.Value
            }, JsonOptions);
        }

        bool useStudio = !string.Equals(reviewMode, "chat", StringComparison.OrdinalIgnoreCase);
        bool studioAvailable = false;
        string? studioUnavailableReason = null;

        if (useStudio && _studioClient != null)
        {
            var session = await _studioClient.GetCurrentSessionAsync(ct).ConfigureAwait(false);
            if (session == null)
            {
                var ensureRes = await _studioClient.EnsureStudioRunningAsync(ct).ConfigureAwait(false);
                studioAvailable = ensureRes.IsSuccess;
                if (ensureRes.IsFailure)
                {
                    studioUnavailableReason = ensureRes.Error;
                }
            }
            else
            {
                studioAvailable = true;
            }
        }

        if (string.Equals(reviewMode, "studio", StringComparison.OrdinalIgnoreCase) && !studioAvailable)
        {
            return SerializeError(
                studioUnavailableReason ?? "Candied Studio could not be opened for 'studio' review mode.",
                "Ensure Candied Studio is built, or show comparison_sheet.png to the user in chat and ask for explicit approval.");
        }

        if (useStudio && studioAvailable && _studioClient != null && job.Candidates != null && job.Candidates.Count > 0)
        {
            byte[] sheetBytes = !string.IsNullOrWhiteSpace(job.ComparisonSheetPath) && File.Exists(job.ComparisonSheetPath)
                ? await File.ReadAllBytesAsync(job.ComparisonSheetPath, ct).ConfigureAwait(false)
                : Array.Empty<byte>();

            var choices = new List<VisualReviewChoice>();
            bool primaryAssigned = false;
            for (int i = 0; i < job.Candidates.Count; i++)
            {
                var c = job.Candidates[i];
                bool isPrimary = !primaryAssigned && c.PassedTechnicalGate;
                if (isPrimary) primaryAssigned = true;
                string gateTag = c.PassedTechnicalGate ? "QC OK" : "QC FAIL";
                choices.Add(new VisualReviewChoice(
                    Id: c.CandidateId,
                    Label: $"Approva {i + 1} ({gateTag})",
                    IsPrimary: isPrimary));
            }

            choices.Add(new VisualReviewChoice("regenerate", "Rigenera", IsDestructive: true));
            choices.Add(new VisualReviewChoice("reject", "Scarta", IsDestructive: true));

            var summaryLines = job.Candidates.Select(c =>
            {
                if (c.MeshMetrics != null)
                {
                    var m = c.MeshMetrics;
                    return $"{c.CandidateId} ({m.Format}): v={m.VertexCount}, tris={m.TriangleCount}, bounds={m.BoundsWidth:0.##}x{m.BoundsHeight:0.##}x{m.BoundsDepth:0.##}m, gate={(c.PassedTechnicalGate ? "PASS" : "FAIL")}";
                }

                return $"{c.CandidateId}: {c.Width}x{c.Height}, cov={c.OpaqueRatio:P0}, gate={(c.PassedTechnicalGate ? "PASS" : "FAIL")}" +
                       (c.MeanPaletteDeltaE.HasValue ? $", dE={c.MeanPaletteDeltaE.Value:F1}" : string.Empty);
            }).ToList();

            var studioRes = await _studioClient.RequestVisualReviewAsync(
                new VisualReviewRequest(
                    Title: $"Asset: {job.AssetId} ({job.Brief.Mode})",
                    Instructions: $"Confronta i candidati con i reference vanilla per '{job.AssetId}' e scegli quale integrare nella mod.",
                    SummaryLines: summaryLines,
                    PreviewImagePng: sheetBytes,
                    Choices: choices,
                    TimeoutSeconds: Math.Clamp(timeoutSeconds <= 0 ? 90 : timeoutSeconds, 5, 90),
                    ReviewId: string.IsNullOrWhiteSpace(reviewId) ? null : reviewId.Trim()),
                ct).ConfigureAwait(false);

            if (studioRes.IsFailure)
            {
                return SerializeError(studioRes.Error.Message, studioRes.Error.Suggestion);
            }

            var sr = studioRes.Value;
            if (sr.Status == VisualReviewOutcomeStatus.Waiting)
            {
                return JsonSerializer.Serialize(new
                {
                    success = true,
                    reviewChannel = "studio",
                    status = sr.Status.ToString(),
                    reviewId = sr.ReviewId,
                    userNotes = sr.UserNotes,
                    comparisonSheetPath = job.ComparisonSheetPath,
                    elapsedMs = sr.ElapsedMs,
                    nextSuggestedStep = $"Candied Studio is still waiting for the user to review '{job.AssetId}'. Call 'review-asset-job(jobId: \"{jobId}\", reviewId: \"{sr.ReviewId}\")' again to continue waiting."
                }, JsonOptions);
            }

            if (sr.Status == VisualReviewOutcomeStatus.Selected && !string.IsNullOrWhiteSpace(sr.SelectedChoiceId))
            {
                var chosenStatus = sr.SelectedChoiceId.ToLowerInvariant() switch
                {
                    "regenerate" => AssetJobStatus.RegenerationRequested,
                    "reject" => AssetJobStatus.Rejected,
                    _ => AssetJobStatus.Approved
                };

                var recRes = await _recordAssetReviewUseCase.ExecuteAsync(
                    targetName,
                    jobId,
                    _storageLayout,
                    chosenStatus,
                    chosenStatus == AssetJobStatus.Approved ? sr.SelectedChoiceId : null,
                    sr.UserNotes ?? notes,
                    addApprovedToStyleReferences,
                    approvalSource: chosenStatus == AssetJobStatus.Approved ? AssetApprovalSource.StudioHuman : AssetApprovalSource.None,
                    ct: ct).ConfigureAwait(false);

                if (recRes.IsFailure)
                {
                    return SerializeDomainError(recRes.Error);
                }

                return JsonSerializer.Serialize(new
                {
                    success = true,
                    reviewChannel = "studio_human",
                    reviewId = sr.ReviewId,
                    selectedChoiceId = sr.SelectedChoiceId,
                    userNotes = sr.UserNotes,
                    elapsedMs = sr.ElapsedMs,
                    job = recRes.Value
                }, JsonOptions);
            }

            return JsonSerializer.Serialize(new
            {
                success = false,
                reviewChannel = "studio",
                reviewId = sr.ReviewId,
                status = sr.Status.ToString(),
                userNotes = sr.UserNotes,
                error = $"Studio visual review ended with status '{sr.Status}'."
            }, JsonOptions);
        }

        return JsonSerializer.Serialize(new
        {
            success = true,
            reviewChannel = "chat_human_required",
            jobId = job.JobId,
            status = job.Status,
            comparisonSheetPath = job.ComparisonSheetPath,
            candidates = job.Candidates,
            instruction = "Show comparisonSheetPath to the user in chat and ask them which style/candidate they approve. Only after explicit user confirmation may you call 'review-asset-job' with decision='approve', humanConfirmedInChat=true, and candidateId."
        }, JsonOptions);
    }

    public async Task<string> PromoteAssetAsync(
        string jobId,
        string modProjectOrDirectory,
        string? candidateId = null,
        AssetInjectionMode injectionMode = AssetInjectionMode.AddNew,
        string? replaceTargetAssetName = null,
        bool forceBypassQc = false,
        string? targetPath = null,
        string? runnerPath = null,
        CancellationToken ct = default)
    {
        if (_promoteAssetUseCase == null)
        {
            return SerializeError("Asset synthesis service is not configured.");
        }

        var locRes = await ResolveTargetLocationAsync(targetPath, runnerPath, ct).ConfigureAwait(false);
        if (locRes.IsFailure)
        {
            return SerializeDomainError(locRes.Error);
        }

        string resolvedModPath = ResolveProjectPath(modProjectOrDirectory);
        var res = await _promoteAssetUseCase.ExecuteAsync(
            locRes.Value.TargetPath,
            locRes.Value.RunnerPath,
            _storageLayout,
            jobId,
            resolvedModPath,
            candidateId,
            injectionMode,
            replaceTargetAssetName,
            forceBypassQc,
            ct).ConfigureAwait(false);

        if (res.IsFailure)
        {
            return SerializeDomainError(res.Error);
        }

        return JsonSerializer.Serialize(new
        {
            success = true,
            job = res.Value.Job,
            bakeReport = res.Value.BakeReport
        }, JsonOptions);
    }

    private MeshTechnicalSpec ResolveMeshSpecPaths(MeshTechnicalSpec spec) =>
        spec with
        {
            AlbedoTexturePath = !string.IsNullOrWhiteSpace(spec.AlbedoTexturePath) ? ResolveWorkspacePath(spec.AlbedoTexturePath) : null,
            NormalMapPath = !string.IsNullOrWhiteSpace(spec.NormalMapPath) ? ResolveWorkspacePath(spec.NormalMapPath) : null,
            RoughnessOrMaskMapPath = !string.IsNullOrWhiteSpace(spec.RoughnessOrMaskMapPath) ? ResolveWorkspacePath(spec.RoughnessOrMaskMapPath) : null
        };

    private static AssetJobStatus? ParseReviewDecision(string decision) =>
        decision.Trim().ToLowerInvariant() switch
        {
            "approve" or "approved" => AssetJobStatus.Approved,
            "regenerate" or "regenerationrequested" => AssetJobStatus.RegenerationRequested,
            "reject" or "rejected" => AssetJobStatus.Rejected,
            _ => null
        };

    private static string SerializeError(string message, string? suggestion = null) =>
        JsonSerializer.Serialize(new
        {
            success = false,
            error = message,
            suggestion
        }, JsonOptions);
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Candied.Core.Models;

namespace Candied.Platforms.Unity.Mono.Internal;

internal static partial class MsBuildDiagnosticParser
{
    private static readonly string[] LineSeparators = ["\r\n", "\r", "\n"];

    [GeneratedRegex(
        @"^(?:(?<file>.+?)(?:\((?<line>\d+)(?:,\s*\d+)?\))?\s*:\s*)?(?<severity>warning|error|info)\s+(?<code>[A-Za-z0-9_]+)\s*:\s*(?<message>.*?)(?:\s*\[.*?\])?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DiagnosticRegex();

    [GeneratedRegex(@"'([A-Za-z0-9_.\-]+),\s*Version=", RegexOptions.CultureInvariant)]
    private static partial Regex AssemblyDisplayNameRegex();

    [GeneratedRegex(@"assembly\s+'([A-Za-z0-9_.\-]+)(?:,|')", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ForwardedAssemblyNameRegex();

    private static readonly (string Token, string ModuleName)[] KnownUnityTypeAndNamespaceHints =
    [
        ("GUIStyle", "UnityEngine.IMGUIModule"),
        ("GUILayout", "UnityEngine.IMGUIModule"),
        ("GUIContent", "UnityEngine.IMGUIModule"),
        ("GUI", "UnityEngine.IMGUIModule"),
        ("Event", "UnityEngine.IMGUIModule"),
        ("TMPro", "Unity.TextMeshPro"),
        ("TextMeshProUGUI", "Unity.TextMeshPro"),
        ("TMP_Text", "Unity.TextMeshPro"),
        ("UnityEngine.UI", "UnityEngine.UI"),
        ("CanvasScaler", "UnityEngine.UI"),
        ("GraphicRaycaster", "UnityEngine.UI"),
        ("InputSystem", "Unity.InputSystem"),
        ("Keyboard", "Unity.InputSystem"),
        ("Gamepad", "Unity.InputSystem"),
        ("AudioSource", "UnityEngine.AudioModule"),
        ("AudioClip", "UnityEngine.AudioModule"),
        ("Collider2D", "UnityEngine.Physics2DModule"),
        ("Rigidbody2D", "UnityEngine.Physics2DModule"),
        ("Physics2D", "UnityEngine.Physics2DModule"),
        ("Collider", "UnityEngine.PhysicsModule"),
        ("Rigidbody", "UnityEngine.PhysicsModule"),
        ("Physics", "UnityEngine.PhysicsModule"),
        ("Animator", "UnityEngine.AnimationModule"),
        ("ParticleSystem", "UnityEngine.ParticleSystemModule"),
        ("ImageConversion", "UnityEngine.ImageConversionModule")
    ];

    public static List<BuildDiagnostic> ParseDiagnostics(string output)
    {
        var diagnostics = new List<BuildDiagnostic>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return diagnostics;
        }

        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lines = output.Split(LineSeparators, StringSplitOptions.RemoveEmptyEntries);
        foreach (var line in lines)
        {
            var match = DiagnosticRegex().Match(line.Trim());
            if (!match.Success) continue;

            string severityStr = match.Groups["severity"].Value;
            var severity = severityStr.Equals("error", StringComparison.OrdinalIgnoreCase)
                ? DiagnosticSeverity.Error
                : severityStr.Equals("warning", StringComparison.OrdinalIgnoreCase)
                    ? DiagnosticSeverity.Warning
                    : DiagnosticSeverity.Info;

            string code = match.Groups["code"].Value.Trim();
            string message = match.Groups["message"].Value.Trim();
            string filePath = match.Groups["file"].Value.Trim();
            int lineNum = int.TryParse(match.Groups["line"].Value, CultureInfo.InvariantCulture, out int l) ? l : 0;

            string fileKey = string.IsNullOrEmpty(filePath) ? string.Empty : Path.GetFileName(filePath);
            string dedupKey = $"{severity}|{code}|{fileKey}|{lineNum}|{message}";
            if (!seenKeys.Add(dedupKey))
            {
                continue;
            }

            diagnostics.Add(new BuildDiagnostic(
                Code: code,
                Message: message,
                FilePath: filePath,
                LineNumber: lineNum,
                Severity: severity));
        }

        return diagnostics;
    }

    public static IReadOnlyList<string> ExtractMissingAssemblyNames(IReadOnlyList<BuildDiagnostic> diagnostics)
    {
        if (diagnostics == null || diagnostics.Count == 0)
        {
            return Array.Empty<string>();
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();

        void TryAdd(string candidate)
        {
            string trimmed = candidate.Trim();
            if (!string.IsNullOrEmpty(trimmed) && seen.Add(trimmed))
            {
                result.Add(trimmed);
            }
        }

        foreach (var diag in diagnostics)
        {
            if (diag == null || string.IsNullOrWhiteSpace(diag.Message))
            {
                continue;
            }

            if (string.Equals(diag.Code, "CS0012", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(diag.Code, "CS1069", StringComparison.OrdinalIgnoreCase))
            {
                var match = AssemblyDisplayNameRegex().Match(diag.Message);
                if (match.Success)
                {
                    TryAdd(match.Groups[1].Value);
                    continue;
                }

                var fwdMatch = ForwardedAssemblyNameRegex().Match(diag.Message);
                if (fwdMatch.Success)
                {
                    TryAdd(fwdMatch.Groups[1].Value);
                    continue;
                }
            }

            if (string.Equals(diag.Code, "CS0234", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(diag.Code, "CS0246", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(diag.Code, "CS0103", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(diag.Code, "CS1069", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var (token, moduleName) in KnownUnityTypeAndNamespaceHints)
                {
                    if (diag.Message.Contains($"'{token}'", StringComparison.Ordinal) ||
                        diag.Message.Contains($".{token}'", StringComparison.Ordinal))
                    {
                        TryAdd(moduleName);
                    }
                }
            }
        }

        return result;
    }
}

internal static class CsprojReferenceMutator
{
    public readonly record struct MutationOutcome(string UpdatedXml, bool AlreadyReferenced);

    public static MutationOutcome AddReference(
        string csprojXml,
        string assemblyName,
        string dllFullPath,
        bool publicize)
    {
        var doc = XDocument.Parse(csprojXml, LoadOptions.PreserveWhitespace);
        var projectRoot = doc.Root ?? throw new InvalidOperationException("Invalid .csproj XML: missing root element.");
        var ns = projectRoot.Name.Namespace;

        var existing = projectRoot
            .Descendants(ns + "Reference")
            .FirstOrDefault(r => string.Equals((string?)r.Attribute("Include"), assemblyName, StringComparison.OrdinalIgnoreCase));

        if (existing != null)
        {
            return new MutationOutcome(csprojXml, AlreadyReferenced: true);
        }

        var refItemGroup = projectRoot
            .Elements(ns + "ItemGroup")
            .FirstOrDefault(g => g.Elements(ns + "Reference").Any());

        if (refItemGroup == null)
        {
            refItemGroup = new XElement(ns + "ItemGroup");
            projectRoot.Add(new XText("\n  "), refItemGroup, new XText("\n"));
        }

        var refElement = new XElement(ns + "Reference",
            new XAttribute("Include", assemblyName),
            new XText("\n      "),
            new XElement(ns + "HintPath", dllFullPath));

        if (publicize)
        {
            refElement.Add(new XText("\n      "), new XElement(ns + "Publicize", "true"));
        }

        refElement.Add(
            new XText("\n      "),
            new XElement(ns + "Private", "false"),
            new XText("\n    "));

        refItemGroup.Add(new XText("  "), refElement, new XText("\n  "));
        return new MutationOutcome(doc.ToString(SaveOptions.DisableFormatting), AlreadyReferenced: false);
    }

    public static string? TryExtractManagedDirectory(string csprojXml)
    {
        if (string.IsNullOrWhiteSpace(csprojXml)) return null;
        try
        {
            var doc = XDocument.Parse(csprojXml);
            var root = doc.Root;
            if (root == null) return null;
            var ns = root.Name.Namespace;

            foreach (var hint in root.Descendants(ns + "HintPath"))
            {
                string? value = hint.Value?.Trim();
                if (string.IsNullOrWhiteSpace(value)) continue;
                string? dir = Path.GetDirectoryName(value);
                if (!string.IsNullOrWhiteSpace(dir) &&
                    string.Equals(Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)), "Managed", StringComparison.OrdinalIgnoreCase))
                {
                    return dir;
                }
            }
        }
        catch
        {
        }

        return null;
    }

    public static string? TryExtractGameRootPath(string csprojXml)
    {
        if (string.IsNullOrWhiteSpace(csprojXml)) return null;
        try
        {
            var doc = XDocument.Parse(csprojXml);
            var root = doc.Root;
            if (root == null) return null;
            var ns = root.Name.Namespace;
            string? gameRoot = root.Descendants(ns + "GameRootPath").FirstOrDefault()?.Value?.Trim();
            return string.IsNullOrWhiteSpace(gameRoot) ? null : gameRoot;
        }
        catch
        {
            return null;
        }
    }
}

internal static class CsprojAssetPipelineMutator
{
    public static string EnsureAssetPipeline(string csprojXml, string? imageConversionDllPath)
    {
        var doc = XDocument.Parse(csprojXml, LoadOptions.PreserveWhitespace);
        var projectRoot = doc.Root ?? throw new InvalidOperationException("Invalid .csproj XML: missing root element.");
        var ns = projectRoot.Name.Namespace;

        if (!string.IsNullOrWhiteSpace(imageConversionDllPath) && File.Exists(imageConversionDllPath))
        {
            var hasImgConv = projectRoot
                .Descendants(ns + "Reference")
                .Any(r => string.Equals((string?)r.Attribute("Include"), "UnityEngine.ImageConversionModule", StringComparison.OrdinalIgnoreCase));

            if (!hasImgConv)
            {
                var mutOutcome = CsprojReferenceMutator.AddReference(
                    doc.ToString(SaveOptions.DisableFormatting),
                    "UnityEngine.ImageConversionModule",
                    imageConversionDllPath,
                    publicize: false);
                doc = XDocument.Parse(mutOutcome.UpdatedXml, LoadOptions.PreserveWhitespace);
                projectRoot = doc.Root!;
                ns = projectRoot.Name.Namespace;
            }
        }

        bool hasAssetsNone = projectRoot
            .Descendants(ns + "None")
            .Any(n => string.Equals((string?)n.Attribute("Update"), @"Assets\**", StringComparison.OrdinalIgnoreCase));

        if (!hasAssetsNone)
        {
            var assetsGroup = new XElement(ns + "ItemGroup",
                new XText("\n    "),
                new XElement(ns + "None",
                    new XAttribute("Update", @"Assets\**"),
                    new XAttribute("CopyToOutputDirectory", "PreserveNewest")),
                new XText("\n  "));

            var deployTarget = projectRoot.Elements(ns + "Target")
                .FirstOrDefault(t => string.Equals((string?)t.Attribute("Name"), "DeployToBepInEx", StringComparison.OrdinalIgnoreCase));

            if (deployTarget != null)
            {
                deployTarget.AddBeforeSelf(assetsGroup, new XText("\n\n  "));
            }
            else
            {
                projectRoot.Add(new XText("  "), assetsGroup, new XText("\n"));
            }
        }

        var target = projectRoot.Elements(ns + "Target")
            .FirstOrDefault(t => string.Equals((string?)t.Attribute("Name"), "DeployToBepInEx", StringComparison.OrdinalIgnoreCase));

        if (target != null)
        {
            bool hasModAssetsCopy = target.Elements(ns + "Copy")
                .Any(c => ((string?)c.Attribute("DestinationFolder"))?.Contains("Assets", StringComparison.OrdinalIgnoreCase) == true);

            if (!hasModAssetsCopy)
            {
                target.Add(
                    new XText("    "),
                    new XElement(ns + "MakeDir",
                        new XAttribute("Directories", "$(ModPluginsDeployDir)Assets"),
                        new XAttribute("Condition", @"Exists('$(MSBuildProjectDirectory)\Assets')")),
                    new XText("\n    "),
                    new XElement(ns + "ItemGroup",
                        new XAttribute("Condition", @"Exists('$(MSBuildProjectDirectory)\Assets')"),
                        new XText("\n      "),
                        new XElement(ns + "ModAssets", new XAttribute("Include", @"$(MSBuildProjectDirectory)\Assets\**\*.*")),
                        new XText("\n    ")),
                    new XText("\n    "),
                    new XElement(ns + "Copy",
                        new XAttribute("SourceFiles", "@(ModAssets)"),
                        new XAttribute("DestinationFolder", @"$(ModPluginsDeployDir)Assets\%(RecursiveDir)"),
                        new XAttribute("SkipUnchangedFiles", "true"),
                        new XAttribute("Condition", @"Exists('$(MSBuildProjectDirectory)\Assets')")),
                    new XText("\n  "));
            }
        }

        return doc.ToString(SaveOptions.DisableFormatting);
    }
}

internal static class UnityMonoTemplateRenderers
{
    public static string RenderBepInExConfig(bool enableConsole) => $"""
[Caching]
EnableAssemblyCache = true

[Logging.Console]
Enabled = {enableConsole.ToString().ToLowerInvariant()}
PreventClose = false
ShiftJisEncoding = false
StandardOutType = Auto
LogLevels = Fatal, Error, Warning, Message, Info

[Logging.Disk]
WriteUnityLog = true
AppendLog = false
Enabled = true
LogLevels = Fatal, Error, Warning, Message, Info
""";

    public static string UpdateBepInExConsoleSetting(string existingConfig, bool enableConsole)
    {
        if (string.IsNullOrWhiteSpace(existingConfig) ||
            !existingConfig.Contains("[Logging.Console]", StringComparison.OrdinalIgnoreCase))
        {
            return RenderBepInExConfig(enableConsole);
        }

        string normalizedValue = enableConsole ? "true" : "false";
        var lines = existingConfig.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var updated = new List<string>(lines.Length + 2);
        string currentSection = string.Empty;
        bool updatedConsoleEnabled = false;

        for (int i = 0; i < lines.Length; i++)
        {
            string rawLine = lines[i];
            string trimmed = rawLine.Trim();

            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                if (string.Equals(currentSection, "[Logging.Console]", StringComparison.OrdinalIgnoreCase) && !updatedConsoleEnabled)
                {
                    updated.Add($"Enabled = {normalizedValue}");
                    updatedConsoleEnabled = true;
                }

                currentSection = trimmed;
                updated.Add(rawLine);
                continue;
            }

            if (!trimmed.StartsWith('#') && !trimmed.StartsWith(';'))
            {
                int eqIdx = trimmed.IndexOf('=');
                if (eqIdx > 0)
                {
                    string key = trimmed[..eqIdx].Trim();
                    if (string.Equals(currentSection, "[Logging.Console]", StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(key, "Enabled", StringComparison.OrdinalIgnoreCase))
                    {
                        updated.Add($"Enabled = {normalizedValue}");
                        updatedConsoleEnabled = true;
                        continue;
                    }

                    if (string.Equals(currentSection, "[Logging.Disk]", StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(key, "Enabled", StringComparison.OrdinalIgnoreCase))
                    {
                        updated.Add("Enabled = true");
                        continue;
                    }
                }
            }

            updated.Add(rawLine);
        }

        if (string.Equals(currentSection, "[Logging.Console]", StringComparison.OrdinalIgnoreCase) && !updatedConsoleEnabled)
        {
            updated.Add($"Enabled = {normalizedValue}");
        }

        return string.Join(Environment.NewLine, updated);
    }

    public static string RenderCsproj(ModScaffoldSpec spec)
    {
        string gameRoot = Directory.Exists(spec.Target.TargetPath)
            ? spec.Target.TargetPath
            : (Path.GetDirectoryName(spec.Target.TargetPath) ?? spec.Target.TargetPath);

        string managedPath = spec.Target.Metadata.TryGetValue("managedPath", out var mp) && !string.IsNullOrWhiteSpace(mp)
            ? mp
            : Path.Combine(gameRoot, $"{spec.Target.Name}_Data", "Managed");

        var assemblyPaths = spec.Target.CodeModules
            .Where(m => m.Tier != CodeModuleTier.AuxiliaryOrThirdParty)
            .Select(m => m.FullPath)
            .ToList();

        if (Directory.Exists(managedPath))
        {
            foreach (var coreDll in new[] { "UnityEngine.dll", "UnityEngine.CoreModule.dll" })
            {
                string full = Path.Combine(managedPath, coreDll);
                if (File.Exists(full) && !assemblyPaths.Contains(full, StringComparer.OrdinalIgnoreCase))
                {
                    assemblyPaths.Add(full);
                }
            }

            if (spec.IncludeAssetPipeline)
            {
                string imgConv = Path.Combine(managedPath, "UnityEngine.ImageConversionModule.dll");
                if (File.Exists(imgConv) && !assemblyPaths.Contains(imgConv, StringComparer.OrdinalIgnoreCase))
                {
                    assemblyPaths.Add(imgConv);
                }
            }
        }

        var publicizedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (spec.PlatformOptions != null && spec.PlatformOptions.TryGetValue("publicize", out var pubCsv) && !string.IsNullOrWhiteSpace(pubCsv))
        {
            foreach (var p in pubCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                publicizedSet.Add(p);
            }
        }

        if (publicizedSet.Count == 0)
        {
            foreach (var path in assemblyPaths)
            {
                string name = Path.GetFileNameWithoutExtension(path);
                if (!name.StartsWith("UnityEngine", StringComparison.OrdinalIgnoreCase) &&
                    !name.Equals("mscorlib", StringComparison.OrdinalIgnoreCase) &&
                    !name.StartsWith("System", StringComparison.OrdinalIgnoreCase))
                {
                    publicizedSet.Add(name);
                }
            }

            if (publicizedSet.Count == 0)
            {
                publicizedSet.Add("Assembly-CSharp");
            }
        }

        var referencesSb = new StringBuilder();
        foreach (var path in assemblyPaths)
        {
            string asmName = Path.GetFileNameWithoutExtension(path);
            bool isPublicized = publicizedSet.Contains(asmName);
            if (isPublicized || asmName.Equals("Assembly-CSharp", StringComparison.OrdinalIgnoreCase) || asmName.StartsWith("UnityEngine", StringComparison.OrdinalIgnoreCase))
            {
                referencesSb.AppendLine(CultureInfo.InvariantCulture, $"    <Reference Include=\"{asmName}\">");
                referencesSb.AppendLine(CultureInfo.InvariantCulture, $"      <HintPath>{path}</HintPath>");
                if (isPublicized)
                {
                    referencesSb.AppendLine("      <Publicize>true</Publicize>");
                }

                referencesSb.AppendLine("      <Private>false</Private>");
                referencesSb.AppendLine("    </Reference>");
            }
        }

        foreach (var pubName in publicizedSet)
        {
            if (!assemblyPaths.Any(p => Path.GetFileNameWithoutExtension(p).Equals(pubName, StringComparison.OrdinalIgnoreCase)))
            {
                string fallbackPath = !string.IsNullOrWhiteSpace(managedPath)
                    ? Path.Combine(managedPath, $"{pubName}.dll")
                    : $"{pubName}.dll";

                referencesSb.AppendLine(CultureInfo.InvariantCulture, $"    <Reference Include=\"{pubName}\">");
                referencesSb.AppendLine(CultureInfo.InvariantCulture, $"      <HintPath>{fallbackPath}</HintPath>");
                referencesSb.AppendLine("      <Publicize>true</Publicize>");
                referencesSb.AppendLine("      <Private>false</Private>");
                referencesSb.AppendLine("    </Reference>");
            }
        }

        string version = string.IsNullOrWhiteSpace(spec.Version) ? "1.0.0" : spec.Version;
        string looseAssetsXml = spec.IncludeAssetPipeline
            ? """

  <ItemGroup>
    <None Update="Assets\**" CopyToOutputDirectory="PreserveNewest" />
  </ItemGroup>
"""
            : string.Empty;

        string deployAssetsTargetXml = spec.IncludeAssetPipeline
            ? """

    <MakeDir Directories="$(ModPluginsDeployDir)Assets" Condition="Exists('$(MSBuildProjectDirectory)\Assets')" />
    <ItemGroup Condition="Exists('$(MSBuildProjectDirectory)\Assets')">
      <ModAssets Include="$(MSBuildProjectDirectory)\Assets\**\*.*" />
    </ItemGroup>
    <Copy SourceFiles="@(ModAssets)"
          DestinationFolder="$(ModPluginsDeployDir)Assets\%(RecursiveDir)"
          SkipUnchangedFiles="true"
          Condition="Exists('$(MSBuildProjectDirectory)\Assets')" />
"""
            : string.Empty;

        return $"""
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>netstandard2.1</TargetFramework>
    <AssemblyName>{spec.ModName}</AssemblyName>
    <Product>{spec.ModName}</Product>
    <Version>{version}</Version>
    <Nullable>enable</Nullable>
    <LangVersion>latest</LangVersion>
    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
    <TreatWarningsAsErrors>false</TreatWarningsAsErrors>
    <EnforceCodeStyleInBuild>false</EnforceCodeStyleInBuild>
    <NoWarn>$(NoWarn);CA1707;NU1900;NU1901;NU1902;NU1903;NU1904</NoWarn>
    <RestoreAdditionalProjectSources>
      https://nuget.bepinex.dev/v3/index.json
    </RestoreAdditionalProjectSources>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="BepInEx.Core" Version="5.4.21" />
    <PackageReference Include="BepInEx.AssemblyPublicizer.MSBuild" Version="0.4.3" PrivateAssets="all" />
  </ItemGroup>

  <ItemGroup>
{referencesSb.ToString().TrimEnd()}
  </ItemGroup>{looseAssetsXml}

  <PropertyGroup>
    <GameRootPath>{gameRoot}</GameRootPath>
    <ModPluginsDeployDir>$(GameRootPath)\BepInEx\plugins\{spec.ModName}\</ModPluginsDeployDir>
  </PropertyGroup>

  <Target Name="DeployToBepInEx" AfterTargets="Build" Condition="Exists('$(GameRootPath)')">
    <MakeDir Directories="$(ModPluginsDeployDir)" />
    <Copy SourceFiles="$(TargetPath)" DestinationFolder="$(ModPluginsDeployDir)" SkipUnchangedFiles="true" />{deployAssetsTargetXml}
  </Target>
</Project>
""";
    }

    public static string RenderPlugin(ModScaffoldSpec spec)
    {
        string version = string.IsNullOrWhiteSpace(spec.Version) ? "1.0.0" : spec.Version;
        return $$"""
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;

namespace {{spec.ModName}};

[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
public class Plugin : BaseUnityPlugin
{
    public const string PluginGuid = "{{spec.ModId.Value}}";
    public const string PluginName = "{{spec.ModName}}";
    public const string PluginVersion = "{{version}}";

    internal static ManualLogSource Log { get; private set; } = null!;
    private Harmony? _harmony;

    private void Awake()
    {
        Log = Logger;
        Log.LogInfo($"Plugin {PluginName} (v{PluginVersion}) loaded successfully.");

        _harmony = new Harmony(PluginGuid);
        _harmony.PatchAll();
    }

    private void OnDestroy()
    {
        _harmony?.UnpatchSelf();
    }
}
""";
    }

    public static string RenderExamplePatch(ModScaffoldSpec spec) => $$"""
using HarmonyLib;

namespace {{spec.ModName}}.Patches;

// Replace TargetType and TargetMethod with actual game symbols discovered via 'query' and 'type'.
// [HarmonyPatch(typeof(TargetType), nameof(TargetType.TargetMethod))]
internal static class ExamplePatch
{
    private static void Postfix()
    {
        Plugin.Log.LogInfo("ExamplePatch executed.");
    }
}
""";

    public static string RenderAssetLoader(ModScaffoldSpec spec) =>
        RenderAssetLoader(spec.ModName, spec.ModName);

    public static string RenderAssetLoader(string modNamespace, string modName) => $$"""
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace {{modNamespace}};

public sealed class AssetManifestEntry
{
    public string Id { get; set; } = string.Empty;
    public string Kind { get; set; } = "Sprite2D";
    public string RelativePath { get; set; } = string.Empty;
    public Dictionary<string, string> DerivedPaths { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public float PixelsPerUnit { get; set; } = 100f;
    public float PivotX { get; set; } = 0.5f;
    public float PivotY { get; set; } = 0.5f;
    public float BorderLeft { get; set; }
    public float BorderBottom { get; set; }
    public float BorderRight { get; set; }
    public float BorderTop { get; set; }
    public string FilterMode { get; set; } = "Bilinear";
    public string WrapMode { get; set; } = "Clamp";
    public bool SRgb { get; set; } = true;
    public bool MipChain { get; set; }
    public string InjectionMode { get; set; } = "AddNew";
    public string? ReplaceTargetAssetName { get; set; }
    public string? ShaderHint { get; set; }
    public string? BaseColorHex { get; set; }
    public float? Metallic { get; set; }
    public float? Smoothness { get; set; }
    public float? ScaleMeters { get; set; }
}

public static class AssetLoader
{
    private static string? s_modDirectory;
    private static Dictionary<string, AssetManifestEntry>? s_manifestById;
    private static readonly Dictionary<string, Texture2D> s_textureCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Sprite> s_spriteCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Mesh> s_meshCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Material> s_materialCache = new(StringComparer.OrdinalIgnoreCase);

    public static string ModDirectory => s_modDirectory ??=
        Path.GetDirectoryName(typeof(AssetLoader).Assembly.Location)
        ?? Path.Combine(BepInEx.Paths.PluginPath, "{{modName}}");

    public static string AssetsDirectory => Path.Combine(ModDirectory, "Assets");
    public static string ManifestPath => Path.Combine(AssetsDirectory, "candied_assets.manifest.json");

    public static void ReloadManifest()
    {
        s_manifestById = LoadManifestEntries();
    }

    public static void ClearCache()
    {
        s_spriteCache.Clear();
        s_textureCache.Clear();
        s_meshCache.Clear();
        s_materialCache.Clear();
        s_manifestById = null;
    }

    public static bool TryGetEntry(string assetId, out AssetManifestEntry entry)
    {
        s_manifestById ??= LoadManifestEntries();
        return s_manifestById.TryGetValue(assetId, out entry!);
    }

    public static IReadOnlyList<AssetManifestEntry> GetReplacementEntries()
    {
        s_manifestById ??= LoadManifestEntries();
        var list = new List<AssetManifestEntry>();
        foreach (var entry in s_manifestById.Values)
        {
            if (string.Equals(entry.InjectionMode, "ReplaceExisting", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrEmpty(entry.ReplaceTargetAssetName))
            {
                list.Add(entry);
            }
        }

        return list;
    }

    public static Texture2D? LoadTexture(string assetIdOrRelativePath)
    {
        if (string.IsNullOrEmpty(assetIdOrRelativePath)) return null;
        if (s_textureCache.TryGetValue(assetIdOrRelativePath, out var cached) && cached != null)
        {
            return cached;
        }

        AssetManifestEntry? entry = null;
        string relPath = assetIdOrRelativePath;
        if (TryGetEntry(assetIdOrRelativePath, out var found))
        {
            entry = found;
            relPath = found.RelativePath;
        }

        var tex = LoadTextureFromDisk(
            relPath,
            entry?.FilterMode ?? "Bilinear",
            entry?.WrapMode ?? "Clamp",
            entry?.SRgb ?? true,
            entry?.MipChain ?? false);

        if (tex != null)
        {
            s_textureCache[assetIdOrRelativePath] = tex;
        }

        return tex;
    }

    public static Texture2D? LoadDerivedTexture(string assetId, string derivedKey)
    {
        if (!TryGetEntry(assetId, out var entry)) return null;
        if (!entry.DerivedPaths.TryGetValue(derivedKey, out var relPath) || string.IsNullOrEmpty(relPath)) return null;

        string cacheKey = $"{assetId}::{derivedKey}";
        if (s_textureCache.TryGetValue(cacheKey, out var cached) && cached != null)
        {
            return cached;
        }

        bool sRgb = !string.Equals(derivedKey, "normal_map", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(derivedKey, "alpha_mask", StringComparison.OrdinalIgnoreCase);

        var tex = LoadTextureFromDisk(relPath, entry.FilterMode, entry.WrapMode, sRgb, entry.MipChain);
        if (tex != null)
        {
            s_textureCache[cacheKey] = tex;
        }

        return tex;
    }

    public static Sprite? LoadSprite(string assetIdOrRelativePath)
    {
        if (string.IsNullOrEmpty(assetIdOrRelativePath)) return null;
        if (s_spriteCache.TryGetValue(assetIdOrRelativePath, out var cached) && cached != null)
        {
            return cached;
        }

        if (TryGetEntry(assetIdOrRelativePath, out var entry))
        {
            var tex = LoadTexture(assetIdOrRelativePath);
            if (tex == null) return null;

            var rect = new Rect(0f, 0f, tex.width, tex.height);
            var pivot = new Vector2(entry.PivotX, entry.PivotY);
            float ppu = entry.PixelsPerUnit > 0f ? entry.PixelsPerUnit : 100f;

            Sprite sprite = (entry.BorderLeft > 0f || entry.BorderBottom > 0f || entry.BorderRight > 0f || entry.BorderTop > 0f)
                ? Sprite.Create(tex, rect, pivot, ppu, 0, SpriteMeshType.FullRect, new Vector4(entry.BorderLeft, entry.BorderBottom, entry.BorderRight, entry.BorderTop))
                : Sprite.Create(tex, rect, pivot, ppu);

            sprite.name = entry.Id;
            s_spriteCache[assetIdOrRelativePath] = sprite;
            return sprite;
        }

        return LoadSprite(assetIdOrRelativePath, 100f);
    }

    public static Sprite? LoadSprite(string relativePath, float pixelsPerUnit)
    {
        var texture = LoadTextureFromDisk(relativePath, "Bilinear", "Clamp", true, false);
        if (texture == null) return null;

        return Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(0.5f, 0.5f), pixelsPerUnit);
    }

    public static Mesh? LoadMesh(string assetIdOrRelativePath)
    {
        if (string.IsNullOrEmpty(assetIdOrRelativePath)) return null;
        if (s_meshCache.TryGetValue(assetIdOrRelativePath, out var cached) && cached != null)
        {
            return cached;
        }

        string relPath = assetIdOrRelativePath;
        string meshName = Path.GetFileNameWithoutExtension(assetIdOrRelativePath);
        if (TryGetEntry(assetIdOrRelativePath, out var entry))
        {
            relPath = entry.RelativePath;
            meshName = entry.Id;
        }

        string? fullPath = ResolveAssetFilePath(relPath);
        if (fullPath == null || !fullPath.EndsWith(".obj", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string objText = File.ReadAllText(fullPath, Encoding.UTF8);
        var mesh = MiniObjMeshReader.ParseToUnityMesh(objText, meshName);
        if (mesh != null)
        {
            s_meshCache[assetIdOrRelativePath] = mesh;
        }

        return mesh;
    }

    public static Material? LoadMaterial(string assetIdOrRelativePath, Material? templateMaterial = null)
    {
        if (string.IsNullOrEmpty(assetIdOrRelativePath)) return null;
        if (templateMaterial == null && s_materialCache.TryGetValue(assetIdOrRelativePath, out var cached) && cached != null)
        {
            return cached;
        }

        TryGetEntry(assetIdOrRelativePath, out var entry);

        Texture2D? albedo = null;
        if (entry != null)
        {
            if (entry.DerivedPaths.ContainsKey("albedo"))
            {
                albedo = LoadDerivedTexture(entry.Id, "albedo");
                if (albedo == null)
                {
                    Debug.LogWarning($"[Candied AssetLoader] Could not load albedo texture '{entry.DerivedPaths["albedo"]}' for asset '{entry.Id}'.");
                }
            }
            else if (string.Equals(entry.Kind, "Material3D", StringComparison.OrdinalIgnoreCase))
            {
                albedo = LoadTexture(entry.Id);
            }
        }
        else
        {
            albedo = LoadTexture(assetIdOrRelativePath);
        }

        bool useTemplate = templateMaterial != null;
        if (useTemplate && albedo != null && !templateMaterial!.HasProperty("_MainTex") && !templateMaterial.HasProperty("_BaseMap"))
        {
            Debug.LogWarning($"[Candied AssetLoader] Template material '{templateMaterial.name}' has no _MainTex/_BaseMap property for albedo texture; falling back to clean shader for '{assetIdOrRelativePath}'.");
            useTemplate = false;
        }

        Material? mat;
        if (useTemplate)
        {
            mat = new Material(templateMaterial!);
            SanitizeClonedTemplateMaterial(mat);
        }
        else
        {
            Shader? shader = null;
            if (entry != null && !string.IsNullOrEmpty(entry.ShaderHint))
            {
                shader = Shader.Find(entry.ShaderHint);
            }

            shader ??= Shader.Find("Universal Render Pipeline/Lit")
                ?? Shader.Find("HDRP/Lit")
                ?? Shader.Find("Standard")
                ?? Shader.Find("Sprites/Default");

            if (shader == null)
            {
                Debug.LogWarning($"[Candied AssetLoader] Could not resolve shader for asset '{assetIdOrRelativePath}'.");
                return null;
            }

            mat = new Material(shader);
        }

        mat.name = entry?.Id ?? assetIdOrRelativePath;

        if (albedo != null)
        {
            bool boundAny = false;
            if (mat.HasProperty("_BaseMap")) { mat.SetTexture("_BaseMap", albedo); boundAny = true; }
            if (mat.HasProperty("_MainTex")) { mat.SetTexture("_MainTex", albedo); boundAny = true; }
            mat.mainTexture = albedo;
            if (!boundAny)
            {
                Debug.LogWarning($"[Candied AssetLoader] Material shader '{mat.shader?.name}' lacks _BaseMap/_MainTex for '{assetIdOrRelativePath}'.");
            }
        }

        if (entry != null)
        {
            if (!string.IsNullOrEmpty(entry.BaseColorHex) && ColorUtility.TryParseHtmlString(entry.BaseColorHex, out var tint))
            {
                if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", tint);
                if (mat.HasProperty("_Color")) mat.SetColor("_Color", tint);
            }
            else if (albedo != null)
            {
                if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", Color.white);
                if (mat.HasProperty("_Color")) mat.SetColor("_Color", Color.white);
            }

            if (entry.Metallic.HasValue && mat.HasProperty("_Metallic"))
            {
                mat.SetFloat("_Metallic", entry.Metallic.Value);
            }

            if (entry.Smoothness.HasValue)
            {
                if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", entry.Smoothness.Value);
                if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", entry.Smoothness.Value);
            }

            Texture2D? normalMap = LoadDerivedTexture(entry.Id, "normal_map");
            if (normalMap != null && mat.HasProperty("_BumpMap"))
            {
                mat.SetTexture("_BumpMap", normalMap);
                mat.EnableKeyword("_NORMALMAP");
            }

            Texture2D? roughMap = LoadDerivedTexture(entry.Id, "roughness_map");
            if (roughMap != null && mat.HasProperty("_MetallicGlossMap"))
            {
                mat.SetTexture("_MetallicGlossMap", roughMap);
                mat.EnableKeyword("_METALLICGLOSSMAP");
            }
        }

        if (!useTemplate)
        {
            s_materialCache[assetIdOrRelativePath] = mat;
        }

        return mat;
    }

    private static void SanitizeClonedTemplateMaterial(Material mat)
    {
        if (mat.HasProperty("_BumpMap")) mat.SetTexture("_BumpMap", null);
        if (mat.HasProperty("_MetallicGlossMap")) mat.SetTexture("_MetallicGlossMap", null);
        if (mat.HasProperty("_OcclusionMap")) mat.SetTexture("_OcclusionMap", null);
        if (mat.HasProperty("_ParallaxMap")) mat.SetTexture("_ParallaxMap", null);
        if (mat.HasProperty("_EmissionMap")) mat.SetTexture("_EmissionMap", null);
        if (mat.HasProperty("_DetailAlbedoMap")) mat.SetTexture("_DetailAlbedoMap", null);
        if (mat.HasProperty("_DetailNormalMap")) mat.SetTexture("_DetailNormalMap", null);
        mat.DisableKeyword("_NORMALMAP");
        mat.DisableKeyword("_METALLICGLOSSMAP");
        mat.DisableKeyword("_EMISSION");
        mat.DisableKeyword("_DETAIL_MULX2");
        mat.DisableKeyword("_SPECGLOSSMAP");

        if (mat.HasProperty("_Color")) mat.SetColor("_Color", Color.white);
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", Color.white);
        if (mat.HasProperty("_EmissionColor")) mat.SetColor("_EmissionColor", Color.black);
        if (mat.HasProperty("_SpecColor")) mat.SetColor("_SpecColor", new Color(0.2f, 0.2f, 0.2f, 1f));
        if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0f);
        if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", 0.5f);
        if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.5f);
    }

    public static GameObject? CreateMeshObject(string assetId, string? objectName = null, Material? templateMaterial = null)
    {
        var mesh = LoadMesh(assetId);
        if (mesh == null) return null;

        var go = new GameObject(string.IsNullOrEmpty(objectName) ? assetId : objectName);
        var filter = go.AddComponent<MeshFilter>();
        filter.sharedMesh = mesh;

        var renderer = go.AddComponent<MeshRenderer>();
        var mat = LoadMaterial(assetId, templateMaterial);
        if (mat != null)
        {
            renderer.sharedMaterial = mat;
        }

        return go;
    }

    private static string? ResolveAssetFilePath(string relativePath)
    {
        string normalized = relativePath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        string candidate = Path.Combine(AssetsDirectory, normalized);
        if (File.Exists(candidate)) return candidate;
        candidate = Path.Combine(ModDirectory, normalized);
        return File.Exists(candidate) ? candidate : null;
    }

    private static Texture2D? LoadTextureFromDisk(
        string relativePath,
        string filterMode,
        string wrapMode,
        bool sRgb,
        bool mipChain)
    {
        string? candidate = ResolveAssetFilePath(relativePath);
        if (candidate == null) return null;

        byte[] bytes = File.ReadAllBytes(candidate);
        var texture = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain, !sRgb);
        if (!ImageConversion.LoadImage(texture, bytes)) return null;

        texture.filterMode = ParseFilterMode(filterMode);
        texture.wrapMode = ParseWrapMode(wrapMode);
        texture.Apply(mipChain, false);
        return texture;
    }

    private static FilterMode ParseFilterMode(string mode)
    {
        if (string.Equals(mode, "Point", StringComparison.OrdinalIgnoreCase)) return FilterMode.Point;
        if (string.Equals(mode, "Trilinear", StringComparison.OrdinalIgnoreCase)) return FilterMode.Trilinear;
        return FilterMode.Bilinear;
    }

    private static TextureWrapMode ParseWrapMode(string mode)
    {
        if (string.Equals(mode, "Repeat", StringComparison.OrdinalIgnoreCase)) return TextureWrapMode.Repeat;
        if (string.Equals(mode, "Mirror", StringComparison.OrdinalIgnoreCase)) return TextureWrapMode.Mirror;
        return TextureWrapMode.Clamp;
    }

    private static Dictionary<string, AssetManifestEntry> LoadManifestEntries()
    {
        var map = new Dictionary<string, AssetManifestEntry>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(ManifestPath)) return map;

        try
        {
            string json = File.ReadAllText(ManifestPath, Encoding.UTF8);
            var parser = new MiniJsonReader(json);
            if (parser.ReadValue() is not Dictionary<string, object?> root) return map;
            if (!TryGetValueIgnoreCase(root, "entries", out var entriesObj) || entriesObj is not List<object?> list) return map;

            foreach (var item in list)
            {
                if (item is not Dictionary<string, object?> obj) continue;
                var entry = new AssetManifestEntry
                {
                    Id = GetString(obj, "id") ?? string.Empty,
                    Kind = GetString(obj, "kind") ?? "Sprite2D",
                    RelativePath = GetString(obj, "relativePath") ?? string.Empty,
                    PixelsPerUnit = GetFloat(obj, "pixelsPerUnit", 100f),
                    PivotX = GetFloat(obj, "pivotX", 0.5f),
                    PivotY = GetFloat(obj, "pivotY", 0.5f),
                    BorderLeft = GetFloat(obj, "borderLeft", 0f),
                    BorderBottom = GetFloat(obj, "borderBottom", 0f),
                    BorderRight = GetFloat(obj, "borderRight", 0f),
                    BorderTop = GetFloat(obj, "borderTop", 0f),
                    FilterMode = GetString(obj, "filterMode") ?? "Bilinear",
                    WrapMode = GetString(obj, "wrapMode") ?? "Clamp",
                    SRgb = GetBool(obj, "sRgb", true),
                    MipChain = GetBool(obj, "mipChain", false),
                    InjectionMode = GetString(obj, "injectionMode") ?? "AddNew",
                    ReplaceTargetAssetName = GetString(obj, "replaceTargetAssetName"),
                    ShaderHint = GetString(obj, "shaderHint"),
                    BaseColorHex = GetString(obj, "baseColorHex"),
                    Metallic = TryGetFloatNullable(obj, "metallic"),
                    Smoothness = TryGetFloatNullable(obj, "smoothness"),
                    ScaleMeters = TryGetFloatNullable(obj, "scaleMeters")
                };

                if (TryGetValueIgnoreCase(obj, "derivedPaths", out var dpObj) && dpObj is Dictionary<string, object?> dpDict)
                {
                    foreach (var kv in dpDict)
                    {
                        if (kv.Value is string s && !string.IsNullOrEmpty(s))
                        {
                            entry.DerivedPaths[kv.Key] = s;
                        }
                    }
                }

                if (!string.IsNullOrEmpty(entry.Id))
                {
                    map[entry.Id] = entry;
                }
            }
        }
        catch
        {
        }

        return map;
    }

    private static bool TryGetValueIgnoreCase(Dictionary<string, object?> dict, string key, out object? value)
    {
        if (dict.TryGetValue(key, out value)) return true;
        foreach (var kv in dict)
        {
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                value = kv.Value;
                return true;
            }
        }

        value = null;
        return false;
    }

    private static string? GetString(Dictionary<string, object?> dict, string key) =>
        TryGetValueIgnoreCase(dict, key, out var v) ? v as string : null;

    private static float GetFloat(Dictionary<string, object?> dict, string key, float fallback)
    {
        if (!TryGetValueIgnoreCase(dict, key, out var v) || v == null) return fallback;
        if (v is double d) return (float)d;
        return float.TryParse(v.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed) ? parsed : fallback;
    }

    private static float? TryGetFloatNullable(Dictionary<string, object?> dict, string key)
    {
        if (!TryGetValueIgnoreCase(dict, key, out var v) || v == null) return null;
        if (v is double d) return (float)d;
        return float.TryParse(v.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed) ? parsed : null;
    }

    private static bool GetBool(Dictionary<string, object?> dict, string key, bool fallback)
    {
        if (!TryGetValueIgnoreCase(dict, key, out var v) || v == null) return fallback;
        return v is bool b ? b : fallback;
    }

    private static class MiniObjMeshReader
    {
        private static readonly char[] Ws = [' ', '\t'];
        private static readonly string[] Lines = ["\r\n", "\r", "\n"];

        public static Mesh? ParseToUnityMesh(string objText, string name)
        {
            var srcPos = new List<Vector3>();
            var srcUv = new List<Vector2>();
            var srcNorm = new List<Vector3>();
            var outVerts = new List<Vector3>();
            var outUvs = new List<Vector2>();
            var outNorms = new List<Vector3>();
            var vertDedup = new Dictionary<long, int>();
            var subMeshTris = new List<List<int>> { new List<int>() };
            int currentSub = 0;
            bool anyNormals = true;
            bool anyUvs = true;

            foreach (var rawLine in objText.Split(Lines, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = rawLine.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                var parts = line.Split(Ws, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) continue;

                switch (parts[0])
                {
                    case "v" when parts.Length >= 4:
                        if (TryF(parts[1], out float vx) && TryF(parts[2], out float vy) && TryF(parts[3], out float vz))
                        {
                            srcPos.Add(new Vector3(vx, vy, vz));
                        }
                        break;

                    case "vt" when parts.Length >= 3:
                        if (TryF(parts[1], out float u) && TryF(parts[2], out float v))
                        {
                            srcUv.Add(new Vector2(u, v));
                        }
                        break;

                    case "vn" when parts.Length >= 4:
                        if (TryF(parts[1], out float nx) && TryF(parts[2], out float ny) && TryF(parts[3], out float nz))
                        {
                            srcNorm.Add(new Vector3(nx, ny, nz));
                        }
                        break;

                    case "g" when parts.Length >= 2:
                        if (subMeshTris[currentSub].Count > 0)
                        {
                            subMeshTris.Add(new List<int>());
                            currentSub = subMeshTris.Count - 1;
                        }
                        break;

                    case "f" when parts.Length >= 4:
                        var poly = new List<int>(parts.Length - 1);
                        for (int i = 1; i < parts.Length; i++)
                        {
                            int idx = ResolveVertex(parts[i], srcPos, srcUv, srcNorm, outVerts, outUvs, outNorms, vertDedup, ref anyNormals, ref anyUvs);
                            if (idx >= 0) poly.Add(idx);
                        }

                        for (int i = 1; i + 1 < poly.Count; i++)
                        {
                            subMeshTris[currentSub].Add(poly[0]);
                            subMeshTris[currentSub].Add(poly[i]);
                            subMeshTris[currentSub].Add(poly[i + 1]);
                        }
                        break;
                }
            }

            if (outVerts.Count == 0) return null;

            var mesh = new Mesh { name = name };
            if (outVerts.Count > 65535)
            {
                mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            }

            mesh.SetVertices(outVerts);
            if (anyUvs && outUvs.Count == outVerts.Count)
            {
                mesh.SetUVs(0, outUvs);
            }

            if (anyNormals && outNorms.Count == outVerts.Count)
            {
                mesh.SetNormals(outNorms);
            }

            int nonEmptySubs = 0;
            for (int i = 0; i < subMeshTris.Count; i++)
            {
                if (subMeshTris[i].Count > 0) nonEmptySubs++;
            }

            mesh.subMeshCount = Math.Max(1, nonEmptySubs);
            int subIdx = 0;
            for (int i = 0; i < subMeshTris.Count; i++)
            {
                if (subMeshTris[i].Count > 0)
                {
                    mesh.SetTriangles(subMeshTris[i], subIdx++);
                }
            }

            if (!anyNormals)
            {
                mesh.RecalculateNormals();
            }

            mesh.RecalculateBounds();
            if (anyUvs)
            {
                mesh.RecalculateTangents();
            }

            return mesh;
        }

        private static int ResolveVertex(
            string token,
            List<Vector3> srcPos,
            List<Vector2> srcUv,
            List<Vector3> srcNorm,
            List<Vector3> outVerts,
            List<Vector2> outUvs,
            List<Vector3> outNorms,
            Dictionary<long, int> vertDedup,
            ref bool anyNormals,
            ref bool anyUvs)
        {
            var segs = token.Split('/');
            if (!TryIdx(segs[0], srcPos.Count, out int pIdx)) return -1;

            int uIdx = -1;
            if (segs.Length >= 2 && !string.IsNullOrEmpty(segs[1]))
            {
                TryIdx(segs[1], srcUv.Count, out uIdx);
            }

            int nIdx = -1;
            if (segs.Length >= 3 && !string.IsNullOrEmpty(segs[2]))
            {
                TryIdx(segs[2], srcNorm.Count, out nIdx);
            }

            if (uIdx < 0) anyUvs = false;
            if (nIdx < 0) anyNormals = false;

            long key = ((long)(pIdx + 1) << 42) | ((long)(uIdx + 1) << 21) | (long)(nIdx + 1);
            if (vertDedup.TryGetValue(key, out int existing))
            {
                return existing;
            }

            int newIdx = outVerts.Count;
            outVerts.Add(srcPos[pIdx]);
            outUvs.Add(uIdx >= 0 ? srcUv[uIdx] : Vector2.zero);
            outNorms.Add(nIdx >= 0 ? srcNorm[nIdx] : Vector3.up);
            vertDedup[key] = newIdx;
            return newIdx;
        }

        private static bool TryIdx(string tok, int count, out int zeroBased)
        {
            zeroBased = -1;
            if (!int.TryParse(tok, NumberStyles.Integer, CultureInfo.InvariantCulture, out int raw) || raw == 0) return false;
            int idx = raw > 0 ? raw - 1 : count + raw;
            if (idx < 0 || idx >= count) return false;
            zeroBased = idx;
            return true;
        }

        private static bool TryF(string tok, out float val) =>
            float.TryParse(tok, NumberStyles.Float, CultureInfo.InvariantCulture, out val);
    }

    private sealed class MiniJsonReader
    {
        private readonly string _src;
        private int _pos;

        public MiniJsonReader(string src) => _src = src ?? string.Empty;

        public object? ReadValue()
        {
            SkipWs();
            if (_pos >= _src.Length) return null;
            char ch = _src[_pos];
            if (ch == '{') return ReadObject();
            if (ch == '[') return ReadArray();
            if (ch == '"') return ReadString();
            if (ch == 't' && MatchLiteral("true")) return true;
            if (ch == 'f' && MatchLiteral("false")) return false;
            if (ch == 'n' && MatchLiteral("null")) return null;
            return ReadNumber();
        }

        private Dictionary<string, object?> ReadObject()
        {
            var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            _pos++; // '{'
            while (true)
            {
                SkipWs();
                if (_pos >= _src.Length) break;
                if (_src[_pos] == '}') { _pos++; break; }
                string key = ReadString();
                SkipWs();
                if (_pos < _src.Length && _src[_pos] == ':') _pos++;
                dict[key] = ReadValue();
                SkipWs();
                if (_pos < _src.Length && _src[_pos] == ',') _pos++;
            }
            return dict;
        }

        private List<object?> ReadArray()
        {
            var list = new List<object?>();
            _pos++; // '['
            while (true)
            {
                SkipWs();
                if (_pos >= _src.Length) break;
                if (_src[_pos] == ']') { _pos++; break; }
                list.Add(ReadValue());
                SkipWs();
                if (_pos < _src.Length && _src[_pos] == ',') _pos++;
            }
            return list;
        }

        private string ReadString()
        {
            if (_pos >= _src.Length || _src[_pos] != '"') return string.Empty;
            _pos++;
            var sb = new StringBuilder();
            while (_pos < _src.Length)
            {
                char c = _src[_pos++];
                if (c == '"') break;
                if (c == '\\' && _pos < _src.Length)
                {
                    char esc = _src[_pos++];
                    switch (esc)
                    {
                        case '"': case '\\': case '/': sb.Append(esc); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (_pos + 4 <= _src.Length &&
                                int.TryParse(_src.AsSpan(_pos, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
                            {
                                sb.Append((char)code);
                                _pos += 4;
                            }
                            break;
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        private double ReadNumber()
        {
            int start = _pos;
            while (_pos < _src.Length && (char.IsDigit(_src[_pos]) || _src[_pos] is '-' or '+' or '.' or 'e' or 'E'))
            {
                _pos++;
            }
            string slice = _src.Substring(start, _pos - start);
            return double.TryParse(slice, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : 0d;
        }

        private bool MatchLiteral(string lit)
        {
            if (_pos + lit.Length <= _src.Length && string.Compare(_src, _pos, lit, 0, lit.Length, StringComparison.Ordinal) == 0)
            {
                _pos += lit.Length;
                return true;
            }
            return false;
        }

        private void SkipWs()
        {
            while (_pos < _src.Length && char.IsWhiteSpace(_src[_pos])) _pos++;
        }
    }
}
""";

    public static string RenderCompilerPolyfills() => """
#if !NET5_0_OR_GREATER
namespace System.Runtime.CompilerServices;

internal static class IsExternalInit
{
}
#endif
""";
}

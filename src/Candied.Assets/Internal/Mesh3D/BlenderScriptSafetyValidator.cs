using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Candied.Assets.Internal.Mesh3D;

internal static partial class BlenderScriptSafetyValidator
{
    private const int MaxScriptLengthChars = 65536;

    [GeneratedRegex(@"\bimport\s+[\w.,\s]*(subprocess|shutil|socket|urllib|requests|http|ctypes|winreg|pathlib|ftplib|smtplib|ssl|multiprocessing|threading|pickle|marshal)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ForbiddenImportRegex();

    [GeneratedRegex(@"\bfrom\s+(subprocess|shutil|socket|urllib|requests|http|ctypes|winreg|pathlib|ftplib|smtplib|ssl|multiprocessing|threading|pickle|marshal)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ForbiddenFromImportRegex();

    [GeneratedRegex(@"\b(eval|exec|__import__|compile|open|breakpoint)\s*\(", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ForbiddenBuiltinRegex();

    [GeneratedRegex(@"\bos\.(system|popen|remove|unlink|rmdir|removedirs|rename|replace|chmod|chown|startfile|fork|kill|exec\w*|spawn\w*)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ForbiddenOsCallRegex();

    [GeneratedRegex(@"\b(sys\.modules|__builtins__|__subclasses__|__globals__)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ForbiddenReflectionRegex();

    public static (bool IsSafe, string? Reason) Validate(string? pythonScript)
    {
        if (string.IsNullOrWhiteSpace(pythonScript))
        {
            return (true, null);
        }

        if (pythonScript.Length > MaxScriptLengthChars)
        {
            return (false, $"Blender authoring script exceeds maximum allowed length ({MaxScriptLengthChars} chars).");
        }

        string codeOnly = StripComments(pythonScript);

        var checks = new (Regex Pattern, string Label)[]
        {
            (ForbiddenImportRegex(), "forbidden module import"),
            (ForbiddenFromImportRegex(), "forbidden module from-import"),
            (ForbiddenBuiltinRegex(), "forbidden builtin function call (eval/exec/open/__import__)"),
            (ForbiddenOsCallRegex(), "forbidden OS process/filesystem call"),
            (ForbiddenReflectionRegex(), "forbidden Python runtime introspection")
        };

        foreach (var (pattern, label) in checks)
        {
            var match = pattern.Match(codeOnly);
            if (match.Success)
            {
                return (false, $"Blender script blocked by static safety validator ({label}: '{match.Value.Trim()}'). Scripts may use bpy, bmesh, mathutils, and math only.");
            }
        }

        return (true, null);
    }

    private static string StripComments(string source)
    {
        var sb = new StringBuilder(source.Length);
        var lines = source.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        foreach (var line in lines)
        {
            int hashIdx = line.IndexOf('#');
            sb.AppendLine(hashIdx >= 0 ? line[..hashIdx] : line);
        }

        return sb.ToString();
    }
}

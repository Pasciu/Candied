using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Candied.Core.Models;

namespace Candied.Assets.Internal.Mesh3D;

internal sealed record BlenderRunResult(bool Succeeded, string? BlenderPath, string Message);

internal interface IBlenderCliRunner
{
    string? DetectBlenderExecutable(string? toolCacheDirectory);

    Task<string?> EnsureBlenderExecutableAsync(
        string? toolCacheDirectory,
        bool allowDownload,
        CancellationToken ct = default);

    Task<BlenderRunResult> RunPythonScriptAsync(
        string scriptContent,
        string workingDirectory,
        string? toolCacheDirectory,
        bool allowDownload = false,
        int timeoutSeconds = 90,
        CancellationToken ct = default);

    Task<BlenderRunResult> NormalizeAndConvertToObjAsync(
        string inputPath,
        string outputObjPath,
        MeshTechnicalSpec spec,
        string? toolCacheDirectory,
        CancellationToken ct = default);
}

internal static class BlenderScriptRenderer
{
    public static string RenderNormalizeAndExportScript(
        string inputPath,
        string outputObjPath,
        MeshTechnicalSpec spec)
    {
        string inEscaped = EscapePythonPath(inputPath);
        string outEscaped = EscapePythonPath(outputObjPath);
        string pivotPolicy = spec.PivotPolicy.ToString();
        string scaleStr = spec.TargetScaleMeters.ToString("0.######", CultureInfo.InvariantCulture);
        string maxTrisStr = spec.MaxTriangles.ToString(CultureInfo.InvariantCulture);

        return $$"""
import math
import os
import bpy
from mathutils import Vector

bpy.ops.wm.read_factory_settings(use_empty=True)

input_path = r"{{inEscaped}}"
output_path = r"{{outEscaped}}"
ext = os.path.splitext(input_path)[1].lower()

if ext in (".glb", ".gltf"):
    bpy.ops.import_scene.gltf(filepath=input_path)
elif ext == ".fbx":
    bpy.ops.import_scene.fbx(filepath=input_path)
elif ext == ".obj":
    if hasattr(bpy.ops.wm, "obj_import"):
        bpy.ops.wm.obj_import(filepath=input_path)
    else:
        bpy.ops.import_scene.obj(filepath=input_path)
else:
    raise RuntimeError(f"Unsupported 3D format for Blender CLI: {ext}")

meshes = [o for o in bpy.context.scene.objects if o.type == "MESH"]
if not meshes:
    raise RuntimeError("Imported 3D file contains no mesh objects.")

bpy.ops.object.select_all(action="DESELECT")
for o in meshes:
    o.select_set(True)
bpy.context.view_layer.objects.active = meshes[0]
if len(meshes) > 1:
    bpy.ops.object.join()

obj = bpy.context.view_layer.objects.active
bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)

tri = obj.modifiers.new(name="CandiedTriangulate", type="TRIANGULATE")
bpy.ops.object.modifier_apply(modifier=tri.name)

max_tris = {{maxTrisStr}}
current_tris = len(obj.data.polygons)
if max_tris > 0 and current_tris > max_tris and current_tris > 0:
    dec = obj.modifiers.new(name="CandiedDecimate", type="DECIMATE")
    dec.ratio = max(0.05, float(max_tris) / float(current_tris))
    bpy.ops.object.modifier_apply(modifier=dec.name)

coords = [obj.matrix_world @ v.co for v in obj.data.vertices]
if coords:
    xs = [c.x for c in coords]
    ys = [c.y for c in coords]
    zs = [c.z for c in coords]
    cx, cy, cz = (min(xs) + max(xs)) * 0.5, (min(ys) + max(ys)) * 0.5, (min(zs) + max(zs)) * 0.5
    max_dim = max(max(xs) - min(xs), max(ys) - min(ys), max(zs) - min(zs))
    target_scale = {{scaleStr}}
    factor = (target_scale / max_dim) if (target_scale > 0.0 and max_dim > 1e-6) else 1.0

    pivot_mode = "{{pivotPolicy}}"
    if pivot_mode == "BottomCenter":
        shift = Vector((cx, cy, min(zs)))
    elif pivot_mode == "CenterBounds":
        shift = Vector((cx, cy, cz))
    else:
        shift = Vector((0.0, 0.0, 0.0))

    for v in obj.data.vertices:
        v.co = (v.co - shift) * factor

os.makedirs(os.path.dirname(output_path), exist_ok=True)
if hasattr(bpy.ops.wm, "obj_export"):
    bpy.ops.wm.obj_export(filepath=output_path, export_selected_objects=True, export_uv=True, export_normals=True, export_triangulated_mesh=True)
else:
    bpy.ops.export_scene.obj(filepath=output_path, use_selection=True, use_uvs=True, use_normals=True, use_triangles=True)
""";
    }

    private static string EscapePythonPath(string path) =>
        (path ?? string.Empty).Replace("\\", "/", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
}

internal sealed class BlenderCliRunner : IBlenderCliRunner
{
    private const string DefaultWindowsPortableBlenderUrl =
        "https://download.blender.org/release/Blender4.2/blender-4.2.3-windows-x64.zip";

    public string? DetectBlenderExecutable(string? toolCacheDirectory)
    {
        string? envPath = Environment.GetEnvironmentVariable("CANDIED_BLENDER_PATH");
        if (!string.IsNullOrWhiteSpace(envPath) && File.Exists(envPath))
        {
            return Path.GetFullPath(envPath);
        }

        string exeName = OperatingSystem.IsWindows() ? "blender.exe" : "blender";

        if (!string.IsNullOrWhiteSpace(toolCacheDirectory) && Directory.Exists(toolCacheDirectory))
        {
            string? cached = FindExecutableBounded(toolCacheDirectory, exeName, maxDepth: 3);
            if (!string.IsNullOrWhiteSpace(cached))
            {
                return cached;
            }
        }

        if (OperatingSystem.IsWindows())
        {
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string foundationDir = Path.Combine(programFiles, "Blender Foundation");
            if (Directory.Exists(foundationDir))
            {
                try
                {
                    string direct = Path.Combine(foundationDir, "blender.exe");
                    if (File.Exists(direct))
                    {
                        return direct;
                    }

                    string? installed = Directory.GetDirectories(foundationDir)
                        .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase)
                        .Select(d => Path.Combine(d, "blender.exe"))
                        .FirstOrDefault(File.Exists);
                    if (!string.IsNullOrWhiteSpace(installed))
                    {
                        return installed;
                    }
                }
                catch
                {
                }
            }
        }

        string? pathVar = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathVar))
        {
            foreach (var segment in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string candidate = Path.Combine(segment.Trim(), exeName);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch
                {
                }
            }
        }

        return null;
    }

    public async Task<string?> EnsureBlenderExecutableAsync(
        string? toolCacheDirectory,
        bool allowDownload,
        CancellationToken ct = default)
    {
        string? existing = DetectBlenderExecutable(toolCacheDirectory);
        if (!string.IsNullOrWhiteSpace(existing))
        {
            return existing;
        }

        if (!allowDownload ||
            string.IsNullOrWhiteSpace(toolCacheDirectory) ||
            string.Equals(Environment.GetEnvironmentVariable("CANDIED_DISABLE_TOOL_DOWNLOAD"), "1", StringComparison.Ordinal))
        {
            return null;
        }

        string? downloadUrl = Environment.GetEnvironmentVariable("CANDIED_BLENDER_DOWNLOAD_URL");
        if (string.IsNullOrWhiteSpace(downloadUrl))
        {
            if (!OperatingSystem.IsWindows())
            {
                return null;
            }

            downloadUrl = DefaultWindowsPortableBlenderUrl;
        }

        string zipTemp = Path.Combine(toolCacheDirectory, $"blender_portable_{Guid.NewGuid():N}.zip");
        string extractRoot = Path.Combine(toolCacheDirectory, "blender-portable");

        try
        {
            Directory.CreateDirectory(toolCacheDirectory);

            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            using (var resp = await http.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                if (!resp.IsSuccessStatusCode)
                {
                    return null;
                }

                await using var netStream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var fs = new FileStream(zipTemp, FileMode.Create, FileAccess.Write, FileShare.None);
                await netStream.CopyToAsync(fs, ct).ConfigureAwait(false);
            }

            Directory.CreateDirectory(extractRoot);
            string extractFullRoot = Path.GetFullPath(extractRoot);
            if (!extractFullRoot.EndsWith(Path.DirectorySeparatorChar))
            {
                extractFullRoot += Path.DirectorySeparatorChar;
            }

            using (var archive = ZipFile.OpenRead(zipTemp))
            {
                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name))
                    {
                        continue;
                    }

                    string destPath = Path.GetFullPath(Path.Combine(extractRoot, entry.FullName));
                    if (!destPath.StartsWith(extractFullRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException($"Unsafe archive path detected while extracting portable Blender: '{entry.FullName}'.");
                    }

                    string? parentDir = Path.GetDirectoryName(destPath);
                    if (!string.IsNullOrEmpty(parentDir))
                    {
                        Directory.CreateDirectory(parentDir);
                    }

                    entry.ExtractToFile(destPath, overwrite: true);
                }
            }

            return DetectBlenderExecutable(toolCacheDirectory);
        }
        catch
        {
            return null;
        }
        finally
        {
            try
            {
                if (File.Exists(zipTemp))
                {
                    File.Delete(zipTemp);
                }
            }
            catch
            {
            }
        }
    }

    public async Task<BlenderRunResult> RunPythonScriptAsync(
        string scriptContent,
        string workingDirectory,
        string? toolCacheDirectory,
        bool allowDownload = false,
        int timeoutSeconds = 90,
        CancellationToken ct = default)
    {
        string? blenderExe = allowDownload
            ? await EnsureBlenderExecutableAsync(toolCacheDirectory, allowDownload: true, ct).ConfigureAwait(false)
            : DetectBlenderExecutable(toolCacheDirectory);

        if (string.IsNullOrWhiteSpace(blenderExe))
        {
            return new BlenderRunResult(
                Succeeded: false,
                BlenderPath: null,
                Message: "Portable or installed Blender CLI was not found (checked CANDIED_BLENDER_PATH, .candied/cache/tools/blender/, Program Files, and PATH).");
        }

        string fullWorkingDir = Path.GetFullPath(workingDirectory);
        Directory.CreateDirectory(fullWorkingDir);
        string scriptPath = Path.GetFullPath(Path.Combine(fullWorkingDir, $"candied_blender_{Guid.NewGuid():N}.py"));

        try
        {
            await File.WriteAllTextAsync(scriptPath, scriptContent, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct).ConfigureAwait(false);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 10, 600)));

            var startInfo = new ProcessStartInfo
            {
                FileName = blenderExe,
                Arguments = $"--background --factory-startup -noaudio --python-exit-code 1 --python \"{scriptPath}\"",
                WorkingDirectory = fullWorkingDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            // Strip host Python environment variables so Blender's embedded Python stays completely isolated.
            startInfo.Environment.Remove("PYTHONHOME");
            startInfo.Environment.Remove("PYTHONPATH");
            startInfo.Environment.Remove("PYTHONSTARTUP");
            startInfo.Environment.Remove("VIRTUAL_ENV");
            startInfo.Environment.Remove("CONDA_PREFIX");

            using var proc = new Process { StartInfo = startInfo };

            var stdoutBuilder = new StringBuilder();
            var stderrBuilder = new StringBuilder();
            var outputLock = new object();

            proc.OutputDataReceived += (_, e) =>
            {
                if (e.Data != null)
                {
                    lock (outputLock)
                    {
                        stdoutBuilder.AppendLine(e.Data);
                    }
                }
            };

            proc.ErrorDataReceived += (_, e) =>
            {
                if (e.Data != null)
                {
                    lock (outputLock)
                    {
                        stderrBuilder.AppendLine(e.Data);
                    }
                }
            };

            if (!proc.Start())
            {
                return new BlenderRunResult(false, blenderExe, "Failed to start Blender CLI process.");
            }

            try
            {
                proc.StandardInput.Close();
            }
            catch
            {
            }

            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            try
            {
                await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    proc.Kill(entireProcessTree: true);
                }
                catch
                {
                }

                string partial;
                lock (outputLock)
                {
                    partial = stderrBuilder.Length > 0 ? stderrBuilder.ToString() : stdoutBuilder.ToString();
                }

                string tail = string.IsNullOrWhiteSpace(partial)
                    ? string.Empty
                    : $" Output: {partial.Trim()}";
                return new BlenderRunResult(false, blenderExe, $"Blender CLI script timed out after {timeoutSeconds}s.{tail}");
            }

            string stderr;
            string stdout;
            lock (outputLock)
            {
                stderr = stderrBuilder.ToString();
                stdout = stdoutBuilder.ToString();
            }

            if (proc.ExitCode != 0)
            {
                string detail = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
                return new BlenderRunResult(
                    false,
                    blenderExe,
                    $"Blender CLI exited with code {proc.ExitCode}: {detail}".Trim());
            }

            return new BlenderRunResult(true, blenderExe, $"Executed cleanly via Blender CLI ({Path.GetFileName(blenderExe)}).");
        }
        catch (Exception ex)
        {
            return new BlenderRunResult(false, blenderExe, $"Blender CLI execution error: {ex.Message}");
        }
        finally
        {
            try
            {
                if (File.Exists(scriptPath))
                {
                    File.Delete(scriptPath);
                }
            }
            catch
            {
            }
        }
    }

    public async Task<BlenderRunResult> NormalizeAndConvertToObjAsync(
        string inputPath,
        string outputObjPath,
        MeshTechnicalSpec spec,
        string? toolCacheDirectory,
        CancellationToken ct = default)
    {
        string workingDir = Path.GetDirectoryName(outputObjPath) ?? Path.GetTempPath();
        string script = BlenderScriptRenderer.RenderNormalizeAndExportScript(inputPath, outputObjPath, spec);
        var res = await RunPythonScriptAsync(script, workingDir, toolCacheDirectory, allowDownload: false, timeoutSeconds: 60, ct).ConfigureAwait(false);
        if (!res.Succeeded)
        {
            return res;
        }

        if (!File.Exists(outputObjPath))
        {
            return new BlenderRunResult(false, res.BlenderPath, "Blender CLI finished with exit code 0 but did not produce output .obj file.");
        }

        return new BlenderRunResult(true, res.BlenderPath, $"Normalized cleanly using Blender CLI ({Path.GetFileName(res.BlenderPath)}).");
    }

    private static string? FindExecutableBounded(string rootDir, string exeName, int maxDepth)
    {
        try
        {
            string direct = Path.Combine(rootDir, exeName);
            if (File.Exists(direct))
            {
                return direct;
            }

            if (maxDepth <= 0)
            {
                return null;
            }

            foreach (string subDir in Directory.GetDirectories(rootDir).OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
            {
                string? found = FindExecutableBounded(subDir, exeName, maxDepth - 1);
                if (!string.IsNullOrWhiteSpace(found))
                {
                    return found;
                }
            }
        }
        catch
        {
        }

        return null;
    }
}

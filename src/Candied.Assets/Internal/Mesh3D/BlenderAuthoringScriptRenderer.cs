using System;
using System.Globalization;
using Candied.Core.Models;

namespace Candied.Assets.Internal.Mesh3D;

internal static class BlenderAuthoringScriptRenderer
{
    public static string RenderAuthoringHarnessScript(
        MeshGenerationRequest request,
        string outputObjPath)
    {
        ArgumentNullException.ThrowIfNull(request);

        var spec = request.Job.Brief.TechnicalSpec;
        var meshSpec = spec.MeshSpec ?? new MeshTechnicalSpec();
        string baseMeshEscaped = EscapePythonPath(request.BaseTemplateMeshPath ?? string.Empty);
        string albedoEscaped = EscapePythonPath(request.AlbedoTexturePath ?? meshSpec.AlbedoTexturePath ?? string.Empty);
        string outObjEscaped = EscapePythonPath(outputObjPath);
        string scaleStr = meshSpec.TargetScaleMeters.ToString("0.######", CultureInfo.InvariantCulture);
        string maxTrisStr = meshSpec.MaxTriangles.ToString(CultureInfo.InvariantCulture);
        string pivotMode = meshSpec.PivotPolicy.ToString();
        string shadingMode = request.StyleProfile?.MeshStyleDna?.ShadingMode ?? "Smooth";
        string autoUvPy = request.AutoSmartUv ? "True" : "False";
        string matchShadingPy = request.MatchVanillaShading ? "True" : "False";
        string userScript = (request.BlenderPythonScript ?? string.Empty)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Trim();

        return $$"""
import math
import bmesh
import bpy
import os
from mathutils import Vector, Matrix, Euler

bpy.ops.wm.read_factory_settings(use_empty=True)

CANDIED_BASE_MESH_PATH = r"{{baseMeshEscaped}}"
CANDIED_ALBEDO_PATH = r"{{albedoEscaped}}"
CANDIED_OUTPUT_OBJ_PATH = r"{{outObjEscaped}}"
CANDIED_TARGET_SCALE = {{scaleStr}}
CANDIED_MAX_TRIANGLES = {{maxTrisStr}}
CANDIED_PIVOT_POLICY = "{{pivotMode}}"
CANDIED_SHADING_MODE = "{{shadingMode}}"
CANDIED_AUTO_SMART_UV = {{autoUvPy}}
CANDIED_MATCH_SHADING = {{matchShadingPy}}

def _candied_import_mesh(filepath):
    ext = os.path.splitext(filepath)[1].lower()
    if ext in (".glb", ".gltf"):
        bpy.ops.import_scene.gltf(filepath=filepath)
    elif ext == ".fbx":
        bpy.ops.import_scene.fbx(filepath=filepath)
    elif ext == ".obj":
        if hasattr(bpy.ops.wm, "obj_import"):
            bpy.ops.wm.obj_import(filepath=filepath)
        else:
            bpy.ops.import_scene.obj(filepath=filepath)
    else:
        raise RuntimeError(f"Unsupported base template mesh extension: {ext}")

base_obj = None
if CANDIED_BASE_MESH_PATH and os.path.exists(CANDIED_BASE_MESH_PATH):
    _candied_import_mesh(CANDIED_BASE_MESH_PATH)
    imported_meshes = [o for o in bpy.context.scene.objects if o.type == "MESH"]
    if imported_meshes:
        bpy.ops.object.select_all(action="DESELECT")
        for o in imported_meshes:
            o.select_set(True)
        bpy.context.view_layer.objects.active = imported_meshes[0]
        if len(imported_meshes) > 1:
            bpy.ops.object.join()
        base_obj = bpy.context.view_layer.objects.active

# --- BEGIN USER AUTHORING SCRIPT ---
{{userScript}}
# --- END USER AUTHORING SCRIPT ---

def _candied_finalize():
    meshes = [o for o in bpy.context.scene.objects if o.type == "MESH" and len(o.data.vertices) > 0]
    if not meshes:
        raise RuntimeError("Authoring script finished with zero mesh geometry in the scene.")

    bpy.ops.object.select_all(action="DESELECT")
    for o in meshes:
        o.select_set(True)
    bpy.context.view_layer.objects.active = meshes[0]
    if len(meshes) > 1:
        bpy.ops.object.join()

    obj = bpy.context.view_layer.objects.active
    bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)

    # Smart UV Project fallback when geometry lacks UV coordinates
    if CANDIED_AUTO_SMART_UV and len(obj.data.uv_layers) == 0:
        bpy.ops.object.mode_set(mode="EDIT")
        bpy.ops.mesh.select_all(action="SELECT")
        bpy.ops.uv.smart_project(angle_limit=1.15192, island_margin=0.02)
        bpy.ops.object.mode_set(mode="OBJECT")

    # Match shading style to Vanilla Style DNA
    if CANDIED_MATCH_SHADING:
        use_smooth = (CANDIED_SHADING_MODE.lower() == "smooth")
        for poly in obj.data.polygons:
            poly.use_smooth = use_smooth

    # Bind albedo texture into Principled BSDF if provided
    if CANDIED_ALBEDO_PATH and os.path.exists(CANDIED_ALBEDO_PATH):
        mat = bpy.data.materials.new(name="CandiedMaterial")
        mat.use_nodes = True
        nodes = mat.node_tree.nodes
        links = mat.node_tree.links
        bsdf = nodes.get("Principled BSDF")
        tex = nodes.new(type="ShaderNodeTexImage")
        tex.image = bpy.data.images.load(CANDIED_ALBEDO_PATH)
        if bsdf is not None:
            links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
        obj.data.materials.clear()
        obj.data.materials.append(mat)

    tri = obj.modifiers.new(name="CandiedTriangulate", type="TRIANGULATE")
    bpy.ops.object.modifier_apply(modifier=tri.name)

    if CANDIED_MAX_TRIANGLES > 0 and len(obj.data.polygons) > CANDIED_MAX_TRIANGLES:
        dec = obj.modifiers.new(name="CandiedDecimate", type="DECIMATE")
        dec.ratio = max(0.05, float(CANDIED_MAX_TRIANGLES) / float(len(obj.data.polygons)))
        bpy.ops.object.modifier_apply(modifier=dec.name)

    coords = [obj.matrix_world @ v.co for v in obj.data.vertices]
    if coords:
        xs = [c.x for c in coords]
        ys = [c.y for c in coords]
        zs = [c.z for c in coords]
        cx, cy, cz = (min(xs) + max(xs)) * 0.5, (min(ys) + max(ys)) * 0.5, (min(zs) + max(zs)) * 0.5
        max_dim = max(max(xs) - min(xs), max(ys) - min(ys), max(zs) - min(zs))
        factor = (CANDIED_TARGET_SCALE / max_dim) if (CANDIED_TARGET_SCALE > 0.0 and max_dim > 1e-6) else 1.0

        if CANDIED_PIVOT_POLICY == "BottomCenter":
            shift = Vector((cx, cy, min(zs)))
        elif CANDIED_PIVOT_POLICY == "CenterBounds":
            shift = Vector((cx, cy, cz))
        else:
            shift = Vector((0.0, 0.0, 0.0))

        for v in obj.data.vertices:
            v.co = (v.co - shift) * factor

    os.makedirs(os.path.dirname(CANDIED_OUTPUT_OBJ_PATH), exist_ok=True)
    if hasattr(bpy.ops.wm, "obj_export"):
        bpy.ops.wm.obj_export(filepath=CANDIED_OUTPUT_OBJ_PATH, export_selected_objects=True, export_uv=True, export_normals=True, export_triangulated_mesh=True)
    else:
        bpy.ops.export_scene.obj(filepath=CANDIED_OUTPUT_OBJ_PATH, use_selection=True, use_uvs=True, use_normals=True, use_triangles=True)

_candied_finalize()
""";
    }

    public static string RenderWorkbenchTurnaroundScript(
        string inputObjPath,
        string? albedoPath,
        string outputDir)
    {
        string inEscaped = EscapePythonPath(inputObjPath);
        string albedoEscaped = EscapePythonPath(albedoPath ?? string.Empty);
        string outDirEscaped = EscapePythonPath(outputDir);

        return $$"""
import math
import os
import bpy
from mathutils import Vector

bpy.ops.wm.read_factory_settings(use_empty=True)

in_path = r"{{inEscaped}}"
albedo_path = r"{{albedoEscaped}}"
out_dir = r"{{outDirEscaped}}"
os.makedirs(out_dir, exist_ok=True)

if hasattr(bpy.ops.wm, "obj_import"):
    bpy.ops.wm.obj_import(filepath=in_path)
else:
    bpy.ops.import_scene.obj(filepath=in_path)

meshes = [o for o in bpy.context.scene.objects if o.type == "MESH"]
if not meshes:
    raise RuntimeError("No mesh loaded for Workbench turnaround.")

if albedo_path and os.path.exists(albedo_path):
    mat = bpy.data.materials.new(name="TurnaroundAlbedo")
    mat.use_nodes = True
    nodes = mat.node_tree.nodes
    links = mat.node_tree.links
    bsdf = nodes.get("Principled BSDF")
    tex = nodes.new(type="ShaderNodeTexImage")
    tex.image = bpy.data.images.load(albedo_path)
    if bsdf is not None:
        links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
    for m in meshes:
        m.data.materials.clear()
        m.data.materials.append(mat)

all_coords = [o.matrix_world @ v.co for o in meshes for v in o.data.vertices]
xs = [c.x for c in all_coords]
ys = [c.y for c in all_coords]
zs = [c.z for c in all_coords]
center = Vector(((min(xs) + max(xs)) * 0.5, (min(ys) + max(ys)) * 0.5, (min(zs) + max(zs)) * 0.5))
radius = max(1e-4, (Vector((max(xs) - min(xs), max(ys) - min(ys), max(zs) - min(zs))).length) * 0.5)

cam_data = bpy.data.cameras.new(name="CandiedCam")
cam_data.type = "ORTHO"
cam_data.ortho_scale = radius * 2.4
cam_obj = bpy.data.objects.new(name="CandiedCam", object_data=cam_data)
bpy.context.scene.collection.objects.link(cam_obj)
bpy.context.scene.camera = cam_obj

scene = bpy.context.scene
scene.render.engine = "BLENDER_WORKBENCH"
scene.display.shading.light = "STUDIO"
scene.display.shading.color_type = "TEXTURE" if (albedo_path and os.path.exists(albedo_path)) else "MATERIAL"
scene.render.resolution_x = 256
scene.render.resolution_y = 256
scene.render.film_transparent = True
scene.render.image_settings.file_format = "PNG"

dist = radius * 4.0
pitch = math.radians(15.0)
for yaw_deg in (0, 90, 180, 270):
    yaw = math.radians(float(yaw_deg))
    offset = Vector((
        math.sin(yaw) * math.cos(pitch) * dist,
        -math.cos(yaw) * math.cos(pitch) * dist,
        math.sin(pitch) * dist
    ))
    cam_obj.location = center + offset
    direction = center - cam_obj.location
    cam_obj.rotation_euler = direction.to_track_quat("-Z", "Y").to_euler()
    scene.render.filepath = os.path.join(out_dir, f"view_{yaw_deg}.png")
    bpy.ops.render.render(write_still=True)
""";
    }

    private static string EscapePythonPath(string path) =>
        (path ?? string.Empty).Replace("\\", "/", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
}

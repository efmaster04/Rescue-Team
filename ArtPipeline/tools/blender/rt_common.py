"""Shared deterministic Blender helpers for Rescue Team asset build scripts.

Conventions:
- 1 Blender unit = 1 meter, +Z up, -Y forward.
- Linear URP workflow: sRGB hex colors are converted once to linear Base Color
  and exported to FBX unchanged.
- Materials use the M_ prefix; static meshes use SM_.
"""
import argparse
import hashlib
import json
import math
from pathlib import Path
import sys
import time
import traceback

sys.dont_write_bytecode = True

ROOT = Path(__file__).resolve().parents[2]


def _require_bpy():
    import bpy
    return bpy


def _scene_render_device():
    try:
        import bpy
    except ImportError:
        return 'not rendered'
    scene = getattr(bpy.context, 'scene', None)
    if scene is None:
        return 'not rendered'
    if 'render_device' in scene:
        return str(scene['render_device'])
    engine = getattr(scene.render, 'engine', '')
    if engine == 'CYCLES':
        return str(scene.cycles.device)
    return str(engine) if engine else 'not rendered'


def srgb_to_linear(value):
    return value / 12.92 if value <= 0.04045 else ((value + 0.055) / 1.055) ** 2.4


def hex_to_linear(hex_color):
    code = hex_color.lstrip('#')
    if len(code) != 6:
        raise ValueError(f'Expected 6-digit hex color, got {hex_color!r}')
    return tuple(srgb_to_linear(int(code[i:i + 2], 16) / 255.0) for i in (0, 2, 4))


def make_material(name, hex_color, *, roughness=0.65, specular=0.25, metallic=0.0,
                  alpha=1.0, transmission=0.0, ior=None):
    bpy = _require_bpy()
    mat_name = name if name.startswith('M_') else f'M_{name}'
    mat = bpy.data.materials.new(mat_name)
    mat.use_nodes = True
    rgb = hex_to_linear(hex_color)
    mat.diffuse_color = (*rgb, alpha)
    mat.roughness = roughness
    shader = mat.node_tree.nodes.get('Principled BSDF')
    if shader is not None:
        shader.inputs['Base Color'].default_value = (*rgb, 1.0)
        shader.inputs['Roughness'].default_value = roughness
        shader.inputs['Metallic'].default_value = metallic
        if 'Specular IOR Level' in shader.inputs:
            shader.inputs['Specular IOR Level'].default_value = specular
        if alpha < 1.0 and 'Alpha' in shader.inputs:
            shader.inputs['Alpha'].default_value = alpha
        if transmission > 0.0 and 'Transmission Weight' in shader.inputs:
            shader.inputs['Transmission Weight'].default_value = transmission
        if ior is not None and 'IOR' in shader.inputs:
            shader.inputs['IOR'].default_value = ior
    return mat


def make_materials(palette, prefix='M_', overrides=None, **defaults):
    if not prefix.startswith('M_'):
        prefix = f'M_{prefix}'
    overrides = overrides or {}
    materials = {}
    for key, hex_color in palette.items():
        params = {**defaults, **overrides.get(key, {})}
        materials[key] = make_material(prefix + key, hex_color, **params)
    return materials


def reset_scene(fps=30):
    bpy = _require_bpy()
    bpy.ops.wm.read_factory_settings(use_empty=True)
    filepaths = bpy.context.preferences.filepaths
    filepaths.save_version = 0
    filepaths.use_auto_save_temporary_files = False
    filepaths.file_preview_type = 'NONE'
    scene = bpy.context.scene
    scene.unit_settings.system = 'METRIC'
    scene.unit_settings.scale_length = 1.0
    scene.render.fps = fps
    return scene


def export_fbx(path, objects, active=None, *, skinned=None, bake_anim=False):
    bpy = _require_bpy()
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    objs = [objects] if isinstance(objects, bpy.types.Object) else list(objects)
    if not objs:
        raise ValueError('export_fbx requires at least one object')
    if skinned is None:
        skinned = any(obj.type == 'ARMATURE' for obj in objs)
    if active is None:
        active = next((obj for obj in objs if obj.type == 'ARMATURE'), objs[0]) if skinned else objs[0]
    if skinned:
        obj_types = {'ARMATURE', 'MESH'}
        if any(obj.type == 'EMPTY' for obj in objs):
            obj_types.add('EMPTY')
    else:
        obj_types = {'EMPTY', 'MESH'}

    bpy.ops.object.select_all(action='DESELECT')
    for obj in objs:
        obj.select_set(True)
    bpy.context.view_layer.objects.active = active

    scene = bpy.context.scene
    old_name = scene.name
    if bake_anim:
        scene.name = path.stem
    try:
        kwargs = dict(
            filepath=str(path),
            use_selection=True,
            object_types=obj_types,
            apply_scale_options='FBX_SCALE_ALL',
            axis_forward='-Z',
            axis_up='Y',
            add_leaf_bones=False,
            mesh_smooth_type='FACE',
            use_mesh_modifiers=False,
            bake_anim=bake_anim,
            use_custom_props=True,
            check_existing=False,
        )
        if skinned:
            kwargs.update(
                use_armature_deform_only=False,
                bake_anim_use_all_actions=False,
                bake_anim_use_nla_strips=False,
                bake_anim_simplify_factor=0,
                bake_anim_force_startend_keying=True,
            )
        bpy.ops.export_scene.fbx(**kwargs)
    finally:
        scene.name = old_name
    return path


def tri_count(target):
    bpy = _require_bpy()
    if isinstance(target, bpy.types.Mesh):
        target.calc_loop_triangles()
        return len(target.loop_triangles)
    if isinstance(target, bpy.types.Object):
        if target.type != 'MESH':
            return 0
        target.data.calc_loop_triangles()
        return len(target.data.loop_triangles)
    return sum(tri_count(item) for item in target)


def quantize_point(point, scale=1e4, offset=0.371):
    return tuple(math.floor(float(v) * scale + offset) for v in point)


def geometry_digest_data(meshes):
    """Order-independent SHA256 digest for mesh geometry (pure Python, no bpy).

    meshes: iterable of (object_name, triangles) where each triangle is
        (corners, material_name) and corners is an iterable of 3D coordinates.
    """
    data = []
    for name, raw_triangles in meshes:
        triangles = []
        for corners, mat_name in raw_triangles:
            q_corners = sorted(quantize_point(pt) for pt in corners)
            triangles.append([q_corners, '' if mat_name is None else str(mat_name)])
        data.append([str(name), sorted(triangles)])
    data.sort()
    payload = json.dumps(data, separators=(',', ':')).encode('utf-8')
    return hashlib.sha256(payload).hexdigest()


def geometry_digest(objects):
    bpy = _require_bpy()
    objs = [objects] if isinstance(objects, bpy.types.Object) else list(objects)
    bpy.context.view_layer.update()
    meshes = []
    for obj in objs:
        if obj.type != 'MESH':
            continue
        mesh = obj.data
        mesh.calc_loop_triangles()
        verts = [obj.matrix_world @ v.co for v in mesh.vertices]
        mats = [m.name if m else '' for m in mesh.materials]
        raw_tris = [
            (
                tuple(verts[i] for i in tri.vertices),
                mats[tri.material_index] if tri.material_index < len(mats) else '',
            )
            for tri in mesh.loop_triangles
        ]
        meshes.append((obj.name, raw_tris))
    return geometry_digest_data(meshes)


def source_digest(path):
    raw = Path(path).read_bytes().replace(b'\r\n', b'\n')
    return hashlib.sha256(raw).hexdigest()


def file_sha256(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()


def write_meta(path, data):
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(data, indent=2, ensure_ascii=False) + '\n', encoding='utf-8')
    return path


def make_build_entry(
    *,
    geometry_sha256,
    source_sha256,
    round_num=1,
    triangles,
    camera_render_seconds=None,
    render_seconds=None,
    render_device=None,
    total_build_seconds=None,
    started=None,
):
    cam_times = {
        str(name): round(float(sec), 3)
        for name, sec in (camera_render_seconds or {}).items()
    }
    if render_seconds is None:
        render_seconds = round(sum(cam_times.values()), 3)
    else:
        render_seconds = round(float(render_seconds), 3)

    if render_device is None:
        if cam_times or render_seconds > 0.0:
            render_device = _scene_render_device()
        else:
            render_device = 'not rendered'

    if total_build_seconds is None:
        if started is not None:
            total_build_seconds = round(time.perf_counter() - started, 3)
        else:
            total_build_seconds = 0.0
    else:
        total_build_seconds = round(float(total_build_seconds), 3)

    return {
        'geometry_sha256': geometry_sha256,
        'source_sha256': source_sha256,
        'round': int(round_num),
        'triangles': triangles,
        'render_seconds': render_seconds,
        'camera_render_seconds': cam_times,
        'render_device': render_device,
        'total_build_seconds': total_build_seconds,
    }


def write_stats(
    path,
    entry=None,
    *,
    geometry_sha256=None,
    source_sha256=None,
    round_num=1,
    total_triangles=None,
    object_triangles=None,
    materials=None,
    camera_render_seconds=None,
    render_seconds=None,
    render_device=None,
    total_build_seconds=None,
    started=None,
    extra=None,
    fbx_paths=None,
    history_limit=12,
    log_digest=True,
):
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    obj_tris = dict(object_triangles) if object_triangles is not None else {}
    mats = dict(materials) if materials is not None else {}

    if total_triangles is None:
        if obj_tris:
            total_triangles = sum(obj_tris.values())
        elif entry is not None and isinstance(entry.get('triangles'), int):
            total_triangles = entry['triangles']
        elif entry is not None and isinstance(entry.get('triangles'), dict):
            total_triangles = sum(entry['triangles'].values())
        else:
            total_triangles = 0

    if entry is None:
        entry = make_build_entry(
            geometry_sha256=geometry_sha256,
            source_sha256=source_sha256,
            round_num=round_num,
            triangles=total_triangles,
            camera_render_seconds=camera_render_seconds,
            render_seconds=render_seconds,
            render_device=render_device,
            total_build_seconds=total_build_seconds,
            started=started,
        )

    old = json.loads(path.read_text(encoding='utf-8')) if path.exists() else {}
    history = (old.get('build_history', []) + [entry])[-history_limit:]
    if fbx_paths is None:
        fbx_files = sorted(path.parent.glob('*.fbx'))
    else:
        fbx_files = sorted((Path(p) for p in fbx_paths), key=lambda p: p.name)
    fbx_hashes = {p.name: file_sha256(p) for p in fbx_files if p.exists()}

    stats = {
        'geometry_sha256': entry['geometry_sha256'],
        'total_triangles': total_triangles,
        'object_triangles': obj_tris,
        'materials': mats,
    }
    if extra:
        stats.update(extra)
    stats['last_build'] = entry
    stats['build_history'] = history
    stats['fbx_sha256'] = fbx_hashes
    path.write_text(json.dumps(stats, indent=2, ensure_ascii=False) + '\n', encoding='utf-8')
    if log_digest and entry.get('geometry_sha256'):
        print(f"GEOMETRY_SHA256 {entry['geometry_sha256']}", flush=True)
    return stats


def parse_args(default_round=1, extra_args=None):
    argv = sys.argv[sys.argv.index('--') + 1:] if '--' in sys.argv else []
    parser = argparse.ArgumentParser()
    parser.add_argument('--round', type=int, default=default_round)
    parser.add_argument('--no-render', action='store_true')
    if extra_args is not None:
        extra_args(parser)
    return parser.parse_args(argv)


def run(main_fn):
    try:
        main_fn()
    except Exception:
        traceback.print_exc()
        print('BUILD FAILED', flush=True)
        sys.exit(1)
    print('BUILD OK', flush=True)

"""SM_FireExtinguisher FBX'ini boş sahneye yükleyip bağımsız denetler; hata exit 1.

İzlenen hiçbir dosyaya yazmaz: rapor stdout'a ve %TEMP%/verify_fire_extinguisher_report.json'a gider.
stats.json'u yalnız build_fire_extinguisher.py yazar.

Çalıştırma (repo kökünden):
  "C:/Program Files/Blender Foundation/Blender 5.2/blender.exe" -b --factory-startup --python-exit-code 1 --python tools/blender/verify_fire_extinguisher.py
"""
import hashlib
import json
import math
from pathlib import Path
import sys
import tempfile
import traceback

sys.dont_write_bytecode = True
sys.path.insert(0, str(Path(__file__).resolve().parent))

import bpy
from mathutils import Vector
import rt_common as rt

ROOT = rt.ROOT
OUT = ROOT / 'Export/Props/FireExtinguisher'
NAME = 'SM_FireExtinguisher'
FBX = OUT / f'{NAME}.fbx'
BUILD_SCRIPT = ROOT / 'tools/blender/build_fire_extinguisher.py'

# Brief + r2 kararları (beklenen değerler meta'dan değil buradan gelir)
EXPECTED_HEX = {
    'M_FireExtinguisher_Red': '#D9483B',
    'M_FireExtinguisher_Black': '#1E1E22',
    'M_FireExtinguisher_Metal': '#A8ADB5',
    'M_FireExtinguisher_Cream': '#F2EDE0',
}
MIN_TRIS, MAX_TRIS = 600, 1500
TARGET_HEIGHT_M, HEIGHT_TOL_M = 0.50, 0.01
BODY_DIAMETER_M = 0.16
PIVOT_TOL_M = 0.0002
RENDERS = ('front', 'side_left', 'side_right', 'three_quarter', 'turnaround',
           'compare_fire_extinguisher', 'scale_with_crew')
DARK_CORNER = 150.0


def raw_fbx_colors(path):
    # Export edilmiş gerçek DiffuseColor değerleri; Blender renk dönüşümünden bağımsız.
    from io_scene_fbx import parse_fbx
    root, _ = parse_fbx.parse(str(path))
    result = {}
    objects = next(e for e in root.elems if e.id == b'Objects')
    for item in objects.elems:
        if item.id != b'Material':
            continue
        name = item.props[1].split(b'\x00')[0].decode()
        for props in item.elems:
            if props.id == b'Properties70':
                for prop in props.elems:
                    if prop.id == b'P' and prop.props[0] == b'DiffuseColor':
                        result[name] = [float(v) for v in prop.props[-3:]]
    return result


def corner_brightness(png):
    img = bpy.data.images.load(str(png), check_existing=False)
    try:
        w, h = img.size
        px = img.pixels[:]
        idx = (0, (w - 1) * 4, (h - 1) * w * 4, (h * w - 1) * 4)
        return max(sum(px[i:i + 3]) / 3.0 * 255.0 for i in idx), [w, h]
    finally:
        bpy.data.images.remove(img)


def verify():
    errors = []

    def check(condition, message):
        if not condition:
            errors.append(message)

    meta = json.loads((OUT / 'fire_extinguisher_meta.json').read_text(encoding='utf-8'))
    stats = json.loads((OUT / 'stats.json').read_text(encoding='utf-8'))
    history = stats.get('build_history', [])

    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.fbx(filepath=str(FBX), use_anim=False)
    bpy.context.view_layer.update()
    objects = {o.name: o for o in bpy.context.scene.objects}

    # Hiyerarşi: tek mesh + mesh'e bağlı Grip_R boşu
    check(set(objects) == {NAME, 'Grip_R'}, 'Beklenmeyen obje listesi: ' + str(sorted(objects)))
    if NAME not in objects or objects[NAME].type != 'MESH':
        raise ValueError(NAME + ' mesh olarak yok')
    obj = objects[NAME]
    mesh = obj.data
    check(obj.parent is None, NAME + ': ebeveyni olmamali')
    check(not obj.modifiers, NAME + ': modifier var')
    mw = obj.matrix_world
    check(all(abs(mw[i][j] - (1.0 if i == j else 0.0)) < 1e-4 for i in range(3) for j in range(3)),
          NAME + ': donus/olcek birim degil')
    check(mw.translation.length < PIVOT_TOL_M and Vector(meta['pivot_m']).length < 1e-9,
          'Pivot taban ortasinda (0,0,0) degil')

    # Üçgenler: tümü üçgen, sıfır alanlı yok, düz gölgeli, bütçe
    mesh.calc_loop_triangles()
    tris = len(mesh.loop_triangles)
    non_tri = sum(1 for p in mesh.polygons if len(p.vertices) != 3)
    min_area = min((t.area for t in mesh.loop_triangles), default=0.0)
    check(non_tri == 0, f'Ucgen olmayan yuz: {non_tri}')
    check(min_area > 1e-10, f'Sifir alanli ucgen: min alan {min_area:.3e}')
    check(all(not p.use_smooth for p in mesh.polygons), 'Duz golgeleme kaybolmus')
    check(MIN_TRIS <= tris <= MAX_TRIS, f'Ucgen butcesi {MIN_TRIS}-{MAX_TRIS} disinda: {tris}')
    check(tris == meta['triangles'], f"FBX ucgen {tris} != meta {meta['triangles']}")
    check(tris == stats.get('total_triangles') and stats.get('object_triangles') == {NAME: tris},
          f"FBX ucgen {tris} != stats {stats.get('object_triangles')}")

    # Ölçüler
    pts = [mw @ v.co for v in mesh.vertices]
    lo = Vector([min(p[i] for p in pts) for i in range(3)])
    hi = Vector([max(p[i] for p in pts) for i in range(3)])
    height = hi.z - lo.z
    check(abs(lo.z) <= 1e-4, f'Taban z = 0 degil: {lo.z:.6f}')
    check(abs(height - TARGET_HEIGHT_M) <= HEIGHT_TOL_M, f'Boy {height:.4f} m, beklenen 0.50 +/- 0.01')
    check(all(abs(a - b) < 1e-4 for a, b in zip(lo, meta['bounds_min_m'])) and
          all(abs(a - b) < 1e-4 for a, b in zip(hi, meta['bounds_max_m'])), 'Sinirlar meta ile uyusmuyor')
    # Gövde çapı: kırmızı gövde materyalli yüzlerin köşeleri (silindirin orta kısmında köşe olmayabilir)
    red = {i for i, m in enumerate(mesh.materials) if m and m.name.endswith('_Red')}
    red_verts = {v for p in mesh.polygons if p.material_index in red for v in p.vertices}
    band = [math.hypot(pts[v].x, pts[v].y) for v in red_verts]
    body_d = 2.0 * max(band) if band else 0.0
    check(abs(body_d - BODY_DIAMETER_M) <= 0.005, f'Govde capi {body_d:.4f} m')
    # r2: hortum ve nozul +X yanında; gövdenin önünde (-Y) bant hizasında bir şey yok
    side = [p for p in pts if p.z < 0.38 and math.hypot(p.x, p.y) > 0.09]
    check(bool(side) and min(p.x for p in side) > 0.05, 'Hortum/nozul +X yaninda degil')
    front = [p for p in pts if 0.05 < p.z < 0.30 and p.y < -0.085]
    check(not front, f'Govdenin onunde (-Y) parca var: {len(front)} kose')

    # Grip_R
    grip = objects.get('Grip_R')
    grip_pos = None
    if grip is None or grip.type != 'EMPTY':
        errors.append('Grip_R bos objesi yok')
    else:
        grip_pos = grip.matrix_world.translation
        check(grip.parent == obj, 'Grip_R ' + NAME + "'e bagli degil")
        check((grip_pos - Vector(meta['grips']['Grip_R']['position_m'])).length <= PIVOT_TOL_M,
              'Grip_R konumu meta ile uyusmuyor')
        check(lo.z < grip_pos.z < hi.z, 'Grip_R mesh siniri disinda')

    # Renkler: FBX DiffuseColor = hex'in lineer karşılığı (sRGB düzeltmesi yok)
    colors = raw_fbx_colors(FBX)
    color_stats = {}
    check(meta.get('materials') == EXPECTED_HEX, 'Meta materyal hex listesi beklenenden farkli')
    check(set(colors) == set(EXPECTED_HEX), 'FBX materyal seti farkli: ' + str(sorted(colors)))
    for name, hex_color in EXPECTED_HEX.items():
        expected = list(rt.hex_to_linear(hex_color))
        actual = colors.get(name)
        check(actual is not None and max(abs(a - b) for a, b in zip(actual, expected)) < 1e-5,
              name + ': FBX lineer renk hex ile uyusmuyor')
        mat = bpy.data.materials.get(name)
        bsdf = next((n for n in mat.node_tree.nodes if n.type == 'BSDF_PRINCIPLED'), None) if mat and mat.node_tree else None
        imported = list(bsdf.inputs['Base Color'].default_value[:3]) if bsdf else None
        check(imported is not None and max(abs(a - b) for a, b in zip(imported, expected)) < 1e-4,
              name + ': yeniden yuklenen Base Color uyusmuyor')
        color_stats[name] = {'hex': hex_color, 'fbx_diffuse_linear': actual}
    check(all(n.type != 'TEX_IMAGE' for m in bpy.data.materials if m.node_tree for n in m.node_tree.nodes),
          'Doku bulundu; duz renk bekleniyor')

    # Determinizm: son iki build aynı kaynak + aynı geometri; stats ve FBX güncel
    deterministic = (len(history) >= 2 and history[-1]['geometry_sha256'] == history[-2]['geometry_sha256']
                     and history[-1]['source_sha256'] == history[-2]['source_sha256'])
    check(deterministic, 'Son iki build ayni hash vermemis')
    source = rt.source_digest(BUILD_SCRIPT)
    check(bool(history) and history[-1]['source_sha256'] == source, 'Build betigi son build\'den sonra degismis')
    check(bool(history) and history[-1]['geometry_sha256'] == stats['geometry_sha256'] == meta['geometry_sha256'],
          'stats/meta geometri hash\'i eski')
    check(stats.get('fbx_sha256', {}).get(FBX.name) == rt.file_sha256(FBX), 'FBX stats\'taki hash ile ayni degil')
    mats = [m.name if m else '' for m in mesh.materials]
    fbx_digest = rt.geometry_digest_data([(obj.name, [
        (tuple(pts[i] for i in t.vertices), mats[t.material_index] if t.material_index < len(mats) else '')
        for t in mesh.loop_triangles])])
    check(fbx_digest == stats['geometry_sha256'], 'FBX geometrisi build geometrisinden farkli')

    # Render'lar var ve koyu değil
    renders = {}
    for view in RENDERS:
        png = OUT / 'renders' / (view + '.png')
        if not png.exists():
            renders[view] = None
            errors.append(view + '.png yok')
            continue
        bright, size = corner_brightness(png)
        renders[view] = {'corner_brightness': round(bright, 1), 'size': size}
        check(bright >= DARK_CORNER, f'{view}.png koyu (kose {bright:.1f})')

    report = {
        'verified': not errors, 'errors': errors, 'triangles': tris,
        'height_m': round(height, 5), 'bounds_min_m': [round(c, 5) for c in lo],
        'bounds_max_m': [round(c, 5) for c in hi], 'body_diameter_m': round(body_d, 5),
        'grip_r_m': [round(c, 5) for c in grip_pos] if grip_pos is not None else None,
        'colors': color_stats, 'two_consecutive_builds_identical': bool(deterministic),
        'fbx_geometry_sha256': fbx_digest, 'renders': renders,
        'last_build': history[-1] if history else None,
    }
    report_path = Path(tempfile.gettempdir()) / 'verify_fire_extinguisher_report.json'
    report_path.write_text(json.dumps(report, indent=2), encoding='utf-8')
    print('REPORT ' + str(report_path), flush=True)
    print(f'FIRE_EXTINGUISHER tris={tris} height={height:.4f} body_d={body_d:.4f} '
          f'deterministic={deterministic} sha={fbx_digest}', flush=True)
    if errors:
        for e in errors:
            print('ERROR ' + e, flush=True)
        print('VERIFY FAILED', flush=True)
        sys.exit(1)
    print('VERIFY OK', flush=True)


if __name__ == '__main__':
    try:
        verify()
    except Exception:
        traceback.print_exc()
        print('VERIFY FAILED', flush=True)
        sys.exit(1)

"""Yangın apartmanı FBX'lerini boş sahnede yeniden yükler ve brief ölçülerine karşı denetler.

Ölçüler üretici betikten değil, aşağıdaki bağımsız brief tablosundan gelir. İzlenen dosya değiştirmez;
rapor stdout'a ve %TEMP%/verify_yangin_apartman_report.json dosyasına yazılır.
"""
import json
import math
import sys
import tempfile
import traceback
from collections import defaultdict
from pathlib import Path

import bpy
from mathutils import Vector
from mathutils.bvhtree import BVHTree

sys.path.insert(0, str(Path(__file__).resolve().parent))
import rt_common as rt

OUT = rt.ROOT / 'Export/YanginApartman'
P = 'SM_YanginApartman_'
MODULES = ['Shell_F0', 'Shell_F1', 'Shell_F2', 'Shell_F3', 'Roof', 'Facade', 'Stairs', 'FireEscape', 'Street', 'Backdrop', 'Door']
VIEWS = ['sokak', 'on', 'yan', 'kesit_kat0', 'kesit_kat1', 'kesit_kat2', 'koridor', 'merdiven']
# brief.md, B sütunu
STEP, CEIL, WIDTH, DEPTH, CORRIDOR = 3.20, 2.95, 13.0, 12.1, 2.4
COR0, COR1, REAR0, BACK = 4.90, 7.30, 7.45, 11.85
FLIGHT_W, RUN, LANDING, RISERS, RISE = 1.5, 2.771, 1.779, 9, 1.6
ESC_W, ESC_RUN, ESC0 = .9, 2.561, 5.45
EAVES, RIDGE = 12.8, 15.0
ROWS = []


def check(name, ok, detail=''):
    ROWS.append({'check': name, 'ok': bool(ok), 'detail': str(detail)})
    print('OK  ' if ok else 'FAIL', name, detail, flush=True)


def near(name, value, want, tol=.012):
    check(name, value is not None and abs(value - want) <= tol, f'{value if value is None else round(value, 4)} (hedef {want})')


def world_tris(obj):
    m = obj.matrix_world
    v = [m @ p.co for p in obj.data.vertices]
    obj.data.calc_loop_triangles()
    names = [s.name.split('.')[0] if s else '' for s in obj.data.materials]
    return [([v[i] for i in t.vertices], names[t.material_index]) for t in obj.data.loop_triangles]


def tree_of(tris):
    pts, faces = [], []
    for t, _ in tris:
        faces.append((len(pts), len(pts) + 1, len(pts) + 2))
        pts += t
    return BVHTree.FromPolygons(pts, faces, all_triangles=True)


def span(tree, point, direction, reach=20):
    """Noktadan iki yöne ışın: serbest açıklık."""
    d = Vector(direction)
    a, b = tree.ray_cast(Vector(point), d, reach), tree.ray_cast(Vector(point), -d, reach)
    return None if a[0] is None or b[0] is None else a[3] + b[3]


def clip_area(a, b):
    """İki 2B üçgenin kesişim alanı (Sutherland-Hodgman)."""
    def ccw(t):
        s = (t[1][0] - t[0][0]) * (t[2][1] - t[0][1]) - (t[1][1] - t[0][1]) * (t[2][0] - t[0][0])
        return t if s > 0 else t[::-1]
    poly, b = list(ccw(a)), ccw(b)
    for i in range(3):
        p, q = b[i], b[(i + 1) % 3]
        side = lambda r: (q[0] - p[0]) * (r[1] - p[1]) - (q[1] - p[1]) * (r[0] - p[0])
        out = []
        for j, c in enumerate(poly):
            n = poly[(j + 1) % len(poly)]
            sc, sn = side(c), side(n)
            if sc >= 0:
                out.append(c)
            if (sc > 0 > sn) or (sc < 0 < sn):
                k = sc / (sc - sn)
                out.append((c[0] + (n[0] - c[0]) * k, c[1] + (n[1] - c[1]) * k))
        poly = out
        if len(poly) < 3:
            return 0
    return abs(sum(poly[i][0] * poly[(i + 1) % len(poly)][1] - poly[(i + 1) % len(poly)][0] * poly[i][1] for i in range(len(poly)))) / 2


def zfight(items, limit=.0015):
    """Aynı düzlemde, aynı yöne bakan, farklı materyalli üst üste yüzeyler."""
    groups = defaultdict(list)
    for name, tris in items.items():
        for t, m in tris:
            n = (t[1] - t[0]).cross(t[2] - t[0]).normalized()
            groups[(round(n.x, 2), round(n.y, 2), round(n.z, 2))].append((n.dot(t[0]), n, t, m, name))
    hits = []
    for lst in groups.values():
        lst.sort(key=lambda e: e[0])
        ax = max(range(3), key=lambda i: abs(lst[0][1][i]))
        ij = [i for i in range(3) if i != ax]
        flat = [[(p[ij[0]], p[ij[1]]) for p in e[2]] for e in lst]
        box = [(min(p[0] for p in f), max(p[0] for p in f), min(p[1] for p in f), max(p[1] for p in f)) for f in flat]
        for i in range(len(lst)):
            for j in range(i + 1, len(lst)):
                if lst[j][0] - lst[i][0] > .0008:
                    break
                if lst[i][3] == lst[j][3]:
                    continue
                a, b = box[i], box[j]
                if a[0] >= b[1] or b[0] >= a[1] or a[2] >= b[3] or b[2] >= a[3]:
                    continue
                area = clip_area(flat[i], flat[j])
                if area > limit:
                    c = sum(lst[i][2], Vector()) / 3
                    hits.append((round(area, 4), lst[i][4].replace(P, ''), lst[i][3], lst[j][4].replace(P, ''), lst[j][3], [round(v, 2) for v in c]))
    return sorted(hits, key=lambda h: -h[0])


def slope_of(tree, x, y0, y1, z_from, count=RISERS):
    """Kolun her basamağının ortasına yukarıdan ışın; en küçük karelerle eğim ve rıhtlar."""
    pts = []
    for i in range(count):
        y = y0 + (y1 - y0) * (i + .5) / count
        z = z_from[0] + (z_from[1] - z_from[0]) * (i + .5) / count
        hit = tree.ray_cast(Vector((x, y, z + .5)), Vector((0, 0, -1)), 1.2)[0]
        if hit is None:
            return None, []
        pts.append((abs(y - y0), hit.z))
    mx, mz = sum(p[0] for p in pts) / count, sum(p[1] for p in pts) / count
    k = sum((p[0] - mx) * (p[1] - mz) for p in pts) / sum((p[0] - mx) ** 2 for p in pts)
    return math.degrees(math.atan(k)), [b[1] - a[1] for a, b in zip(pts, pts[1:])]


def column(c, x, y):
    """(x, y) düşey çizgisinin collider kutusu içinde kalan z aralığı; dokunmuyorsa None."""
    if abs(x - c['center'][0]) > c['size'][0] / 2:
        return None
    a = math.radians(c['rotation_x_deg'])
    dy, lo, hi = y - c['center'][1], -1e9, 1e9
    # Yerel y = dy·cos + dz·sin, yerel z = -dy·sin + dz·cos
    for base, k, half in ((dy * math.cos(a), math.sin(a), c['size'][1] / 2), (-dy * math.sin(a), math.cos(a), c['size'][2] / 2)):
        if abs(k) < 1e-9:
            if abs(base) > half:
                return None
            continue
        p, q = sorted(((-half - base) / k, (half - base) / k))
        lo, hi = max(lo, p), min(hi, q)
    return None if lo > hi else (c['center'][2] + lo, c['center'][2] + hi)


def walk(colliders, path, z, step=.002):
    """Yol boyunca yürünebilir yüzeyi izler: (en büyük yatay boşluk, en büyük kot sıçraması, son kot)."""
    ground = [c for c in colliders if c['kind'] in ('floor', 'ramp')]
    gap = worst = jump = 0
    where = None
    for a, b in zip(path, path[1:]):
        n = max(1, round(math.dist(a, b) / step))
        for i in range(n + 1):
            x, y = a[0] + (b[0] - a[0]) * i / n, a[1] + (b[1] - a[1]) * i / n
            tops = [s[1] for s in (column(c, x, y) for c in ground) if s and abs(s[1] - z) < .06]
            if tops:
                jump, z, gap = max(jump, abs(max(tops) - z)), max(tops), 0
            else:
                gap += math.dist(a, b) / n
                if gap > worst:
                    worst, where = gap, (round(x, 3), round(y, 3), round(z, 3))
    return worst, jump, z, where


def main():
    meta = json.loads((OUT / 'yangin_apartman_meta.json').read_text(encoding='utf-8'))
    marks = json.loads((OUT / 'markers.json').read_text(encoding='utf-8'))
    stats = json.loads((OUT / 'stats.json').read_text(encoding='utf-8'))
    rt.reset_scene()
    items, module_tris, colors, geometry = {}, {}, {}, []
    for mod in MODULES:
        path = OUT / f'{P}{mod}.fbx'
        check(f'FBX var: {mod}', path.exists())
        if not path.exists():
            continue
        check(f'FBX stats ile aynı: {mod}', rt.file_sha256(path) == stats['fbx_sha256'].get(path.name))
        before = set(bpy.data.objects)
        bpy.ops.import_scene.fbx(filepath=str(path), use_custom_normals=False)
        new = sorted((o for o in bpy.data.objects if o not in before), key=lambda o: o.name)
        bpy.context.view_layer.update()
        n = 0
        want = meta['modules'][mod]['objects']
        check(f'obje adları: {mod}', [o.name for o in new] == sorted(want), len(new))
        for o in new:
            tris = world_tris(o)
            items[o.name] = tris
            n += len(tris)
            check(f'{o.name}: üçgen, ölçek, pivot, alan', len(tris) == want[o.name]['triangles'] == stats['object_triangles'][o.name]
                  and all(len(p.vertices) == 3 for p in o.data.polygons) and not o.modifiers
                  and all(abs(s - 1) < 1e-4 for s in o.matrix_world.to_scale())
                  and (o.matrix_world.translation - Vector(want[o.name]['pivot_m'])).length < 2e-4
                  and all((t[1] - t[0]).cross(t[2] - t[0]).length / 2 > 1e-10 for t, _ in tris), len(tris))
            for m in o.data.materials:
                shader = m.node_tree.nodes.get('Principled BSDF')
                colors[m.name.split('.')[0]] = tuple(shader.inputs['Base Color'].default_value)[:3]
        module_tris[mod] = n

    # Bütçe
    T = module_tris
    shells = T['Shell_F0'] + T['Shell_F1'] + T['Shell_F2']
    for name, value, limit in (('üç iç kat', shells, 27000), ('3. kat + çatı', T['Shell_F3'] + T['Roof'], 5000), ('cephe', T['Facade'], 10000),
                               ('iki merdiven', T['Stairs'] + T['FireEscape'], 8000), ('sokak', T['Street'], 8000),
                               ('oynanabilir alan', sum(v for k, v in T.items() if k != 'Backdrop'), 60000), ('arka plan', T['Backdrop'], 30000)):
        check(f'bütçe {name}', 0 < value <= limit, f'{value} / {limit}')
    # Renk
    bad = [k for k, v in meta['materials'].items() if k not in colors or max(abs(a - b) for a, b in zip(colors[k], rt.hex_to_linear(v))) > .004]
    check('materyal renkleri = hex lineer', not bad and set(colors) == set(meta['materials']), bad or len(colors))

    inside = {k: v for k, v in items.items() if '_Shell_' in k or '_Stairs_' in k}
    house = {k: v for k, v in items.items() if not any(s in k for s in ('Backdrop', 'Street', '_Door_'))}
    walls = tree_of([t for k, l in items.items() if '_Shell_' in k for t in l])
    tree = tree_of([t for l in house.values() for t in l])
    allpts = [p for k, l in items.items() if '_Shell_' in k for t, _ in l for p in t]
    near('bina X', max(p.x for p in allpts) - min(p.x for p in allpts), WIDTH, .002)
    near('bina Y', max(p.y for p in allpts) - min(p.y for p in allpts), DEPTH, .002)
    near('ön cephe Y=0', min(p.y for p in allpts), 0, .001)
    mid = (COR0 + COR1) / 2
    for f in range(3):
        z = f * STEP
        for x in ((4.2, 5.8) if f == 0 else (-5.8, -4.2, 4.2, 5.8)):
            near(f'kat {f} koridor genişliği x={x}', span(walls, (x, mid, z + 1.5), (0, 1, 0)), CORRIDOR)
        near(f'kat {f} tavan altı', span(walls, (4.0, mid, z + 1.5), (0, 0, 1)), CEIL)
        for s in ((1,) if f == 0 else (-1, 1)):
            for tag, y, d in (('salon', COR0 - .075, 4.5), ('yatak', COR1 + .075, 4.4)):
                near(f'kat {f} {tag} kapı eni {s:+}', span(walls, (s * 3, y, z + 1), (1, 0, 0)), 1.1)
                hit = walls.ray_cast(Vector((s * 3, y, z + .5)), Vector((0, 0, 1)), 5)
                near(f'kat {f} {tag} kapı boyu {s:+}', hit[3] + .5 if hit[0] else None, 2.05)
                yc = .25 + d / 2 if tag == 'salon' else REAR0 + d / 2
                near(f'kat {f} {tag} derinlik {s:+}', span(walls, (s * 5.2, yc, z + 2.6), (0, 1, 0)), d)
                near(f'kat {f} {tag} genişlik {s:+}', span(walls, (s * 4, yc, z + 2.6), (1, 0, 0)), 4.5)
            if f:
                near(f'kat {f} balkon kapısı {s:+}', span(walls, (s * 4, .125, z + 1), (1, 0, 0)), 1.0)
        near(f'kat {f} yangın çıkışı eni', span(walls, (6.375, mid, z + 1), (0, 1, 0)), 1.0)
        near(f'kat {f} merdiven boşluğu', span(walls, (0, 9, z + 1.4), (1, 0, 0)), 3.2)
    near('giriş eni', span(walls, (0, .125, 1), (1, 0, 0)), 1.6)
    # Kapı ve koridor boyunca engel: oyuncu kapsülü (r 0,30) geçişi, kabuk + merdiven + cephe
    stuck = []
    clear = tree_of([t for k, l in house.items() if 'Roof' not in k for t in l])
    for f in range(3):
        z = f * STEP
        lines = [((-5.7 if f else -1.2, mid), (5.7, mid)), ((0, .9), (0, mid)), ((5.7, mid), (7.0, mid))]
        for s in ((1,) if f == 0 else (-1, 1)):
            lines += [((s * 3, 2.5), (s * 3, 9.5))] + ([((s * 4, 2), (s * 4, -.6))] if f else [])
        if f == 0:
            lines.append(((0, 1), (0, -1)))
        for a, b in lines:
            n = max(2, int(math.dist(a, b) / .1))
            for i in range(n + 1):
                q = Vector((a[0] + (b[0] - a[0]) * i / n, a[1] + (b[1] - a[1]) * i / n, 0))
                for h in (.45, .9, 1.4):
                    hit = clear.find_nearest(q + Vector((0, 0, z + h)), .30)
                    if hit[0] is not None:
                        stuck.append((f, [round(v, 2) for v in q], h))
    check('kapı/koridor yolları açık (r 0,30)', not stuck, stuck[:4])

    # Eğimler: mesh basamakları ve collider
    y1 = COR1 + RUN
    for f in (0, 1):
        z = f * STEP
        for tag, x, a, b, za, zb in (('sağ', .85, COR1, y1, z, z + RISE), ('sol', -.85, y1, COR1, z + RISE, z + STEP)):
            deg, steps = slope_of(tree_of(items[f'{P}Stairs_F{f}']), x, a, b, (za, zb))
            near(f'merdiven {f} {tag} eğim', deg, 30, .1)
            check(f'merdiven {f} {tag} rıht ≤0,18', steps and max(steps) <= .18 and min(steps) > .17, round(max(steps or [9]), 4))
        near(f'merdiven {f} sahanlık derinliği', y1 and BACK - y1, LANDING, .003)
        hit = tree.ray_cast(Vector((0, 11, z + RISE + .5)), Vector((0, 0, -1)), 1)
        near(f'merdiven {f} sahanlık kotu', hit[0].z if hit[0] else None, z + RISE, .002)
    for f in (1, 2):
        t = tree_of(items[f'{P}FireEscape_F{f}'])
        ya, yb, z = ESC0 + 1.3, ESC0 + 1.3 + ESC_RUN, f * STEP
        for tag, x, a, b, za, zb in (('dış', 7.95, yb, ya, z - RISE, z), ('iç', 6.98, ya, yb, z - STEP, z - RISE)):
            deg, _ = slope_of(t, x, a, b, (za, zb))
            near(f'yangın merdiveni {f} {tag} eğim', deg, 32, .1)
    # Baş yüksekliği: kol boyunca 2,3 m
    low = []
    for f in (0, 1):
        for x, a, b, za in ((.85, COR1, y1, f * STEP), (-.85, y1, COR1, f * STEP + RISE)):
            for i in range(20):
                k = (i + .5) / 20
                p = Vector((x, a + (b - a) * k, za + RISE * k + .3))
                hit = tree.ray_cast(p, Vector((0, 0, 1)), 6)
                if hit[0] and hit[3] + .2 < 2.3:
                    low.append((f, x, round(hit[3] + .3, 2)))
    check('merdivende baş yüksekliği ≥2,3', not low, low[:3])
    ramps = [c for c in marks['colliders'] if c['kind'] == 'ramp']
    check('rampa collider 8 adet, hepsi ≤33°', len(ramps) == 8 and all(abs(c['rotation_x_deg']) <= 33 for c in ramps), sorted({abs(c['rotation_x_deg']) for c in ramps}))
    check('rampa açıları 30° ve 32°', all(min(abs(abs(c['rotation_x_deg']) - 30), abs(abs(c['rotation_x_deg']) - 32)) < .02 for c in ramps))
    check('iç kol 1,5 / yangın kolu ≥0,9', all(abs(c['size'][0] - (FLIGHT_W if 'Stair' in c['name'] else ESC_W)) < .002 for c in ramps))
    roof = [p for t, _ in items[P + 'Roof'] for p in t]
    gable = [p for t, m in items[P + 'Roof'] for p in t if abs(p.x - 6.5) < 1e-3 and 'Plaster' in m]
    near('mahya (kalkan tepesi)', max(p.z for p in gable), RIDGE, .01)
    check('çatı saçağı 12,8 çevresinde', min(p.z for p in roof) > EAVES - .6, round(min(p.z for p in roof), 2))

    # Yürünen collider zinciri kesintisiz mi: iç merdiven, yangın merdiveni, balkon ve kapı eşikleri
    y1, ya, yb = COR1 + RUN, ESC0 + 1.3, ESC0 + 1.3 + ESC_RUN
    routes = []
    for off in (-.5, 0, .5):
        for f in (0, 1):
            r, l = .85 + off, -.85 + off
            routes.append((f'iç merdiven F{f} {off:+}', [(r, mid), (r, y1 + .9), (l, y1 + .9), (l, mid)], f * STEP, (f + 1) * STEP))
        for f in (1, 2):
            o, i = 7.95 + off * .7, 6.98 + off * .7
            routes.append((f'yangın merdiveni F{f} {off:+}', [(5.5, mid + off * .7), (o, mid + off * .7), (o, yb + .5), (i, yb + .5), (i, mid)], f * STEP, (f - 1) * STEP))
            routes += [(f'balkon F{f} {s:+} {off:+}', [(s * 4 + off * .8, 2), (s * 4 + off * .8, -1.05)], f * STEP, f * STEP) for s in (-1, 1)]
        routes.append((f'zemin çıkışı {off:+}', [(5.5, mid + off * .7), (7.0, mid + off * .7)], 0, 0))
        routes.append((f'giriş {off:+}', [(off, 1), (off, -1)], 0, 0))
    bad, gaps, jumps = [], [], []
    for name, path, z0, z1 in routes:
        gap, jump, z, where = walk(marks['colliders'], path, z0)
        gaps.append(gap)
        jumps.append(jump)
        if gap > .01 or jump > .02 or abs(z - z1) > .01:
            bad.append((name, round(gap, 3), round(jump, 3), where))
    check('yürünen collider boşluğu ≤1 cm, sıçrama ≤2 cm', not bad, bad or f'{len(routes)} yol, en büyük boşluk {max(gaps):.3f}, sıçrama {max(jumps):.3f}')
    intrude = set()                            # korkuluk kutuları ara sahanlığın içine taşmamalı
    for f in (1, 2):
        z = f * STEP - RISE
        for c in (c for c in marks['colliders'] if c['kind'] == 'rail'):
            for i in range(24):
                for j in range(12):
                    s = column(c, 6.55 + 1.77 * i / 23, yb + .02 + .90 * j / 11)
                    if s and s[0] < z + 1.5 and s[1] > z + .02:
                        intrude.add(c['name'])
    check('yangın merdiveni ara sahanlığı boş', not intrude, sorted(intrude))

    # Collider kutuları mesh ile uyuşuyor mu: kapı boşluğunda duvar collider'ı olmamalı
    def blocked(p, kinds=('wall', 'floor', 'rail', 'prop')):
        return [c['name'] for c in marks['colliders'] if c['kind'] in kinds and not c['rotation_x_deg']
                and all(abs(p[i] - c['center'][i]) < c['size'][i] / 2 - 1e-4 for i in range(3))]
    doors = marks['doors']
    bad = []
    for d in doors:
        w = {'Room': 1.1, 'Entry': .8, 'Exit': 1.0, 'Balcony': 1.0}[d['leaf'].split('_')[-1]]
        a = math.radians(d['yaw_deg'])
        p = [d['position'][0] + math.cos(a) * w / 2, d['position'][1] + math.sin(a) * w / 2, d['position'][2] + 1]
        if blocked(p) or clear.find_nearest(Vector(p), .2)[0] is not None:
            bad.append((d['name'], blocked(p)))
    check('kapı kanatları boşluğun ortasında', not bad and len(doors) == 19, bad or len(doors))
    leafs = {d['leaf'] for d in doors}
    check('kapı kanadı objeleri var', leafs <= set(items), sorted(leafs))

    # İşaretler
    m = marks['markers']
    fire = {k: v for k, v in m.items() if k.startswith('FireNode_')}
    res = {k: v for k, v in m.items() if k.startswith('Resident_')}
    check('FireNode 21 (5+8+8)', [sum(v['floor'] == f for v in fire.values()) for f in range(3)] == [5, 8, 8], len(fire))
    check('Resident 7', sorted(res) == [f'Resident_{i:02}' for i in range(1, 8)])
    check('diğer işaretler', {'FireStart', 'Trampoline', 'Hydrant', 'PlayerSpawn', 'DeliveryArea', 'Minivan', 'Ambulance'} <= set(m))
    names = {d['name'] for d in doors}
    sym = all(any(b['node'] == k for b in fire[e['node']]['neighbours']) for k, v in fire.items() for e in v['neighbours'])
    seen, todo = set(), [m['FireStart']['node']]
    while todo:
        k = todo.pop()
        if k not in seen:
            seen.add(k)
            todo += [e['node'] for e in fire[k]['neighbours']]
    check('komşuluk simetrik ve bağlı, kapı adları geçerli', sym and len(seen) == 21 and all(e.get('door', next(iter(names))) in names for v in fire.values() for e in v['neighbours']), len(seen))
    check('FireStart 2. kat B salon', fire[m['FireStart']['node']]['room'] == 'B_Salon' and m['FireStart']['floor'] == 2)
    check('branda ölçüsü', m['Trampoline']['position'] == [-4.0, -2.9, 0] and m['Trampoline']['diameter'] == 3.0 and m['Trampoline']['rim_height'] == .8)
    check('teslim alanı', m['DeliveryArea']['bounds']['min'][:2] == [6, -11] and m['DeliveryArea']['bounds']['max'][:2] == [12, -6])
    bad = []
    for k, v in {**fire, **res}.items():
        p = Vector(v['position'])
        hit = tree.ray_cast(p + Vector((0, 0, .5)), Vector((0, 0, -1)), 1)
        if hit[0] is None or abs(hit[0].z - p.z) > .01 or blocked([p.x, p.y, p.z + .8]):
            bad.append((k, None if hit[0] is None else round(hit[0].z - p.z, 3)))
    check('FireNode ve Resident döşemede, duvar dışında', not bad, bad)
    tr = Vector((*m['Trampoline']['position'][:2], .8))
    hits = [c['name'] for c in marks['colliders'] if c['kind'] == 'prop' and math.hypot(max(0, abs(tr.x - c['center'][0]) - c['size'][0] / 2), max(0, abs(tr.y - c['center'][1]) - c['size'][1] / 2)) < 1.5]
    check('brandanın yeri boş', not hits, hits)

    # Görsel sağlık
    zf = zfight(items)
    check('z-fight yok (aynı düzlemde farklı renk)', not zf, zf[:12] if zf else '')
    inner = []                                 # arka plan evleri bina içine girmesin
    for k, l in items.items():
        if 'Backdrop' in k:
            inner += [k for t, _ in l for p in t if abs(p.x) < 6.49 and .01 < p.y < 12.09 and p.z > .01]
    check('arka plan binaya girmiyor', not inner, len(inner))

    h = stats['build_history'][-2:]
    check('son iki build aynı geometri', len(h) == 2 and h[0]['geometry_sha256'] == h[1]['geometry_sha256'] == meta['geometry_sha256'], [e['geometry_sha256'][:12] for e in h])
    check('kaynak hash güncel', stats['last_build']['source_sha256'] == rt.source_digest(Path(__file__).with_name('build_yangin_apartman.py')))
    rounds = sorted((OUT / 'renders').glob('round_*'))
    check('en az bir görsel tur', len(rounds) >= 1, [r.name for r in rounds])
    for v in VIEWS:
        path = rounds[-1] / f'{v}.png' if rounds else OUT / 'yok'
        if not path.exists():
            check(f'render {v}', False, 'yok')
            continue
        img = bpy.data.images.load(str(path), check_existing=False)
        px = img.pixels[:]
        mean = sum(px[i] + px[i + 1] + px[i + 2] for i in range(0, len(px), 4 * 97)) / (3 * len(range(0, len(px), 4 * 97)))
        check(f'render {v}', mean > .12, f'parlaklık {mean:.2f}')
        bpy.data.images.remove(img)
    print('TRIANGLES', module_tris)


ok = False
try:
    main()
    ok = all(r['ok'] for r in ROWS)
except Exception:
    traceback.print_exc()
(Path(tempfile.gettempdir()) / 'verify_yangin_apartman_report.json').write_text(json.dumps(ROWS, indent=1, ensure_ascii=False), encoding='utf-8')
print(f'{sum(r["ok"] for r in ROWS)}/{len(ROWS)} denetim geçti')
print('VERIFY OK' if ok else 'VERIFY FAILED', flush=True)
sys.exit(0 if ok else 1)

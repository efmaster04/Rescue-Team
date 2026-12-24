"""Blender 5.2: Yangın bölümü mekânı (4 katlı apartman + sokak), parametrik ve deterministik.

blender -b --factory-startup --python-exit-code 1 --python tools/blender/build_yangin_apartman.py -- [--no-render] [--round N]
        [--variant A|B] [--views sokak,on,...]
Varsayılan ölçü B'dir. A ölçüsü Export/YanginApartman/variant_A/ altına yazılır.
Eksen: X cephe boyunca (bina ortası 0), -Y sokak, +Y arka, zemin kat döşemesi ve kaldırım Z = 0.
"""
import math
import random
import sys
import time
from pathlib import Path

import bpy
from mathutils import Matrix, Vector

sys.path.insert(0, str(Path(__file__).resolve().parent))
import rt_common as rt

ASSET = 'SM_YanginApartman'
SEED = 241226

# ---------------------------------------------------------------- ölçüler (kaynak: ArtSource/YanginApartman/brief.md)
VARIANTS = {
    'A': dict(step=2.8, corridor=1.9, rear=4.0, flight=1.4, risers=8),
    'B': dict(step=3.2, corridor=2.4, rear=4.4, flight=1.5, risers=9),
}
COMMON = dict(outer=.25, inner=.15, slab=.25, room_w=4.5, well_w=3.2, front_d=4.5, stair_deg=30., escape_deg=32., roof_deg=20.,
              door_w=1.1, door_h=2.05, entry_w=1.6, entry_h=2.1, exit_w=1.0, balcony_door_w=1.0, balcony_w=2.4, balcony_d=1.2,
              balcony_rail=.8, balcony_x=4.0, escape_flight=.9, escape_door_landing=1.3, escape_mid_landing=1.0, escape_out=1.9,
              trampoline=(-4.0, -2.9), trampoline_d=3.0, trampoline_h=.8, sidewalk=5.0, road=7.0, curb=.12,
              play_x=(-13.0, 14.0), play_y0=-12.0, play_back=2.0)


class Dim:
    """Tablodan türeyen bütün ölçüler; geometri yalnız buradan okur."""

    def __init__(self, name):
        self.name = name
        self.__dict__.update(COMMON)
        self.__dict__.update(VARIANTS[name])
        self.half = self.step / 2
        self.well = self.well_w / 2                              # merdiven boşluğu yarım eni
        self.room0 = self.well + self.inner                      # oda iç kenarı
        self.room1 = self.room0 + self.room_w                    # oda dış kenarı
        self.W = self.room1 + self.outer                         # bina yarım eni
        self.D = 2 * self.outer + self.front_d + self.corridor + self.rear + 2 * self.inner
        self.cor0 = self.outer + self.front_d + self.inner
        self.cor1 = self.cor0 + self.corridor
        self.rear0 = self.cor1 + self.inner
        self.back = self.D - self.outer                          # arka duvarın iç yüzü
        self.run = self.half / math.tan(math.radians(self.stair_deg))
        self.stair1 = self.cor1 + self.run
        self.landing = self.back - self.stair1
        self.riser, self.tread = self.half / self.risers, self.run / self.risers
        self.ceil = self.step - self.slab
        self.mid = (self.cor0 + self.cor1) / 2
        self.esc_run = self.half / math.tan(math.radians(self.escape_deg))
        self.esc0 = self.mid - self.escape_door_landing / 2
        self.esc1 = self.esc0 + self.escape_door_landing         # kapı sahanlığı bitişi
        self.esc2 = self.esc1 + self.esc_run
        self.esc3 = self.esc2 + self.escape_mid_landing
        self.eaves = 4 * self.step
        self.ridge = self.eaves + self.D / 2 * math.tan(math.radians(self.roof_deg))
        self.play_y1 = self.D + self.play_back

    def table(self):
        return {k: (round(v, 4) if isinstance(v, float) else v) for k, v in self.__dict__.items()}


# ---------------------------------------------------------------- renkler (hex, sRGB)
PALETTE = {
    'PlasterOrange': '#C27753', 'PlasterOrangeDark': '#AF6242', 'PlasterCream': '#E3CDA9', 'PlasterCreamDark': '#D0B48E',
    'PlasterOchre': '#DAAE74', 'PlasterSand': '#DCC7A4', 'PlasterRose': '#CB8D70', 'Stone': '#D0BC9E', 'StoneDark': '#B39C82',
    'Brick': '#BD866A', 'Roof1': '#B4694B', 'Roof2': '#C27A58', 'Roof3': '#9A573E',
    'Shutter': '#46684C', 'ShutterDark': '#34503B', 'ShutterBrown': '#75573F', 'Iron': '#3D3F46', 'IronLight': '#565A63',
    'Wood': '#8E6545', 'WoodDark': '#644836', 'AwningRed': '#CC5E4C', 'AwningWhite': '#F4E8D2', 'AwningTeal': '#4E8E85',
    'Glass': '#A9CBD4', 'GlassDark': '#46535C', 'Curtain': '#EFE3CD', 'LampGlass': '#FFE2A6',
    'Cobble1': '#A3907E', 'Cobble2': '#9A8776', 'Cobble3': '#AC9986', 'Cobble4': '#8F7D6D',
    'Pave1': '#C3B09A', 'Pave2': '#BAA691', 'Pave3': '#CBB9A3', 'Curb': '#D6C8B2', 'Soil': '#6B4C36', 'Grass': '#94A066',
    'Leaf': '#749A4C', 'LeafLight': '#8FB05C', 'LeafDark': '#5A7D44', 'Trunk': '#7C5536', 'Terracotta': '#BE7350', 'Flower': '#DB5A52',
    'ClothBlue': '#4F7FA8', 'ClothYellow': '#E8BC52', 'ClothPink': '#DE8078', 'ClothWhite': '#F3EBDC',
    'Hydrant': '#C8443A', 'Hill': '#B7A98B', 'Steel': '#A9ACAE', 'BinGreen': '#48705A',
    'WallSalon': '#E8CFA6', 'WallBed': '#B9CCC8', 'WallHall': '#EDE1CB', 'WallHallLow': '#A8B398', 'Trim': '#F6EBD6', 'Ceiling': '#F3E9D7',
    'WoodFloor1': '#B99270', 'WoodFloor2': '#AC8564', 'BedFloor1': '#A5866A', 'BedFloor2': '#9A7B60', 'TileA': '#E2D0B2', 'TileB': '#CFA788',
    'StairTop': '#D8C4A4', 'StairRiser': '#C0A88A', 'WallCut': '#6B5648', 'ClosedCut': '#9C8C7C',
    'DoorGreen': '#5F7348', 'DoorWood': '#9C6C49', 'DoorExit': '#B4584A',
}
OVERRIDES = {'Glass': dict(roughness=.15, specular=.5, alpha=.38), 'GlassDark': dict(roughness=.25, specular=.4),
             'Iron': dict(roughness=.55), 'IronLight': dict(roughness=.5), 'Steel': dict(roughness=.4)}
# İsli duvar / yanık kapı: geometri değişmez, Unity aynı slot'a bu rengi basar.
SOOT_VARIANTS = {'WallSalon': '#6A5B4B', 'WallBed': '#565B59', 'WallHall': '#6D6457', 'WallHallLow': '#4E5145', 'Trim': '#716759', 'Ceiling': '#4A443D',
                 'WoodFloor1': '#5A4431', 'WoodFloor2': '#4F3B2A', 'BedFloor1': '#4F3E30', 'BedFloor2': '#473729',
                 'DoorWood': '#3E2C20', 'PlasterCream': '#8A7761', 'PlasterOrange': '#77432C'}
MATS = {}
OBJECTS = {}      # modül adı -> obje listesi
COLLIDERS = []
FLOOR_TAGS = {}   # obje adı -> kat (kesit görünümü için)

BOX_FACES = {'x-': (0, 3, 7, 4), 'x+': (1, 2, 6, 5), 'y-': (0, 1, 5, 4), 'y+': (2, 3, 7, 6), 'z-': (0, 1, 2, 3), 'z+': (4, 5, 6, 7)}
BOX_NORMAL = {'x-': (-1, 0, 0), 'x+': (1, 0, 0), 'y-': (0, -1, 0), 'y+': (0, 1, 0), 'z-': (0, 0, -1), 'z+': (0, 0, 1)}


class Geo:
    """Materyalli üçgen toplayıcı. face() yönü istenen normale göre kendisi çevirir."""

    def __init__(self, name, seed=0):
        self.name = name
        self.v, self.f, self.m = [], [], []
        self.xf = Matrix.Identity(4)
        self.rng = random.Random(f'{SEED}/{name}/{seed}')

    def face(self, pts, mat, n):
        pts = [Vector(p) for p in pts]
        area = Vector((0, 0, 0))
        for i, p in enumerate(pts):
            area += p.cross(pts[(i + 1) % len(pts)])
        if area.length < 2e-6:
            return
        if area.dot(Vector(n)) < 0:
            pts.reverse()
        base = len(self.v)
        self.v.extend(tuple(self.xf @ p) for p in pts)
        for i in range(1, len(pts) - 1):
            if (pts[i] - pts[0]).cross(pts[i + 1] - pts[0]).length > 1e-6:
                self.f.append((base, base + i, base + i + 1))
                self.m.append(mat)

    def hexa(self, p, mat, skip='', mats=None):
        """p: alt 4 + üst 4 köşe (box sırası). Yüz yönü ağırlık merkezinden dışarı."""
        p = [Vector(q) for q in p]
        c = sum(p, Vector()) / 8
        for key, idx in BOX_FACES.items():
            if key in skip.split():
                continue
            q = [p[i] for i in idx]
            self.face(q, (mats or {}).get(key, mat), sum(q, Vector()) / 4 - c)

    def box(self, x0, x1, y0, y1, z0, z1, mat, skip='', mats=None):
        x0, x1 = min(x0, x1), max(x0, x1)
        y0, y1 = min(y0, y1), max(y0, y1)
        z0, z1 = min(z0, z1), max(z0, z1)
        p = [(x0, y0, z0), (x1, y0, z0), (x1, y1, z0), (x0, y1, z0), (x0, y0, z1), (x1, y0, z1), (x1, y1, z1), (x0, y1, z1)]
        for key, idx in BOX_FACES.items():
            if key not in skip.split():
                self.face([p[i] for i in idx], (mats or {}).get(key, mat), BOX_NORMAL[key])

    def beam(self, a, b, w, h, mat, caps=True):
        """a-b doğrultusunda dikdörtgen kesitli çubuk (w yatay, h dik)."""
        a, b = Vector(a), Vector(b)
        d = (b - a).normalized()
        side = d.cross(Vector((0, 0, 1)))
        side = Vector((1, 0, 0)) if side.length < 1e-4 else side.normalized()
        up = side.cross(d).normalized()
        ring = [(-1, -1), (1, -1), (1, 1), (-1, 1)]
        pa = [a + side * w / 2 * s + up * h / 2 * t for s, t in ring]
        pb = [b + side * w / 2 * s + up * h / 2 * t for s, t in ring]
        for i in range(4):
            j = (i + 1) % 4
            self.face([pa[i], pa[j], pb[j], pb[i]], mat, (pa[i] + pa[j]) / 2 - a)
        if caps:
            self.face(pa, mat, -d)
            self.face(pb, mat, d)

    def lathe(self, center, profile, mat, n=8, cap=True, mats=None):
        """profile: (yarıçap, z) listesi; dönel gövde."""
        cx, cy, cz = center
        rings = [[(cx + r * math.cos(2 * math.pi * (i + .5) / n), cy + r * math.sin(2 * math.pi * (i + .5) / n), cz + z) for i in range(n)] for r, z in profile]
        for k in range(len(rings) - 1):
            (r0, z0), (r1, z1) = profile[k], profile[k + 1]
            for i in range(n):
                j = (i + 1) % n
                a = 2 * math.pi * (i + 1) / n
                nrm = Vector((math.cos(a) * (z1 - z0), math.sin(a) * (z1 - z0), r0 - r1))
                self.face([rings[k][i], rings[k][j], rings[k + 1][j], rings[k + 1][i]], mats[k] if mats else mat, nrm)
        if cap:
            self.face(rings[0], mats[0] if mats else mat, (0, 0, -1))
            self.face(rings[-1], mats[-1] if mats else mat, (0, 0, 1))

    def blob(self, center, size, mats, sub=1, jitter=.10):
        """Fasetli yaprak kümesi: bölünmüş ikosahedron; üst yüzler açık, alt yüzler koyu."""
        t = (1 + 5 ** .5) / 2
        vs = [Vector(v).normalized() for v in [(-1, t, 0), (1, t, 0), (-1, -t, 0), (1, -t, 0), (0, -1, t), (0, 1, t), (0, -1, -t), (0, 1, -t),
                                               (t, 0, -1), (t, 0, 1), (-t, 0, -1), (-t, 0, 1)]]
        fs = [(0, 11, 5), (0, 5, 1), (0, 1, 7), (0, 7, 10), (0, 10, 11), (1, 5, 9), (5, 11, 4), (11, 10, 2), (10, 7, 6), (7, 1, 8),
              (3, 9, 4), (3, 4, 2), (3, 2, 6), (3, 6, 8), (3, 8, 9), (4, 9, 5), (2, 4, 11), (6, 2, 10), (8, 6, 7), (9, 8, 1)]
        for _ in range(sub):
            cache, out = {}, []

            def midpoint(a, b):
                key = (min(a, b), max(a, b))
                if key not in cache:
                    vs.append(((vs[a] + vs[b]) / 2).normalized())
                    cache[key] = len(vs) - 1
                return cache[key]
            for a, b, c in fs:
                ab, bc, ca = midpoint(a, b), midpoint(b, c), midpoint(c, a)
                out += [(a, ab, ca), (b, bc, ab), (c, ca, bc), (ab, bc, ca)]
            fs = out
        c = Vector(center)
        pts = [c + Vector((v.x * size[0], v.y * size[1], v.z * size[2])) * (1 + self.rng.uniform(-jitter, jitter)) for v in vs]
        for f in fs:
            mid = sum((pts[i] for i in f), Vector()) / 3 - c
            up = mid.normalized().z
            self.face([pts[i] for i in f], mats[0] if up > .45 else mats[1] if up > -.25 else mats[2], mid)

    def finish(self, module, location=(0, 0, 0), floor=None):
        used = sorted(set(self.m))
        mesh = bpy.data.meshes.new(self.name)
        mesh.from_pydata(self.v, [], self.f)
        for m in used:
            mesh.materials.append(MATS[m])
        index = {m: i for i, m in enumerate(used)}
        mesh.polygons.foreach_set('material_index', [index[m] for m in self.m])
        mesh.update()
        obj = bpy.data.objects.new(self.name, mesh)
        bpy.context.collection.objects.link(obj)
        obj.location = location
        if module:
            OBJECTS.setdefault(module, []).append(obj)
            FLOOR_TAGS[obj.name] = floor
        return obj


class Frame:
    """Duvar yüzü yerel ekseni: (u boyunca, dışarı o, yukarı z). Cephe elemanları bununla kurulur."""

    def __init__(self, geo, origin, u, n):
        self.g, self.o, self.u, self.n = geo, Vector(origin), Vector(u), Vector(n)

    def p(self, u, o, z):
        return self.o + self.u * u + self.n * o + Vector((0, 0, z))

    def box(self, u0, u1, o0, o1, z0, z1, mat, back=False, **kw):
        a, b = self.p(u0, o0, z0), self.p(u1, o1, z1)
        # Duvara yapışan arka yüz varsayılan olarak yazılmaz.
        skip = kw.pop('skip', '')
        if not back:
            key = ('x' if abs(self.n.x) > .5 else 'y') + ('-' if (self.n.x + self.n.y) > 0 else '+')
            skip = (skip + ' ' + key).strip()
        self.g.box(a.x, b.x, a.y, b.y, a.z, b.z, mat, skip=skip, **kw)

    def poly(self, pts, o0, o1, mat, side=None):
        """Dışbükey çokgen levha: (u,z) listesi."""
        c = sum((self.p(u, o1, z) for u, z in pts), Vector()) / len(pts)
        self.g.face([self.p(u, o1, z) for u, z in pts], mat, self.n)
        for i, (u, z) in enumerate(pts):
            u2, z2 = pts[(i + 1) % len(pts)]
            q = [self.p(u, o0, z), self.p(u2, o0, z2), self.p(u2, o1, z2), self.p(u, o1, z)]
            self.g.face(q, side or mat, (q[2] + q[3]) / 2 - c)


LAP = .01         # yürünen komşu collider'ların birbirine bindirmesi (m)


def collider(name, x0, x1, y0, y1, z0, z1, floor=None, kind='wall'):
    COLLIDERS.append({'name': name, 'kind': kind, 'floor': floor,
                      'center': [round((x0 + x1) / 2, 4), round((y0 + y1) / 2, 4), round((z0 + z1) / 2, 4)],
                      'size': [round(abs(x1 - x0), 4), round(abs(y1 - y0), 4), round(abs(z1 - z0), 4)], 'rotation_x_deg': 0.0})


def ramp_collider(name, x0, x1, ya, za, yb, zb, floor, tread, thick=.2):
    """Düz eğik kutu: üst yüzü basamak ortalarından geçer (hat yarım basamak geri kaydırılır)."""
    if zb < za:
        ya, za, yb, zb = yb, zb, ya, za
    s = 1 if yb > ya else -1
    ya, yb = ya - s * tread / 2, yb - s * tread / 2
    length = math.hypot(yb - ya, zb - za)
    ang = math.atan2(zb - za, abs(yb - ya))
    n = Vector((0, -s * math.sin(ang), math.cos(ang)))
    c = Vector(((x0 + x1) / 2, (ya + yb) / 2, (za + zb) / 2)) - n * thick / 2
    COLLIDERS.append({'name': name, 'kind': 'ramp', 'floor': floor, 'center': [round(v, 4) for v in c],
                      'size': [round(x1 - x0, 4), round(length, 4), thick], 'rotation_x_deg': round(math.degrees(ang) * s, 4)})


# ---------------------------------------------------------------- duvar kurucu
def wall(g, axis, p0, p1, a, b, z0, z1, neg, pos, openings=(), caps=(None, None), base=(False, False), casing=(False, False),
         reveal='Trim', top='WallCut', name=None, floor=None):
    """axis yönünde a..b arası, dik eksende p0..p1 kalınlığında duvar.
    neg/pos: p0 ve p1 yüzünün materyali ya da [(z üst sınırı, materyal), ...] bandı. openings: (u0, u1, zalt, züst, kasa)."""
    def bands(m):
        return [(z1, m)] if isinstance(m, str) else m

    def pt(u, p, z):
        return (u, p, z) if axis == 'x' else (p, u, z)

    nrm = (lambda s: (0, s, 0)) if axis == 'x' else (lambda s: (s, 0, 0))
    along = (lambda s: (s, 0, 0)) if axis == 'x' else (lambda s: (0, s, 0))
    us = sorted({a, b, *[v for o in openings for v in o[:2]]})
    for p, side, sign in ((p0, neg, -1), (p1, pos, 1)):
        if side is None:
            continue
        bs = bands(side)
        zs = sorted({z0, z1, *[v for o in openings for v in o[2:4] if z0 < v < z1], *[z for z, _ in bs if z0 < z < z1]})
        for i in range(len(us) - 1):
            um = (us[i] + us[i + 1]) / 2
            for k in range(len(zs) - 1):
                zm = (zs[k] + zs[k + 1]) / 2
                if any(o[0] < um < o[1] and o[2] < zm < o[3] for o in openings):
                    continue
                mat = next(m for z, m in bs if zm < z)
                g.face([pt(us[i], p, zs[k]), pt(us[i + 1], p, zs[k]), pt(us[i + 1], p, zs[k + 1]), pt(us[i], p, zs[k + 1])], mat, nrm(sign))
    if top:
        g.face([pt(a, p0, z1), pt(b, p0, z1), pt(b, p1, z1), pt(a, p1, z1)], top, (0, 0, 1))
    for u, cap, s in ((a, caps[0], -1), (b, caps[1], 1)):
        if cap:
            lo = z0
            for z, m in bands(cap):
                g.face([pt(u, p0, lo), pt(u, p1, lo), pt(u, p1, z), pt(u, p0, z)], m, along(s))
                lo = z
    for u0, u1, w0, w1, *_ in openings:
        for u, s in ((u0, 1), (u1, -1)):
            g.face([pt(u, p0, w0), pt(u, p1, w0), pt(u, p1, w1), pt(u, p0, w1)], reveal, along(s))
        g.face([pt(u0, p0, w1), pt(u1, p0, w1), pt(u1, p1, w1), pt(u0, p1, w1)], reveal, (0, 0, -1))
        if w0 > z0 + .001:
            g.face([pt(u0, p0, w0), pt(u1, p0, w0), pt(u1, p1, w0), pt(u0, p1, w0)], reveal, (0, 0, 1))

    def slab(u0, u1, q0, q1, lo, hi, mat, skip=''):
        if axis == 'x':
            g.box(u0, u1, q0, q1, lo, hi, mat, skip)
        else:
            g.box(q0, q1, u0, u1, lo, hi, mat, skip.replace('y', 'x'))
    floor_z = z0 if z0 >= 0 and abs(z0 / D.step - round(z0 / D.step)) < 1e-6 else z0 + D.slab
    doors = sorted(o for o in openings if o[2] < floor_z + .01)
    for flag, cas, p, s in ((base[0], casing[0], p0, -1), (base[1], casing[1], p1, 1)):
        hide = 'y+' if s < 0 else 'y-'
        if flag:
            u = a
            for o in doors + [(b, b)]:
                k = .09 if cas and o[0] < b else 0
                if o[0] - k - u > .02:
                    slab(u, o[0] - k, p, p + s * .022, floor_z, floor_z + .13, 'Trim', hide + ' z-')
                u = o[1] + k
        if cas:
            for u0, u1, w0, w1, *_ in openings:
                d = p + s * .035
                door = w0 < floor_z + .01
                slab(u0 - .09, u0, p, d, w0, w1, 'Trim', hide)
                slab(u1, u1 + .09, p, d, w0, w1, 'Trim', hide)
                slab(u0 - .12, u1 + .12, p, d + s * .012, w1, w1 + .10, 'Trim', hide)
                if not door:
                    slab(u0 - .12, u1 + .12, p, d + s * .05, w0 - .07, w0, 'Trim', hide)
    if name:
        edges, u, n = sorted((o[0], o[1], o[2], o[3]) for o in openings), a, 0

        def add(u0, u1, lo, hi, tag):
            box = (u0, u1, p0, p1) if axis == 'x' else (p0, p1, u0, u1)
            collider(f'{name}_{tag}', *box, lo, hi, floor)
        for o in edges:
            if o[0] - u > .001:
                add(u, o[0], z0, z1, f'{n:02}')
                n += 1
            if o[2] > floor_z + .01:
                add(o[0], o[1], z0, o[2], f'sill{n:02}')
                add(o[0], o[1], o[2], o[3], f'window{n:02}')
            add(o[0], o[1], o[3], z1, f'lintel{n:02}')
            u = o[1]
        if b - u > .001:
            add(u, b, z0, z1, f'{n:02}')


def rows(g, x0, x1, y0, y1, z, row, lengths, mats, along='x', n=(0, 0, 1), stagger=True):
    """Düz yüzeyi taş/tahta sıralarına böler: aynı düzlemde, boşluksuz, yalnız renk lekesi."""
    a0, a1, b0, b1 = (x0, x1, y0, y1) if along == 'x' else (y0, y1, x0, x1)
    count = max(1, round((b1 - b0) / row))
    last = None
    for r in range(count):
        q0, q1 = b0 + (b1 - b0) * r / count, b0 + (b1 - b0) * (r + 1) / count
        u = a0
        first = stagger
        while u < a1 - 1e-6:
            w = g.rng.uniform(*lengths)
            if first:
                w *= g.rng.uniform(.4, 1)
                first = False
            e = a1 if a1 - (u + w) < lengths[0] * .5 else u + w
            mat = g.rng.choice(mats)
            if mat == last:
                mat = g.rng.choice(mats)
            last = mat
            pts = [(u, q0, z), (e, q0, z), (e, q1, z), (u, q1, z)]
            g.face(pts if along == 'x' else [(q[1], q[0], z) for q in pts], mat, n)
            u = e


def checker(g, x0, x1, y0, y1, z, size, mats):
    nx, ny = (max(2, 2 * round((b - a) / size / 2)) for a, b in ((x0, x1), (y0, y1)))   # çift sayı: komşu alanlarla dama kesilmez
    for i in range(nx):
        for j in range(ny):
            a, b = x0 + (x1 - x0) * i / nx, x0 + (x1 - x0) * (i + 1) / nx
            c, d = y0 + (y1 - y0) * j / ny, y0 + (y1 - y0) * (j + 1) / ny
            g.face([(a, c, z), (b, c, z), (b, d, z), (a, d, z)], mats[(i + j) % 2], (0, 0, 1))


# ---------------------------------------------------------------- açıklıklar (kabuk ve cephe aynı listeyi kullanır)
def front_openings(f):
    z = f * D.step
    h = D.door_h
    if f == 0:
        return {'left': [(-6.0, -2.35, z, z + 2.3)], 'hall': [(-D.entry_w / 2, D.entry_w / 2, z, z + D.entry_h)], 'right': [(3.2, 4.8, z + .9, z + 2.2)]}
    bx, bw = D.balcony_x, D.balcony_door_w / 2
    right = [(bx - bw, bx + bw, z, z + h)] if f < 3 else [(bx - .65, bx + .65, z + .9, z + 2.2)]
    return {'left': [(-bx - bw, -bx + bw, z, z + h)], 'hall': [(-.65, .65, z + .9, z + 2.2)], 'right': right}


def side_openings(f):
    z = f * D.step
    return {'front': [(1.9, 3.1, z + .9, z + 2.2)], 'cor': [(D.mid - D.exit_w / 2, D.mid + D.exit_w / 2, z, z + D.door_h)], 'rear': []}


def left_openings(f):
    z = f * D.step
    if f < 2:
        return {'front': [], 'cor': [], 'rear': []}
    c = (D.rear0 + D.back) / 2
    return {'front': [(1.9, 3.1, z + .9, z + 2.2)], 'cor': [], 'rear': [(c - .6, c + .6, z + .9, z + 2.2)]}


def back_openings(f):
    z = f * D.step
    beds = [(D.balcony_x - .6, D.balcony_x + .6, z + .9, z + 2.2)]
    left = [(-D.balcony_x - .6, -D.balcony_x + .6, z + .9, z + 2.2)]
    # Ara sahanlık penceresi kat sınırını kesmez; bir üst katın kabuğunda, sahanlığın altında/üstünde kalır.
    well = [] if f == 0 else [(-.55, .55, z + .3, z + D.half - .42)] if f == 1 else [(-.55, .55, z + .9, z + 2.2)]
    return {'left': left if f else [], 'hall': well, 'right': beds}


# ---------------------------------------------------------------- kat kabukları
def make_shell(f):
    g = Geo(f'{ASSET}_Shell_F{f}')
    z, top = f * D.step, f * D.step + D.ceil
    lo = z if f == 0 else z - D.slab          # dış duvar döşeme kalınlığını da örter
    W, w0, r0, r1, dep, o = D.W, D.well, D.room0, D.room1, D.D, D.outer
    px = (D.well + D.room0) / 2               # iç duvar ekseni: renk sınırı duvarın içinde saklanır
    pf, pr = D.cor0 - D.inner / 2, D.cor1 + D.inner / 2
    playable = f < 3
    hall = [(z + 1.0, 'WallHallLow'), (z + 1.06, 'Trim'), (top, 'WallHall')]
    salon, bed = 'WallSalon', 'WallBed'
    closed_left = f == 0
    inner = lambda m: m if playable else 'WallCut'
    N = f'F{f}_'
    fo, so, lf, bo = front_openings(f), side_openings(f), left_openings(f), back_openings(f)
    kw = dict(floor=f)

    def nm(s):
        return N + s if playable else None
    # Dış duvarlar. Turuncu/krem sınırı sol iç duvar ekseninde.
    for key, a, b, ext, mat, caps in (('left', -W, -px, 'PlasterOrange', salon, ('PlasterOrange', None)), ('hall', -px, px, 'PlasterCream', hall, (None, None)),
                                      ('right', px, W, 'PlasterCream', salon, (None, 'PlasterCream'))):
        shut = closed_left and key == 'left'
        wall(g, 'x', 0, o, a, b, lo, top, ext, inner('ClosedCut' if shut else mat), fo[key], caps=caps, base=(False, playable and not shut),
             casing=(False, playable and not shut), name=nm('Front_' + key), **kw)
    for key, a, b, ext, mat, caps in (('left', -W, -px, 'PlasterOrange', bed, ('PlasterOrange', None)), ('hall', -px, px, 'PlasterCream', 'WallHall', (None, None)),
                                      ('right', px, W, 'PlasterCream', bed, (None, 'PlasterCream'))):
        shut = closed_left and key == 'left'
        wall(g, 'x', dep - o, dep, a, b, lo, top, inner('ClosedCut' if shut else mat), ext, bo[key], caps=caps,
             base=(playable and not shut and (key != 'hall' or f == 0), False), casing=(playable and not shut, False), name=nm('Back_' + key), **kw)
    for key, a, b, mat in (('front', o, pf, salon), ('cor', pf, pr, hall), ('rear', pr, dep - o, bed)):
        wall(g, 'y', W - o, W, a, b, lo, top, inner(mat), 'PlasterCream', so[key], base=(playable, False), casing=(playable, False), name=nm('Right_' + key), **kw)
        shut = closed_left
        wall(g, 'y', -W, -W + o, a, b, lo, top, 'PlasterOrange', inner('ClosedCut' if shut else mat), lf[key], base=(False, playable and not shut),
             casing=(False, playable and not shut), name=nm('Left_' + key), **kw)
    # Döşeme altı (alt katın tavanı) ve merdiven boşluğu kenarları
    zb = z - D.slab
    if f:
        rects = [(-r1, r1, o, D.cor1), (w0, r1, D.cor1, D.back), (-r1, -w0, D.cor1, D.back)]
        if f == 3:
            rects = [(-r1, r1, o, D.back)]
        for x0, x1, y0, y1 in rects:
            g.face([(x0, y0, zb), (x1, y0, zb), (x1, y1, zb), (x0, y1, zb)], 'Ceiling', (0, 0, -1))
        if f < 3:
            g.face([(-w0, D.cor1, zb), (w0, D.cor1, zb), (w0, D.cor1, z), (-w0, D.cor1, z)], 'Trim', (0, 1, 0))
            for s in (-1, 1):
                g.face([(s * w0, D.cor1, zb), (s * w0, D.back, zb), (s * w0, D.back, z), (s * w0, D.cor1, z)], 'WallHall', (-s, 0, 0))
    if f == 3:
        g.face([(-r1, o, z), (r1, o, z), (r1, D.back, z), (-r1, D.back, z)], 'ClosedCut', (0, 0, 1))
        g.finish(f'Shell_F{f}', floor=f)
        return
    # Zemin kaplamaları
    wood, bedw = ['WoodFloor1', 'WoodFloor2'], ['BedFloor1', 'BedFloor2']
    for s in (-1, 1):
        if s < 0 and closed_left:
            continue
        x0, x1 = sorted((s * px, s * r1))
        rows(g, x0, x1, o, pf, z, .32, (1.2, 2.4), wood, along='y')
        rows(g, x0, x1, pr, D.back, z, .32, (1.2, 2.4), bedw, along='y')
    tiles = ['TileA', 'TileB']
    checker(g, -px, px, o, pf, z, .6, tiles)
    for a, b in ((-r1, -px), (-px, px), (px, r1)) if f else ((-px, px), (px, r1)):
        checker(g, a, b, pf, D.cor1, z, .6, tiles)
    for s in (-1, 1):                         # kapı eşikleri (koridor kenarı ile oda arası)
        if s < 0 and closed_left:
            continue
        x0, x1 = sorted((s * px, s * r1))
        g.face([(x0, D.cor1, z), (x1, D.cor1, z), (x1, pr, z), (x0, pr, z)], 'TileB', (0, 0, 1))
    if f == 0:
        checker(g, -px, px, D.cor1, D.back, z, .6, tiles)
        g.box(-r1, -r0, o, D.back, D.ceil - .3, D.ceil - .02, 'ClosedCut', skip='x- x+ y- y+ z-')
    if f:
        collider(N + 'Slab_front', -r1, r1, o, D.cor1, zb, z, f, 'floor')
        collider(N + 'Slab_rear_R', w0, r1, D.cor1, D.back, zb, z, f, 'floor')
        collider(N + 'Slab_rear_L', -r1, -w0, D.cor1, D.back, zb, z, f, 'floor')
        if f == 2:
            collider('F3_Slab_ceiling', -r1, r1, o, D.back, 3 * D.step - D.slab, 3 * D.step, 3, 'floor')
    # İç duvarlar
    d0, d1 = 3 - D.door_w / 2, 3 + D.door_w / 2
    for s in (-1, 1):
        tag = 'R' if s > 0 else 'L'
        shut = s < 0 and closed_left
        xa, xb = sorted((s * w0, s * r0))
        wm = lambda room: ((hall, room) if s > 0 else (room, hall))
        for key, ya, yb, room, caps in (('hall', o, D.cor0, salon, (None, hall)), ('well', D.cor1, D.back, bed, (hall, None))):
            n, p = wm('ClosedCut' if shut else room)
            # Koridora bakan uç yüzü: oda kapı duvarıyla aynı düzlemde biter.
            hs = key == 'hall' or f == 0
            bs = (hs, not shut) if s > 0 else (not shut, hs)
            if key == 'well':                  # merdiven boşluğunda kat boya bandı yok (kol eğimiyle çakışırdı)
                n, p = ('WallHall' if s > 0 else n), (p if s > 0 else 'WallHall')
            wall(g, 'y', xa, xb, ya, yb, z, top, n, p, caps=caps, base=bs, name=N + f'Inner_{key}_{tag}', floor=f)
        if shut:                               # zemin katın solu kapalı: koridorun sol ucu düz duvar
            wall(g, 'y', -r0, -w0, D.cor0, D.cor1, z, top, None, hall, base=(False, True), name=N + 'Closed_L', floor=f)
            continue
        x0, x1 = sorted((s * r0, s * r1))
        door = [(min(s * d0, s * d1), max(s * d0, s * d1), z, z + D.door_h)]
        wall(g, 'x', D.cor0 - D.inner, D.cor0, x0, x1, z, top, salon, hall, door, base=(True, True), casing=(True, True), name=N + f'Door_salon_{tag}', floor=f)
        wall(g, 'x', D.cor1, D.cor1 + D.inner, x0, x1, z, top, hall, bed, door, base=(True, True), casing=(True, True), name=N + f'Door_bed_{tag}', floor=f)
        # Koridor aplikleri: iki kapının ortasında, yürüme hattının üstünde
        for y, n in ((D.cor0, 1), (D.cor1, -1)):
            F = Frame(g, (s * 4.7, y, z), (1, 0, 0), (0, n, 0))
            F.box(-.06, .06, 0, .05, 1.72, 1.98, 'Wood')
            F.box(-.1, .1, .05, .19, 1.80, 2.04, 'LampGlass', back=True)
    if f == 0:                                 # iniş kolunun altındaki alçak boşluk kapatılır
        y = D.cor1 + 1.6
        h = D.step - 1.6 * math.tan(math.radians(D.stair_deg)) - .2
        g.box(-w0, .1, y, y + .1, 0, h, 'WallHall', skip='z- x- x+', mats={'z+': 'Trim'})
        F = Frame(g, (-.75, y, 0), (1, 0, 0), (0, -1, 0))
        F.box(-.42, .42, 0, .03, .02, 1.5, 'DoorWood')
        F.box(-.34, .34, .03, .045, .12, 1.4, 'Wood')
        F.box(.24, .30, .045, .08, .74, .80, 'Iron')
        collider('F0_UnderStair', -w0, .1, y, y + .1, 0, h, 0)
    g.finish(f'Shell_F{f}', floor=f)


# ---------------------------------------------------------------- cephe elemanları
AXIS_SKIP = {True: 'x- x+', False: 'y- y+'}      # komşu parçanın örttüğü uç yüzler


def shutter(F, u0, u1, z0, z1, mat='Shutter', dark='ShutterDark', o=.012, slats=7):
    if slats == 0:                             # sade kanat: arka cephe ve arka plan evleri
        F.box(u0, u1, o, o + .05, z0, z1, mat)
        m = (z0 + z1) / 2
        for a, b in ((z0 + .08, m - .03), (m + .03, z1 - .08)):
            F.g.face([F.p(u0 + .06, o + .054, a), F.p(u1 - .06, o + .054, a), F.p(u1 - .06, o + .054, b), F.p(u0 + .06, o + .054, b)], dark, F.n)
        return
    F.box(u0, u1, o, o + .03, z0, z1, dark)
    s = .055
    F.box(u0, u0 + s, o + .03, o + .06, z0, z1, mat)
    F.box(u1 - s, u1, o + .03, o + .06, z0, z1, mat)
    zm = (z0 + z1) / 2
    for a, b in ((z0, z0 + .07), (z1 - .07, z1)):
        F.box(u0 + s, u1 - s, o + .03, o + .055, a, b, mat, skip=AXIS_SKIP[abs(F.u.x) > .5])
    F.g.face([F.p(u0 + s, o + .055, zm - .03), F.p(u1 - s, o + .055, zm - .03), F.p(u1 - s, o + .055, zm + .03), F.p(u0 + s, o + .055, zm + .03)], mat, F.n)
    n = max(2, slats // 2)
    for a, b in ((z0 + .07, zm - .03), (zm + .03, z1 - .07)):
        for i in range(n):
            q0, q1 = a + (b - a) * i / n, a + (b - a) * (i + 1) / n
            pts = [F.p(u0 + s, o + .052, q0 + .01), F.p(u1 - s, o + .052, q0 + .01), F.p(u1 - s, o + .032, q1), F.p(u0 + s, o + .032, q1)]
            F.g.face(pts, mat, F.n)


def flowerbox(F, uc, w, z, o=.05):
    g = F.g
    F.box(uc - w / 2, uc + w / 2, o, o + .24, z, z + .2, 'Terracotta', back=True)
    n = max(3, round(w / .28))
    for i in range(n):
        u = uc - w / 2 + w * (i + .5) / n
        c = F.p(u, o + .12, z + .27)
        r = g.rng.uniform(.11, .15)
        g.blob(c, (r, r, r), ('LeafLight', 'Leaf', 'LeafDark') if i % 2 else ('Flower', 'Leaf', 'LeafDark'), sub=0, jitter=.12)


def window(F, u0, u1, z0, z1, style='open', opaque=False, sill=True, shutters=('Shutter', 'ShutterDark'), sw=.5, box=False, slats=7):
    """Duvardaki boşluğa kasa + cam; dışına panjur, söve ve denizlik."""
    um = (u0 + u1) / 2
    t = .06
    for a, b, c, d in ((u0, u0 + t, z0, z1), (u1 - t, u1, z0, z1), (u0 + t, u1 - t, z1 - t, z1), (u0 + t, u1 - t, z0, z0 + t), (um - .03, um + .03, z0 + t, z1 - t)):
        F.box(a, b, -.17, -.10, c, d, 'Trim', back=True)
    if z1 - z0 > 1.1:
        zc = z0 + (z1 - z0) * .66
        for a, b in ((u0 + t, um - .03), (um + .03, u1 - t)):
            F.box(a, b, -.16, -.11, zc - .02, zc + .02, 'Trim', back=True)
    if opaque:
        F.g.face([F.p(u0, -.145, z0), F.p(u1, -.145, z0), F.p(u1, -.145, z1), F.p(u0, -.145, z1)], 'GlassDark', F.n)
        for a, b in ((u0 + t, u0 + t + (u1 - u0) * .2), (u1 - t - (u1 - u0) * .2, u1 - t)):
            F.g.face([F.p(a, -.139, z0 + t), F.p(b, -.139, z0 + t), F.p(b, -.139, z1 - t), F.p(a, -.139, z1 - t)], 'Curtain', F.n)
    else:
        F.box(u0 + t, u1 - t, -.139, -.131, z0 + t, z1 - t, 'Glass', back=True)
    F.box(u0 - .12, u1 + .12, 0, .06, z1, z1 + .13, 'Stone')
    if sill:
        F.box(u0 - .10, u1 + .10, -.09, .11, z0 - .08, z0 + .012, 'Stone')
    if style == 'open':
        shutter(F, u0 - sw - .03, u0 - .03, z0, z1 - .02, *shutters, slats=slats)
        shutter(F, u1 + .03, u1 + sw + .03, z0, z1 - .02, *shutters, slats=slats)
    elif style == 'grille':
        for i in range(8):
            u = u0 - .04 + (u1 - u0 + .08) * i / 7
            F.box(u - .014, u + .014, .10, .128, z0 - .02, z1 + .02, 'Iron', back=True)
        for zz in (z0 + .12, (z0 + z1) / 2, z1 - .12):
            F.box(u0 - .08, u1 + .08, .128, .15, zz - .02, zz + .02, 'Iron', back=True)
        for u in (u0 - .08, u1 + .04):
            for zz in (z0 + .12, z1 - .12):
                F.box(u, u + .04, 0, .128, zz - .02, zz + .02, 'Iron')
    if box:
        flowerbox(F, um, (u1 - u0) * .95, z0 - .30, .03)


def rail(g, a, b, h, mat='Iron', step=.15, z_bottom=.08, posts=True):
    """Düz yatay korkuluk; a ve b ayak noktaları."""
    a, b = Vector(a), Vector(b)
    up = Vector((0, 0, 1))
    g.beam(a + up * (h - .025), b + up * (h - .025), .06, .05, mat)
    g.beam(a + up * z_bottom, b + up * z_bottom, .035, .03, mat, caps=False)
    n = max(1, round((b - a).length / step))
    for i in range(1, n):
        p = a.lerp(b, i / n)
        g.box(p.x - .011, p.x + .011, p.y - .011, p.y + .011, p.z + z_bottom + .015, p.z + h - .05, mat, skip='z- z+')
    if posts:
        for p in (a, b):
            g.box(p.x - .025, p.x + .025, p.y - .025, p.y + .025, p.z, p.z + h - .05, mat, skip='z- z+')


def pot(g, x, y, z, r=.2, h=.34, plant='bush', scale=1.0):
    g.lathe((x, y, z), [(r * .68, 0), (r * .95, h * .8), (r * 1.08, h * .8), (r * 1.08, h)], 'Terracotta', n=7)
    if plant == 'bush':
        g.blob((x, y, z + h + r * .75 * scale), (r * 1.25 * scale, r * 1.25 * scale, r * 1.2 * scale), ('LeafLight', 'Leaf', 'LeafDark'), sub=0, jitter=.14)
    elif plant == 'cypress':
        g.lathe((x, y, z + h), [(r * .55, 0), (r * 1.15, .22), (r * .95, .6), (r * .5, 1.05), (.02, 1.35)], 'Leaf', n=7,
                mats=['LeafDark', 'Leaf', 'Leaf', 'LeafLight'])
    else:                                      # uzun yapraklı bitki
        for i in range(7):
            a = 2 * math.pi * i / 7 + g.rng.uniform(-.2, .2)
            l, t = r * g.rng.uniform(1.3, 1.9), g.rng.uniform(.45, .7) * scale
            c, s = math.cos(a), math.sin(a)
            base, tip = Vector((x, y, z + h - .02)), Vector((x + c * l, y + s * l, z + h + t))
            mid = base.lerp(tip, .55) + Vector((-s, c, 0)) * .06
            mid2 = base.lerp(tip, .55) - Vector((-s, c, 0)) * .06
            mat = 'LeafLight' if i % 2 else 'Leaf'
            back = Vector((c, s, -.4)) * .012
            g.face([base, mid, tip, mid2], mat, Vector((-c, -s, .6)))
            g.face([base + back, mid + back, tip + back, mid2 + back], mat, -Vector((-c, -s, .6)))


def balcony(g, xc, f, plants):
    z, w, d = f * D.step, D.balcony_w / 2, D.balcony_d
    g.box(xc - w, xc + w, -d, 0, z - .16, z, 'Stone', skip='y+')
    g.box(xc - w + .1, xc + w - .1, -d + .1, 0, z - .228, z - .16, 'StoneDark', skip='y+ z+')
    for s in (-1, 1):                          # taş konsollar
        x = xc + s * (w - .4)
        g.hexa([(x - .08, -.10, z - .62), (x + .08, -.10, z - .62), (x + .08, 0, z - .62), (x - .08, 0, z - .62),
                (x - .08, -.75, z - .24), (x + .08, -.75, z - .24), (x + .08, 0, z - .24), (x - .08, 0, z - .24)], 'Stone', skip='y+ z+')
    e = .05
    pts = [(xc - w + e, -.03, z), (xc - w + e, -d + e, z), (xc + w - e, -d + e, z), (xc + w - e, -.03, z)]
    for i in range(3):
        rail(g, pts[i], pts[i + 1], D.balcony_rail, step=.21)
    if f < 3:
        N = f'F{f}_Balcony_' + ('R' if xc > 0 else 'L')
        collider(N, xc - w, xc + w, -d, D.outer, z - .16, z, f, 'floor')      # kapı eşiği dahil, iç döşemeye kadar
        collider(N + '_rail_front', xc - w, xc + w, -d, -d + .1, z, z + D.balcony_rail, f, 'rail')
        for tag, x in (('a', xc - w), ('b', xc + w - .1)):
            collider(N + '_rail_' + tag, x, x + .1, -d + .1, 0, z, z + D.balcony_rail, f, 'rail')
    for x, kind in plants:
        pot(g, xc + x, -d + .28, z, r=.14, h=.24, plant=kind)


def awning(F, u0, u1, z_top, z_low, out, mats, n):
    w = (u1 - u0) / n
    for i in range(n):
        a, b, m = u0 + i * w, u0 + (i + 1) * w, mats[i % 2]
        P = F.p
        lo = [P(a, 0, z_top - .04), P(b, 0, z_top - .04), P(b, out, z_low - .04), P(a, out, z_low - .04)]
        hi = [P(a, 0, z_top), P(b, 0, z_top), P(b, out, z_low), P(a, out, z_low)]
        F.g.hexa(lo + hi, m, skip='y-' + (' x-' if i else '') + (' x+' if i < n - 1 else ''))
        # Saçak: alt ucu daralan dil
        F.poly([(a, z_low - .04), (b, z_low - .04), (b, z_low - .17), ((a + b) / 2 + w * .2, z_low - .235), ((a + b) / 2 - w * .2, z_low - .235), (a, z_low - .17)],
               out - .025, out, m)
        F.g.face([P(a, out - .025, z_low - .04), P(b, out - .025, z_low - .04), P(b, out - .025, z_low - .17), P((a + b) / 2 + w * .2, out - .025, z_low - .235),
                  P((a + b) / 2 - w * .2, out - .025, z_low - .235), P(a, out - .025, z_low - .17)], m, -F.n)
    for u in (u0 + .05, u1 - .05):
        F.g.beam(F.p(u, .02, z_low - .1), F.p(u, out - .05, z_low - .07), .03, .03, 'Iron')


def laundry(g, x0, x1, z, items):
    y = -.42
    g.beam((x0, y, z), (x1, y, z), .018, .018, 'ClothWhite')
    for x in (x0, x1):
        g.beam((x, 0, z), (x, y - .04, z), .035, .035, 'Iron')
    n = len(items)
    F = Frame(g, (0, y - .015, 0), (1, 0, 0), (0, -1, 0))
    for i, (kind, mat) in enumerate(items):
        c = x0 + (x1 - x0) * (i + .5) / n + g.rng.uniform(-.04, .04)
        b = dict(back=True)
        if kind == 'shirt':
            F.box(c - .15, c + .15, 0, .03, z - .48, z - .01, mat, **b)
            F.box(c - .27, c - .15, .003, .027, z - .2, z - .01, mat, **b)
            F.box(c + .15, c + .27, .003, .027, z - .2, z - .01, mat, **b)
        elif kind == 'pants':
            F.box(c - .16, c + .16, 0, .03, z - .18, z - .01, mat, **b)
            F.box(c - .16, c - .02, .002, .028, z - .62, z - .18, mat, **b)
            F.box(c + .02, c + .16, .002, .028, z - .62, z - .18, mat, **b)
        else:
            F.box(c - .2, c + .2, 0, .02, z - .5, z - .01, mat, **b)


def patch(F, u, z, w, h, mat, bricks=True):
    """Dökülmüş sıva: düzensiz koyu leke, bir kenarında açığa çıkmış şaşırtmalı tuğlalar."""
    r = F.g.rng
    n = 9
    phase = r.uniform(0, 6.28)
    pts = []
    for i in range(n):
        a = phase + 2 * math.pi * (i + r.uniform(-.28, .28)) / n
        k = r.uniform(.80, 1.0)
        pts.append((u + math.cos(a) * w / 2 * k, z + math.sin(a) * h / 2 * k))
    F.poly(pts, 0, .010, mat)
    if bricks:
        bw, bh = .27, .115
        c = u + r.uniform(-.1, .1) * w
        for row, count in enumerate((1, 2, 2, 1) if h > .75 else (1, 2)):
            zz = z - h * .26 + row * (bh + .025)
            x = c - count * (bw + .025) / 2 + (.07 if row % 2 else -.05)
            for i in range(count):
                F.box(x + i * (bw + .025), x + i * (bw + .025) + bw, .010, .024, zz, zz + bh, 'Brick' if (i + row) % 3 else 'StoneDark')


def quoins(F, u, sign, z0, z1, n):
    """Köşe taşları: dönüşümlü uzunlukta, iki yüzde aynı sırayla."""
    for i in range(n):
        a = z0 + (z1 - z0) * i / n
        b = z0 + (z1 - z0) * (i + 1) / n
        l = .5 if i % 2 else .32
        F.box(*sorted((u, u - sign * l)), 0, .035, a + .012, b - .012, 'Stone' if i % 3 else 'StoneDark')


def make_facade(f):
    g = Geo(f'{ASSET}_Facade_F{f}')
    z, W, H = f * D.step, D.W, D.step
    front = Frame(g, (0, 0, 0), (1, 0, 0), (0, -1, 0))
    right = Frame(g, (W, 0, 0), (0, 1, 0), (1, 0, 0))
    left = Frame(g, (-W, 0, 0), (0, 1, 0), (-1, 0, 0))
    back = Frame(g, (0, D.D, 0), (1, 0, 0), (0, 1, 0))
    fo, so, lf, bo = front_openings(f), side_openings(f), left_openings(f), back_openings(f)
    opaque = f == 3
    brown = ('ShutterBrown', 'WoodDark')
    # Kat silmesi: köşelerde ön/arka parça yanların üstünü örter
    if f:
        a, b = z - .24, z - .10
        for F in (front, back):
            F.box(-W - .055, W + .055, 0, .055, a, b, 'Stone', back=False)
        for F in (left, right):
            F.box(0, D.D, 0, .055, a, b, 'Stone', skip='y- y+')
        g.face([(-W - .055, 0, a), (-W - .055, 0, b), (-W, 0, b), (-W, 0, a)], 'Stone', (0, 1, 0))
    if f == 0:
        h = .55
        for F, spans in ((front, [(-W - .04, -6.0), (-2.35, -.98), (.98, W + .04)]), (back, [(-W - .04, W + .04)]),
                         (right, [(0, D.mid - .6), (D.mid + .6, D.D)]), (left, [(NEIGHBOUR_D, D.D)])):
            for a, b in spans:
                F.box(a, b, 0, .04, 0, h, 'StoneDark', skip='z-')
        for F, u in ((front, W), (right, 0)):
            s = 1 if u > 1 else -1
            quoins(F, u + (.035 if F in (front, back) else 0), s, h, D.ceil - .05, 7)
        # Giriş: taş söve + basık kemerli üst cam
        e = D.entry_w / 2
        front.box(-e - .18, -e, 0, .09, 0, D.entry_h, 'Stone', skip='z-')
        front.box(e, e + .18, 0, .09, 0, D.entry_h, 'Stone', skip='z-')
        rise = min(.55, D.ceil - .08 - D.entry_h - .16)
        arc = lambda rx, rz, n=10: [(rx * math.cos(math.pi * i / n), D.entry_h + rz * math.sin(math.pi * i / n)) for i in range(n + 1)]
        front.poly(arc(e + .18, rise + .16), 0, .07, 'Stone')
        front.poly([(u, q + .05) for u, q in arc(e - .02, rise - .04)], .07, .078, 'GlassDark')
        for ang in (45, 90, 135):
            c, s = math.cos(math.radians(ang)), math.sin(math.radians(ang))
            g.beam(front.p(0, .085, D.entry_h + .06), front.p((e - .06) * c, .085, D.entry_h + .05 + (rise - .07) * s), .035, .035, 'WoodDark')
        front.box(-e - .02, e + .02, .07, .11, D.entry_h, D.entry_h + .07, 'Wood')
        front.box(1.12, 1.32, 0, .1, 1.35, 1.62, 'Iron')       # posta kutusu
        window(front, *fo['right'][0], style='grille')
        window(right, *so['front'][0], style='grille')
        window(back, *bo['right'][0], style='grille')
        back.box(-4.6, -3.4, 0, .03, .9, 2.2, 'Stone')
        shutter(back, -4.55, -4.01, .92, 2.18, *brown, o=.03)
        shutter(back, -3.99, -3.45, .92, 2.18, *brown, o=.03)
        # Dükkân cephesi: kapalı kabuk, camın arkası yok
        u0, u1, _, zt = fo['left'][0]
        ud = -3.45
        g.face([front.p(u0, -.2, 0), front.p(u1, -.2, 0), front.p(u1, -.2, zt), front.p(u0, -.2, zt)], 'GlassDark', front.n)
        front.box(u0, ud, -.2, -.05, 0, .55, 'Wood')
        for a, b in ((u0, u0 + .09), (-4.72 - .035, -4.72 + .035), (ud - .09, ud), (ud, ud + .08), (u1 - .09, u1)):
            front.box(a, b, -.2, -.10, .55 if a < ud - .001 else 0, zt, 'Wood')
        front.box(u0 + .09, u1 - .09, -.2, -.09, zt - .16, zt, 'Wood')
        front.box(ud + .08, u1 - .09, -.2, -.12, 0, .75, 'WoodDark')
        front.box(ud + .08, u1 - .09, -.2, -.12, 1.02, 1.08, 'Wood')
        front.box(u0 + .15, ud - .15, -.2, -.14, .50, .85, 'Curtain')
        front.box(u0, u1, 0, .07, zt, zt + .16, 'Wood')
        top = D.ceil - .3
        awning(front, -6.15, -2.2, top, top - .55, 1.05, ('AwningRed', 'AwningWhite'), 13)
        collider('F0_Shop', u0, u1, 0, .25, 0, zt, 0)
    else:
        sh = {1: ('Shutter', 'ShutterDark'), 2: ('Shutter', 'ShutterDark'), 3: ('Shutter', 'ShutterDark')}[f]
        for s, key in ((-1, 'left'), (1, 'right')):
            o = fo[key][0]
            is_door = o[2] < z + .01
            if is_door:
                # Balkon kapısı: kanat ayrı modülde; F3'te oynanmaz, sabit cam
                front.box(o[0] - .12, o[1] + .12, 0, .06, o[3], o[3] + .13, 'Stone')
                shutter(front, o[0] - .55, o[0] - .03, z + .04, o[3] - .02, *(brown if s < 0 else sh))
                shutter(front, o[1] + .03, o[1] + .55, z + .04, o[3] - .02, *(brown if s < 0 else sh))
                if opaque:
                    window(front, *o, style='none', opaque=True, sill=False)
                plants = {(-1, 1): [(-.85, 'long'), (.9, 'bush')], (1, 1): [(-.9, 'bush'), (.9, 'long')], (-1, 2): [(-.9, 'long')], (1, 2): [(.85, 'bush'), (.5, 'bush')],
                          (-1, 3): [(-.9, 'long'), (.9, 'bush')]}[(s, f)]
                balcony(g, s * D.balcony_x, f, plants)
            else:
                window(front, *o, opaque=opaque, shutters=sh)
        window(front, *fo['hall'][0], opaque=opaque, shutters=sh, box=f == 1)
        window(right, *so['front'][0], opaque=opaque, shutters=sh, box=f < 3)
        for key in ('front', 'rear'):
            for o in lf[key]:
                window(left, *o, opaque=opaque, shutters=brown, slats=0)
        window(back, *bo['left'][0], opaque=opaque, shutters=brown, slats=0)
        window(back, *bo['right'][0], opaque=opaque, shutters=sh, slats=0)
        window(back, *bo['hall'][0], style='none', opaque=opaque)
        if f == 3:                             # dekor yangın çıkışı kapısı
            o = so['cor'][0]
            g.face([right.p(o[0], -.1, z), right.p(o[1], -.1, z), right.p(o[1], -.1, o[3]), right.p(o[0], -.1, o[3])], 'DoorExit', right.n)
            right.box(o[0] + .12, o[1] - .12, -.1, -.08, z + .2, z + 1.85, 'WoodDark')
        if f in (2, 3):
            items = [('pants', 'ClothBlue'), ('shirt', 'ClothYellow'), ('towel', 'ClothWhite'), ('shirt', 'ClothPink'), ('pants', 'ClothYellow'), ('shirt', 'ClothBlue')]
            laundry(g, -2.45 if f == 2 else -1.5, 2.45, z - .02 - .3, items if f == 2 else items[1:5])
    # Yangın çıkışı sövesi (sağ yan)
    o = so['cor'][0]
    right.box(o[0] - .10, o[0], 0, .05, z + (.0 if f else 0), o[3], 'Stone', skip='z-')
    right.box(o[1], o[1] + .10, 0, .05, z, o[3], 'Stone', skip='z-')
    right.box(o[0] - .10, o[1] + .10, 0, .06, o[3], o[3] + .12, 'Stone')
    # Dökülmüş sıva lekeleri
    for F, u, zz, w, h, b in {0: [(front, 5.35, 2.45, .9, .5, True), (right, 4.3, 1.5, .9, 1.0, True), (front, 2.0, 1.75, .7, .6, False)],
                              1: [(front, 2.3, 1.15, .75, .9, True), (right, .75, 2.35, .8, .5, True), (front, -2.2, 2.3, .6, .5, False), (right, D.D - 1.0, 1.6, .8, 1.2, True)],
                              2: [(front, 5.72, 1.2, .8, 1.1, True), (right, 4.4, 1.6, .8, .7, True), (front, -5.95, 2.4, .6, .5, True), (front, 2.2, 2.3, .8, .5, False)],
                              3: [(front, 2.2, 1.3, .8, 1.0, True), (right, .8, .6, .8, .7, True), (right, 4.4, 2.0, .7, .5, False), (front, -2.3, .7, .5, .6, True)]}[f]:
        patch(F, u, z + zz, w * 1.15, h * 1.1, 'PlasterCreamDark' if (F is right or u > -1.6) else 'PlasterOrangeDark', b)
    # Yağmur iniş boruları
    lo = z - D.slab if f else 0
    for x in (-W + .14, W - .14) if f else (-W + .14,):
        g.lathe((x, -.11, 0), [(.05, lo), (.05, z + D.ceil)], 'IronLight', n=6, cap=False)
        front.box(x - .075, x + .075, .0, .175, z + 1.6, z + 1.66, 'Iron')
    if f == 1:
        x = W - .14
        g.beam((x, -.11, lo), (x, -.11, lo - .01), .1, .1, 'IronLight')
    g.finish('Facade', floor=f)


# ---------------------------------------------------------------- çatı
def tiled_slope(g, x0, x1, y_eave, z_eave, y_ridge, z_ridge, period, courses, amp=.075, lip=.06, lips=True, mats=('Roof1', 'Roof2', 'Roof3')):
    """Oluklu kiremit: her sıra ve oluk ayrı tonda, alt kenarında gölge veren dudak."""
    slope = Vector((0, y_ridge - y_eave, z_ridge - z_eave))
    L = slope.length
    d = slope.normalized()
    n = Vector((0, -d.z, d.y)) if d.y > 0 else Vector((0, d.z, -d.y))
    P = max(2, round((x1 - x0) / period))
    pw = (x1 - x0) / P
    prof = [(0, 0), (.28, 1), (.72, 1), (1, 0)]
    base = Vector((0, y_eave, z_eave))
    for k in range(courses):
        t0, t1 = L * k / courses, L * (k + 1) / courses
        for i in range(P):
            mat = g.rng.choices(mats, (5, 3, 2))[0]
            for (a, ha), (b, hb) in zip(prof, prof[1:]):
                xa, xb = x0 + (i + a) * pw, x0 + (i + b) * pw
                pt = lambda x, t, h: Vector((x, 0, 0)) + base + d * t + n * h
                lo_a, lo_b, hi_a, hi_b = lip + ha * amp, lip + hb * amp, ha * amp, hb * amp
                if not lips:
                    lo_a, lo_b = hi_a, hi_b
                q = [pt(xa, t0, lo_a), pt(xb, t0, lo_b), pt(xb, t1, hi_b), pt(xa, t1, hi_a)]
                out = n + Vector((ha - hb, 0, 0)) * .5
                g.face(q, mat, out)
                if lips:
                    drop = lambda h: h * amp if k else -.03
                    g.face([pt(xa, t0, lo_a), pt(xb, t0, lo_b), pt(xb, t0, drop(hb)), pt(xa, t0, drop(ha))], 'Roof3', -d)


def make_roof():
    g = Geo(f'{ASSET}_Roof')
    W, dep, e, r = D.W, D.D, D.eaves, D.ridge
    zt = e - D.slab
    px = -(D.well + D.room0) / 2
    g.box(-W, px, 0, dep, zt, e, 'PlasterOrange', skip='x+ z-')
    g.box(px, W, 0, dep, zt, e, 'PlasterCream', skip='x- z-')
    g.face([(-W, 0, zt), (W, 0, zt), (W, dep, zt), (-W, dep, zt)], 'ClosedCut', (0, 0, -1))
    for s, m in ((-1, 'PlasterOrange'), (1, 'PlasterCream')):
        g.face([(s * W, 0, e), (s * W, dep, e), (s * W, dep / 2, r)], m, (s, 0, 0))
    F = Frame(g, (W, 0, 0), (0, 1, 0), (1, 0, 0))
    F.poly([(dep / 2 + .34 * math.cos(math.pi * i / 4), e + .95 + .34 * math.sin(math.pi * i / 4)) for i in range(8)], 0, .05, 'Stone')
    F.poly([(dep / 2 + .23 * math.cos(math.pi * i / 4), e + .95 + .23 * math.sin(math.pi * i / 4)) for i in range(8)], .05, .056, 'GlassDark')
    tan = math.tan(math.radians(D.roof_deg))
    ov, gx = .5, .4                            # saçak ve kalkan taşması
    up = .10                                   # kiremit altı kaplama kalınlığı
    for s in (-1, 1):
        y0, y1 = (-ov, dep / 2) if s < 0 else (dep + ov, dep / 2)
        z0 = e - ov * tan
        lo = [(-W - gx, y0, z0), (W + gx, y0, z0), (W + gx, y1, r), (-W - gx, y1, r)]
        hi = [(x, y, z + up) for x, y, z in lo]
        c = [Vector(p) for p in lo]
        nd = (c[1] - c[0]).cross(c[3] - c[0]).normalized()
        nd = nd if nd.z < 0 else -nd
        g.face(lo, 'Wood', nd)                 # saçak altı ahşap
        g.face([lo[0], lo[1], hi[1], hi[0]], 'WoodDark', (0, s, 0))
        for a, b, sx in ((0, 3, -1), (1, 2, 1)):
            g.face([lo[a], lo[b], (hi[b][0], hi[b][1], hi[b][2] + .08), (hi[a][0], hi[a][1], hi[a][2] + .08)], 'WoodDark', (sx, 0, 0))
        tiled_slope(g, -W - gx, W + gx, y0 + s * .06, z0 + up - .06 * tan, y1, r + up, .56, 6)
        # Oluk ve saçak dişleri
        g.beam((-W - gx + .05, y0 + s * .13, z0 + .03), (W + gx - .05, y0 + s * .13, z0 + .03), .12, .10, 'IronLight')
        fy = 0 if s < 0 else dep
        F = Frame(g, (0, fy, 0), (1, 0, 0), (0, s, 0))
        F.box(-W - .08, W + .08, 0, .08, zt - .02, e - .06, 'Stone')
        for i in range(19):
            x = -W + .25 + (2 * W - .5) * i / 18
            F.box(x - .07, x + .07, .08, .30, zt + .02, zt + .13, 'Stone')
    n = 14                                     # mahya kiremitleri
    for i in range(n):
        e2 = W + gx + .012
        a, b = -e2 + 2 * e2 * i / n, -e2 + 2 * e2 * (i + 1) / n
        prof = [(-.20, r + up + .02), (-.12, r + up + .17), (.12, r + up + .17), (.20, r + up + .02)]
        k = .02 if i % 2 else 0
        mat = ('Roof1', 'Roof2')[i % 2]
        for (ya, za), (yb, zb) in zip(prof, prof[1:]):
            g.face([(a, dep / 2 + ya, za + k), (b, dep / 2 + ya, za + k), (b, dep / 2 + yb, zb + k), (a, dep / 2 + yb, zb + k)], mat, (0, ya + yb, .15))
        for x, sx in ((a, -1), (b, 1)):
            g.face([(x, dep / 2 + ya, za + k) for ya, za in prof], mat, (sx, 0, 0))
    chimney(g, -4.6, dep * .30, e + dep * .30 * tan - .1, 1.75)
    chimney(g, 2.2, dep * .70, e + dep * .30 * tan - .1, 1.6)
    x, y = 4.6, dep * .36
    z = e + y * tan
    g.lathe((x, y, z), [(.11, 0), (.11, 1.25)], 'IronLight', n=7, cap=False)
    g.lathe((x, y, z + 1.32), [(.20, 0), (.20, .05), (.03, .22)], 'Iron', n=7)
    g.lathe((x, y, z + 1.25), [(.11, 0), (.11, .07)], 'Iron', n=5, cap=False)
    g.finish('Roof', floor=4)


def chimney(g, x, y, z, h, s=.36):
    g.box(x - s, x + s, y - s, y + s, z, z + h, 'PlasterCream', skip='z-')
    g.box(x - s - .07, x + s + .07, y - s - .07, y + s + .07, z + h, z + h + .1, 'Stone')
    for sx in (-1, 1):
        for sy in (-1, 1):
            g.box(x + sx * (s - .07) - .07, x + sx * (s - .07) + .07, y + sy * (s - .07) - .07, y + sy * (s - .07) + .07, z + h + .1, z + h + .32, 'PlasterCream', skip='z- z+')
    a, b, c = s + .1, z + h + .32, z + h + .6
    g.face([(x - a, y - a, b), (x + a, y - a, b), (x + a, y + a, b), (x - a, y + a, b)], 'Roof3', (0, 0, -1))
    ring = [(x - a, y - a), (x + a, y - a), (x + a, y + a), (x - a, y + a)]
    for i in range(4):
        p, q = ring[i], ring[(i + 1) % 4]
        g.face([(*p, b), (*q, b), (x, y, c)], ('Roof1', 'Roof2')[i % 2], ((p[0] + q[0]) / 2 - x, (p[1] + q[1]) / 2 - y, .5))


# ---------------------------------------------------------------- iç merdiven
def flight(g, x0, x1, ys, s, z0, solid, rail_x):
    """ys'ten s yönünde yükselen kol; basamak ölçüsü brief'teki rıht/basamak."""
    r, t, n = D.riser, D.tread, D.risers
    sof = lambda i: z0 if solid else z0 + i * r - .2
    for i in range(n):
        ya, yb = ys + s * i * t, ys + s * (i + 1) * t
        za, zb = z0 + i * r, z0 + (i + 1) * r
        g.face([(x0, ya, za), (x1, ya, za), (x1, ya, zb), (x0, ya, zb)], 'StairRiser', (0, -s, 0))
        g.face([(x0, ya, zb), (x1, ya, zb), (x1, yb, zb), (x0, yb, zb)], 'StairTop', (0, 0, 1))
        for x, sx in ((x0, -1), (x1, 1)):
            g.face([(x, ya, zb), (x, yb, zb), (x, yb, sof(i + 1)), (x, ya, sof(i))], 'Trim', (sx, 0, 0))
    ye = ys + s * n * t
    if not solid:
        g.face([(x0, ys, sof(0)), (x1, ys, sof(0)), (x1, ye, sof(n)), (x0, ye, sof(n))], 'Ceiling', (0, s, -2))
    # Korkuluk
    up = .85 + r
    g.beam((rail_x, ys, z0 + up), (rail_x, ye, z0 + n * r + up), .07, .055, 'Wood')
    for i in range(n):
        y = ys + s * (i + .5) * t
        g.box(rail_x - .013, rail_x + .013, y - .013, y + .013, z0 + (i + 1) * r, z0 + (i + .5) * r + up - .02, 'Iron', skip='z- z+')


def make_stairs():
    w, fl, y0, y1 = D.well, D.flight, D.cor1, D.stair1
    for f in (0, 1):
        g = Geo(f'{ASSET}_Stairs_F{f}')
        z, zm = f * D.step, f * D.step + D.half
        ri, le = w - fl, -w + fl               # kolların boşluğa bakan kenarları
        flight(g, ri, w, y0, 1, z, f == 0, ri + .05)
        flight(g, -w, le, y1, -1, zm, False, le - .05)
        # İki kol arasındaki dar yarık: çıkan kolun hattını izleyen şerit (üstten karanlık delik görünmez)
        g.hexa([(le, y0, z - .1), (ri, y0, z - .1), (ri, y1, zm - .1), (le, y1, zm - .1), (le, y0, z - .02), (ri, y0, z - .02), (ri, y1, zm - .02), (le, y1, zm - .02)],
               'Trim', skip='x- x+ y- y+')
        g.box(-w, w, y1, D.back, zm - .2, zm, 'Trim', skip='x- x+ y+', mats={'z-': 'Ceiling', 'z+': 'StairTop'})
        for x, y, zz in ((ri + .05, y0 - .05, z), (le - .05, y1 + .05, zm), (ri + .05, y1 + .05, zm), (le - .05, y0 - .05, z + D.step)):
            if f == 1 and zz > z + D.half + .1:
                continue                       # 2. kattaki dikme korkuluk objesinde
            g.box(x - .05, x + .05, y - .05, y + .05, zz, zz + 1.1, 'Wood', skip='z-')
            g.box(x - .065, x + .065, y - .065, y + .065, zz + 1.1, zz + 1.15, 'WoodDark')
        g.beam((le - .05, y1 + .05, zm + 1.0), (ri + .05, y1 + .05, zm + 1.0), .07, .055, 'Wood', caps=False)
        N = f'F{f}_Stair_'
        ramp_collider(N + 'up_R', ri, w, y0, z, y1, zm, f, D.tread)
        ramp_collider(N + 'up_L', -w, le, y1, zm, y0, z + D.step, f, D.tread)
        # Rampa hattı yarım basamak geri kayık olduğundan üst ucu y0 + yarım basamakta biter; arayı döşeme kapatır
        collider(f'F{f + 1}_Slab_stair', -w, le, y0 - LAP, y0 + D.tread / 2 + LAP, z + D.step - D.slab, z + D.step, f + 1, 'floor')
        collider(N + 'landing', -w, w, y1 - D.tread / 2 - LAP, D.back, zm - .2, zm, f, 'floor')
        for tag, x, a, za, b, zb in (('R', ri + .05, y0, z, y1, zm), ('L', le - .05, y1, zm, y0, z + D.step)):
            ang = math.atan2(D.half, D.run) * (1 if b > a else -1)
            COLLIDERS.append({'name': N + 'rail_' + tag, 'kind': 'rail', 'floor': f, 'rotation_x_deg': round(math.degrees(ang), 4),
                              'center': [round(x, 4), round((a + b) / 2, 4), round((za + zb) / 2 + .55, 4)],
                              'size': [.08, round(math.hypot(D.half, D.run), 4), .9]})
        g.finish('Stairs', floor=f)
    g = Geo(f'{ASSET}_Stairs_F2')              # üst kata çıkış yok: çıkış kolunun yerinde korkuluk
    z, le = 2 * D.step, -w + fl
    y = y0 - .05
    a, b = le - .05, w
    g.box(a - .05, a + .05, y - .05, y + .05, z, z + 1.1, 'Wood', skip='z-')
    g.box(a - .065, a + .065, y - .065, y + .065, z + 1.1, z + 1.15, 'WoodDark')
    g.beam((a, y, z + .98), (b, y, z + .98), .07, .055, 'Wood', caps=False)
    g.beam((a, y, z + .1), (b, y, z + .1), .04, .04, 'Iron', caps=False)
    for i in range(1, 11):
        x = a + (b - a) * i / 11
        g.box(x - .013, x + .013, y - .013, y + .013, z + .12, z + .955, 'Iron', skip='z- z+')
    collider('F2_StairGuard', a, b, y - .05, y + .05, z, z + 1.1, 2, 'rail')
    g.finish('Stairs', floor=2)


# ---------------------------------------------------------------- yangın merdiveni
def escape_flight(g, x0, x1, ya, za, yb, zb, rails):
    """(ya,za) üst uç, (yb,zb) alt uç; metal basamak + yan taşıyıcı + korkuluk."""
    n = D.risers
    r, t = (za - zb) / n, (ya - yb) / n        # alttan yukarı
    for i in range(n):
        y0, y1 = yb + i * t, yb + (i + 1) * t
        z = zb + (i + 1) * r
        s = 1 if t > 0 else -1
        g.box(x0 + .05, x1 - .05, y0 + s * .02, y1 - s * .01, z - .045, z, 'IronLight')
    for x in (x0 + .03, x1 - .03):
        g.beam((x, yb, zb + .06), (x, ya, za - .06 + .02), .045, .2, 'Iron')
    for x in rails:
        g.beam((x, yb, zb + .95), (x, ya, za + .95), .05, .05, 'Iron')
        g.beam((x, yb, zb + .52), (x, ya, za + .52), .03, .03, 'Iron', caps=False)
        for i in range(n):
            y, z = yb + (i + .5) * t, zb + (i + .5) * r
            g.box(x - .012, x + .012, y - .012, y + .012, z + .1, z + .93, 'Iron', skip='z- z+')


def make_escape():
    X, out, fw = D.W, D.escape_out, D.escape_flight
    ya, yb, yc, yd = D.esc0, D.esc1, D.esc2, D.esc3
    xi0, xi1, xo0, xo1 = X + .065, X + fw, X + out - fw, X + out
    for f in (1, 2, 3):
        g = Geo(f'{ASSET}_FireEscape_F{f}')
        z, zm, zl = f * D.step, f * D.step - D.half, (f - 1) * D.step
        N = f'Escape_F{f}_'
        for y0, y1, zz, tag in ((ya, yb, z, 'door'), (yc, yd, zm, 'mid')):
            g.box(X + .06, xo1, y0, y1, zz - .05, zz, 'IronLight')
            for y in (y0 + .04, y1 - .04):
                g.beam((X + .06, y, zz - .11), (xo1, y, zz - .11), .06, .12, 'Iron')
                g.beam((X + .02, y, zz - 1.0), (xo1 - .35, y, zz - .15), .055, .055, 'Iron')
            for x in (xo1 - .03,):
                g.beam((x, y0 + .07, zz - .11), (x, y1 - .07, zz - .11), .06, .12, 'Iron', caps=False)
            rail(g, (xo1 - .03, y0 + .03, zz), (xo1 - .03, y1 - .03, zz), 1.0, step=.16)
            ye = y0 + .03 if tag == 'door' else y1 - .03
            rail(g, (X + .1, ye, zz), (xo1 - .03, ye, zz), 1.0, step=.16)
            # Sahanlık kutusu rampanın üst ucuna, kapı önünde ayrıca dış duvar eşiğine kadar uzar
            half = D.esc_run / D.risers / 2 + LAP if f < 3 else 0
            c0, c1 = (y0, y1 + half) if tag == 'door' else (y0 - half, y1)
            collider(N + tag, X - (D.outer if tag == 'door' and f < 3 else 0), xo1, c0, c1, zz - .12, zz, f, 'floor')
            if f < 3 or tag == 'mid':
                collider(N + tag + '_rail_out', xo1 - .06, xo1, y0, y1, zz, zz + 1.0, f, 'rail')
                collider(N + tag + '_rail_end', X, xo1, *((y0, y0 + .06) if tag == 'door' else (y1 - .06, y1)), zz, zz + 1.0, f, 'rail')
        if f >= 2:                             # 3. kata çıkan kol dekor: 2. kattan yukarısı kapalı
            if f == 2:
                rail(g, (xi0 + .05, yb - .03, z), (xi1 - .02, yb - .03, z), 1.0, step=.13)
                collider('Escape_F2_gate', X, xi1, yb - .08, yb, z, z + 2.0, 2, 'rail')
            else:
                rail(g, (xi0 + .05, yb - .03, z), (xi1 + .02, yb - .03, z), 1.0, step=.16)
        escape_flight(g, xo0, xo1, yb, z, yc, zm, (xo0 + .03, xo1 - .03))
        escape_flight(g, xi0, xi1, yc, zm, yb, zl, (xi1 - .03,))
        if f < 3:
            ramp_collider(N + 'leg_out', xo0, xo1, yc, zm, yb, z, f, D.esc_run / D.risers, .12)
            ramp_collider(N + 'leg_in', X, xi1, yb, zl, yc, zm, f, D.esc_run / D.risers, .12)
            for tag, x, p, q in (('out_a', xo0, (yc, zm), (yb, z)), ('out_b', xo1 - .06, (yc, zm), (yb, z)), ('in', xi1 - .06, (yb, zl), (yc, zm))):
                ang = math.degrees(math.atan2(D.half, abs(q[0] - p[0]))) * (1 if q[0] > p[0] else -1)
                # Eğik kutunun uçları sahanlığa h/2·sin kadar taşar; iki kol arasındaki korkuluklar bu kadar kısalır
                cut = 0 if tag == 'out_b' else .9 * math.sin(math.radians(abs(ang)))
                COLLIDERS.append({'name': N + 'rail_' + tag, 'kind': 'rail', 'floor': f, 'rotation_x_deg': round(ang, 4),
                                  'center': [round(x + .03, 4), round((p[0] + q[0]) / 2, 4), round((p[1] + q[1]) / 2 + .5, 4)],
                                  'size': [.06, round((D.esc_run - cut) / math.cos(math.radians(ang)), 4), .9]})
        g.finish('FireEscape', floor=f)


# ---------------------------------------------------------------- sokak
def tree(g, x, y, z=0, h=4.2, r=1.35, sub=1, planter=True, small=1):
    if planter:
        g.box(x - .75, x + .75, y - .75, y + .75, z, z + .14, 'Curb', skip='z- z+')
        for a in (((-.75, .75), (-.75, -.6)), ((-.75, .75), (.6, .75)), ((-.75, -.6), (-.6, .6)), ((.6, .75), (-.6, .6))):
            (p, q), (s, t) = a
            g.face([(x + p, y + s, z + .14), (x + q, y + s, z + .14), (x + q, y + t, z + .14), (x + p, y + t, z + .14)], 'Curb', (0, 0, 1))
        g.face([(x - .6, y - .6, z + .10), (x + .6, y - .6, z + .10), (x + .6, y + .6, z + .10), (x - .6, y + .6, z + .10)], 'Soil', (0, 0, 1))
        for s in (-1, 1):
            g.face([(x + s * .6, y - .6, z + .10), (x + s * .6, y + .6, z + .10), (x + s * .6, y + .6, z + .14), (x + s * .6, y - .6, z + .14)], 'Curb', (-s, 0, 0))
            g.face([(x - .6, y + s * .6, z + .10), (x + .6, y + s * .6, z + .10), (x + .6, y + s * .6, z + .14), (x - .6, y + s * .6, z + .14)], 'Curb', (0, -s, 0))
    t = h * .52
    g.lathe((x, y, z + (.08 if planter else 0)), [(.19, 0), (.13, t * .5), (.12, t)], 'Trunk', n=6)
    for s in (-1, 1):
        g.beam((x, y, z + t * .72), (x + s * r * .42, y + s * .12, z + t * 1.12), .09, .09, 'Trunk')
    mats = ('LeafLight', 'Leaf', 'LeafDark')
    c = z + t + r * .62
    g.blob((x, y, c + r * .25), (r, r, r * .92), mats, sub)
    a = g.rng.uniform(0, 6.28)
    for k in range(2):
        b = a + k * 2.6
        g.blob((x + math.cos(b) * r * .62, y + math.sin(b) * r * .62, c - r * .12), (r * .62, r * .62, r * .55), mats, small)


def lamp(g, x, y, z=0):
    g.lathe((x, y, z), [(.19, 0), (.19, .12), (.12, .2), (.09, .62), (.05, .7), (.045, 2.75), (.09, 2.82), (.09, 2.88)], 'Iron', n=7)
    g.lathe((x, y, z + 2.88), [(.10, 0), (.17, .36)], 'LampGlass', n=6, cap=False)
    g.lathe((x, y, z + 3.24), [(.22, 0), (.22, .03), (.08, .18), (.03, .3)], 'Iron', n=6)


def hose(g, pts, r=.045, n=5, mat='Hydrant'):
    rings = []
    for i, p in enumerate(pts):
        d = (Vector(pts[min(i + 1, len(pts) - 1)]) - Vector(pts[max(i - 1, 0)])).normalized()
        s = d.cross(Vector((0, 0, 1))).normalized()
        u = s.cross(d)
        rings.append((Vector(p), [Vector(p) + (s * math.cos(2 * math.pi * k / n) + u * math.sin(2 * math.pi * k / n)) * r for k in range(n)]))
    for (ca, a), (cb, b) in zip(rings, rings[1:]):
        for k in range(n):
            j = (k + 1) % n
            g.face([a[k], a[j], b[j], b[k]], mat, (a[k] + a[j]) / 2 - ca)


def crate(g, x, y, z, fruit, w=.62, d=.42):
    g.box(x - w / 2, x + w / 2, y - d / 2, y + d / 2, z, z + .26, 'Wood', skip='z-', mats={'z+': 'WoodDark'})
    for i in range(4):
        for j in range(2):
            g.blob((x + (i - 1.5) * w * .22, y + (j - .5) * d * .42, z + .29), (.075, .075, .07), (fruit,) * 3, sub=0, jitter=.05)


PAVE = ['Pave1', 'Pave1', 'Pave2', 'Pave3']
COBBLE = ['Cobble1', 'Cobble1', 'Cobble2', 'Cobble3', 'Cobble4']
HYDRANT = (7.6, -3.9)
STREET_TREES = [(-10.6, -3.4), (12.6, -3.2), (11.9, 11.2)]
STREET_LAMPS = [(-7.6, -4.35), (5.6, -4.35), (13.2, 3.4)]


def make_street():
    g = Geo(f'{ASSET}_Street')
    x0, x1 = D.play_x
    W, dep, y1 = D.W, D.D, D.play_y1
    s = D.sidewalk
    rows(g, x0, x1, -s - D.road, -s, -D.curb, .39, (.42, .82), COBBLE)
    rows(g, x0, x1, -s + .3, 0, 0, .78, (.9, 1.6), PAVE)
    rows(g, W, x1, 0, y1, 0, .85, (.9, 1.7), PAVE)
    rows(g, x0, W, dep, y1, 0, .85, (.9, 1.7), PAVE)
    rows(g, x0, -W, NEIGHBOUR_D, dep, 0, .85, (.9, 1.7), PAVE)
    n = 20                                     # bordür taşları
    for i in range(n):
        a, b = x0 + (x1 - x0) * i / n, x0 + (x1 - x0) * (i + 1) / n
        g.box(a, b, -s, -s + .3, -D.curb, 0, 'Curb' if i % 3 else 'Pave3', skip='x- x+ y+ z-')
    # Yol kenarı oluğu ve bir ızgara: yoldan 5 mm yüksek
    g.box(1.6, 2.5, -s - .5, -s - .06, -D.curb, -D.curb + .012, 'Iron', skip='z-')
    for i in range(6):
        x = 1.68 + i * .145
        g.box(x, x + .06, -s - .46, -s - .10, -D.curb + .012, -D.curb + .024, 'IronLight', skip='z-')
    # Bahçe duvarı (arka sınır), kiremit harpuştalı
    for a, b in ((x0, -4.5), (-4.5, 4.5), (4.5, x1)):
        g.box(a, b, y1, y1 + .3, 0, 2.1, 'PlasterSand', skip='z- x- x+')
    g.box(x0, x1, y1 - .04, y1 + .3, 0, .4, 'StoneDark', skip='z- y+')
    nx = 34
    for i in range(nx):
        a, b = x0 + (x1 - x0) * i / nx, x0 + (x1 - x0) * (i + 1) / nx
        m = g.rng.choice(('Roof1', 'Roof2', 'Roof3'))
        yc = y1 + .15
        for q, ny in ((y1 - .1, -1), (y1 + .4, 1)):
            g.face([(a, q, 2.08), (b, q, 2.08), (b, yc, 2.3), (a, yc, 2.3)], m, (0, ny, 1.2))
        g.face([(a, y1 - .1, 2.08), (b, y1 - .1, 2.08), (b, y1 + .4, 2.08), (a, y1 + .4, 2.08)], 'Roof3', (0, 0, -1))
    collider('Street_GardenWall', x0, x1, y1, y1 + .3, 0, 2.3, None)
    for x, y in STREET_TREES:
        tree(g, x, y)
        collider(f'Street_Tree_{x:.0f}', x - .75, x + .75, y - .75, y + .75, 0, .14, None, 'prop')
        collider(f'Street_Trunk_{x:.0f}', x - .17, x + .17, y - .17, y + .17, 0, 2.6, None, 'prop')
    for i, (x, y) in enumerate(STREET_LAMPS):
        lamp(g, x, y)
        collider(f'Street_Lamp_{i}', x - .16, x + .16, y - .16, y + .16, 0, 3.4, None, 'prop')
    # Saksılar
    for i, (x, y, r, h, kind) in enumerate([(-1.38, -.42, .24, .4, 'cypress'), (1.62, -.42, .24, .4, 'cypress'), (5.75, -.45, .24, .36, 'bush'), (W + .45, .75, .25, .4, 'long'),
                                            (W + .5, 4.2, .24, .36, 'bush'), (2.45, -.40, .19, .3, 'long')]):
        pot(g, x, y, 0, r, h, kind, 1.1)
        collider(f'Street_Pot_{i}', x - r, x + r, y - r, y + r, 0, h, None, 'prop')
    g.box(3.35, 4.55, -.62, -.10, 0, .38, 'Wood', skip='z-', mats={'z+': 'Soil'})      # pencere altı ahşap çiçeklik
    for i in range(5):
        g.blob((3.5 + i * .23, -.36, .48), (.17, .19, .17), ('LeafLight', 'Leaf', 'LeafDark') if i % 2 else ('Flower', 'Leaf', 'LeafDark'), sub=0, jitter=.12)
    collider('Street_Planter', 3.35, 4.55, -.62, -.1, 0, .5, None, 'prop')
    # Dükkân önü kasaları
    g.box(-5.95, -3.6, -.62, -.12, 0, .2, 'WoodDark', skip='z-')
    for i, fr in enumerate(('AwningRed', 'ClothYellow', 'LeafLight')):
        crate(g, -5.6 + i * .78, -.37, .2, fr)
    collider('Street_Crates', -5.95, -3.6, -.62, -.12, 0, .55, None, 'prop')
    # Çöp kovaları: yangın merdiveninin arkasında, yolu kapatmaz
    for i, (x, m) in enumerate(((W + .42, 'BinGreen'), (W + 1.1, 'IronLight'))):
        y = D.esc3 + .75
        g.lathe((x, y, 0), [(.24, 0), (.28, .78), (.31, .78), (.31, .86), (.10, .96)], m, n=8)
        collider(f'Street_Bin_{i}', x - .3, x + .3, y - .3, y + .3, 0, .95, None, 'prop')
    # Hidrant ve hortum (dekor)
    x, y = HYDRANT
    g.lathe((x, y, 0), [(.22, 0), (.22, .08), (.14, .1), (.14, .58), (.19, .6), (.19, .66), (.13, .78), (.05, .86)], 'Hydrant', n=8)
    for sx in (-1, 1):
        g.beam((x + sx * .1, y, .42), (x + sx * .25, y, .42), .14, .14, 'Steel')
    collider('Street_Hydrant', x - .22, x + .22, y - .22, y + .22, 0, .86, None, 'prop')
    pts = [(x + .25, y, .42), (x + .42, y, .36), (x + .55, y - .02, .16), (x + .75, y - .04, .05)]
    c = Vector((x + 1.75, y - .02, 0))
    turns = 26
    for i in range(turns + 1):
        a = math.pi + 2 * math.pi * 2.25 * i / turns
        r = .95 - .42 * i / turns
        pts.append((c.x + math.cos(a) * r, c.y + math.sin(a) * r * .8, .05 + (.012 if i > 11 else 0)))
    hose(g, pts)
    # Mantar babalar: sağdaki yaya alanını yoldan ayırır
    for i in range(3):
        x = 10.9 + i * 1.2
        g.lathe((x, -4.55, 0), [(.10, 0), (.10, .62), (.13, .66), (.06, .78)], 'Iron', n=6)
        collider(f'Street_Bollard_{i}', x - .12, x + .12, -4.67, -4.43, 0, .78, None, 'prop')
    g.finish('Street')
    zb = -D.curb
    collider('Ground_Sidewalk', x0, x1, -s, y1, -.3, 0, None, 'floor')
    collider('Ground_Road', x0, x1, -s - D.road, -s, -.42, zb, None, 'floor')
    collider('Neighbour_House', x0 - .5, -W, 0, NEIGHBOUR_D, 0, 5.4, None)
    for tag, b in (('W', (x0 - .3, x0, D.play_y0, y1)), ('E', (x1, x1 + .3, D.play_y0, y1)), ('S', (x0, x1, D.play_y0 - .3, D.play_y0))):
        collider('Boundary_' + tag, *b, -.5, 4.0, None, 'boundary')


# ---------------------------------------------------------------- arka plan
NEIGHBOUR_D = 9.0


def house(g, x, y, yaw, w, d, h, wall_mat, floors=2, detail=2, awn=None, seed_door=0, shutters=('Shutter', 'ShutterDark'), base=0.0, sides='LR', over=(.28, .28)):
    """Ön yüzünün ortası (x, y), ön -Y yönünde; yaw derece. detail 2: dudaklı kiremit ve dükkân, 1: sade, 0: uzak."""
    old = g.xf
    g.xf = Matrix.Translation((x, y, base)) @ Matrix.Rotation(math.radians(yaw), 4, 'Z')
    hw = w / 2
    ridge = h + d / 2 * math.tan(math.radians(20))
    g.box(-hw, hw, 0, d, 0, h, wall_mat, skip='z- z+')
    for s in (-1, 1):
        g.face([(s * hw, 0, h), (s * hw, d, h), (s * hw, d / 2, ridge)], wall_mat, (s, 0, 0))
    ov, (gl, gr), tan = .4, over, math.tan(math.radians(20))
    for s in (-1, 1):
        y0 = -ov if s < 0 else d + ov
        z0 = h - ov * tan
        lo = [(-hw - gl, y0, z0), (hw + gr, y0, z0), (hw + gr, d / 2, ridge), (-hw - gl, d / 2, ridge)]
        g.face(lo, 'WoodDark', (0, s * .3, -1))
        for a, b, sx in ((0, 3, -1), (1, 2, 1)):
            g.face([lo[a], lo[b], (lo[b][0], lo[b][1], lo[b][2] + .17), (lo[a][0], lo[a][1], lo[a][2] + .17)], 'Roof3', (sx, 0, 0))
        g.face([lo[0], lo[1], (lo[1][0], y0, z0 + .09), (lo[0][0], y0, z0 + .09)], 'WoodDark', (0, s, 0))
        if detail == 2:
            tiled_slope(g, -hw - gl, hw + gr, y0, z0 + .08, d / 2, ridge + .08, .85, 3, amp=.09, lip=.08)
        elif detail == 1:
            tiled_slope(g, -hw - gl, hw + gr, y0, z0 + .08, d / 2, ridge + .08, 1.1, 2, amp=.10, lips=False)
        else:                                  # uzak ev: düz renk şeritleri
            n = 7
            for i in range(n):
                a, b = -hw - gl + (w + gl + gr) * i / n, -hw - gl + (w + gl + gr) * (i + 1) / n
                g.face([(a, y0, z0 + .08), (b, y0, z0 + .08), (b, d / 2, ridge + .08), (a, d / 2, ridge + .08)], g.rng.choice(('Roof1', 'Roof1', 'Roof2', 'Roof3')), (0, s * .3, 1))
    g.beam((-hw - gl - .015, d / 2, ridge + .12), (hw + gr + (.015 if gr > 0 else -.015), d / 2, ridge + .12), .3, .2, 'Roof2')
    fh = h / floors
    F = {'F': Frame(g, (0, 0, 0), (1, 0, 0), (0, -1, 0)), 'B': Frame(g, (0, d, 0), (1, 0, 0), (0, 1, 0)),
         'L': Frame(g, (-hw, d / 2, 0), (0, 1, 0), (-1, 0, 0)), 'R': Frame(g, (hw, d / 2, 0), (0, 1, 0), (1, 0, 0))}
    r = g.rng

    def quad(fr, a, b, o, c, d2, mat):
        fr.g.face([fr.p(a, o, c), fr.p(b, o, c), fr.p(b, o, d2), fr.p(a, o, d2)], mat, fr.n)

    def win(fr, u, z, closed=False, flowers=False):
        a, b, zt = u - .42, u + .42, z + 1.25
        if detail == 0:
            quad(fr, a - .3, b + .3, .02, z, zt, shutters[0])
            quad(fr, a, b, .04, z, zt, shutters[1] if closed else 'GlassDark')
            return
        if closed:
            quad(fr, a - .07, b + .07, .012, z - .06, zt + .07, 'Stone')
            shutter(fr, a, u - .01, z, zt, *shutters, o=.0, slats=0)
            shutter(fr, u + .01, b, z, zt, *shutters, o=.0, slats=0)
            return
        quad(fr, a - .05, b + .05, .012, z - .05, zt + .05, 'Trim')
        quad(fr, a, u - .03, .024, z, zt, 'GlassDark')
        quad(fr, u + .03, b, .024, z, zt, 'GlassDark')
        for p, q in ((a - .5, a - .06), (b + .06, b + .5)):
            shutter(fr, p, q, z, zt, *shutters, o=0, slats=0)
        fr.box(a - .1, b + .1, 0, .12, z - .13, z - .05, 'Stone')
        if flowers:
            flowerbox(fr, u, .9, z - .36, .03)
    cols = max(2, round((w - 1.0) / 2.6))
    for side, fr in F.items():
        if side != 'F' and side not in sides:
            continue
        span = w if side in 'FB' else d
        n = cols if side in 'FB' else max(1, round((d - 1.5) / 3.4))
        for k in range(floors):
            for i in range(n):
                if side == 'F' and k == 0 and detail == 2:
                    continue
                win(fr, -span / 2 + span * (i + .5) / n, k * fh + (fh - 1.3) * .55, closed=r.random() < .3, flowers=detail == 2 and side == 'F' and r.random() < .45)
    fr = F['F']
    if detail == 2:                            # zemin kat: kapı + dükkân ya da pencere
        dx = (-1 if seed_door % 2 else 1) * (hw - 1.1)
        fr.box(dx - .62, dx + .62, 0, .05, 0, 2.35, 'Stone', skip='z-')
        fr.box(dx - .48, dx + .48, .05, .08, 0, 2.2, 'DoorGreen' if seed_door % 3 else 'WoodDark', skip='z-')
        fr.box(dx - .34, dx - .05, .08, .095, 1.15, 2.0, 'Wood')
        fr.box(dx + .05, dx + .34, .08, .095, 1.15, 2.0, 'Wood')
        c, sw = -dx * .38, hw * 1.05
        if awn:
            fr.box(c - sw / 2 - .1, c + sw / 2 + .1, 0, .06, 0, 2.3, 'Wood', skip='z-')
            fr.box(c - sw / 2, c - .04, .06, .068, .6, 2.15, 'GlassDark')
            fr.box(c + .04, c + sw / 2, .06, .068, .6, 2.15, 'GlassDark')
            awning(fr, c - sw / 2 - .25, c + sw / 2 + .25, 2.75, 2.35, .95, awn, max(5, round(sw / .6)))
        else:
            for i in (-1, 1):
                win(fr, c + i * sw * .32, .9, closed=i > 0)
        fr.box(-hw, hw, 0, .035, fh - .05, fh + .07, 'Stone')
        chimney(g, hw * .45, d * .3, h + d * .3 * tan - .1, .9, .26)
        g.xf = old
        return
    chimney_box = (hw * .4, d * .32)
    g.box(chimney_box[0] - .25, chimney_box[0] + .25, chimney_box[1] - .25, chimney_box[1] + .25, h + .6, ridge + .7, wall_mat, skip='z-')
    g.xf = old


def make_backdrop():
    RW, TW = ('AwningRed', 'AwningWhite'), ('AwningTeal', 'AwningTeal')
    BW = ('ClothBlue', 'AwningWhite')
    brown = ('ShutterBrown', 'WoodDark')
    s, road = D.sidewalk, D.road
    X0, X1 = D.play_x
    y1 = D.play_y1
    # Sol: bitişik 2 katlı ev ve sokağın devamı
    g = Geo(f'{ASSET}_Backdrop_Left')
    w = -D.W - (X0 - .5)
    house(g, -D.W - w / 2, 0, 0, w, NEIGHBOUR_D, 5.4, 'PlasterOchre', awn=TW, seed_door=2, shutters=brown, sides='LB', over=(.28, -.01))
    house(g, -18.6, -1.2, 0, 8.6, 9, 6.2, 'PlasterRose', awn=BW, seed_door=1)
    house(g, -28.0, .3, 0, 9.0, 9, 5.6, 'PlasterSand', awn=None, seed_door=4)
    house(g, -38.0, -.6, 0, 9.5, 9, 6.6, 'PlasterOrange', detail=1)
    # Sarmaşık: bitişik evin sol köşesinde
    for i in range(9):
        z = .5 + i * .5
        g.blob((-D.W - w + .25 + g.rng.uniform(-.1, .3), -.10, z), (.32, .16, .34), ('LeafLight', 'Leaf', 'LeafDark'), sub=0, jitter=.2)
    pot(g, -D.W - w + .3, -.45, 0, .25, .4, 'cypress')
    tree(g, -23.4, -3.2, small=0)
    lamp(g, -16.2, -4.3)
    g.finish('Backdrop')
    # Sağ
    g = Geo(f'{ASSET}_Backdrop_Right')
    house(g, X1 + .5, 9.0, -90, 9.6, 8, 5.8, 'PlasterOchre', awn=None, seed_door=3)
    house(g, 28.6, .6, 0, 9.4, 9, 6.0, 'PlasterRose', awn=RW, seed_door=2)
    house(g, 39.0, -.4, 0, 9.5, 9, 5.6, 'PlasterSand', detail=0)
    tree(g, 24.3, -2.9, small=0)
    lamp(g, 21.0, -4.3)
    g.finish('Backdrop')
    # Karşı kaldırım: güneydoğu köşesi küçük meydan (güneş ve kamera oradan girer)
    g = Geo(f'{ASSET}_Backdrop_Opposite')
    yo = -s - road - 3
    house(g, -8.6, yo, 180, 9.0, 8, 5.8, 'PlasterOchre', awn=RW, seed_door=1)
    house(g, -18.8, yo, 180, 9.4, 8, 6.4, 'PlasterSand', awn=None, seed_door=2, shutters=brown)
    house(g, -29.2, yo, 180, 9.4, 8, 5.6, 'PlasterRose', awn=TW, seed_door=3)
    house(g, -39.6, yo, 180, 9.4, 8, 6.2, 'PlasterOchre', detail=1)
    house(g, 8.0, yo - 21, 180, 9.4, 8, 6.2, 'PlasterRose', detail=1)
    house(g, 18.5, yo - 21, 180, 9.4, 8, 5.6, 'PlasterSand', detail=1)
    house(g, 29.0, yo - 19, 180, 9.4, 8, 6.4, 'PlasterOchre', detail=0)
    house(g, 32.0, yo - 5, 90, 9.4, 8, 5.8, 'PlasterCream', detail=1)
    # Meydanın alçak taş duvarlı yeşil adaları (01'deki ön plan)
    for x0, x1, a, b in ((2.2, 6.4, yo - 5.6, yo + .6), (21.0, 26.5, yo - 5.0, yo + .4)):
        g.box(x0, x1, a, b, 0, .75, 'PlasterSand', skip='z- z+')
        g.box(x0 - .06, x1 + .06, a - .06, a + .3, .75, .87, 'Curb')
        g.box(x0 - .06, x1 + .06, b - .3, b + .06, .75, .87, 'Curb')
        g.box(x0 - .06, x0 + .3, a + .3, b - .3, .75, .87, 'Curb', skip='y- y+')
        g.box(x1 - .3, x1 + .06, a + .3, b - .3, .75, .87, 'Curb', skip='y- y+')
        g.face([(x0 + .3, a + .3, .78), (x1 - .3, a + .3, .78), (x1 - .3, b - .3, .78), (x0 + .3, b - .3, .78)], 'Grass', (0, 0, 1))
        tree(g, (x0 + x1) / 2, (a + b) / 2, .74, planter=False, small=0)
        for i in range(6):
            g.blob((x0 + .6 + i * (x1 - x0 - 1.2) / 5, b - .65, .92), (.36, .32, .3), ('LeafLight', 'Leaf', 'LeafDark'), sub=0, jitter=.15)
    lamp(g, 1.2, yo + 2.5)
    lamp(g, 19.4, yo + 2.5)
    g.finish('Backdrop')
    # Arka mahalle + zemin + ufuk
    g = Geo(f'{ASSET}_Backdrop_Far')
    for i, (x, y, w, h, m) in enumerate([(-30, 21, 10, 6.4, 'PlasterOchre'), (-18, 22, 10, 7.2, 'PlasterSand'), (-6, 23, 10, 6.6, 'PlasterRose'), (6.5, 22, 10, 7.4, 'PlasterSand'),
                                         (18.5, 21, 10, 7.0, 'PlasterCream'), (31, 22, 10, 6.4, 'PlasterOchre')]):
        house(g, x, y, 0, w, 8.5, h, m, detail=1, sides='LR')
    for i in range(9):
        x = -66 + i * 16 + g.rng.uniform(-2, 2)
        y = 39 + g.rng.uniform(-3, 5) + abs(i - 4) * -1.4
        house(g, x, y, g.rng.choice((0, 0, 8, -8)), g.rng.uniform(9, 12), 9, g.rng.uniform(6.5, 9.5), g.rng.choice(('PlasterOchre', 'PlasterSand', 'PlasterRose', 'PlasterCream')),
              detail=0, sides='')
    for i, (x, y) in enumerate([(-52, -2), (-64, 3), (-52, 14), (-66, 20), (-50, -20), (-64, -17), (52, 0), (64, 5), (54, 16), (52, -20), (66, -14)]):
        house(g, x, y, (90 if x < 0 else -90) if i % 2 else (0 if y > -10 else 180), 10, 9, 6 + (i * 7 % 4) * .7, ('PlasterSand', 'PlasterRose', 'PlasterOchre')[i % 3], detail=0, sides='LR')
    for x, y, h, r in ((-10.8, 17.2, 4.6, 1.5), (-1.5, 17.6, 5.2, 1.7), (10.4, 17.0, 4.8, 1.6), (20.5, 17.0, 4.4, 1.5), (-24, 17, 4.6, 1.5)):
        tree(g, x, y, 0, h, r, planter=False, small=0)
    far = 130
    yr0, yr1 = -s - road, -s
    # Aynı düzlemde bindirme yok: bölgeler birbirini tamamlar
    for a, b in ((-far, X0), (X1, far)):
        if a > 0:
            rows(g, a, 48, yr0, yr1, -D.curb, 1.2, (1.6, 3.0), COBBLE)
            g.face([(48, yr0, -D.curb), (b, yr0, -D.curb), (b, yr1, -D.curb), (48, yr1, -D.curb)], 'Cobble1', (0, 0, 1))
            rows(g, a, 48, yr1, y1, 0, 1.9, (2.4, 4.4), PAVE)
            g.face([(48, yr1, 0), (b, yr1, 0), (b, y1, 0), (48, y1, 0)], 'Pave1', (0, 0, 1))
            g.face([(a, yr1, -D.curb), (b, yr1, -D.curb), (b, yr1, 0), (a, yr1, 0)], 'Curb', (0, -1, 0))
        else:
            rows(g, -48, b, yr0, yr1, -D.curb, 1.2, (1.6, 3.0), COBBLE)
            g.face([(a, yr0, -D.curb), (-48, yr0, -D.curb), (-48, yr1, -D.curb), (a, yr1, -D.curb)], 'Cobble1', (0, 0, 1))
            rows(g, -48, b, yr1, 0, 0, 1.7, (2.4, 4.0), PAVE)
            g.face([(a, yr1, 0), (-48, yr1, 0), (-48, 0, 0), (a, 0, 0)], 'Pave1', (0, 0, 1))
            g.face([(a, 0, 0), (b, 0, 0), (b, y1, 0), (a, y1, 0)], 'Pave2', (0, 0, 1))
            g.face([(a, yr1, -D.curb), (b, yr1, -D.curb), (b, yr1, 0), (a, yr1, 0)], 'Curb', (0, -1, 0))
    g.face([(-far, y1, 0), (far, y1, 0), (far, far, 0), (-far, far, 0)], 'Grass', (0, 0, 1))
    # Karşı taraf: kaldırım (x < 1.9) + meydan (yol kotunda)
    rows(g, -48, 1.9, yr0 - 3, yr0, 0, 1.0, (1.6, 2.8), PAVE)
    g.face([(-48, yr0, -D.curb), (1.9, yr0, -D.curb), (1.9, yr0, 0), (-48, yr0, 0)], 'Curb', (0, 1, 0))
    g.face([(1.9, yr0 - 3, -D.curb), (1.9, yr0, -D.curb), (1.9, yr0, 0), (1.9, yr0 - 3, 0)], 'Curb', (1, 0, 0))
    g.face([(-far, -far, -.01), (1.9, -far, -.01), (1.9, yr0 - 3, -.01), (-far, yr0 - 3, -.01)], 'Pave2', (0, 0, 1))
    g.face([(-far, yr0 - 3, 0), (-48, yr0 - 3, 0), (-48, yr0, 0), (-far, yr0, 0)], 'Pave2', (0, 0, 1))
    g.face([(1.9, -far, -.12), (1.9, yr0 - 3, -.12), (1.9, yr0 - 3, -.01), (1.9, -far, -.01)], 'Curb', (1, 0, 0))
    rows(g, 1.9, 48, yr0 - 20, yr0, -D.curb, 1.2, (1.6, 3.0), COBBLE)
    g.face([(48, yr0 - 20, -D.curb), (far, yr0 - 20, -D.curb), (far, yr0, -D.curb), (48, yr0, -D.curb)], 'Cobble1', (0, 0, 1))
    g.face([(1.9, -far, -D.curb), (far, -far, -D.curb), (far, yr0 - 20, -D.curb), (1.9, yr0 - 20, -D.curb)], 'Cobble1', (0, 0, 1))
    # Ufuk tepeleri
    n = 26
    prev = None
    for i in range(n + 1):
        a = math.radians(-10 + 200 * i / n)
        r = 118
        hgt = 6 + 7 * g.rng.random()
        p = (Vector((math.cos(a) * r, math.sin(a) * r, 0)), Vector((math.cos(a) * (r + 10), math.sin(a) * (r + 10), hgt)))
        if prev:
            g.face([prev[0], p[0], p[1], prev[1]], 'Hill', -(p[0] + prev[0]) + Vector((0, 0, 100)))
        prev = p
    g.finish('Backdrop')


# ---------------------------------------------------------------- kapılar
def make_doors():
    """Kanat yerel ekseni: menteşe orijinde, kanat +X boyunca, kalınlık Y'de ortalı. FBX içinde yan yana dizilir."""
    def leaf(name, w, h, mat, panel, kind, x):
        g = Geo(f'{ASSET}_Door_{name}')
        t = .025
        gap = .012
        if kind == 'glass':
            fr = .11
            for a, b, c, d in ((gap, fr, gap, h - gap), (w - fr, w - gap, gap, h - gap), (fr, w - fr, h - gap - .1, h - gap), (fr, w - fr, gap, .5), (fr, w - fr, 1.25, 1.31)):
                g.box(a, b, -t, t, c, d, mat)
            g.box(fr, w - fr, -.004, .004, .5, h - gap - .1, 'Glass', skip='x- x+ z- z+')
        else:
            g.box(gap, w - gap, -t, t, gap, h - gap, mat)
            for s in (-1, 1):
                y0, y1 = sorted((s * t, s * (t + .012)))
                skip = 'y+' if s < 0 else 'y-'
                if kind == 'exit':
                    g.box(.12, w - .12, y0, y1, .95, 1.07, 'Steel', skip=skip)
                    g.box(.2, w - .2, y0, y1, 1.35, 1.8, panel, skip=skip)
                else:
                    m = .13
                    for a, b in ((.18, .92), (1.08, h - .18)):
                        g.box(m, w - m, y0, y1, a, b, panel, skip=skip)
        if kind != 'exit':
            for s in (-1, 1):
                y0, y1 = sorted((s * t, s * (t + .05)))
                g.box(w - .10, w - .055, y0, y1, 1.0, 1.05, 'Steel', skip='y+' if s < 0 else 'y-')
        g.finish('Door', location=(x, 0, 0))
    leaf('Room', D.door_w, D.door_h, 'DoorWood', 'Wood', 'panel', 0)
    leaf('Entry', D.entry_w / 2, D.entry_h, 'DoorGreen', 'ShutterDark', 'panel', 2)
    leaf('Exit', D.exit_w, D.door_h, 'DoorExit', 'WoodDark', 'exit', 4)
    leaf('Balcony', D.balcony_door_w, D.door_h, 'Trim', 'Trim', 'glass', 6)


def door_placements():
    """yaw_deg: kapalı konum (kanat +X -> dünya). open_deg: açılma yönü ve miktarı."""
    out = []

    def add(name, leaf, x, y, f, yaw, opened):
        out.append({'name': name, 'leaf': f'{ASSET}_Door_{leaf}', 'floor': f, 'position': [round(x, 4), round(y, 4), round(f * D.step, 4)], 'yaw_deg': yaw, 'open_deg': opened})
    a, b = 3 - D.door_w / 2, 3 + D.door_w / 2
    for f in range(3):
        for s, tag in ((-1, 'A'), (1, 'B')):
            if f == 0 and s < 0:
                continue
            # Menteşe dış duvar tarafında; kanat odaya açılır
            add(f'Door_F{f}_{tag}_Salon', 'Room', s * b, D.cor0 - D.inner + .04, f, 180 if s > 0 else 0, 95 if s > 0 else -95)
            add(f'Door_F{f}_{tag}_Bed', 'Room', s * b, D.cor1 + D.inner - .04, f, 180 if s > 0 else 0, -95 if s > 0 else 95)
            if f:
                e = D.balcony_door_w / 2
                add(f'Door_F{f}_{tag}_Balcony', 'Balcony', s * (D.balcony_x + e), .19, f, 180 if s > 0 else 0, -92 if s > 0 else 92)
        add(f'Door_F{f}_Exit', 'Exit', D.W - .12, D.mid - D.exit_w / 2, f, 90, -100)
    e = D.entry_w / 2
    add('Door_F0_Entry_L', 'Entry', -e, .12, 0, 0, 95)
    add('Door_F0_Entry_R', 'Entry', e, .12, 0, 180, -95)
    return out


# ---------------------------------------------------------------- işaretler
def make_markers(doors):
    m = {}
    H = D.step
    ys, yb = D.outer + D.front_d / 2, (D.rear0 + D.back) / 2
    rx = (D.room0 + D.room1) / 2
    xc = (D.well + D.room1) / 2

    def add(name, x, y, z, **kw):
        m[name] = {'position': [round(x, 4), round(y, 4), round(z, 4)], **kw}
    nodes, index = [], {}

    def node(f, room, x, y, z=None):
        name = f'FireNode_{len(nodes) + 1:02}'
        index[(f, room)] = name
        nodes.append((name, f, room))
        add(name, x, y, f * H if z is None else z, floor=f, room=room, neighbours=[])
    for f in range(3):
        if f:
            node(f, 'A_Salon', -rx, ys)
            node(f, 'A_Bed', -rx, yb)
        node(f, 'B_Salon', rx, ys)
        node(f, 'B_Bed', rx, yb)
        node(f, 'EntryHall' if f == 0 else 'Hall', 0, ys)
        if f:
            node(f, 'Corridor_L', -xc, D.mid)
            node(f, 'Corridor_R', xc, D.mid)
        else:
            node(f, 'Corridor', D.room1 / 2, D.mid)
        # 2. katta çıkış kolu yok; düğüm iniş kolunun başında, döşeme üstünde kalır
        if f < 2:
            node(f, 'Stairs', 0, D.stair1 + D.landing / 2, f * H + D.half)
        else:
            node(f, 'Stairs', -(D.well - D.flight / 2), D.cor1 - .35)

    def link(a, b, via, door=None):
        for p, q in ((a, b), (b, a)):
            e = {'node': index[q], 'via': via}
            if door:
                e['door'] = door
            m[index[p]]['neighbours'].append(e)
    for f in range(3):
        if f:
            for t, c in (('A', 'Corridor_L'), ('B', 'Corridor_R')):
                link((f, t + '_Salon'), (f, c), 'door', f'Door_F{f}_{t}_Salon')
                link((f, t + '_Bed'), (f, c), 'door', f'Door_F{f}_{t}_Bed')
                link((f, 'Hall'), (f, c), 'opening')
                link((f, 'Stairs'), (f, c), 'opening')
            link((f, 'Corridor_L'), (f, 'Corridor_R'), 'opening')
            link((f - 1, 'Stairs'), (f, 'Stairs'), 'stairwell')
        else:
            link((0, 'B_Salon'), (0, 'Corridor'), 'door', 'Door_F0_B_Salon')
            link((0, 'B_Bed'), (0, 'Corridor'), 'door', 'Door_F0_B_Bed')
            link((0, 'EntryHall'), (0, 'Corridor'), 'opening')
            link((0, 'Stairs'), (0, 'Corridor'), 'opening')
    add('FireStart', rx, ys, 2 * H, node=index[(2, 'B_Salon')], floor=2)
    for i, (x, y, yaw) in enumerate(((-D.balcony_x, -.1, 0), (0, -.1, 0), (D.balcony_x, -.1, 0), (D.W + .1, 2.5, 90)), 1):
        add(f'VisualFlame_{i:02}', x, y, 3 * H + (1.0 if i > 1 else .3), floor=3, yaw_deg=yaw, visual_only=True)
    bal = (-D.balcony_x, -.75)
    for i, (x, y, f, room, extra) in enumerate(((rx, yb, 0, 'B_Bed', {}), (*bal, 1, 'A_Balcony', {'rescue': 'trampoline'}), (-rx, yb, 1, 'A_Bed', {}), (rx, ys - 1.0, 1, 'B_Salon', {}),
                                                (*bal, 2, 'A_Balcony', {}), (-rx, yb, 2, 'A_Bed', {}), (rx, yb, 2, 'B_Bed', {})), 1):
        add(f'Resident_{i:02}', x, y, f * H, floor=f, room=room, **extra)
    tx, ty = D.trampoline
    add('Trampoline', tx, ty, 0, diameter=D.trampoline_d, rim_height=D.trampoline_h, serves='F1_A_Balcony')
    add('Hydrant', *HYDRANT, 0, decor=True, geometry_in='SM_YanginApartman_Street')
    add('PlayerSpawn', 1.0, -7.2, -D.curb, yaw_deg=180, look_at=[0, 0, 1.3])
    add('DeliveryArea', 9.0, -8.5, -D.curb, bounds={'min': [6, -11, -D.curb], 'max': [12, -6, 2.5]})
    # Araçların kendi önü -Y; yaw dünya Z çevresinde
    add('Minivan', 1.2, -10.3, -D.curb, yaw_deg=90, asset='Export/Minivan/SM_Minivan.fbx')
    add('Ambulance', 9.0, -10.75, -D.curb, yaw_deg=-90, asset='Export/Ambulance/SM_Ambulance.fbx')
    for name, d in m.items():
        e = bpy.data.objects.new(name, None)
        bpy.context.collection.objects.link(e)
        e.location = d['position']
        e.empty_display_size = .3
        e.rotation_euler.z = math.radians(d.get('yaw_deg', 0))
    x0, x1 = D.play_x
    return {'schema_version': 1, 'units': 'meters', 'variant': D.name,
            'coordinate_system': 'Blender: X cephe boyunca, -Y sokak, +Y arka, Z yukarı. Unity: (x, y, z) -> (-x, z, -y).',
            'play_bounds': {'min': [x0, D.play_y0], 'max': [x1, round(D.play_y1, 4)]},
            'counts': {'FireNode': sum(k.startswith('FireNode') for k in m), 'Resident': sum(k.startswith('Resident') for k in m), 'Door': len(doors)},
            'markers': m, 'doors': doors, 'colliders': COLLIDERS,
            'collider_note': 'Kutu: center/size metre, rotation_x_deg Blender X ekseni çevresinde (+ = +Y yönünde yükselir). kind=ramp düz eğik kutudur; basamak collider\'ı yoktur.',
            'no_collider': ['SM_YanginApartman_Shell_F3', 'SM_YanginApartman_Roof', 'SM_YanginApartman_Facade_F3', 'SM_YanginApartman_FireEscape_F3', 'SM_YanginApartman_Backdrop_*'],
            'floor_objects': {k: v for k, v in sorted(FLOOR_TAGS.items()) if v is not None}}


# ---------------------------------------------------------------- sunum (FBX'e girmez)
def mannequin(name, x, y, z, yaw=0, mat='Hydrant'):
    """1,50 m boyunda tıknaz boy mankeni."""
    g = Geo('RENDER_' + name)
    g.xf = Matrix.Translation((x, y, z)) @ Matrix.Rotation(math.radians(yaw), 4, 'Z')
    for s in (-1, 1):
        g.lathe((s * .11, 0, 0), [(.10, 0), (.10, .1), (.085, .12), (.09, .48)], 'GlassDark', n=8)
        g.beam((s * .24, 0, .84), (s * .34, -.04, .5), .11, .11, 'ClothBlue')
        g.blob((s * .35, -.045, .45), (.07, .07, .07), ('PlasterCream',) * 3, sub=1, jitter=0)
    g.lathe((0, 0, .44), [(.19, 0), (.23, .12), (.20, .46), (.10, .5)], 'ClothBlue', n=10)
    g.blob((0, 0, 1.18), (.27, .26, .26), ('PlasterCream',) * 3, sub=2, jitter=0)
    g.lathe((0, 0, 1.24), [(.31, 0), (.29, .06), (.22, .19), (.08, .26)], mat, n=10)
    for s in (-1, 1):
        g.box(s * .1 - .025, s * .1 + .025, -.265, -.235, 1.14, 1.21, 'Iron')
    return g.finish(None)


def trampoline_dummy():
    g = Geo('RENDER_Trampoline')
    x, y = D.trampoline
    r, h = D.trampoline_d / 2, D.trampoline_h
    n = 20
    P = lambda rr, i, z: (x + rr * math.cos(2 * math.pi * i / n), y + rr * math.sin(2 * math.pi * i / n), z)
    g.face([P(r - .16, i, h - .04) for i in range(n)], 'Hydrant', (0, 0, 1))
    g.face([P(r - .16, i, h - .06) for i in range(n)], 'Hydrant', (0, 0, -1))
    for i in range(n):
        g.beam(P(r - .08, i, h), P(r - .08, i + 1, h), .16, .10, 'Iron')
        if i % 4 == 0:
            g.beam(P(r - .08, i, h), P(r - .02, i, 0), .07, .07, 'Iron')
    return g.finish(None)


def import_vehicle(marker, data):
    path = rt.ROOT / data['asset']
    if not path.exists():
        return []
    before = set(bpy.data.objects)
    bpy.ops.import_scene.fbx(filepath=str(path))
    new = [o for o in bpy.data.objects if o not in before]
    root = bpy.data.objects.new('RENDER_' + marker, None)
    bpy.context.collection.objects.link(root)
    for o in new:
        if o.parent is None:
            o.parent = root
    root.location = data['position']
    root.rotation_euler.z = math.radians(data['yaw_deg'])
    return new + [root]


def camera(name, loc, target, lens, ortho=None):
    cam = bpy.data.cameras.new(name)
    obj = bpy.data.objects.new(name, cam)
    bpy.context.collection.objects.link(obj)
    obj.location = loc
    obj.rotation_euler = (Vector(target) - Vector(loc)).to_track_quat('-Z', 'Y').to_euler()
    cam.lens = lens
    cam.clip_start, cam.clip_end = .05, 600
    if ortho:
        cam.type, cam.ortho_scale = 'ORTHO', ortho
    return obj


def setup_scene():
    sc = bpy.context.scene
    sc.render.engine = 'CYCLES'
    sc.cycles.samples = 96
    sc.cycles.use_denoising = True
    sc.cycles.seed = 7
    sc.cycles.max_bounces = 7
    sc.cycles.transparent_max_bounces = 12
    device = 'CPU'
    prefs = bpy.context.preferences.addons['cycles'].preferences
    for backend in ('OPTIX', 'CUDA'):
        try:
            prefs.compute_device_type = backend
        except TypeError:
            continue
        prefs.get_devices()
        if any(d.type == backend for d in prefs.devices):
            for d in prefs.devices:
                d.use = d.type == backend
            sc.cycles.device, device = 'GPU', backend
            break
    sc['render_device'] = device
    sc.render.resolution_x, sc.render.resolution_y = 1600, 900
    sc.render.image_settings.file_format = 'PNG'
    sc.view_settings.view_transform = 'Khronos PBR Neutral'
    sc.view_settings.exposure = 0
    world = bpy.data.worlds.new('RENDER_Sunset')
    sc.world = world
    world.use_nodes = True
    nt = world.node_tree
    bg = nt.nodes['Background']
    tex, sep, ramp = nt.nodes.new('ShaderNodeTexCoord'), nt.nodes.new('ShaderNodeSeparateXYZ'), nt.nodes.new('ShaderNodeValToRGB')
    nt.links.new(tex.outputs['Generated'], sep.inputs[0])
    nt.links.new(sep.outputs['Z'], ramp.inputs[0])
    el = ramp.color_ramp.elements
    el[0].position, el[0].color = 0.0, (*rt.hex_to_linear('#F3BE84'), 1)
    el[1].position, el[1].color = .75, (*rt.hex_to_linear('#B9B6BC'), 1)
    e = el.new(.10)
    e.color = (*rt.hex_to_linear('#F5CFA0'), 1)
    e = el.new(.32)
    e.color = (*rt.hex_to_linear('#EAD6BC'), 1)
    nt.links.new(ramp.outputs[0], bg.inputs[0])
    # Kamera gökyüzünü olduğu gibi görür; aydınlatma biraz kısılır ki güneş gölgesi okunsun
    ray, mix, amb, out = nt.nodes.new('ShaderNodeLightPath'), nt.nodes.new('ShaderNodeMixShader'), nt.nodes.new('ShaderNodeBackground'), nt.nodes['World Output']
    amb.inputs[0].default_value = (.74, .77, .86, 1)
    amb.inputs[1].default_value = .78
    bg.inputs[1].default_value = .95
    nt.links.new(ray.outputs['Is Camera Ray'], mix.inputs[0])
    nt.links.new(amb.outputs[0], mix.inputs[1])
    nt.links.new(bg.outputs[0], mix.inputs[2])
    nt.links.new(mix.outputs[0], out.inputs['Surface'])
    sun = bpy.data.lights.new('RENDER_Sun', 'SUN')
    sun.energy, sun.angle, sun.color = 3.1, math.radians(2.5), (1.0, .86, .68)
    so = bpy.data.objects.new('RENDER_Sun', sun)
    bpy.context.collection.objects.link(so)
    so.rotation_euler = Vector((-.62, .80, -.62)).to_track_quat('-Z', 'Y').to_euler()
    for f in range(3):                         # iç aydınlatma: yalnız oyuncu kamerası karelerinde açılır
        for x, y, p in ((-3.6, D.mid, 38), (0, D.mid, 38), (3.6, D.mid, 38), (0, D.outer + 2.2, 30), (0, D.back - 1.0, 40)):
            l = bpy.data.lights.new('RENDER_In', 'POINT')
            l.energy, l.color, l.shadow_soft_size = p, (1, .92, .80), .25
            o = bpy.data.objects.new(f'RENDER_In_F{f}', l)
            o.location = (x, y, f * D.step + D.ceil - .35 - (.35 if y > D.stair1 and f < 2 else 0))
            bpy.context.collection.objects.link(o)
            o.hide_render = True


def render_views(args, out, data):
    sc = bpy.context.scene
    marks = data['markers']
    folder = out / 'renders' / f'round_{args.round:02}'
    folder.mkdir(parents=True, exist_ok=True)
    doors = []
    for d in data['doors']:
        src = bpy.data.objects[d['leaf']]
        o = bpy.data.objects.new('RENDER_' + d['name'], src.data)
        bpy.context.collection.objects.link(o)
        o.location = d['position']
        o.rotation_euler.z = math.radians(d['yaw_deg'] + (0 if 'Exit' in d['name'] or 'Balcony' in d['name'] else d['open_deg'] * .8))
        doors.append((o, d['floor']))
    for o in OBJECTS['Door']:
        o.hide_render = True
    cars = import_vehicle('Minivan', marks['Minivan']) + import_vehicle('Ambulance', marks['Ambulance'])
    tramp = trampoline_dummy()
    H, dep = D.step, D.D
    street_people = [mannequin('Man_S1', -1.6, -3.6, 0, 100, 'ClothYellow'), mannequin('Man_S2', 2.4, -6.4, -D.curb, 160)]
    cor = mannequin('Man_Cor', -2.4, D.mid, H, 90)
    ty = D.cor1 + D.run * .45
    stair = mannequin('Man_Stair', D.well - D.flight / 2, ty, (ty - D.cor1) * math.tan(math.radians(D.stair_deg)) + D.riser / 2, 180)
    cuts = []
    for f in range(3):
        cuts.append([mannequin(f'Man_Cut{f}_{i}', x, y, z, 0, c) for i, (x, y, z, c) in enumerate(((2.2, D.mid, f * H, 'Hydrant'), (0, 2.3, f * H, 'ClothYellow')))])
    pivot = Vector((-2.4, D.mid, H + 1.3))
    pit = math.radians(12)
    cor_cam = pivot + Vector((-math.cos(pit), 0, math.sin(pit))) * 3
    sp = Vector((D.well - D.flight / 2, ty, stair.data.vertices[0].co.z * 0 + (ty - D.cor1) * math.tan(math.radians(D.stair_deg)) + 1.3))
    st_cam = sp + Vector((-.30, -math.cos(pit), math.sin(pit) * .6)).normalized() * 3
    views = {
        'sokak': (camera('CAM_sokak', (22.5, -27.5, 12.4), (.6, 0, 5.9), 31.5), 'all'),
        'on': (camera('CAM_on', (0, -40, 7.5), (0, 0, 7.3), 50), 'front'),
        'yan': (camera('CAM_yan', (40, -7, 8.0), (4, 5.6, 7.2), 48), 'side'),
        'kesit_kat0': (camera('CAM_k0', (0, -7.5, 21), (0, dep / 2 - .1, 0), 36), 0),
        'kesit_kat1': (camera('CAM_k1', (0, -7.5, 21 + H), (0, dep / 2 - .1, H), 36), 1),
        'kesit_kat2': (camera('CAM_k2', (0, -7.5, 21 + 2 * H), (0, dep / 2 - .1, 2 * H), 36), 2),
        'koridor': (camera('CAM_koridor', cor_cam, pivot + Vector((.6, 0, 0)), 20), 'in'),
        'merdiven': (camera('CAM_merdiven', st_cam, sp + Vector((0, .5, .1)), 20), 'in'),
        'sokak_oyuncu': (camera('CAM_oyuncu', (4.4, -8.1, 1.75), (-1.0, 0, 3.9), 18), 'all'),
    }
    inside = [o for o in bpy.data.objects if o.name.startswith('RENDER_In_F')]
    everything = [o for k, l in OBJECTS.items() if k != 'Door' for o in l]
    times = {}
    wanted = args.views.split(',') if args.views else list(views)
    for name in wanted:
        cam, mode = views[name]
        top = mode if isinstance(mode, int) else 9
        for o in everything:
            fl = FLOOR_TAGS.get(o.name)
            o.hide_render = (fl is not None and fl > top) or (mode in ('front',) and o.name.endswith('Backdrop_Opposite')) or (mode == 'side' and o.name.endswith('Backdrop_Right'))
        for o, fl in doors:
            o.hide_render = fl > top
        for o in cars:
            o.hide_render = mode in ('side', 'front')
        tramp.hide_render = False
        for o in street_people:
            o.hide_render = mode == 'in'
        cor.hide_render, stair.hide_render = name != 'koridor', name != 'merdiven'
        for f, l in enumerate(cuts):
            for o in l:
                o.hide_render = mode != f
        for o in inside:
            o.hide_render = mode != 'in'
        sc.camera = cam
        sc.view_settings.exposure = .25 if mode == 'in' else 0
        path = folder / f'{name}.png'
        sc.render.filepath = str(path)
        t = time.perf_counter()
        for attempt in range(3):
            bpy.ops.render.render(write_still=True)
            if not dark(path):
                break
        times[name] = time.perf_counter() - t
        print('RENDER', name, round(times[name], 1), flush=True)
    if 'sokak' in wanted:
        compare(rt.ROOT / 'ArtSource/YanginApartman/references/01_dis_cephe.jpg', folder / 'sokak.png', folder / 'compare_sokak.png')
    return times


def pixels(path, w=None, h=None):
    import numpy as np
    img = bpy.data.images.load(str(path), check_existing=False)
    if w:
        img.scale(w, h)
    a = np.array(img.pixels[:], dtype=np.float32).reshape(img.size[1], img.size[0], 4)
    bpy.data.images.remove(img)
    return a


def dark(path):
    return float(pixels(path)[..., :3].mean()) < .08


def compare(ref, render, target):
    import numpy as np
    a = np.concatenate([pixels(ref, 1600, 900), pixels(render, 1600, 900)], axis=1)
    img = bpy.data.images.new('compare', 3200, 900)
    img.pixels.foreach_set(a.ravel())
    img.filepath_raw, img.file_format = str(target), 'PNG'
    img.save()
    bpy.data.images.remove(img)


# ---------------------------------------------------------------- ana akış
def main():
    global D
    args = rt.parse_args(extra_args=lambda p: (p.add_argument('--variant', choices=sorted(VARIANTS), default='B'), p.add_argument('--views', default='')))
    started = time.perf_counter()
    D = Dim(args.variant)
    out = rt.ROOT / 'Export/YanginApartman'
    if args.variant != 'B':
        out = out / f'variant_{args.variant}'
    out.mkdir(parents=True, exist_ok=True)
    rt.reset_scene()
    MATS.update(rt.make_materials(PALETTE, prefix='M_YA_', overrides=OVERRIDES, roughness=.8, specular=.22))
    for f in range(4):
        make_shell(f)
        make_facade(f)
    make_roof()
    make_stairs()
    make_escape()
    make_street()
    make_backdrop()
    make_doors()
    doors = door_placements()
    data = make_markers(doors)
    bpy.context.view_layer.update()
    objects = [o for l in OBJECTS.values() for o in l]
    digest = rt.geometry_digest(objects)
    tris = {o.name: rt.tri_count(o) for o in sorted(objects, key=lambda o: o.name)}
    modules = {k: sum(tris[o.name] for o in l) for k, l in OBJECTS.items()}
    for name, l in OBJECTS.items():
        rt.export_fbx(out / f'{ASSET}_{name}.fbx', l)
    rt.write_meta(out / 'markers.json', data)
    used = sorted({m.name for o in objects for m in o.data.materials})
    rt.write_meta(out / 'yangin_apartman_meta.json', {
        'asset': 'YanginApartman', 'variant': args.variant, 'units': 'meters', 'geometry_sha256': digest,
        'dimensions': D.table(),
        'modules': {k: {'fbx': f'{ASSET}_{k}.fbx', 'triangles': modules[k], 'objects': {o.name: {'triangles': tris[o.name], 'pivot_m': [round(v, 4) for v in o.location],
                                                                                              'floor': FLOOR_TAGS[o.name]} for o in l}} for k, l in OBJECTS.items()},
        'materials': {f'M_YA_{k}': v for k, v in PALETTE.items() if f'M_YA_{k}' in used},
        'glass_alpha': {'M_YA_Glass': OVERRIDES['Glass']['alpha']},
        'soot_variants': {f'M_YA_{k}': v for k, v in SOOT_VARIANTS.items()},
        'notes': ['Bütün modüller dünya orijininde yerleşir; Door kanatları hariç (menteşe pivotlu, yerleşim markers.json/doors).',
                  'Kesit görünümü: floor > oyuncu katı olan objeler gizlenir (markers.json/floor_objects); bir katın tavanı üst katın objesindedir.',
                  'soot_variants: aynı materyal slot\'una basılacak isli/yanık renk; geometri değişmez.'],
    })
    times = {}
    if not args.no_render:
        setup_scene()
        times = render_views(args, out, data)
        bpy.ops.wm.save_as_mainfile(filepath=str(out / 'YanginApartman.blend'), compress=True)
    entry = rt.make_build_entry(geometry_sha256=digest, source_sha256=rt.source_digest(__file__), round_num=args.round, triangles=sum(tris.values()),
                                camera_render_seconds=times, started=started)
    playable = sum(v for k, v in modules.items() if k != 'Backdrop')
    rt.write_stats(out / 'stats.json', entry, total_triangles=sum(tris.values()), object_triangles=tris,
                   materials={f'M_YA_{k}': v for k, v in PALETTE.items() if f'M_YA_{k}' in used},
                   extra={'variant': args.variant, 'module_triangles': modules, 'playable_triangles': playable, 'backdrop_triangles': modules['Backdrop']})
    print('MODULES', modules, 'PLAYABLE', playable, flush=True)


if __name__ == '__main__':
    rt.run(main)

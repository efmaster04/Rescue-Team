"""Low-poly handheld red fire extinguisher prop (SM_FireExtinguisher) using rt_common.

Blender 5.2, meters, +Z up, -Y forward (manometer on front -Y side; hose leaves the
neck sideways and runs down the +X side of the body, nozzle at the +X lower side),
bottom-center pivot (0, 0, 0), single-hand hold point empty Grip_R at handle midpoint.

Run from repo root:
  "C:/Program Files/Blender Foundation/Blender 5.2/blender.exe" -b --factory-startup --python-exit-code 1 --python tools/blender/build_fire_extinguisher.py -- [--no-render] [--round N]
"""
import math
from pathlib import Path
import sys
import time

sys.dont_write_bytecode = True
sys.path.insert(0, str(Path(__file__).resolve().parent))

import bmesh
import bpy
from bpy_extras.object_utils import world_to_camera_view
from mathutils import Matrix, Vector
import numpy as np
import rt_common as rt

OUT = rt.ROOT / 'Export/Props/FireExtinguisher'
REF_IMG = rt.ROOT / 'ArtSource/FireExtinguisher/references/01_turnaround.jpg'
CREW_FBX = rt.ROOT / 'Export/RescueCrew/SK_RescueCrew_Blue.fbx'

NAME = 'SM_FireExtinguisher'
TAU = 2.0 * math.pi

PALETTE = {
    'Red': 'D9483B',  # r2: konseptin mercan kırmızısı (C8281E çok koyuydu)
    'Black': '1E1E22',
    'Metal': 'A8ADB5',
    'Cream': 'F2EDE0',
}

MAT_ORDER = ('Red', 'Black', 'Metal', 'Cream')
MAT_IDX = {key: idx for idx, key in enumerate(MAT_ORDER)}

MAT_OVERRIDES = {
    'Red': {'roughness': 0.52, 'specular': 0.25, 'metallic': 0.0},
    'Black': {'roughness': 0.68, 'specular': 0.22, 'metallic': 0.0},
    'Metal': {'roughness': 0.38, 'specular': 0.50, 'metallic': 0.75},
    'Cream': {'roughness': 0.72, 'specular': 0.20, 'metallic': 0.0},
}

# Brief specifications (dimension source of truth)
TARGET_HEIGHT_M = 0.50
BODY_DIAMETER_M = 0.16
BODY_HEIGHT_M = 0.36
# r2: şef görsel turu "tutamak kolu biraz daha kalın ve kısa" dedi; 0.20 -> 0.185 m (Y -0.025..0.160)
HANDLE_LENGTH_M = 0.185
MIN_TRIS = 600
MAX_TRIS = 1500

# Single-hand hold point at midpoint of lower carry handle (Y 0.014..0.160)
GRIP_R_POS = (0.0, 0.087, 0.430)

# Hose/nozzle column on the +X side of the body (r2: no longer in front of the cream band)
HOSE_X_BOTTOM = 0.100
HOSE_Y = 0.0

# Hose centerline: leaves the +X valve port sideways, arcs out and runs down the +X side
HOSE_PATH = [
    (0.036, HOSE_Y, 0.405),  # starts inside the metal port
    (0.058, HOSE_Y, 0.404),
    (0.078, HOSE_Y, 0.396),
    (0.095, HOSE_Y, 0.379),
    (0.106, HOSE_Y, 0.352),
    (0.112, HOSE_Y, 0.310),
    (0.114, HOSE_Y, 0.255),
    (0.113, HOSE_Y, 0.200),
    (0.109, HOSE_Y, 0.150),
    (0.104, HOSE_Y, 0.115),
    (0.101, HOSE_Y, 0.097),
    (HOSE_X_BOTTOM, HOSE_Y, 0.090),  # ends inside the retaining clip
]


def _round_pt(pt):
    return (round(float(pt[0]), 4), round(float(pt[1]), 4), round(float(pt[2]), 4))


class MeshBuilder:
    """Builds closed, outward-oriented, triangulated flat-shaded sub-shells."""

    def __init__(self):
        self.verts = []
        self.faces = []
        self.face_mats = []

    def add_shell(self, verts, faces, mat_or_mats):
        bm = bmesh.new()
        bm_verts = [bm.verts.new(_round_pt(v)) for v in verts]
        bm.verts.ensure_lookup_table()
        if isinstance(mat_or_mats, int):
            mats = [mat_or_mats] * len(faces)
        else:
            mats = list(mat_or_mats)
        if len(mats) != len(faces):
            bm.free()
            raise ValueError(f'Material list length {len(mats)} != face count {len(faces)}')
        for face_idx, m_idx in zip(faces, mats):
            f = bm.faces.new([bm_verts[i] for i in face_idx])
            f.material_index = m_idx
        bmesh.ops.recalc_face_normals(bm, faces=list(bm.faces))
        bmesh.ops.triangulate(
            bm,
            faces=list(bm.faces),
            quad_method='FIXED',
            ngon_method='EAR_CLIP',
        )
        bm.verts.ensure_lookup_table()
        bm.verts.index_update()
        offset = len(self.verts)
        for v in bm.verts:
            self.verts.append(_round_pt(v.co))
        for f in bm.faces:
            if len(f.verts) != 3:
                bm.free()
                raise RuntimeError(f'Non-triangle face after triangulation: {len(f.verts)}')
            area = f.calc_area()
            if area <= 1e-10:
                bm.free()
                raise RuntimeError(f'Zero-area triangle detected: area={area:.3e}')
            self.faces.append(tuple(offset + v.index for v in f.verts))
            self.face_mats.append(f.material_index)
        bm.free()

    def add_lathe_frame(
        self,
        origin,
        axis_z,
        axis_x,
        profile,
        sides,
        band_mats,
        bottom_mat,
        top_mat,
        phase=0.0,
    ):
        """Closed surface of revolution along local axis_z with radial rings (r, z)."""
        orig = Vector(origin)
        az = Vector(axis_z).normalized()
        ax = Vector(axis_x)
        ax = (ax - az * ax.dot(az)).normalized()
        ay = az.cross(ax).normalized()

        ring_count = len(profile)
        if ring_count < 2 or len(band_mats) != ring_count - 1:
            raise ValueError('Invalid lathe profile / band_mats lengths')

        verts = [orig + az * profile[0][1]]
        for r, z in profile:
            for i in range(sides):
                ang = TAU * i / sides + phase
                pt = orig + (ax * math.cos(ang) + ay * math.sin(ang)) * r + az * z
                verts.append(pt)
        verts.append(orig + az * profile[-1][1])

        faces = []
        mats = []
        # Bottom cap fan
        for i in range(sides):
            ni = (i + 1) % sides
            faces.append((0, 1 + ni, 1 + i))
            mats.append(bottom_mat)
        # Side quad bands
        for k in range(ring_count - 1):
            r0 = 1 + k * sides
            r1 = 1 + (k + 1) * sides
            m = band_mats[k]
            for i in range(sides):
                ni = (i + 1) % sides
                faces.append((r0 + i, r0 + ni, r1 + ni, r1 + i))
                mats.append(m)
        # Top cap fan
        top_pole = 1 + ring_count * sides
        last = 1 + (ring_count - 1) * sides
        for i in range(sides):
            ni = (i + 1) % sides
            faces.append((top_pole, last + i, last + ni))
            mats.append(top_mat)

        self.add_shell(verts, faces, mats)

    def add_cylinder_axis(self, p0, p1, radius, sides, mat, phase=0.0):
        a = Vector(p0)
        b = Vector(p1)
        d = b - a
        az = d.normalized()
        ref = Vector((0.0, 0.0, 1.0)) if abs(az.z) < 0.9 else Vector((1.0, 0.0, 0.0))
        ax = ref.cross(az).normalized()
        ay = az.cross(ax).normalized()

        verts = []
        for end in (a, b):
            for i in range(sides):
                ang = TAU * i / sides + phase
                verts.append(end + (ax * math.cos(ang) + ay * math.sin(ang)) * radius)

        faces = [
            (i, (i + 1) % sides, sides + (i + 1) % sides, sides + i)
            for i in range(sides)
        ]
        faces.append(tuple(range(sides - 1, -1, -1)))
        faces.append(tuple(range(sides, 2 * sides)))
        self.add_shell(verts, faces, mat)

    def add_swept_chamfer_beam(self, stations, mat):
        """Sweeps an 8-vertex chamfered rectangle across YZ stations (y, z0, z1, hw, ch)."""
        verts = []
        for y, z0, z1, hw, ch in stations:
            c = min(ch, hw * 0.45, (z1 - z0) * 0.45)
            verts.extend([
                (-hw + c, y, z1),
                (hw - c, y, z1),
                (hw, y, z1 - c),
                (hw, y, z0 + c),
                (hw - c, y, z0),
                (-hw + c, y, z0),
                (-hw, y, z0 + c),
                (-hw, y, z1 - c),
            ])
        sides = 8
        faces = []
        for k in range(len(stations) - 1):
            r0 = k * sides
            r1 = (k + 1) * sides
            for i in range(sides):
                ni = (i + 1) % sides
                faces.append((r0 + i, r0 + ni, r1 + ni, r1 + i))
        faces.append(tuple(range(sides - 1, -1, -1)))
        last = (len(stations) - 1) * sides
        faces.append(tuple(range(last, last + sides)))
        self.add_shell(verts, faces, mat)

    def add_tube(self, points, radius, sides, mat, ref_axis=(1.0, 0.0, 0.0)):
        pts = [Vector(p) for p in points]
        ref = Vector(ref_axis).normalized()
        verts = []
        for k, p in enumerate(pts):
            d = (pts[min(k + 1, len(pts) - 1)] - pts[max(k - 1, 0)]).normalized()
            w = d.cross(ref).normalized()
            u = w.cross(d).normalized()
            for i in range(sides):
                ang = TAU * i / sides
                verts.append(p + (u * math.cos(ang) + w * math.sin(ang)) * radius)
        faces = []
        for k in range(len(pts) - 1):
            r0 = k * sides
            r1 = (k + 1) * sides
            for i in range(sides):
                ni = (i + 1) % sides
                faces.append((r0 + i, r0 + ni, r1 + ni, r1 + i))
        faces.append(tuple(range(sides - 1, -1, -1)))
        last = (len(pts) - 1) * sides
        faces.append(tuple(range(last, last + sides)))
        self.add_shell(verts, faces, mat)

    def add_torus_frame(self, center, axis_z, axis_x, major, minor, maj_seg, min_seg, mat):
        c = Vector(center)
        az = Vector(axis_z).normalized()
        ax = Vector(axis_x)
        ax = (ax - az * ax.dot(az)).normalized()
        ay = az.cross(ax).normalized()

        verts = []
        for i in range(maj_seg):
            a = TAU * i / maj_seg
            radial = ax * math.cos(a) + ay * math.sin(a)
            for j in range(min_seg):
                b = TAU * j / min_seg
                pt = c + radial * (major + minor * math.cos(b)) + az * (minor * math.sin(b))
                verts.append(pt)
        faces = []
        for i in range(maj_seg):
            ni = (i + 1) % maj_seg
            for j in range(min_seg):
                nj = (j + 1) % min_seg
                a_idx = i * min_seg + j
                b_idx = i * min_seg + nj
                c_idx = ni * min_seg + nj
                d_idx = ni * min_seg + j
                faces.append((a_idx, d_idx, c_idx, b_idx))
        self.add_shell(verts, faces, mat)

    def add_oriented_wedge(self, origin, ax, ay, az, x0, x1, y0_lo, y0_hi, y1_lo, y1_hi, z0, z1, mat):
        """Adds an 8-vertex oriented box/wedge in local (ax, ay, az) frame."""
        o = Vector(origin)
        u = Vector(ax).normalized()
        v = Vector(ay).normalized()
        w = Vector(az).normalized()

        def pt(x, y, z):
            return o + u * x + v * y + w * z

        verts = [
            pt(x0, y0_lo, z0),
            pt(x1, y1_lo, z0),
            pt(x1, y1_hi, z0),
            pt(x0, y0_hi, z0),
            pt(x0, y0_lo, z1),
            pt(x1, y1_lo, z1),
            pt(x1, y1_hi, z1),
            pt(x0, y0_hi, z1),
        ]
        faces = [
            (0, 3, 2, 1),
            (4, 5, 6, 7),
            (0, 1, 5, 4),
            (2, 3, 7, 6),
            (0, 4, 7, 3),
            (1, 2, 6, 5),
        ]
        self.add_shell(verts, faces, mat)


def build_geometry():
    mb = MeshBuilder()
    red = MAT_IDX['Red']
    black = MAT_IDX['Black']
    metal = MAT_IDX['Metal']
    cream = MAT_IDX['Cream']

    # 1. Main cylinder tank (0.16 m outer diameter, 0.36 m height) + flush-stepped cream band
    tank_profile = [
        (0.0440, 0.0000),  # bottom flat contact disk at Z=0
        (0.0630, 0.0085),
        (0.0745, 0.0235),
        (0.0792, 0.0440),  # lower red wall
        (0.0792, 0.1160),  # cream band lower lip
        (0.0800, 0.1180),  # cream band outer diameter = 0.1600 m
        (0.0800, 0.2420),
        (0.0792, 0.2440),  # cream band upper lip
        (0.0792, 0.2940),  # upper red wall
        (0.0740, 0.3190),  # upper dome curve
        (0.0610, 0.3400),
        (0.0430, 0.3535),
        (0.0280, 0.3600),  # top shoulder at Z=0.3600 m
    ]
    tank_band_mats = [
        red, red, red, red,
        cream, cream, cream,
        red, red, red, red, red,
    ]
    mb.add_lathe_frame(
        origin=(0.0, 0.0, 0.0),
        axis_z=(0.0, 0.0, 1.0),
        axis_x=(1.0, 0.0, 0.0),
        profile=tank_profile,
        sides=16,
        band_mats=tank_band_mats,
        bottom_mat=red,
        top_mat=red,
        phase=0.0,
    )

    # 2. Short black neck collar + metallic valve body
    neck_valve_profile = [
        (0.0315, 0.3540),  # anchored inside dome top
        (0.0315, 0.3765),  # black neck collar
        (0.0285, 0.3800),
        (0.0240, 0.3800),  # step into metal valve
        (0.0240, 0.4260),  # metal valve wall
        (0.0215, 0.4290),
    ]
    neck_valve_mats = [black, black, black, metal, metal]
    mb.add_lathe_frame(
        origin=(0.0, 0.0, 0.0),
        axis_z=(0.0, 0.0, 1.0),
        axis_x=(1.0, 0.0, 0.0),
        profile=neck_valve_profile,
        sides=12,
        band_mats=neck_valve_mats,
        bottom_mat=black,
        top_mat=metal,
        phase=0.0,
    )

    # 3. Horizontal metal hose fitting port on the +X side of the valve (r2: was front -Y)
    mb.add_cylinder_axis(
        p0=(0.014, HOSE_Y, 0.405),
        p1=(0.046, HOSE_Y, 0.405),
        radius=0.0135,
        sides=8,
        mat=metal,
    )

    # 4. Pivot housing + upper squeeze lever (Y span -0.025..+0.160 = 0.185 m, top Z = 0.50 m)
    # r2: konseptteki gibi daha kalın (uçta 2.0 cm) ve daha kısa
    upper_lever_stations = [
        (-0.025, 0.434, 0.458, 0.0170, 0.0035),
        (-0.014, 0.422, 0.468, 0.0200, 0.0045),
        (0.024, 0.422, 0.472, 0.0200, 0.0045),
        (0.046, 0.450, 0.478, 0.0175, 0.0040),
        (0.105, 0.467, 0.491, 0.0165, 0.0040),
        (0.160, 0.480, 0.500, 0.0150, 0.0035),
    ]
    mb.add_swept_chamfer_beam(upper_lever_stations, black)

    # 5. Lower fixed carry handle (Grip_R at midpoint (0, 0.087, 0.430)), same tip Y as the lever
    lower_handle_stations = [
        (0.014, 0.423, 0.445, 0.0155, 0.0035),
        (0.048, 0.421, 0.442, 0.0150, 0.0035),
        (0.095, 0.418, 0.438, 0.0145, 0.0035),
        (0.138, 0.411, 0.430, 0.0135, 0.0035),
        (0.160, 0.398, 0.413, 0.0120, 0.0030),
    ]
    mb.add_swept_chamfer_beam(lower_handle_stations, black)

    # 6. Metallic pivot rivet pin through handle head
    mb.add_cylinder_axis(
        p0=(-0.0225, 0.006, 0.442),  # r2: lever head half-width is now 0.020
        p1=(0.0225, 0.006, 0.442),
        radius=0.0042,
        sides=6,
        mat=metal,
    )

    # 7. Pressure gauge / manometer (no numbers; front-right of valve, visible from -Y and -X)
    gauge_base = Vector((-0.015, -0.017, 0.405))
    gauge_n = Vector((-0.65, -0.76, 0.0)).normalized()
    gauge_up = Vector((0.0, 0.0, 1.0))
    gauge_right = gauge_up.cross(gauge_n).normalized()

    # Short metal stem into valve
    mb.add_cylinder_axis(
        p0=gauge_base,
        p1=gauge_base + gauge_n * 0.012,
        radius=0.0085,
        sides=8,
        mat=metal,
    )
    # Chunky metal bezel + recessed cream dial
    gauge_profile = [
        (0.0185, 0.0090),
        (0.0210, 0.0110),
        (0.0210, 0.0230),
        (0.0195, 0.0250),
        (0.0165, 0.0250),
        (0.0165, 0.0225),
    ]
    gauge_band_mats = [metal, metal, metal, metal, metal]
    mb.add_lathe_frame(
        origin=gauge_base,
        axis_z=gauge_n,
        axis_x=gauge_right,
        profile=gauge_profile,
        sides=12,
        band_mats=gauge_band_mats,
        bottom_mat=metal,
        top_mat=cream,
        phase=0.0,
    )
    # Small black pointer needle tilted ~30 deg right of vertical
    needle_ang = math.radians(32.0)
    needle_dir = (gauge_up * math.cos(needle_ang) + gauge_right * math.sin(needle_ang)).normalized()
    needle_side = gauge_n.cross(needle_dir).normalized()
    mb.add_oriented_wedge(
        origin=gauge_base + gauge_n * 0.0225,
        ax=needle_dir,
        ay=needle_side,
        az=gauge_n,
        x0=-0.0032,
        x1=0.0120,
        y0_lo=-0.0017,
        y0_hi=0.0017,
        y1_lo=-0.0007,
        y1_hi=0.0007,
        z0=0.0000,
        z1=0.0023,
        mat=black,
    )

    # 8. Safety pin shaft + hanging pull-ring (metal)
    mb.add_cylinder_axis(
        p0=(-0.026, 0.018, 0.431),  # r2: lever head is wider, keep the pin end visible
        p1=(0.020, 0.018, 0.431),
        radius=0.0026,
        sides=6,
        mat=metal,
    )
    ring_axis_z = Vector((-0.92, -0.26, 0.28)).normalized()
    ring_axis_x = Vector((0.0, 1.0, 0.0))
    mb.add_torus_frame(
        center=(-0.025, 0.022, 0.413),
        axis_z=ring_axis_z,
        axis_x=ring_axis_x,
        major=0.0180,
        minor=0.0028,
        maj_seg=12,
        min_seg=4,
        mat=metal,
    )

    # 9. Curved black hose down the +X side. Path lies in the XZ plane, so the ring
    # reference axis is Y (never parallel to the hose tangent).
    mb.add_tube(HOSE_PATH, radius=0.0105, sides=8, mat=black, ref_axis=(0.0, 1.0, 0.0))

    # 10. Metal retaining clip holding hose to lower body (+X side)
    mb.add_cylinder_axis(
        p0=(HOSE_X_BOTTOM, HOSE_Y, 0.079),
        p1=(HOSE_X_BOTTOM, HOSE_Y, 0.097),
        radius=0.0135,
        sides=8,
        mat=metal,
    )
    # Bracket bridging body wall (r=0.0792) and clip; inner end sinks into the body
    mb.add_oriented_wedge(
        origin=(0.088, HOSE_Y, 0.088),
        ax=(1.0, 0.0, 0.0),
        ay=(0.0, 1.0, 0.0),
        az=(0.0, 0.0, 1.0),
        x0=-0.0120,
        x1=0.0120,
        y0_lo=-0.0070,
        y0_hi=0.0070,
        y1_lo=-0.0070,
        y1_hi=0.0070,
        z0=-0.0070,
        z1=0.0070,
        mat=metal,
    )

    # 11. Small conical nozzle at end of hose (+X lower side, well above Z=0)
    nozzle_profile = [
        (0.0105, 0.0800),  # anchored inside clip
        (0.0115, 0.0700),
        (0.0170, 0.0415),  # flared cone lip
        (0.0155, 0.0380),  # bottom bevel
        (0.0095, 0.0380),  # inner bore rim
    ]
    nozzle_band_mats = [black, black, black, black]
    mb.add_lathe_frame(
        origin=(HOSE_X_BOTTOM, HOSE_Y, 0.0),
        axis_z=(0.0, 0.0, 1.0),
        axis_x=(1.0, 0.0, 0.0),
        profile=nozzle_profile,
        sides=8,
        band_mats=nozzle_band_mats,
        bottom_mat=black,
        top_mat=black,
        phase=0.0,
    )

    return mb


def create_asset(materials):
    mb = build_geometry()

    mesh = bpy.data.meshes.new(NAME)
    mesh.from_pydata(mb.verts, [], mb.faces)
    for key in MAT_ORDER:
        mesh.materials.append(materials[key])
    for poly, m_idx in zip(mesh.polygons, mb.face_mats):
        poly.material_index = m_idx
        poly.use_smooth = False
    mesh.validate(verbose=False)
    mesh.update()

    obj = bpy.data.objects.new(NAME, mesh)
    bpy.context.collection.objects.link(obj)

    grip = bpy.data.objects.new('Grip_R', None)
    grip.empty_display_type = 'ARROWS'
    grip.empty_display_size = 0.03
    grip.location = GRIP_R_POS
    bpy.context.collection.objects.link(grip)
    grip.parent = obj

    bpy.context.view_layer.update()
    return obj, grip


def setup_workbench_render(res_x=1280, res_y=960):
    scene = bpy.context.scene
    scene.render.engine = 'BLENDER_WORKBENCH'
    shading = scene.display.shading
    shading.light = 'STUDIO'
    shading.color_type = 'MATERIAL'
    shading.background_type = 'WORLD'
    # r2: krem bant render'da gri okunuyordu. Gölge ve oyuk kararmasını azalt,
    # pozlamayı aç (aşağıda); yalnızca render ayarı, oyun verisi değişmez.
    shading.show_shadows = True
    shading.shadow_intensity = 0.18
    shading.show_cavity = True
    shading.cavity_type = 'BOTH'
    shading.curvature_ridge_factor = 0.40
    shading.curvature_valley_factor = 0.45
    shading.show_specular_highlight = True
    shading.show_object_outline = True
    scene.display.render_aa = '16'

    if scene.world is None:
        scene.world = bpy.data.worlds.new('World')
    scene.world.use_nodes = False
    scene.world.color = (0.82, 0.84, 0.86)

    scene.view_settings.view_transform = 'Standard'
    scene.view_settings.look = 'None'
    # Workbench stüdyo ışığı öne bakan yüzü albedonun ~%70'iyle aydınlatıyor;
    # +0.5 EV (x1.41) ile krem bant ~#F0EBDD, gövde ~#D9483B okunur. Arka plan beyaza doyar.
    scene.view_settings.exposure = 0.5

    scene.render.resolution_x = res_x
    scene.render.resolution_y = res_y
    scene.render.resolution_percentage = 100
    scene.render.film_transparent = False
    scene.render.image_settings.file_format = 'PNG'

    cam_data = bpy.data.cameras.new('StudioCamera')
    cam_data.type = 'ORTHO'
    cam_data.ortho_scale = 1.0
    cam = bpy.data.objects.new('StudioCamera', cam_data)
    bpy.context.collection.objects.link(cam)
    scene.camera = cam
    return cam


def _world_points(objects):
    pts = []
    for o in objects:
        if o.type != 'MESH':
            continue
        mw = o.matrix_world
        pts.extend(mw @ v.co for v in o.data.vertices)
    return pts


def fit_ortho_camera(scene, cam, objects, view_dir, fill_ratio=0.80, dist=3.0):
    """Positions and scales orthographic camera by projecting vertices with world_to_camera_view."""
    pts = _world_points(objects)
    lo = Vector((min(p.x for p in pts), min(p.y for p in pts), min(p.z for p in pts)))
    hi = Vector((max(p.x for p in pts), max(p.y for p in pts), max(p.z for p in pts)))
    center = (lo + hi) * 0.5
    vdir = Vector(view_dir).normalized()

    cam.location = center + vdir * dist
    cam.rotation_euler = (center - cam.location).to_track_quat('-Z', 'Y').to_euler()
    cam.data.ortho_scale = 1.0
    bpy.context.view_layer.update()

    proj = [world_to_camera_view(scene, cam, p) for p in pts]
    min_x = min(p.x for p in proj)
    max_x = max(p.x for p in proj)
    min_y = min(p.y for p in proj)
    max_y = max(p.y for p in proj)

    # Shift target so projected bounds are centered in NDC (0.5, 0.5)
    aspect = scene.render.resolution_x / float(scene.render.resolution_y)
    dx_ndc = 0.5 * (min_x + max_x) - 0.5
    dy_ndc = 0.5 * (min_y + max_y) - 0.5
    cam_right = cam.matrix_world.to_3x3() @ Vector((1.0, 0.0, 0.0))
    cam_up = cam.matrix_world.to_3x3() @ Vector((0.0, 1.0, 0.0))
    width_m = 1.0 if aspect >= 1.0 else aspect
    height_m = (1.0 / aspect) if aspect >= 1.0 else 1.0
    shift = cam_right * (dx_ndc * width_m) + cam_up * (dy_ndc * height_m)
    center = center + shift
    cam.location = center + vdir * dist
    cam.rotation_euler = (center - cam.location).to_track_quat('-Z', 'Y').to_euler()

    span = max(max_x - min_x, max_y - min_y)
    cam.data.ortho_scale = max(0.05, span / fill_ratio)
    bpy.context.view_layer.update()


def _corner_brightness(png_path):
    img = bpy.data.images.load(str(png_path), check_existing=False)
    try:
        w, h = img.size
        px = np.empty(w * h * 4, dtype=np.float32)
        img.pixels.foreach_get(px)
        px = px.reshape(h, w, 4)
        corners = (px[0, 0], px[0, -1], px[-1, 0], px[-1, -1])
        return max(float(c[:3].mean()) * 255.0 for c in corners)
    finally:
        bpy.data.images.remove(img)


def render_checked(scene, png_path, retries=3):
    png_path.parent.mkdir(parents=True, exist_ok=True)
    t0 = time.perf_counter()
    for attempt in range(retries):
        scene.render.filepath = str(png_path)
        bpy.ops.render.render(write_still=True)
        bright = _corner_brightness(png_path)
        if bright >= 150.0:
            return round(time.perf_counter() - t0, 3)
        if attempt + 1 >= retries:
            raise RuntimeError(f'Dark render frame {png_path.name}: brightness={bright:.1f}')
    return round(time.perf_counter() - t0, 3)


def snapshot_meshes(objects, transform):
    dg = bpy.context.evaluated_depsgraph_get()
    copies = []
    for o in objects:
        if o.type != 'MESH':
            continue
        mesh = bpy.data.meshes.new_from_object(o.evaluated_get(dg), depsgraph=dg)
        dup = bpy.data.objects.new('RenderCopy_' + o.name, mesh)
        bpy.context.collection.objects.link(dup)
        dup.matrix_world = transform @ o.matrix_world
        copies.append(dup)
    return copies


def remove_copies(copies):
    for o in copies:
        mesh = o.data
        bpy.data.objects.remove(o, do_unlink=True)
        if mesh and mesh.users == 0:
            bpy.data.meshes.remove(mesh)


def compose_compare(reference_path, render_path, out_path):
    """Stacks reference turnaround (top) above rendered turnaround (bottom) on 1920x1080."""
    canvas = np.ones((1080, 1920, 4), dtype=np.float32)
    # Row 0 is bottom in Blender image pixel layout: render in [0..540], reference in [540..1080]
    slots = ((render_path, 0, 540), (reference_path, 540, 540))
    for src, y0, band_h in slots:
        if not src.exists():
            continue
        img = bpy.data.images.load(str(src), check_existing=False)
        try:
            w, h = img.size
            arr = np.empty(w * h * 4, dtype=np.float32)
            img.pixels.foreach_get(arr)
            arr = arr.reshape(h, w, 4)
            scale = min(1880.0 / w, (band_h - 24.0) / h)
            nw = max(1, int(round(w * scale)))
            nh = max(1, int(round(h * scale)))
            ys = np.minimum((np.arange(nh) / scale).astype(int), h - 1)[:, None]
            xs = np.minimum((np.arange(nw) / scale).astype(int), w - 1)[None, :]
            resized = arr[ys, xs]
            px0 = (1920 - nw) // 2
            py0 = y0 + (band_h - nh) // 2
            canvas[py0:py0 + nh, px0:px0 + nw] = resized
        finally:
            bpy.data.images.remove(img)
    out_img = bpy.data.images.new('CompareFireExtinguisher', 1920, 1080, alpha=True)
    try:
        out_img.pixels.foreach_set(canvas.ravel())
        out_img.filepath_raw = str(out_path)
        out_img.file_format = 'PNG'
        out_img.save()
    finally:
        bpy.data.images.remove(out_img)


def render_all(obj):
    renders_dir = OUT / 'renders'
    renders_dir.mkdir(parents=True, exist_ok=True)
    scene = bpy.context.scene
    cam = setup_workbench_render(res_x=1080, res_y=1080)
    cam_times = {}

    try:
        # Individual orthographic views
        views = (
            ('front', (0.0, -1.0, 0.0)),
            ('side_left', (-1.0, 0.0, 0.0)),
            ('side_right', (1.0, 0.0, 0.0)),
            ('three_quarter', (-0.65, -0.78, 0.30)),
        )
        for view_name, vdir in views:
            fit_ortho_camera(scene, cam, [obj], vdir, fill_ratio=0.80, dist=2.5)
            cam_times[view_name] = render_checked(scene, renders_dir / f'{view_name}.png')

        # 3-view turnaround matching ArtSource/FireExtinguisher/references/01_turnaround.jpg
        scene.render.resolution_x = 1920
        scene.render.resolution_y = 640
        obj.hide_render = True
        copies = []
        try:
            # r2: konseptteki gibi hortum dış slotlarda kenarda görünsün (önü kapatmasın).
            # Left: back view (rotate 180 deg) -> +X hose on screen left
            copies += snapshot_meshes([obj], Matrix.Translation((-0.38, 0.0, 0.0)) @ Matrix.Rotation(math.pi, 4, 'Z'))
            # Center: 3/4 front, manometer front-right, hose tucked behind the right edge
            copies += snapshot_meshes([obj], Matrix.Translation((0.0, 0.0, 0.0)) @ Matrix.Rotation(math.radians(32.0), 4, 'Z'))
            # Right: front view (no rotation) -> manometer front, +X hose on screen right
            copies += snapshot_meshes([obj], Matrix.Translation((0.38, 0.0, 0.0)))
            fit_ortho_camera(scene, cam, copies, (0.0, -1.0, 0.04), fill_ratio=0.86, dist=3.0)
            cam_times['turnaround'] = render_checked(scene, renders_dir / 'turnaround.png')
        finally:
            remove_copies(copies)
            obj.hide_render = False

        compose_compare(
            REF_IMG,
            renders_dir / 'turnaround.png',
            renders_dir / 'compare_fire_extinguisher.png',
        )

        # Scale comparison alongside RescueCrew character (1.50 m tall vs 0.50 m prop)
        if CREW_FBX.exists():
            scene.render.resolution_x = 1280
            scene.render.resolution_y = 960
            obj.hide_render = True
            before = set(bpy.data.objects)
            imported = []
            scale_copies = []
            try:
                bpy.ops.import_scene.fbx(filepath=str(CREW_FBX), use_anim=False)
                imported = [o for o in bpy.data.objects if o not in before]
                crew_meshes = [o for o in imported if o.type == 'MESH']
                scale_copies += snapshot_meshes(crew_meshes, Matrix.Translation((-0.38, 0.0, 0.0)))
                # r2: içe aktarılan orijinal karakter de render'a giriyordu (üst üste iki
                # karakter). Yalnızca kaydırılmış kopya görünsün.
                for o in imported:
                    o.hide_render = True
                scale_copies += snapshot_meshes(
                    [obj],
                    Matrix.Translation((0.40, 0.0, 0.0)) @ Matrix.Rotation(-math.radians(25.0), 4, 'Z'),
                )
                fit_ortho_camera(scene, cam, scale_copies, (0.0, -1.0, 0.06), fill_ratio=0.84, dist=4.5)
                cam_times['scale_with_crew'] = render_checked(scene, renders_dir / 'scale_with_crew.png')
            finally:
                remove_copies(scale_copies)
                for o in imported:
                    if o.name in bpy.data.objects:
                        bpy.data.objects.remove(o, do_unlink=True)
                scene.render.fps = 30
                obj.hide_render = False
    finally:
        cam_data = cam.data
        bpy.data.objects.remove(cam, do_unlink=True)
        if cam_data and cam_data.users == 0:
            bpy.data.cameras.remove(cam_data)

    return cam_times


def main():
    args = rt.parse_args(default_round=1)
    started = time.perf_counter()
    rt.reset_scene(fps=30)
    OUT.mkdir(parents=True, exist_ok=True)

    materials = rt.make_materials(
        PALETTE,
        prefix='M_FireExtinguisher_',
        overrides=MAT_OVERRIDES,
    )
    obj, grip = create_asset(materials)

    tris = rt.tri_count(obj)
    if not (MIN_TRIS <= tris <= MAX_TRIS):
        raise ValueError(f'Triangle budget {MIN_TRIS}-{MAX_TRIS} violated: got {tris}')

    pts = [obj.matrix_world @ v.co for v in obj.data.vertices]
    lo = [min(p[i] for p in pts) for i in range(3)]
    hi = [max(p[i] for p in pts) for i in range(3)]
    height_m = hi[2] - lo[2]
    if abs(lo[2]) > 1e-4:
        raise ValueError(f'Base Z must be 0.0, got {lo[2]:.6f}')
    if abs(height_m - TARGET_HEIGHT_M) > 0.01:
        raise ValueError(f'Height {height_m:.6f} m outside {TARGET_HEIGHT_M} +/- 0.01 m')

    digest = rt.geometry_digest([obj])
    source = rt.source_digest(__file__)

    fbx_path = rt.export_fbx(
        OUT / f'{NAME}.fbx',
        [obj, grip],
        active=obj,
        skinned=False,
    )

    camera_durations = {}
    render_device = 'not rendered'
    if not args.no_render:
        camera_durations = render_all(obj)
        render_device = bpy.context.scene.render.engine

    mat_map = {materials[k].name: f'#{PALETTE[k].upper()}' for k in MAT_ORDER}
    meta = {
        'schema_version': 1,
        'name': NAME,
        'file': f'{NAME}.fbx',
        'units': 'meters',
        'coordinates': {'up': '+Z', 'forward': '-Y', 'left': '+X', 'right': '-X'},
        'pivot_m': [0.0, 0.0, 0.0],
        'pivot_note': 'Bottom-center of extinguisher base (Z=0).',
        'dimensions_m': {
            'width_x': round(hi[0] - lo[0], 6),
            'depth_y': round(hi[1] - lo[1], 6),
            'height_z': round(height_m, 6),
            'body_diameter_m': BODY_DIAMETER_M,
            'body_height_m': BODY_HEIGHT_M,
            'handle_length_m': HANDLE_LENGTH_M,
        },
        'bounds_min_m': [round(c, 6) for c in lo],
        'bounds_max_m': [round(c, 6) for c in hi],
        'grips': {
            'Grip_R': {
                'position_m': [round(c, 6) for c in GRIP_R_POS],
                'parent': NAME,
                'note': 'Single-hand right-hand hold point at midpoint of lower carry handle (Y 0.014..0.160).',
            },
        },
        'materials': mat_map,
        'triangles': tris,
        'vertices': len(obj.data.vertices),
        'unity_import': {
            'scale_factor': 1,
            'bake_axis_conversion': False,
            'color_note': 'Hex sRGB -> linear Base Color -> unchanged FBX DiffuseColor; Linear URP.',
        },
        'geometry_sha256': digest,
        'source_sha256': source,
    }
    rt.write_meta(OUT / 'fire_extinguisher_meta.json', meta)

    entry = rt.make_build_entry(
        geometry_sha256=digest,
        source_sha256=source,
        round_num=args.round,
        triangles=tris,
        camera_render_seconds=camera_durations,
        render_device=render_device,
        started=started,
    )
    rt.write_stats(
        OUT / 'stats.json',
        entry,
        total_triangles=tris,
        object_triangles={obj.name: tris},
        materials=mat_map,
        extra={
            'height_m': round(height_m, 6),
            'bounds_min_m': meta['bounds_min_m'],
            'bounds_max_m': meta['bounds_max_m'],
            'grip_r_m': meta['grips']['Grip_R']['position_m'],
        },
        fbx_paths=[fbx_path],
    )
    print(
        f'FIRE_EXTINGUISHER tris={tris} height={height_m:.4f}m '
        f'dims=({hi[0]-lo[0]:.4f}, {hi[1]-lo[1]:.4f}, {height_m:.4f})',
        flush=True,
    )


if __name__ == '__main__':
    rt.run(main)

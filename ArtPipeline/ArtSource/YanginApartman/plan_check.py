# Yangın apartmanı brief ölçülerini denetler ve kat planını çizer (metre, X cephe boyunca, +Y arka, Z yukarı)
import math, sys
from pathlib import Path

OUTER, INNER, SLAB = 0.25, 0.15, 0.25
ROOM_W, WELL_W, FRONT_D = 4.5, 3.2, 4.5
VARIANTS = {
    "A": dict(step=2.8, corridor=1.9, rear=4.0, flight=1.4, risers=8),
    "B": dict(step=3.2, corridor=2.4, rear=4.4, flight=1.5, risers=9),
}
STAIR_DEG, ESCAPE_DEG = 30, 32

def layout(v):
    r = dict(v)
    half = v["step"] / 2
    r["width"] = 2 * (OUTER + ROOM_W + INNER) + WELL_W
    r["depth"] = 2 * OUTER + FRONT_D + v["corridor"] + v["rear"] + 2 * INNER
    r["cor0"] = OUTER + FRONT_D + INNER
    r["cor1"] = r["cor0"] + v["corridor"]
    r["rear0"] = r["cor1"] + INNER
    r["run"] = half / math.tan(math.radians(STAIR_DEG))
    # Merdiven boşluğunda koridorla arada duvar yok: kol koridor kenarından başlar
    r["landing"] = r["depth"] - OUTER - r["cor1"] - r["run"]
    r["riser"], r["tread"] = half / v["risers"], r["run"] / v["risers"]
    r["ceiling"] = v["step"] - SLAB
    r["esc_run"] = half / math.tan(math.radians(ESCAPE_DEG))
    r["esc0"] = (r["cor0"] + r["cor1"]) / 2 - 0.65
    r["esc1"] = r["esc0"] + 1.3 + r["esc_run"] + 1.0
    r["eaves"] = 4 * v["step"]
    r["ridge"] = r["eaves"] + (r["depth"] / 2) * math.tan(math.radians(20))
    return r

ok = True
for name, v in VARIANTS.items():
    r = layout(v)
    print(name, {k: round(x, 3) for k, x in r.items()})
    checks = {
        "koridor >= 1.9": r["corridor"] >= 1.9,
        "sahanlik >= kol genisligi": r["landing"] >= r["flight"],
        "iki kol bosluga sigar": 2 * r["flight"] <= WELL_W,
        "basamak <= 0.18": r["riser"] <= 0.18,
        "kol ustu bos yukseklik >= 2.3": r["ceiling"] >= 2.3,
        "kapi 2.05 tavana sigar": r["ceiling"] >= 2.25,
        "yangin merdiveni yan duvara sigar": r["esc1"] <= r["depth"],
        "egimler <= 33": max(STAIR_DEG, ESCAPE_DEG) <= 33,
    }
    for label, passed in checks.items():
        ok &= passed
        print("  ", "OK  " if passed else "FAIL", label)

if "--draw" in sys.argv:
    r = layout(VARIANTS["A"])
    W, D = r["width"] / 2, r["depth"]
    well, room0, room1 = WELL_W / 2, WELL_W / 2 + INNER, WELL_W / 2 + INNER + ROOM_W
    S, PW, PH = 32, 17.2, 17.6  # ölçek (px/m), kat paneli genişliği ve yüksekliği (m)
    svg = []
    WALL, ROOM_A, ROOM_B, CLOSED, HALL, STAIR, DOOR = "#6b5a4e", "#f6e3c5", "#dfe8f3", "#cccccc", "#fff3d6", "#c9c9c9", "#2f8f4e"
    people = {0: [(4.0, 8.0)], 1: [(-4, -0.95), (-4, 8.0), (4, 1.2)], 2: [(-4, -0.95), (-4, 8.0), (4, 8.0)]}
    for f in range(3):
        px = lambda x: (f * PW + 7.2 + x) * S
        py = lambda y: (PH - 4.9 - y) * S
        def box(x0, y0, x1, y1, color, label=""):
            svg.append(f'<rect x="{px(x0):.1f}" y="{py(y1):.1f}" width="{(x1 - x0) * S:.1f}" height="{(y1 - y0) * S:.1f}" fill="{color}" stroke="#444"/>')
            lines = label.split("|")
            for i, line in enumerate(lines):
                svg.append(f'<text x="{px((x0 + x1) / 2):.1f}" y="{py((y0 + y1) / 2) + 5 + (i - (len(lines) - 1) / 2) * 17:.1f}">{line}</text>')
        def circle(x, y, rad, style):
            svg.append(f'<circle cx="{px(x):.1f}" cy="{py(y):.1f}" r="{rad * S:.1f}" {style}/>')
        svg.append(f'<text x="{px(0):.1f}" y="{py(D + 0.5):.1f}" style="font-size:22px;font-weight:bold">{("Zemin kat", "1. kat", "2. kat")[f]}</text>')
        box(-W, 0, W, D, WALL)
        box(-room1, OUTER, -room0, OUTER + FRONT_D, CLOSED if f == 0 else ROOM_A, "Dükkân|(kapalı)" if f == 0 else "A Salon|4,5 x 4,5")
        box(room0, OUTER, room1, OUTER + FRONT_D, "#ff9a4d" if f == 2 else ROOM_A, "B Salon|4,5 x 4,5" + ("|YANGIN BAŞLANGICI" if f == 2 else ""))
        box(-room1, r["rear0"], -room0, D - OUTER, CLOSED if f == 0 else ROOM_B, "Depo|(kapalı)" if f == 0 else "A Yatak|4,5 x 4,0")
        box(room0, r["rear0"], room1, D - OUTER, ROOM_B, "B Yatak|4,5 x 4,0")
        box(-well, OUTER, well, r["cor0"], HALL, "Giriş holü" if f == 0 else "Kat holü")
        box(-well if f == 0 else -room1, r["cor0"], room1, r["cor1"], HALL, "Koridor 1,9 m")
        y1 = r["cor1"] + r["run"]
        box(-well, r["cor1"], well, y1, "#8d8378")
        if f > 0:
            box(-well, r["cor1"], -well + 1.4, y1, STAIR, "iniş")
        if f < 2:
            box(well - 1.4, r["cor1"], well, y1, STAIR, "çıkış")
        if f == 2:
            box(well - 1.4, r["cor1"], well, r["cor1"] + 0.12, "#333333")  # korkuluk: üst kata çıkış yok
        box(-well, y1, well, D - OUTER, "#b5b5b5", "ara sahanlık")
        for s in ((1,) if f == 0 else (-1, 1)):
            for y in (r["cor0"] - INNER, r["cor1"]):
                box(s * 3 - 0.55, y, s * 3 + 0.55, y + INNER, DOOR)
            if f:
                box(s * 4 - 1.2, -1.2, s * 4 + 1.2, 0, "#e9d2b0", "balkon")
                box(s * 4 - 0.5, 0, s * 4 + 0.5, OUTER, DOOR)
        if f == 0:
            box(-0.8, 0, 0.8, OUTER, DOOR)
        mid = (r["cor0"] + r["cor1"]) / 2
        box(W - OUTER, mid - 0.5, W, mid + 0.5, DOOR)
        box(W, r["esc0"], W + 1.9, r["esc1"], "#9fb0bd", "yangın|merd.")
        if f == 0:
            circle(-4, -2.9, 1.5, 'fill="#e0453a" stroke="#333"')
            svg.append(f'<text x="{px(-4):.1f}" y="{py(-2.9) + 5:.1f}">branda</text>')
        for x, y in people[f]:
            circle(x, y, 0.2, 'fill="#1f5fd0" stroke="#fff"')
    TW, TH = 3 * PW * S, PH * S + 40
    title = "Yangın apartmanı, A ölçüsü (13,0 x 11,2 m). Aşağısı sokak. Yeşil: kapı. Mavi: sakin (7). Turuncu: yangın başlangıcı."
    out = Path(__file__).resolve().parent / "kat_plani.svg"
    out.write_text(f'<svg xmlns="http://www.w3.org/2000/svg" width="{TW:.0f}" height="{TH:.0f}" viewBox="0 0 {TW:.0f} {TH:.0f}">'
        '<style>text{font:14px Arial,sans-serif;text-anchor:middle;fill:#222}</style><rect width="100%" height="100%" fill="#fff"/>'
        f'<text x="{TW / 2:.0f}" y="28" style="font-size:20px">{title}</text>' + '<g transform="translate(0,40)">' + "".join(svg) + "</g></svg>", encoding="utf-8")
    print("cizim:", out.name)
print("PLAN OK" if ok else "PLAN FAILED")
sys.exit(0 if ok else 1)

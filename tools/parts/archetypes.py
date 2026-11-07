"""Archétypes de pièces : chaque fonction remplit un Kit aux cotes du JSON.

Repère : mètres, +Y = nez, origine au centre de la pièce (y de −H/2 à +H/2).
Tout est géométrie générée ; aucune texture, aucun asset externe.
"""
import math

from kit import (ABLATOR, BEIGE, BLACK, BLUE, COPPER, DARK, GOLD, GREY, MLI,
                 NOZZLE, ORANGE, RED, SILVER, STEEL, TITANE, WHITE, Kit,
                 emissive, glass, matte, metal, paint)

TAU = 2.0 * math.pi

# Panneau peint des radiateurs du module de service (blanc cassé, mat).
RADIATOR = matte((0.885, 0.885, 0.870))


def _lerp(a, b, t):
    return a + (b - a) * t


def _frac(p, key, default=0.0):
    return float(p.get(key, default))


def arc(k, r, y0, y1, a0, a1, mat, segs=10, grow=0.0):
    """Bande de coque sur un secteur (motif de roulis, panneaux)."""
    k.lathe([(r + grow, y0), (r + grow, y1)], mat, segs=segs, arc=(a0, a1),
            cap_bottom=False, cap_top=False)


def panels(k, r0, r1, y0, y1, count, mat, grow=0.004, width=0.007):
    """Lignes de panneaux verticales, segmentées pour suivre un fuselage conique."""
    steps = 4 if abs(r1 - r0) < 0.02 * max(r0, r1) else 8
    for i in range(count):
        a = TAU * i / count
        for j in range(steps):
            ya = _lerp(y0, y1, j / steps)
            yb = _lerp(y0, y1, (j + 1) / steps)
            r = _lerp(r0, r1, (j + 0.5) / steps) + grow
            k.radial_box(a, r, (ya + yb) / 2, 0.004, width, yb - ya, mat)


def bolts(k, radius, y, count, mat, size=0.03):
    for i in range(count):
        a = TAU * i / count
        k.radial_box(a, radius, y, size, size * 0.7, size, mat)


# --------------------------------------------------------------------------- réservoirs
def tank(k, p, st):
    r = _frac(p, "radius", 0.5)
    rt = _frac(p, "radius_top", r)
    h = _frac(p, "height", 1.0)
    y0, y1 = -h / 2, h / 2
    body, accent, met = st["body"], st["accent"], st["metal"]
    bevel = min(0.05, h * 0.04)
    k.lathe([(r * 0.982, y0), (r, y0 + bevel), (rt, y1 - bevel), (rt * 0.982, y1)],
            body, segs=56, cap_bottom=True, cap_top=True)

    # Cerclages de jonction et raidisseurs.
    k.band(r, y0 + bevel * 1.1, max(0.05, h * 0.012), met, grow=0.008)
    k.band(rt, y1 - bevel * 1.1, max(0.05, h * 0.012), met, grow=0.008)
    step = max(1.1, min(2.6, h / 3.0))
    n = max(1, int((h - 2 * bevel) / step))
    for i in range(1, n):
        y = y0 + h * i / n
        rr = _lerp(r, rt, i / n)
        k.band(rr, y, 0.035 if h > 3 else 0.02,
               accent if i % 2 else met, grow=0.004)

    # Lignes de panneaux (fines, segmentées pour suivre les fuseaux coniques).
    if h > 2.0:
        panels(k, r, rt, y0 + bevel * 2, y1 - bevel * 2, 12 if r < 1.4 else 18,
               st["trim"], grow=0.002, width=0.004)

    # Goulotte de câbles le long du flanc + valves.
    if h > 1.2 and r > 0.35 and abs(r - rt) < 0.05 * max(r, 0.01):
        k.lathe([(0.045, y0 + bevel), (0.045, y1 - bevel)], met, segs=10,
                center=(r + 0.025, 0, 0))
    k.radial_box(0.45, r + 0.01, y0 + bevel * 2.5, 0.05, 0.12, 0.10, met)
    k.radial_box(0.45, r + 0.01, y1 - bevel * 2.5, 0.04, 0.09, 0.07, met)

    # Grands étages Saturn : motifs de roulis noirs et drapeau.
    if h > 5.5 and r > 1.8:
        ya, yb = y1 - 0.30 * h, y1 - 0.20 * h
        for q in range(4):
            if q % 2 == 0:
                arc(k, r, ya, yb, TAU * q / 4, TAU * (q + 1) / 4, BLACK, segs=8)
        flag(k, r, y1 - 0.44 * h, 0.55, 0.34)
    elif h > 3.0 and r > 1.1:
        flag(k, r, y1 - 0.35 * h, 0.42, 0.26)


def flag(k, hull_r, y, w, h):
    """Drapeau américain simplifié, plaqué contre la coque."""
    a = -0.75
    c, s = math.cos(a), math.sin(a)
    cx, cz = (hull_r + 0.012) * c, (hull_r + 0.012) * s
    u = (-s, 0.0, c)
    for row in range(7):
        yy = y - h / 2 + h * (row + 0.5) / 7
        mat = RED if row % 2 == 0 else WHITE
        k.quad(mat,
               (cx - u[0] * w / 2, yy - h / 14, cz - u[2] * w / 2),
               (cx + u[0] * w / 2, yy - h / 14, cz + u[2] * w / 2),
               (cx + u[0] * w / 2, yy + h / 14, cz + u[2] * w / 2),
               (cx - u[0] * w / 2, yy + h / 14, cz - u[2] * w / 2),
               (c, 0, s), (c, 0, s), (c, 0, s), (c, 0, s))
    k.quad(BLUE,
           (cx - u[0] * w / 2, y + h * 0.5 - h * 0.5, cz - u[2] * w / 2),
           (cx - u[0] * w / 2 + u[0] * w * 0.45, y + h * 0.5 - h * 0.5, cz - u[2] * w / 2 + u[2] * w * 0.45),
           (cx - u[0] * w / 2 + u[0] * w * 0.45, y + h * 0.5, cz - u[2] * w / 2 + u[2] * w * 0.45),
           (cx - u[0] * w / 2, y + h * 0.5, cz - u[2] * w / 2),
           (c, 0, s), (c, 0, s), (c, 0, s), (c, 0, s))


def plate(k, p, st):
    """Plat de montage : anneau, nervures et couronne de boulons."""
    r = _frac(p, "radius", 1.0)
    h = max(_frac(p, "height", 0.3), 0.06)
    y0, y1 = -h / 2, h / 2
    body, met = st["body"], st["metal"]
    k.lathe([(r * 0.97, y0), (r, y0 + h * 0.18), (r, y1 - h * 0.18), (r * 0.97, y1)],
            body, segs=56)
    k.band(r, y0 + h * 0.18, h * 0.16, met, grow=0.01)
    k.band(r, y1 - h * 0.18, h * 0.16, met, grow=0.01)
    bolts(k, r * 0.92, y1 - h * 0.28, 24, met, size=min(0.06, h * 0.3))
    for i in range(8):
        a = TAU * i / 8
        k.radial_box(a, r * 0.75, 0.0, r * 0.22, 0.05, h * 0.9, met)
    k.disc((0, y0, 0), (0, -1, 0), r * 0.55, DARK)


def instrument_unit(k, p, st):
    """Anneau d'instruments (IU) : secteurs noir/blanc, boîtiers, prise ombilicale."""
    r = _frac(p, "radius", 1.8)
    h = _frac(p, "height", 0.6)
    y0, y1 = -h / 2, h / 2
    k.lathe([(r, y0), (r, y1)], WHITE, segs=56)
    for q in range(8):
        if q % 2:
            arc(k, r, y0, y1, TAU * q / 8, TAU * (q + 1) / 8, BLACK, segs=7, grow=0.002)
    for q in range(12):
        a = TAU * q / 12 + 0.12
        k.radial_box(a, r + 0.02, 0.0, 0.07, 0.22, h * 0.55, st["metal"])
    k.band(r, y0, 0.08, st["metal"], grow=0.01)
    k.band(r, y1, 0.08, st["metal"], grow=0.01)
    k.radial_box(-1.4, r + 0.03, y0 + h * 0.2, 0.16, 0.35, h * 0.5, DARK)


# --------------------------------------------------------------------------- moteurs
def engine(k, p, st):
    r = _frac(p, "radius", 0.5)
    h = _frac(p, "height", 1.0)
    y0, y1 = -h / 2, h / 2
    R = r * 0.97
    met = NOZZLE
    # Tuyère : cloche parabolique jusqu'à la chambre.
    bell = [(1.00, 0.00), (0.97, 0.05), (0.88, 0.15), (0.77, 0.28),
            (0.66, 0.41), (0.56, 0.53), (0.48, 0.62), (0.44, 0.68),
            (0.46, 0.74), (0.44, 0.80), (0.34, 0.85), (0.24, 0.88)]
    k.lathe([(R * rr, y0 + h * tt) for rr, tt in bell], met, segs=48)
    # Lèvre de sortie.
    k.torus(R * 0.99, max(0.012, R * 0.025), y0 + 0.012, COPPER, segs=48, sides=8)
    # Raidisseurs de cloche (trois cercles).
    for t, rr in ((0.18, 0.84), (0.36, 0.70), (0.54, 0.55)):
        k.torus(R * rr, max(0.008, R * 0.012), y0 + h * t, STEEL, segs=48, sides=6)
    # Chambre et dôme d'injection.
    k.cylinder(R * 0.30, y0 + h * 0.86, y0 + h * 0.93, STEEL, segs=32)
    # Bloc de cardan et vérins.
    k.cylinder(R * 0.20, y0 + h * 0.93, y1, SILVER, segs=24)
    k.box((0, y0 + h * 0.955, 0), (R * 0.62, h * 0.05, R * 0.22), DARK)
    for sx in (-1, 1):
        k.strut((sx * R * 0.28, y1 - h * 0.08, 0), (sx * R * 0.10, y1 - h * 0.005, 0),
                max(0.012, R * 0.025), SILVER, segs=8)
    # Turbopompe et tuyauteries.
    px = R * 0.52
    k.cylinder(R * 0.20, y0 + h * 0.74, y0 + h * 0.93, SILVER, segs=20,
              caps=True)
    k.box((px, y0 + h * 0.735, 0), (R * 0.34, h * 0.06, R * 0.34), STEEL)
    k.strut((px, y0 + h * 0.90, 0), (R * 0.28, y0 + h * 0.80, 0), max(0.015, R * 0.04),
            COPPER, segs=8)
    k.strut((px, y0 + h * 0.78, R * 0.10), (R * 0.30, y0 + h * 0.70, R * 0.18),
            max(0.012, R * 0.03), STEEL, segs=8)
    # Collecteur d'échappement.
    k.torus(R * 0.55, max(0.010, R * 0.02), y0 + h * 0.70, DARK, segs=32, sides=6)


def booster(k, p, st):
    """Propulseur à propergol solide : corps, segments, ogive, ailettes, tuyère."""
    r = _frac(p, "radius", 0.5)
    rt = _frac(p, "radius_top", r)
    h = _frac(p, "height", 3.0)
    y0, y1 = -h / 2, h / 2
    body = st["body"]
    nose_h = h * 0.22
    body_top = y1 - nose_h
    k.lathe([(r * 0.98, y0), (r, y0 + 0.04), (r, body_top), (rt * 0.99, y1)], body, segs=48)
    # Segments et cerclages.
    segs = max(2, int(h / 1.4))
    for i in range(segs):
        y = _lerp(y0 + 0.12, body_top - 0.12, i / max(segs - 1, 1))
        k.band(r, y, 0.05, st["metal"], grow=0.008)
    for i in range(16):
        a = TAU * (i + 0.5) / 16
        k.radial_box(a, r + 0.005, (y0 + body_top) / 2, 0.012, 0.02, body_top - y0 - 0.2, st["metal"])
    # Ailettes.
    for q in range(4):
        a = TAU * q / 4 + math.pi / 4
        c, s = math.cos(a), math.sin(a)
        for span, chord, thick in ((1.55, 0.55, 0.05),):
            base = (r * c, y0 + h * 0.06, r * s)
            tip = (r * c * span, y0 + h * 0.22, r * s * span)
            u = (c, 0.0, s)
            w = (-s, 0.0, c)
            k.box_basis(((base[0] + tip[0]) / 2, (base[1] + tip[1]) / 2, (base[2] + tip[2]) / 2),
                        u, (0.0, 1.0, 0.0), w, ((span - 1) * r, chord, thick), st["accent"])
    # Tuyère et jupe.
    k.lathe([(r * 0.70, y0), (r * 0.52, y0 + h * 0.10), (r * 0.42, y0 + h * 0.16),
             (r * 0.36, y0 + h * 0.22)], NOZZLE, segs=40)
    k.torus(r * 0.70, 0.02, y0 + 0.01, STEEL)
    k.band(r, y0 + h * 0.20, 0.06, DARK, grow=0.006)


# --------------------------------------------------------------------------- capsules
def capsule(k, p, st, family="apollo", docking=False, lander=False):
    """Capsule habitée : bouclier convexe, cône, épaule, hublots, écoutille, RCS."""
    r = _frac(p, "radius", 1.0)
    rt = _frac(p, "radius_top", r * 0.4)
    h = _frac(p, "height", 2.0)
    y0, y1 = -h / 2, h / 2
    # Les pièces FASA donnent un rayon haut égal au rayon bas : on conique quand même.
    top_r = rt if rt < 0.62 * r else 0.52 * r
    body = st["body"]
    prof = [(r, y0), (r, y0 + 0.03 * h), (0.985 * r, y0 + 0.09 * h),
            (0.94 * r, y0 + 0.20 * h), (0.86 * r, y0 + 0.36 * h),
            (0.75 * r, y0 + 0.54 * h), (0.60 * r, y0 + 0.72 * h),
            (0.48 * r, y0 + 0.86 * h), (top_r, y1 - 0.04 * h), (top_r * 0.88, y1)]
    k.lathe(prof, body, segs=64, cap_bottom=True, cap_top=True)
    # Bouclier ablatif : disque plat sous la coque, lèvre métallique au ras du rayon.
    k.disc((0, y0 - 0.004, 0), (0, -1, 0), r * 0.96, ABLATOR, segs=48)
    k.torus(r * 0.985, max(0.012, r * 0.016), y0 + 0.012, STEEL, segs=64, sides=8)

    # Hublots sur le cône (rayon de coque interpolé).
    def hull_r(frac):
        yy = y0 + h * frac
        for (r0, y_0), (r1, y_1) in zip(prof, prof[1:]):
            if y_0 <= yy <= y_1 and y_1 > y_0:
                return _lerp(r0, r1, (yy - y_0) / (y_1 - y_0))
        return prof[-1][0]

    def porthole(a, frac, size):
        rr = hull_r(frac)
        yy = y0 + h * frac
        c, s = math.cos(a), math.sin(a)
        base = (rr * c, yy, rr * s)
        out = (base[0] + c * 0.05, base[1] + 0.02, base[2] + s * 0.05)
        k.strut(base, out, size * 1.35, SILVER, segs=14)
        k.strut((base[0] + c * 0.02, base[1] + 0.008, base[2] + s * 0.02),
                (base[0] + c * 0.055, base[1] + 0.024, base[2] + s * 0.055),
                size, glass(), segs=14)

    def hatch(frac, width, height):
        rr = hull_r(frac)
        yy = y0 + h * frac
        a = math.pi
        c, s_ = math.cos(a), math.sin(a)
        n = (c, 0.10, s_)
        base = (rr * c + c * 0.02, yy, rr * s_ + s_ * 0.02)
        k.disc(base, n, width * 0.5, SILVER, segs=24)
        k.disc((base[0] + c * 0.02, yy, base[2] + s_ * 0.02), n, width * 0.36, DARK, segs=24)
        k.strut((rr * c, yy, rr * s_), (rr * c + c * 0.05, yy, rr * s_ + s_ * 0.05),
                width * 0.15, STEEL, segs=10)

    if family == "mercury":
        # Capsule Mercury : bords de tuiles ablatifs horizontaux (renflements fins),
        # hublot rond de l'astronaute et fenetre laterale rectangulaire.
        porthole(0.35, 0.62, max(0.055, r * 0.055))
        for i in range(11):
            f = 0.08 + 0.80 * i / 10.0
            rr = hull_r(f)
            k.band(rr * 1.004, y0 + h * f, max(0.007, h * 0.013), SILVER, grow=0.003)
        k.torus(top_r * 1.02, max(0.012, h * 0.012), y1 - h * 0.03, STEEL, segs=48)
        for q in range(3):
            a = TAU * q / 3 + 0.4
            k.radial_box(a, r * 0.96, y0 + h * 0.28, 0.04, 0.08, 0.12, BLACK)
    elif family == "gemini":
        for a in (-0.26, 0.26):
            porthole(a, 0.60, max(0.06, r * 0.065))
        k.band(top_r * 1.03, y1 - h * 0.06, h * 0.10, BLACK, grow=0.006)
        hatch(0.38, min(0.55, r * 0.55), h * 0.30)
    else:
        for a in (-0.30, 0.30):
            porthole(a, 0.58, max(0.07, r * 0.055))
        # Écoutille et panneau de commande.
        hatch(0.40, min(0.85, r * 0.50), h * 0.34)
    # Blocs RCS près de l'épaule.
    for q in range(4):
        a = TAU * q / 4 + math.pi / 4
        rr = hull_r(0.80)
        yy = y0 + h * 0.80
        k.radial_box(a, rr, yy, 0.10, 0.14, 0.12, DARK)
        for dz in (-0.035, 0.035):
            k.strut((rr * math.cos(a), yy + dz, rr * math.sin(a)),
                    (rr * 1.16 * math.cos(a), yy + dz + 0.03, rr * 1.16 * math.sin(a)),
                    0.018, STEEL, segs=6)
    # Antenne fouet.
    k.strut((0, y1, 0), (0, y1 + 0.16, 0), 0.012, SILVER, segs=6)
    if docking:
        k.lathe([(top_r * 0.62, y1), (top_r * 0.62, y1 + 0.10), (top_r * 0.34, y1 + 0.18)],
                st["metal"], segs=24)
        k.torus(top_r * 0.62, 0.02, y1 + 0.10, SILVER, segs=32)
    if lander:
        for q in range(4):
            a = TAU * q / 4 + math.pi / 4
            top = (r * 0.55 * math.cos(a), y0 + h * 0.28, r * 0.55 * math.sin(a))
            foot = (r * 1.55 * math.cos(a), y0 - h * 0.42, r * 1.55 * math.sin(a))
            k.strut(top, foot, max(0.03, r * 0.04), st["metal"], segs=8)
            k.disc((foot[0], foot[1] - 0.01, foot[2]), (0, -1, 0), r * 0.18, STEEL)


def service_module(k, p, st):
    r = _frac(p, "radius", 1.9)
    h = _frac(p, "height", 4.0)
    y0, y1 = -h / 2, h / 2
    body = st["body"]
    k.lathe([(r * 0.985, y0), (r, y0 + 0.04), (r, y1 - 0.04), (r * 0.985, y1)], body, segs=56)
    # Bandes de réservoirs et radiateurs.
    k.band(r, y1 - 0.06, 0.08, st["metal"], grow=0.008)
    k.band(r, y0 + 0.08, 0.10, MLI, grow=0.006)
    # Radiateurs : cadre métal, panneau peint clair et nervures horizontales.
    # Une simple boîte de titane se lisait comme une plaque grise sans matière.
    w, hh = r * 0.55, h * 0.55
    for q in range(4):
        a = TAU * q / 4 + 0.2
        k.radial_box(a, r + 0.012, 0.0, 0.035, w + 0.07, hh + 0.07, TITANE)
        k.radial_box(a, r + 0.030, 0.0, 0.030, w, hh, RADIATOR)
        for i in range(5):
            yb = _lerp(-hh * 0.36, hh * 0.36, i / 4.0)
            k.radial_box(a, r + 0.046, yb, 0.012, w - 0.07, 0.024, STEEL)
    # Blocs RCS.
    for q in range(4):
        a = TAU * q / 4 + math.pi / 4
        k.radial_box(a, r + 0.02, y1 - h * 0.12, 0.10, 0.18, 0.14, DARK)
        for dz in (-0.04, 0.04):
            k.strut((r * 1.00 * math.cos(a), y1 - h * 0.12 + dz, r * 1.00 * math.sin(a)),
                    (r * 1.08 * math.cos(a), y1 - h * 0.10 + dz, r * 1.08 * math.sin(a)),
                    0.018, STEEL, segs=6)
    # Moteur SPS.
    k.lathe([(r * 0.34, y0), (r * 0.22, y0 + h * 0.06), (r * 0.16, y0 + h * 0.12),
             (r * 0.14, y0 + h * 0.20)], NOZZLE, segs=40)
    k.torus(r * 0.34, 0.02, y0 + 0.01, COPPER, segs=40)
    # Panneau d'antenne et ombilical.
    k.radial_box(-1.0, r * 0.98, y1 - h * 0.05, 0.04, 0.26, 0.22, DARK)
    k.strut((0, y1, 0), (0.0, y1 + 0.06, 0), 0.015, SILVER, segs=6)


# --------------------------------------------------------------------------- structure
def decoupler(k, p, st):
    r = _frac(p, "radius", 1.0)
    rt = _frac(p, "radius_top", r)
    h = _frac(p, "height", 0.2)
    y0, y1 = -h / 2, h / 2
    met = st["metal"]
    if h < max(0.35, 0.25 * max(r, rt)):
        # Anneau de séparation.
        k.lathe([(r * 0.97, y0), (r, y0 + h * 0.25), (rt, y1 - h * 0.25), (rt * 0.97, y1)],
                paint((0.80, 0.81, 0.82)), segs=48)
        k.disc((0, y0, 0), (0, -1, 0), r * 0.80, DARK)
        k.disc((0, y1, 0), (0, 1, 0), rt * 0.80, DARK)
        k.band(r, y0 + h * 0.2, h * 0.22, met, grow=0.008)
        k.band(rt, y1 - h * 0.2, h * 0.22, met, grow=0.008)
        bolts(k, r * 0.88, y0 + h * 0.2, 16, met, size=min(0.05, h * 0.3))
        for q in range(4):
            a = TAU * q / 4 + math.pi / 4
            k.lathe([(0.04, y0 - h * 0.35), (0.04, y0 + h * 0.1)], SILVER, segs=8,
                    center=(r * 0.62 * math.cos(a), 0.0, r * 0.62 * math.sin(a)))
    else:
        # Adaptateur conique : coque, nervures, anneaux de séparation.
        k.lathe([(r * 0.985, y0), (r, y0 + 0.05), (rt, y1 - 0.05), (rt * 0.985, y1)],
                paint((0.80, 0.81, 0.82)), segs=48)
        k.band(r, y0 + 0.05, 0.08, met, grow=0.01)
        k.band(rt, y1 - 0.05, 0.08, met, grow=0.01)
        for q in range(12):
            a = TAU * q / 12
            for j in range(4):
                ya = -h * 0.45 + h * 0.9 * j / 4
                rr = _lerp(r, rt, (j + 0.5) / 4) * 0.995
                k.radial_box(a, rr, ya + h * 0.9 / 8, 0.03, 0.05, h * 0.9 / 4, met)
        for q in range(4):
            a = TAU * q / 4 + math.pi / 4
            k.strut((r * 0.75 * math.cos(a), y0 + 0.02, r * 0.75 * math.sin(a)),
                    (r * 0.75 * math.cos(a), y0 - h * 0.18, r * 0.75 * math.sin(a)),
                    0.03, SILVER, segs=8)
        k.disc((0, y1, 0), (0, 1, 0), rt * 0.86, DARK)


def fairing(k, p, st):
    r = _frac(p, "radius", 1.8)
    rt = _frac(p, "radius_top", r * 0.4)
    h = _frac(p, "height", 3.0)
    y0, y1 = -h / 2, h / 2
    # Ogive : rayon qui se referme. Le rayon haut du JSON sert souvent au
    # raccordement (égal au rayon bas) : la pointe est alors imposée étroite.
    tip = rt if rt < 0.35 * r else 0.10 * r
    prof = [(r * 0.99, y0)]
    steps = 8
    for i in range(1, steps + 1):
        t = i / steps
        rr = tip + (r - tip) * math.cos(t * math.pi / 2) ** 0.85
        prof.append((max(rr, 0.02), y0 + h * t))
    prof[-1] = (0.0, y1)
    k.lathe(prof, st["body"], segs=48, cap_top=False)
    k.band(r, y0 + 0.05, 0.10, st["metal"], grow=0.01)
    # Lignes de séparation des demi-coiffes.
    for a in (math.pi / 2, -math.pi / 2):
        for i in range(steps):
            t0, t1 = i / steps, (i + 1) / steps
            r0 = tip + (r - tip) * math.cos(t0 * math.pi / 2) ** 0.85
            r1 = tip + (r - tip) * math.cos(t1 * math.pi / 2) ** 0.85
            a0 = (r0 * math.cos(a), y0 + h * t0, r0 * math.sin(a))
            a1 = (r1 * math.cos(a), y0 + h * t1, r1 * math.sin(a))
            k.strut(a0, a1, 0.015, st["accent"], segs=6, caps=False)


def nosecone(k, p, st):
    r = _frac(p, "radius", 1.0)
    rt = _frac(p, "radius_top", 0.1)
    h = _frac(p, "height", 1.5)
    y0, y1 = -h / 2, h / 2
    prof = [(r, y0)]
    for i in range(1, 9):
        t = i / 8
        rr = r * (1 - t) ** 1.6 + rt * t
        prof.append((max(rr, 0.01), y0 + h * t))
    prof[-1] = (max(rt * 0.4, 0.01), y1)
    k.lathe(prof, st["body"], segs=48)
    k.band(r, y0 + 0.04, 0.08, st["metal"], grow=0.008)
    if rt > 0.06:
        k.lathe([(rt, y1), (rt * 0.9, y1 + 0.03), (rt * 0.5, y1 + 0.07)], st["accent"], segs=16)


# --------------------------------------------------------------------------- énergie / com
def solar(k, p, st):
    r = _frac(p, "radius", 0.7)
    h = _frac(p, "height", 1.7)
    y0, y1 = -h / 2, h / 2
    # Mât et boîtier.
    k.cylinder(max(0.05, r * 0.10), y0, y1, st["metal"], segs=12)
    k.radial_box(0.0, r * 0.12, 0.0, 0.10, 0.16, h * 0.4, DARK)
    # Deux ailes repliées en éventail.
    for side in (-1, 1):
        x0, x1 = side * r * 0.10, side * r * 0.98
        z = 0.0
        # Cadre.
        frame = st["metal"]
        k.box(((x0 + x1) / 2, 0.0, z), (abs(x1 - x0), h * 0.92, 0.025), frame)
        # Cellules.
        cols, rows = 6, 8
        for cx in range(cols):
            for cy in range(rows):
                fx0 = _lerp(x0, x1, cx / cols)
                fx1 = _lerp(x0, x1, (cx + 1) / cols)
                fy0 = _lerp(y0 + h * 0.04, y1 - h * 0.04, cy / rows)
                fy1 = _lerp(y0 + h * 0.04, y1 - h * 0.04, (cy + 1) / rows)
                m = BLUE if (cx + cy) % 3 else DARK
                for zz, s in ((0.016, 1), (-0.016, -1)):
                    k.quad(m,
                           (fx0, fy0, zz), (fx1, fy0, zz), (fx1, fy1, zz), (fx0, fy1, zz),
                           (0, 0, s), (0, 0, s), (0, 0, s), (0, 0, s))
        # Nervures.
        for cy in range(rows + 1):
            yy = _lerp(y0 + h * 0.04, y1 - h * 0.04, cy / rows)
            k.box(((x0 + x1) / 2, yy, z), (abs(x1 - x0), 0.012, 0.03), frame)


def antenna(k, p, st):
    r = _frac(p, "radius", 0.3)
    h = _frac(p, "height", 0.5)
    y0, y1 = -h / 2, h / 2
    # Socle.
    k.cylinder(r * 0.35, y0, y0 + h * 0.18, st["metal"], segs=16)
    # Parabole.
    prof = [(0.06 * r, y0 + h * 0.20), (r * 0.45, y0 + h * 0.32), (r * 0.85, y0 + h * 0.50),
            (r, y0 + h * 0.62)]
    k.lathe(prof, WHITE, segs=32, cap_bottom=True, cap_top=False)
    # Foyer.
    focus = (0, y0 + h * 0.95, 0)
    k.cylinder(0.02, y0 + h * 0.62, focus[1], st["metal"], segs=6)
    k.box(focus, (0.07, 0.06, 0.05), DARK)
    for q in range(3):
        a = TAU * q / 3
        p0 = (r * 0.8 * math.cos(a), y0 + h * 0.55, r * 0.8 * math.sin(a))
        k.strut(p0, focus, 0.008, st["metal"], segs=5, caps=False)
    # Fouet latéral.
    k.strut((r * 0.4, y0 + h * 0.15, 0), (r * 1.2, y0 + h * 0.15, 0), 0.008, SILVER, segs=5)


def towerbase(k, p, st):
    """Base conique tronquee de la tour de sauvetage (nez Mercury)."""
    r = _frac(p, "radius", 0.38)
    rt = _frac(p, "radius_top", 0.16)
    h = _frac(p, "height", 0.6)
    y0, y1 = -h / 2, h / 2
    def rad(t):
        return r + (rt - r) * (t ** 1.2) + 0.02 * math.sin(math.pi * min(max(t, 0.0), 1.0))
    prof = [(rad(i / 12), y0 + h * i / 12) for i in range(13)]
    k.lathe(prof, st["accent"], segs=48, cap_bottom=True, cap_top=True)
    for q in range(3):
        a = TAU * q / 3 + 0.4
        for i in range(5):
            t0, t1 = i / 5, (i + 1) / 5
            r0, r1 = rad(t0) + 0.014, rad(t1) + 0.014
            k.strut((r0 * math.cos(a), y0 + h * t0, r0 * math.sin(a)),
                    (r1 * math.cos(a), y0 + h * t1, r1 * math.sin(a)),
                    0.018, st["metal"], segs=6, caps=False)
    k.torus(rt, 0.016, y1 - 0.012, st["metal"], segs=32, sides=8)
    k.cylinder(rt * 0.72, y1 - 0.03, y1 + 0.012, st["trim"], segs=24)
    for q in range(2):
        a = TAU * (q + 0.5) / 2 + 0.9
        k.strut((r * 1.02 * math.cos(a), y0 + 0.03, r * 1.02 * math.sin(a)),
                (r * 1.02 * math.cos(a), y1 + 0.10, r * 1.02 * math.sin(a)),
                0.006, st["trim"], segs=5, caps=False)


def nosecanister(k, p, st):
    """Nez Mercury : collerette surbaissée, boîtier d'antennes et fouets.

    La capsule MR-1A se termine par un méplat de 0,43 m : pas de cône pointu,
    juste le carénage du parachute stabilisateur et des capteurs d'horizon.
    """
    r = _frac(p, "radius", 0.42)
    # Le JSON garde un radius_top quasi nul (couple aérodynamique d'origine) :
    # la visière du boîtier se déduit du rayon, pas de cette valeur.
    rt = max(_frac(p, "radius_top", 0.0), r * 0.65)
    h = _frac(p, "height", 0.63)
    y0, y1 = -h / 2, h / 2
    shoulder = y0 + min(0.14, h * 0.22)
    # Collerette qui raccorde le méplat de la capsule au boîtier.
    k.lathe([(r, y0), (r * 0.995, y0 + 0.018), (rt * 1.03, shoulder)],
            st["metal"], segs=40, cap_bottom=True, cap_top=False)
    # Boîtier cylindrique, toit bombe.
    k.cylinder(rt, shoulder, y1 - 0.075, st["body"], segs=40, caps=False)
    k.lathe([(rt, y1 - 0.075), (rt * 0.99, y1 - 0.045), (rt * 0.95, y1 - 0.018),
             (rt * 0.86, y1)], st["body"], segs=40, cap_bottom=False, cap_top=True)
    # Colliers et trappe d'accès.
    k.torus(rt * 1.012, 0.011, shoulder + 0.035, st["metal"], segs=40, sides=8)
    k.torus(rt * 1.012, 0.011, y1 - 0.095, st["metal"], segs=40, sides=8)
    k.radial_box(0.0, rt * 0.99, (shoulder + y1) * 0.5, 0.012, 0.10, 0.11, st["accent"])
    # Trois fouets d'antenne partant du toit.
    for q in range(3):
        a = TAU * q / 3 + 0.5
        base = (rt * 0.80 * math.cos(a), y1 - 0.02, rt * 0.80 * math.sin(a))
        tip = (rt * 1.12 * math.cos(a), y1 + 0.14, rt * 1.12 * math.sin(a))
        k.strut(base, tip, 0.006, st["trim"], segs=5, caps=False)


def rcs(k, p, st):
    r = _frac(p, "radius", 0.2)
    h = _frac(p, "height", 0.3)
    y0, y1 = -h / 2, h / 2
    k.box((0.0, 0.0, 0.0), (r * 1.6, h, r * 1.2), st["metal"])
    for sx in (-1, 1):
        for sy in (-1, 1):
            base = (sx * r * 0.75, sy * h * 0.28, 0)
            tip = (sx * r * 1.15, sy * h * 0.28, 0)
            k.strut(base, tip, max(0.02, r * 0.10), NOZZLE, segs=8)
            k.lathe([(max(0.02, r * 0.10), 0), (max(0.035, r * 0.14), -0.03)],
                    COPPER, segs=10, center=tip)
    k.box((0, 0, r * 0.55), (r * 0.8, h * 0.5, r * 0.2), DARK)


def docking(k, p, st):
    r = _frac(p, "radius", 0.6)
    h = _frac(p, "height", 0.25)
    y0, y1 = -h / 2, h / 2
    k.cylinder(r * 0.92, y0, y1, st["metal"], segs=32)
    k.torus(r * 0.90, 0.035, y1, SILVER, segs=32, sides=8)
    k.disc((0, y1, 0), (0, 1, 0), r * 0.78, DARK)
    for q in range(3):
        a = TAU * q / 3
        k.radial_box(a, r * 0.80, y1 + 0.02, 0.05, 0.12, 0.05, SILVER)
        k.strut((r * 0.60 * math.cos(a), y1, r * 0.60 * math.sin(a)),
                (r * 0.68 * math.cos(a), y1 + h * 0.6, r * 0.68 * math.sin(a)),
                0.015, st["metal"], segs=6)
    k.lathe([(r * 0.20, y1), (r * 0.12, y1 + h * 0.5)], SILVER, segs=16)


def science(k, p, st):
    r = _frac(p, "radius", 0.2)
    h = _frac(p, "height", 0.4)
    y0, y1 = -h / 2, h / 2
    k.box((0, 0, 0), (r * 1.8, h * 0.9, r * 1.4), st["metal"])
    k.box((0, h * 0.42, 0), (r * 1.2, h * 0.12, r * 0.9), DARK)
    # Optique.
    n = (0, 0.15, 1)
    base = (0, 0.0, r * 0.70)
    k.strut(base, (0, 0.02, r * 0.92), r * 0.30, SILVER, segs=12)
    k.strut((0, 0.02, r * 0.90), (0, 0.03, r * 0.96), r * 0.22, glass(), segs=12)
    # Capteur et boom.
    k.strut((r * 0.8, 0, 0), (r * 1.6, 0, 0), 0.015, st["metal"], segs=5)
    k.box((r * 1.6, 0, 0), (0.08, 0.08, 0.08), DARK)


def canister(k, p, st):
    r = _frac(p, "radius", 0.4)
    h = _frac(p, "height", 0.6)
    y0, y1 = -h / 2, h / 2
    k.lathe([(r * 0.95, y0), (r, y0 + 0.03), (r, y1 - 0.08), (r * 0.86, y1)], st["body"], segs=40)
    k.band(r, y0 + 0.05, 0.06, st["metal"], grow=0.006)
    k.band(r, y1 - 0.10, 0.06, st["metal"], grow=0.006)
    for q in range(4):
        a = TAU * q / 4
        k.radial_box(a, r * 1.0, 0.0, 0.03, 0.06, h * 0.9, st["accent"])
    k.disc((0, y1 + 0.001, 0), (0, 1, 0), r * 0.84, DARK)


def float_ring(k, p, st):
    r = _frac(p, "radius", 0.1)
    h = _frac(p, "height", 0.09)
    major = r * 0.82
    minor = max(h * 0.5, r * 0.28)
    k.torus(major, minor, 0.0, st["body"], segs=40, sides=12)
    k.torus(major, minor * 0.45, 0.0, st["accent"], segs=40, sides=8)


# --------------------------------------------------------------------------- tours / trains
def lattice(k, a, b, radius, mat, braces=0):
    """Mât en treillis entre deux points."""
    k.strut(a, b, radius, mat, segs=6)


def les(k, p, st):
    """Tour de sauvetage : jupe, treillis, moteur d'éjection, tuyère vers le bas."""
    r = _frac(p, "radius", 0.4)
    h = _frac(p, "height", 6.0)
    y0, y1 = -h / 2, h / 2
    met = st["metal"]
    tower_top = y0 + 0.44 * h
    # Jupe de fixation sur la capsule.
    k.lathe([(r * 1.02, y0), (r * 0.92, y0 + 0.035 * h), (r * 0.55, y0 + 0.07 * h)],
            st["body"], segs=32)
    k.band(r * 0.95, y0 + 0.03 * h, 0.05, met, grow=0.01)
    # Quatre montants qui se resserrent vers le moteur, et croisillons.
    levels = max(4, int(h / 1.1))
    for q in range(4):
        a = TAU * q / 4 + math.pi / 4
        c, s_ = math.cos(a), math.sin(a)
        base = (r * 0.72 * c, y0 + 0.03 * h, r * 0.72 * s_)
        top = (r * 0.42 * c, tower_top, r * 0.42 * s_)
        k.strut(base, top, max(0.018, r * 0.055), met, segs=6)
        for i in range(levels):
            t0, t1 = i / levels, (i + 1) / levels
            ya = y0 + 0.03 * h + (tower_top - y0 - 0.03 * h) * t0
            yb = y0 + 0.03 * h + (tower_top - y0 - 0.03 * h) * t1
            ra = _lerp(r * 0.72, r * 0.42, t0)
            rb = _lerp(r * 0.72, r * 0.42, t1)
            k.strut((ra * c, ya, ra * s_), (rb * c, yb, rb * s_), 0.010, met, segs=4, caps=False)
    for i in range(levels):
        t0, t1 = i / levels, (i + 1) / levels
        ya = y0 + 0.03 * h + (tower_top - y0 - 0.03 * h) * t0
        yb = y0 + 0.03 * h + (tower_top - y0 - 0.03 * h) * t1
        ra = _lerp(r * 0.72, r * 0.42, t0)
        rb = _lerp(r * 0.72, r * 0.42, t1)
        for q in range(4):
            a0 = TAU * q / 4 + math.pi / 4
            a1 = TAU * (q + 1) / 4 + math.pi / 4
            k.strut((ra * math.cos(a0), ya, ra * math.sin(a0)),
                    (rb * math.cos(a1), yb, rb * math.sin(a1)), 0.009, met, segs=4, caps=False)
    # Moteur d'éjection : corps, ogive, tuyère tournée vers la capsule.
    k.lathe([(r * 0.52, tower_top - 0.02 * h), (r * 0.62, tower_top + 0.04 * h),
             (r * 0.62, y1 - 0.12 * h), (r * 0.48, y1 - 0.05 * h), (r * 0.24, y1)],
            st["body"], segs=40)
    k.lathe([(r * 0.30, tower_top - 0.16 * h), (r * 0.40, tower_top - 0.10 * h),
             (r * 0.48, tower_top - 0.02 * h)], NOZZLE, segs=32)
    k.torus(r * 0.30, 0.012, tower_top - 0.16 * h, COPPER, segs=32, sides=6)
    # Petits moteurs de largage.
    for q in range(4):
        a = TAU * q / 4 + math.pi / 4
        c, s_ = math.cos(a), math.sin(a)
        k.strut((r * 0.55 * c, tower_top, r * 0.55 * s_),
                (r * 0.80 * c, tower_top - 0.03 * h, r * 0.80 * s_), 0.03, met, segs=6)
        k.lathe([(0.03, 0), (0.05, -0.05)], COPPER, segs=8,
                center=(r * 0.80 * c, tower_top - 0.03 * h, r * 0.80 * s_))


def launch_clamp(k, p, st):
    r = _frac(p, "radius", 1.3)
    h = _frac(p, "height", 1.6)
    y0, y1 = -h / 2, h / 2
    k.lathe([(r * 0.98, y0), (r, y0 + 0.05), (r, y0 + 0.12), (r * 0.92, y0 + 0.16)],
            st["metal"], segs=32)
    for q in range(4):
        a = TAU * q / 4 + math.pi / 4
        c, s = math.cos(a), math.sin(a)
        base = (r * 0.85 * c, y0 + 0.05, r * 0.85 * s)
        elbow = (r * 1.05 * c, y1 - h * 0.15, r * 1.05 * s)
        jaw = (r * 0.35 * c, y1 - h * 0.10, r * 0.35 * s)
        k.strut(base, elbow, max(0.04, r * 0.05), st["accent"], segs=8)
        k.strut(elbow, jaw, max(0.035, r * 0.04), st["accent"], segs=8)
        k.box(elbow, (0.14, 0.14, 0.14), DARK)
    k.torus(r * 0.99, 0.05, y0 + 0.09, st["body"], segs=40, sides=8)


def launch_tower(k, p, st):
    r = _frac(p, "radius", 5.0)
    h = _frac(p, "height", 10.0)
    y0, y1 = -h / 2, h / 2
    span = min(r * 0.62, 2.2)
    met = st["metal"]
    # Quatre montants et cadres.
    for sx in (-1, 1):
        for sz in (-1, 1):
            k.strut((sx * span, y0, sz * span), (sx * span, y1, sz * span),
                    0.10, met, segs=8)
    levels = max(3, int(h / 2.2))
    for i in range(levels + 1):
        y = _lerp(y0, y1, i / levels)
        pts = [(sx * span, y, sz * span) for sx, sz in ((-1, -1), (1, -1), (1, 1), (-1, 1))]
        for q in range(4):
            k.strut(pts[q], pts[(q + 1) % 4], 0.06, met, segs=6)
        if i < levels:
            for q in range(4):
                y2 = _lerp(y0, y1, (i + 1) / levels)
                a = pts[q]
                b = (pts[(q + 1) % 4][0], y2, pts[(q + 1) % 4][2])
                k.strut(a, b, 0.035, met, segs=5, caps=False)
    # Planchers, ascenseur, bras.
    for i in range(1, levels, 2):
        y = _lerp(y0, y1, i / levels)
        k.box((0, y, 0), (span * 2.1, 0.10, span * 2.1), st["accent"])
        k.box((0, y + 0.9, 0), (0.9, 1.8, 0.9), DARK)
    k.box((span * 1.2, y1 - h * 0.12, 0), (span * 1.2, 0.35, span * 1.1), met)
    k.box((-span * 1.1, y1 - h * 0.28, 0), (span, 0.30, span * 0.8), met)
    k.strut((0, y1, 0), (0, y1 + 1.2, 0), 0.05, SILVER, segs=6)


def landing_leg(k, p, st):
    """Jambe de train : montant, vérin, patin."""
    r = _frac(p, "radius", 0.2)
    h = _frac(p, "height", 1.0)
    y0, y1 = -h / 2, h / 2
    k.strut((0, y1, 0), (0, y0 + h * 0.2, 0), max(0.03, r * 0.18), st["metal"], segs=8)
    k.strut((0, y1 - h * 0.1, 0), (r * 0.9, y0 + h * 0.15, 0), max(0.025, r * 0.12),
            st["accent"], segs=8)
    k.disc((r * 0.9, y0 + h * 0.13, 0), (0, 1, 0), max(0.08, r * 0.45), st["metal"])


# --------------------------------------------------------------------------- sondes
def probe_bus(k, p, st):
    r = _frac(p, "radius", 0.5)
    h = _frac(p, "height", 1.0)
    y0, y1 = -h / 2, h / 2
    k.lathe([(r * 0.75, y0), (r, y0 + 0.10), (r, y1 - 0.10), (r * 0.75, y1)],
            st["body"], segs=32)
    k.band(r, y0 + 0.12, 0.05, st["metal"], grow=0.006)
    k.band(r, y1 - 0.12, 0.05, st["metal"], grow=0.006)
    # Panneaux.
    for q in range(4):
        a = TAU * q / 4
        c, s = math.cos(a), math.sin(a)
        p0 = (r * c, 0.0, r * s)
        p1 = (r * 2.1 * c, 0.0, r * 2.1 * s)
        k.strut(p0, p1, 0.02, st["metal"], segs=5)
        center = ((p0[0] + p1[0]) / 2, 0.0, (p0[2] + p1[2]) / 2)
        u = (c, 0, s)
        w = (-s, 0, c)
        k.box_basis(center, u, (0, 1, 0), w, (r * 2.0, h * 0.55, 0.02), BLUE)
    # Antenne parabolique.
    k.lathe([(0.03, y1), (r * 0.18, y1 + 0.10), (r * 0.42, y1 + 0.28), (r * 0.5, y1 + 0.38)],
            WHITE, segs=24, cap_top=False)
    k.strut((0, y1 + 0.38, 0), (0, y1 + 0.52, 0), 0.012, st["metal"], segs=5)
    # Instruments.
    k.box((0, y1 + 0.06, r * 0.6), (r * 0.5, 0.10, r * 0.3), DARK)


# --------------------------------------------------------------------------- divers
def heatshield(k, p, st):
    """Bouclier : dôme ablatif, lèvre métallique, boulons."""
    r = _frac(p, "radius", 1.0)
    h = max(_frac(p, "height", 0.2), 0.04)
    y0, y1 = -h / 2, h / 2
    k.lathe([(r * 0.55, y0), (r * 0.82, y0 + h * 0.14), (r * 0.96, y0 + h * 0.34),
             (r, y0 + h * 0.52), (r * 0.98, y1 - h * 0.10), (r * 0.72, y1)],
            ABLATOR, segs=56)
    k.torus(r * 0.97, max(0.015, r * 0.02), y0 + h * 0.50, STEEL, segs=56, sides=8)
    bolts(k, r * 0.88, y0 + h * 0.54, 20, st["metal"], size=max(0.02, r * 0.04))
    if h > 0.25:
        k.disc((0, y1 - 0.001, 0), (0, 1, 0), r * 0.70, DARK)


def equipment(k, p, st):
    """Module d'équipement : anneau cylindrique, caissons, petits propulseurs."""
    r = _frac(p, "radius", 1.0)
    h = max(_frac(p, "height", 0.5), 0.1)
    y0, y1 = -h / 2, h / 2
    k.lathe([(r * 0.90, y0), (r, y0 + h * 0.10), (r, y1 - h * 0.10), (r * 0.90, y1)],
            st["body"], segs=48)
    k.band(r, y0 + h * 0.12, h * 0.06, st["metal"], grow=0.008)
    k.band(r, y1 - h * 0.12, h * 0.06, st["metal"], grow=0.008)
    for q in range(6):
        a = TAU * q / 6 + 0.2
        k.radial_box(a, r * 0.98, 0.0, 0.06, r * 0.35, h * 0.55, DARK)
    for q in range(4):
        a = TAU * q / 4 + math.pi / 4
        k.radial_box(a, r * 1.0, y1 - h * 0.18, 0.09, 0.12, 0.10, st["metal"])
        k.strut((r * 1.02 * math.cos(a), y1 - h * 0.18, r * 1.02 * math.sin(a)),
                (r * 1.14 * math.cos(a), y1 - h * 0.14, r * 1.14 * math.sin(a)),
                0.018, NOZZLE, segs=6)
    k.strut((0, y0, 0), (0, y0 - h * 0.25, 0), 0.02, SILVER, segs=6)


def fin(k, p, st):
    """Aile/ailette : envergure selon +X, corde selon Y, épaisseur selon Z."""
    mod = next((m for m in p.get("modules", []) if m.get("type") == "aero_surface"), {})
    span = float(mod.get("span") or _frac(p, "radius", 1.0) * 1.6)
    chord = float(mod.get("chord") or _frac(p, "height", 1.0))
    thick = max(0.02, min(0.09, chord * 0.06))
    tip = 0.55
    sweep = chord * 0.35
    x0, x1 = 0.0, span * 0.92
    # Deux sections (emplanture, extrémité), peau supérieure et inférieure.
    def section(x, c, lead, t):
        return [(x, lead, t / 2), (x, lead - c * 0.55, t / 2), (x, lead - c, t / 2),
                (x, lead - c, -t / 2), (x, lead - c * 0.55, -t / 2), (x, lead, -t / 2)]
    root = section(x0, chord, chord * 0.5, thick)
    tipsec = section(x1, chord * tip, chord * 0.5 - sweep, thick * tip)
    n = len(root)
    for i in range(n):
        j = (i + 1) % n
        k.quad(st["body"], root[i], tipsec[i], tipsec[j], root[j],
               (0, 1, 0), (0, 1, 0), (0, 1, 0), (0, 1, 0))
    # Bords d'attaque et de fuite.
    k.quad(st["accent"], root[0], root[5], tipsec[5], tipsec[0],
           (0, 0, 1), (0, 0, 1), (0, 0, 1), (0, 0, 1))
    k.quad(st["accent"], root[2], root[3], tipsec[3], tipsec[2],
           (0, 0, -1), (0, 0, -1), (0, 0, -1), (0, 0, -1))
    k.box((x0 + 0.02, chord * 0.5 - sweep * 0.2, 0), (0.06, chord * 0.6, thick * 1.4), st["metal"])


def umbilical(k, p, st):
    """Tour ombilicale : mât, bras oscillants, plateforme."""
    r = _frac(p, "radius", 3.0)
    h = _frac(p, "height", 4.0)
    y0, y1 = -h / 2, h / 2
    span = min(r * 0.45, 2.0)
    met = st["metal"]
    for sx in (-1, 1):
        for sz in (-1, 1):
            k.strut((sx * span, y0, sz * span), (sx * span, y1, sz * span), 0.08, met, segs=6)
    levels = max(2, int(h / 1.4))
    for i in range(levels + 1):
        y = _lerp(y0, y1, i / levels)
        pts = [(sx * span, y, sz * span) for sx, sz in ((-1, -1), (1, -1), (1, 1), (-1, 1))]
        for q in range(4):
            k.strut(pts[q], pts[(q + 1) % 4], 0.045, met, segs=5)
    for i in range(1, levels):
        y = _lerp(y0, y1, i / levels)
        k.box((0, y, 0), (span * 2.1, 0.08, span * 2.1), st["accent"])
        if i % 2 == 0:
            k.box((span * 1.5, y + 0.25, 0), (span * 1.2, 0.15, 0.5), met)
            k.strut((span, y + 0.2, 0), (span * 1.9, y + 0.2, 0), 0.05, met, segs=5)
    k.strut((0, y1, 0), (0, y1 + 1.0, 0), 0.05, SILVER, segs=6)


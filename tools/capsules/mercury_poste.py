"""Intérieur de la capsule Mercury (Friendship 7), modèle et textures générés.

    python3 tools/capsules/mercury_poste.py [dossier]     # défaut : data/models/capsules

Écrit mercury_poste.glb et mercury_poste.json (repère de la pièce mercury_capsule :
+Y vers le nez, la fenêtre côté −Z) lus par CockpitInterior (module cockpit,
"deck": "capsules/mercury_poste"). L'astronaute est allongé sur sa couchette moulée,
dos au bouclier thermique, face à la planche principale ; la fenêtre trapézoïdale est
au-dessus de la planche. Planche : colonne des voyants de séquence à gauche (ABORT …
RESCUE, avec leurs poignées de commande manuelle), écrans au centre (la toile
interactive du jeu), à droite environnement, électricité et radio ; console gauche
avec la poignée d'éjection, manche à trois axes sous la main droite.
"""
import json
import math
import os
import sys

import numpy as np

here = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(here, "..", "navette"))
from glb import Material  # noqa: E402
import panneaux as pn  # noqa: E402
import poste as ps  # noqa: E402
from poste import V, unit, quad, box, cylinder, rounded_box  # noqa: E402

Y_FLOOR, Y_TOP = -0.66, 0.53
WALL = 0.06
EYE = V(0.0, -0.28, 0.06)
LOOK = unit(V(0.0, 1.0, -0.35))
UP = V(0.0, 0.0, -1.0)


def r_outer(y):
    return 0.70 - 0.333 * np.asarray(y, float)


def r_inner(y):
    return r_outer(y) - WALL


# Fenêtre (côté −Z) : trapèze, plus étroit vers le nez.
WIN_Y = (-0.17, 0.17)
WIN_HALF = (0.15, 0.10)


def in_window(theta, y, grow=0.0):
    """theta : angle autour de l'axe, 0 = −Z ; demi-largeur en mètres sur la paroi."""
    t = (np.asarray(y) - WIN_Y[0]) / (WIN_Y[1] - WIN_Y[0])
    half = WIN_HALF[0] + (WIN_HALF[1] - WIN_HALF[0]) * t
    arc = np.abs(theta) * r_inner(y)
    return (arc < half + grow) & (np.asarray(y) > WIN_Y[0] - grow) & (np.asarray(y) < WIN_Y[1] + grow)


def wall_point(theta, y, r):
    return np.stack([np.sin(theta) * r, np.asarray(y) * np.ones_like(theta), -np.cos(theta) * r], -1)


def shell(kit):
    m = kit.mesh
    ys = np.arange(Y_FLOOR, Y_TOP + 1e-6, 0.012)
    th = np.linspace(-math.pi, math.pi, 541)
    T, Yg = np.meshgrid(th, ys)
    P = wall_point(T, Yg, r_inner(Yg))
    rows, cols = P.shape[:2]
    from glb import grid_triangles
    tris = grid_triangles(rows, cols, flip=False)
    pos = P.reshape(-1, 3)
    nrm = -unit_rows(np.stack([np.sin(T), 0.333 * np.ones_like(T), -np.cos(T)], -1).reshape(-1, 3))
    hole = in_window(T, Yg).reshape(-1)
    tris = tris[hole[tris].sum(1) == 0]
    f = np.cross(pos[tris[:, 1]] - pos[tris[:, 0]], pos[tris[:, 2]] - pos[tris[:, 0]])
    flip = (f * nrm[tris[:, 0]]).sum(1) < 0
    tris[flip] = tris[flip][:, ::-1]
    uv = np.stack([(T * r_inner(Yg)).ravel() / 0.6, Yg.ravel() / 0.6], 1)
    m.add(kit.wall_m, pos, nrm, uv, tris)

    # Embrasure et cadre de la fenêtre, vitre sur la peau.
    ring = []
    for k in range(4):
        corners = [(-1, WIN_Y[0]), (1, WIN_Y[0]), (1, WIN_Y[1]), (-1, WIN_Y[1])]
        (sa, ya), (sb, yb) = corners[k], corners[(k + 1) % 4]
        for t in np.linspace(0, 1, 12, endpoint=False):
            y = ya + (yb - ya) * t
            s = sa + (sb - sa) * t
            half = WIN_HALF[0] + (WIN_HALF[1] - WIN_HALF[0]) * (y - WIN_Y[0]) / (WIN_Y[1] - WIN_Y[0])
            ring.append((s * half, y))
    ring.append(ring[0])
    inner, outer, fo, fi = [], [], [], []
    for (arc, y) in ring:
        r_i = float(r_inner(y))
        th0 = arc / r_i
        inner.append(wall_point(np.array(th0), y, r_i))
        outer.append(wall_point(np.array(arc / float(r_outer(y))), y, float(r_outer(y))))
        c = math.hypot(arc, y)
        grow_dir = (arc / c, y / c) if c > 1e-9 else (0, 0)
        for g, lst in ((0.035, fo), (-0.012, fi)):
            a2, y2 = arc + grow_dir[0] * g, y + grow_dir[1] * g
            lst.append(wall_point(np.array(a2 / (r_i - 0.003)), y2, r_i - 0.003))
    ps.strip_between(m, kit.dark, np.array(outer), np.array(inner))
    ps.strip_between(m, kit.frame, np.array(fo), np.array(fi))
    outer = np.array(outer)
    center = outer[:-1].mean(0)
    pos = np.concatenate([[center], outer])
    tri = np.array([(0, i + 1, i + 2) for i in range(len(outer) - 1)])
    m.add(kit.glass, pos, np.tile([0, 0.33, -1.0], (len(pos), 1)), np.zeros((len(pos), 2)), tri)

    # Fond (côté bouclier) et cloison haute (vers le compartiment des parachutes).
    for y, rr, n, mat in ((Y_FLOOR, float(r_inner(Y_FLOOR)), V(0, 1, 0), kit.floor_m),
                          (Y_TOP, float(r_inner(Y_TOP)), V(0, -1, 0), kit.wall_m)):
        a = np.linspace(0, 2 * math.pi, 73)
        ringp = np.stack([np.sin(a) * rr, np.full_like(a, y), -np.cos(a) * rr], 1)
        pos = np.concatenate([[[0, y, 0]], ringp])
        tri = np.array([(0, i + 1, i + 2) for i in range(72)])
        m.add(mat, pos, np.tile(n, (len(pos), 1)), pos[:, [0, 2]] / 0.6, tri)
    # Écoutille vers le compartiment (cercle sombre) et trappe latérale (côté +Z).
    a = np.linspace(0, 2 * math.pi, 41)
    hatch = np.stack([np.sin(a) * 0.25, np.full_like(a, Y_TOP - 0.003), -np.cos(a) * 0.25 + 0.05], 1)
    pos = np.concatenate([[[0, Y_TOP - 0.003, 0.05]], hatch])
    m.add(kit.dark, pos, np.tile([0, -1, 0], (len(pos), 1)), np.zeros((len(pos), 2)), np.array([(0, i + 1, i + 2) for i in range(40)]))


def unit_rows(v):
    return v / np.maximum(np.linalg.norm(v, axis=-1, keepdims=True), 1e-9)


# ------------------------------------------------------------------ dessins de la planche

MERC_BG = (70, 73, 78)


def art_left():
    a = pn.Art(0.24, 0.40, "SEQ", 501, bg=MERC_BG)
    a.text(0.12, 0.018, "SEQUENCE", size=0.009)
    labels = ["ABORT", "JETT TOWER", "SEP CAPSULE", "RETRO SEQ", "RETRO ATT", "FIRE RETRO",
              "JETT RETRO", "RETRACT SCOPE", ".05 G", "MAIN", "LANDING BAG", "RESCUE"]
    for k, lab in enumerate(labels):
        y = 0.04 + k * 0.028
        a.d.rectangle(a.R(0.012, y, 0.016, 0.016), fill=(30, 120, 50) if k % 3 else (140, 30, 26), outline=(20, 20, 20))
        a.d.rectangle(a.R(0.03, y, 0.016, 0.016), fill=(140, 30, 26) if k == 0 else (110, 30, 26), outline=(20, 20, 20))
        a.text(0.052, y + 0.008, lab, size=0.0072, anchor="lm")
        a.d.rectangle(a.R(0.185, y + 0.002, 0.04, 0.012), fill=(186, 190, 196), outline=(40, 40, 40))
        a.elements.append(("push", 0.205, y + 0.008, 0.012))
    a.frame()
    return a


def dial(a, cx, cy, r, label, ticks=10):
    a.d.ellipse(a.R(cx - r * 1.12, cy - r * 1.12, r * 2.24, r * 2.24), fill=(150, 154, 160))
    a.d.ellipse(a.R(cx - r, cy - r, 2 * r, 2 * r), fill=(14, 14, 16))
    for k in range(ticks + 1):
        ang = math.radians(-135 + 270 * k / ticks)
        p0 = (cx + math.sin(ang) * r * 0.78, cy - math.cos(ang) * r * 0.78)
        p1 = (cx + math.sin(ang) * r * 0.95, cy - math.cos(ang) * r * 0.95)
        a.d.line([a.P(*p0), a.P(*p1)], fill=(235, 235, 235), width=max(1, int(0.0012 * a.s)))
    ang = math.radians(-135 + 270 * a.rng.random())
    a.d.line([a.P(cx, cy), a.P(cx + math.sin(ang) * r * 0.8, cy - math.cos(ang) * r * 0.8)], fill=(245, 245, 240), width=max(2, int(0.002 * a.s)))
    a.text(cx, cy + r * 0.45, label, size=r * 0.22)


def art_right():
    a = pn.Art(0.24, 0.40, "ECS", 502, bg=MERC_BG)
    dial(a, 0.065, 0.065, 0.045, "CABIN PRESS")
    dial(a, 0.175, 0.065, 0.045, "SUIT TEMP")
    dial(a, 0.065, 0.175, 0.045, "O2 QUAN")
    dial(a, 0.175, 0.175, 0.045, "CABIN TEMP")
    a.group(0.01, 0.235, 0.22, 0.07, "DC POWER")
    for k in range(4):
        a.toggle(0.035 + k * 0.055, 0.275, label=["MAIN", "STBY", "ISOL", "AUX"][k], states=("ON", "OFF"))
    a.group(0.01, 0.32, 0.22, 0.07, "COMM")
    for k in range(3):
        a.knob(0.05 + k * 0.07, 0.355, r=0.011, label=["UHF", "HF", "VOL"][k])
    a.frame()
    return a


def art_center(cw, ch):
    a = pn.Art(0.40, 0.40, "MAIN", 503, bg=MERC_BG)
    # Cadre de la toile (écrans du jeu) au centre ; au-dessus, l'indicateur de route
    # terrestre (globe) et l'horloge du satellite.
    a.d.rectangle(a.R(0.2 - cw / 2 - 0.006, 0.105, cw + 0.012, ch + 0.012), fill=(30, 32, 36))
    a.d.ellipse(a.R(0.055, 0.012, 0.085, 0.085), fill=(30, 70, 120), outline=(160, 160, 160))
    a.d.ellipse(a.R(0.075, 0.025, 0.03, 0.02), fill=(70, 120, 60))
    a.text(0.0975, 0.1, "EARTH PATH", size=0.006)
    a.digits(0.215, 0.03, 0.12, 0.028, "00:52:14")
    a.text(0.275, 0.07, "SATELLITE CLOCK", size=0.006)
    a.group(0.01, 0.12 + ch + 0.02, 0.38, 0.06, "ATTITUDE MODE")
    for k, lab in enumerate(["ASCS", "FBW", "MAN", "RSCS", "AUX DAMP"]):
        a.toggle(0.04 + k * 0.075, 0.12 + ch + 0.055, label=lab, states=("ON", "OFF"))
    a.frame()
    return a


def art_console(ident, seed, w, h, abort=False):
    a = pn.Art(w, h, ident, seed, bg=MERC_BG)
    if abort:
        a.d.rectangle(a.R(0.02, 0.02, w - 0.04, 0.07), fill=(190, 160, 40), outline=(30, 30, 30))
        a.text(w / 2, 0.055, "ABORT", size=0.02, fill=(20, 20, 20))
        a.fill_switches(0.02, 0.11, w - 0.04, h - 0.14, "RETRO")
    else:
        a.auto(0.01, 0.01, w - 0.02, h - 0.04, kinds=("sw", "kn", "tb"), cell=(0.14, 0.11))
    a.frame()
    return a


# ------------------------------------------------------------------ assemblage

def main():
    out_dir = sys.argv[1] if len(sys.argv) > 1 else os.path.join(here, "..", "..", "data", "models", "capsules")
    os.makedirs(out_dir, exist_ok=True)
    kit = ps.Kit()
    kit.wall_m = Material("merc_paroi", image=ps.wall_image(), roughness=0.8)
    kit.floor_m = Material("merc_fond", color=(0.25, 0.26, 0.27), roughness=0.9)
    kit.frame = Material("merc_cadre", color=(0.12, 0.12, 0.13), roughness=0.7)
    kit.couch = Material("merc_couchette", color=(0.86, 0.86, 0.84), finish="paint", roughness=0.5)
    m = kit.mesh

    print("[mercury] coque, fenêtre…")
    shell(kit)

    # Repère du regard : z vers l'arrière, x à droite, y en haut (comme CockpitInterior).
    z = -LOOK
    x = unit(np.cross(UP, z))
    y = np.cross(z, x)

    print("[mercury] planche…")
    scale = 0.30
    cw, ch = 1.12 * scale, 0.74 * scale
    dist = 0.52
    center = EYE + LOOK * dist
    # Planche en trois volets légèrement repliés vers l'œil.
    main_art = art_center(cw, ch)
    tl = center - x * 0.20 + y * 0.20
    ps.panel(kit, main_art, tl, x, -y, EYE)
    for side, art in ((-1, art_left()), (1, art_right())):
        hinge = center + x * side * 0.20
        u = unit(x + z * 0.45) if side > 0 else unit(x - z * 0.45)
        start = hinge if side > 0 else hinge - u * 0.24
        ps.panel(kit, art, start + y * 0.20, u, -y, EYE)
    panel_center = tl + x * 0.20 - y * (0.105 + 0.006 + ch / 2) + z * 0.003
    # Cadre du tableau et fixations sur la paroi.
    box(m, kit.frame, center - z * 0.03 + y * 0.22, (x, y, z), (0.92, 0.025, 0.05))
    box(m, kit.frame, center - z * 0.03 - y * 0.22, (x, y, z), (0.92, 0.025, 0.05))

    # Consoles de part et d'autre du torse, tournées vers l'œil : gauche (poignée
    # d'éjection, manette), droite (manche à trois axes).
    def facing(center, w, h):
        n = unit(EYE - center)
        u = unit(LOOK - n * np.dot(LOOK, n))
        v = np.cross(u, n)
        return center - u * w / 2 - v * h / 2, u, v, n

    consoles = {}
    for side, art in ((-1, art_console("L", 504, 0.30, 0.16, abort=True)), (1, art_console("R", 505, 0.30, 0.16))):
        c = EYE + x * side * 0.30 - y * 0.27 + LOOK * 0.10
        tl, u, v, n = facing(c, art.w, art.h)
        ps.panel(kit, art, tl, u, v, EYE)
        consoles[side] = (c, u, v, n)
    c, u, v, n = consoles[-1]
    t0 = c + u * 0.06 + n * 0.004
    cylinder(m, kit.metal, t0, t0 + n * 0.06, 0.008)
    box(m, Material("merc_abort", color=(0.9, 0.75, 0.1), finish="paint"), t0 + n * 0.065, (u, -v, n), (0.018, 0.09, 0.018))
    th_c, th_y, th_z = c - u * 0.07 + n * 0.0, u, n
    th_x = np.cross(th_y, th_z)
    c, u, v, n = consoles[1]
    s0 = c + n * 0.02
    box(m, kit.structure, s0, (u, -v, n), (0.10, 0.07, 0.04))
    cylinder(m, kit.dark, s0 + n * 0.02, s0 + n * 0.10 + u * 0.02, 0.012)
    rounded_box(m, kit.dark, s0 + n * 0.12 + u * 0.03, (u, -v, n), (0.05, 0.04, 0.09), uv_scale=0.2)

    print("[mercury] couchette…")
    # Couchette moulée : dossier sous le dos, assise, jambes relevées, appui-tête.
    back = EYE + z * 0.15 - y * 0.35
    rounded_box(m, kit.couch, back, (x, y, z), (0.52, 0.62, 0.10))
    rounded_box(m, kit.couch, EYE + z * 0.16 + y * 0.03, (x, y, z), (0.30, 0.18, 0.09))
    for s in (-1, 1):
        rounded_box(m, kit.couch, back + x * s * 0.27 - z * 0.06, (x, y, z), (0.05, 0.62, 0.16))
    seat = back - y * 0.36 - z * 0.12
    legs_axes = (x, unit(-y * 0.3 - z * 1.0), unit(-y * 1.0 + z * 0.3))
    rounded_box(m, kit.couch, seat - z * 0.25, legs_axes, (0.46, 0.46, 0.09))
    for s in (-1, 1):
        box(m, kit.strap, back + x * s * 0.12 - z * 0.055, (x, y, z), (0.05, 0.6, 0.01))

    path = os.path.join(out_dir, "mercury_poste.glb")
    m.write(path, "mercury_poste")
    anchors = {
        "eye": EYE.round(4).tolist(),
        "look": LOOK.round(5).tolist(),
        "up": UP.tolist(),
        "panel_center": panel_center.round(4).tolist(),
        "panel_x": x.round(5).tolist(),
        "panel_y": y.round(5).tolist(),
        "panel_z": z.round(5).tolist(),
        "panel_scale": scale,
        "throttle_center": th_c.round(4).tolist(),
        "throttle_x": th_x.round(5).tolist(),
        "throttle_y": th_y.round(5).tolist(),
        "throttle_z": th_z.round(5).tolist(),
    }
    with open(os.path.join(out_dir, "mercury_poste.json"), "w") as f:
        json.dump(anchors, f, indent="\t")
    print(f"[mercury] {path}")
    print("[mercury] cockpit : \"eye\":", anchors["eye"], "\"look\":", anchors["look"], "\"up\":", anchors["up"])


if __name__ == "__main__":
    main()

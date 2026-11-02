"""Poste de pilotage de l'orbiteur (flight deck), modèle et textures générés.

    python3 tools/navette/poste.py [dossier]     # défaut : data/models/navette

Écrit poste.glb (repère de la pièce navette_nez : +X tribord, +Y avant, +Z haut) et
poste.json (œil du commandant, toile des écrans interactifs, manette de poussée) lus
par CockpitInterior. La coque intérieure suit le fuselage de orbiteur.py, 12 cm en
retrait, percée aux mêmes vitres ; la disposition reprend celle du poste réel :
planche avant F6 (commandant) / F7 (écrans) / F8 (pilote) sous le pare-soleil, console
centrale C2–C3 à claviers, consoles latérales L/R, panneaux de plafond O, poste arrière
(A) face à la soute, quatre sièges, manches (RHC), palonniers, accès au pont inférieur.
"""
import json
import math
import os
import sys

import numpy as np
from PIL import Image, ImageDraw

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from glb import Material, Mesh, grid_triangles, smooth_normals  # noqa: E402
import orbiteur as orb  # noqa: E402
import panneaux as pn  # noqa: E402

FLOOR = 0.80

# Thème des panneaux de la navette (d'après les photos et les rendus de référence) :
# gris-bleu, sérigraphie blanche, traits de schéma, interrupteurs en embase carrée,
# jauges à ruban, velcro bleu.
THEME = dict(bg=(112, 124, 136), line=(236, 238, 240), text=(246, 247, 249))


def new_art(*args, **kw):
    for k, v in THEME.items():
        kw.setdefault(k, v)
    a = pn.Art(*args, **kw)
    a.square_switches = a.schematic = a.velcro = True
    return a


INSET = 0.12
EYE = np.array([-0.62, 2.30, 2.02])
LOOK = np.array([0.0, 1.0, -0.14])

V = lambda *a: np.array(a, float)  # noqa: E731


def unit(v):
    v = np.asarray(v, float)
    return v / np.linalg.norm(v)


# ------------------------------------------------------------------ primitives

def quad(mesh, mat, a, b, c, d, uv=((0, 0), (1, 0), (1, 1), (0, 1)), normal=None):
    a, b, c, d = map(np.asarray, (a, b, c, d))
    n = normal if normal is not None else unit(np.cross(b - a, d - a))
    tris = np.array([(0, 1, 2), (0, 2, 3)])
    if np.dot(np.cross(b - a, c - a), n) < 0:
        tris = tris[:, ::-1]
    mesh.add(mat, np.array([a, b, c, d]), np.tile(n, (4, 1)), np.array(uv, float), tris)


def box(mesh, mat, center, axes, size):
    ax, ay, az = (np.asarray(a, float) for a in axes)
    h = np.asarray(size, float) / 2
    c = np.asarray(center, float)

    def P(sx, sy, sz):
        return c + ax * sx * h[0] + ay * sy * h[1] + az * sz * h[2]
    quad(mesh, mat, P(-1, -1, 1), P(1, -1, 1), P(1, 1, 1), P(-1, 1, 1), normal=az)
    quad(mesh, mat, P(1, -1, -1), P(-1, -1, -1), P(-1, 1, -1), P(1, 1, -1), normal=-az)
    quad(mesh, mat, P(1, -1, 1), P(1, -1, -1), P(1, 1, -1), P(1, 1, 1), normal=ax)
    quad(mesh, mat, P(-1, -1, -1), P(-1, -1, 1), P(-1, 1, 1), P(-1, 1, -1), normal=-ax)
    quad(mesh, mat, P(-1, 1, 1), P(1, 1, 1), P(1, 1, -1), P(-1, 1, -1), normal=ay)
    quad(mesh, mat, P(-1, -1, -1), P(1, -1, -1), P(1, -1, 1), P(-1, -1, 1), normal=-ay)


AXES = (V(1, 0, 0), V(0, 1, 0), V(0, 0, 1))


def boxat(mesh, mat, x, y, z, sx, sy, sz):
    box(mesh, mat, (x, y, z), AXES, (sx, sy, sz))


def rounded_box(mesh, mat, center, axes, size, radius=0.04, n=6, uv_scale=0.5):
    """Boîte aux arêtes arrondies (superellipsoïde) : coussins de siège."""
    ax, ay, az = (np.asarray(a, float) for a in axes)
    h = np.asarray(size, float) / 2
    e = 2.0 / max(2.0, 2.0 + 10.0 * (1 - radius / min(h)))
    nu, nv = 4 * n, 2 * n
    us = np.linspace(-math.pi, math.pi, nu + 1)
    vs = np.linspace(-math.pi / 2, math.pi / 2, nv + 1)
    U, Vv = np.meshgrid(us, vs)
    sp = lambda w, p: np.sign(w) * np.abs(w) ** p  # noqa: E731
    cu, su, cv, sv = np.cos(U), np.sin(U), np.cos(Vv), np.sin(Vv)
    p = 0.25
    X = h[0] * sp(cv, p) * sp(cu, p)
    Y = h[1] * sp(cv, p) * sp(su, p)
    Z = h[2] * sp(sv, p)
    pos = np.asarray(center) + X[..., None] * ax + Y[..., None] * ay + Z[..., None] * az
    pos = pos.reshape(-1, 3)
    tris = grid_triangles(nv + 1, nu + 1, flip=True)
    nrm = smooth_normals(pos, tris)
    out = pos - np.asarray(center)
    if (np.sum(nrm * out, axis=1)).mean() < 0:
        tris = tris[:, ::-1]
        nrm = -nrm
    uv = np.stack([(X + Z).ravel() / uv_scale, (Y + Z).ravel() / uv_scale], 1)
    mesh.add(mat, pos, nrm, uv, tris)


def cylinder(mesh, mat, p0, p1, r, segs=8, cap=True):
    p0, p1 = np.asarray(p0, float), np.asarray(p1, float)
    t = unit(p1 - p0)
    ref = V(0, 0, 1) if abs(t[2]) < 0.9 else V(1, 0, 0)
    a = unit(np.cross(t, ref))
    b = np.cross(t, a)
    ang = np.linspace(0, 2 * math.pi, segs + 1)
    ring = np.cos(ang)[:, None] * a + np.sin(ang)[:, None] * b
    pos = np.concatenate([p0 + r * ring, p1 + r * ring])
    nrm = np.concatenate([ring, ring])
    n = segs + 1
    tris = []
    for i in range(segs):
        tris += [(i, i + 1, n + i), (i + 1, n + i + 1, n + i)]
    tris = np.array(tris)
    f = np.cross(pos[tris[0, 1]] - pos[tris[0, 0]], pos[tris[0, 2]] - pos[tris[0, 0]])
    if np.dot(f, nrm[tris[0, 0]]) < 0:
        tris = tris[:, ::-1]
    mesh.add(mat, pos, nrm, np.zeros((len(pos), 2)), tris)
    if cap:
        cpos = np.concatenate([[p1], p1 + r * ring])
        ctr = np.array([(0, i + 1, i + 2) for i in range(segs)])
        f = np.cross(cpos[ctr[0, 1]] - cpos[0], cpos[ctr[0, 2]] - cpos[0])
        if np.dot(f, t) < 0:
            ctr = ctr[:, ::-1]
        mesh.add(mat, cpos, np.tile(t, (len(cpos), 1)), np.zeros((len(cpos), 2)), ctr)


# ------------------------------------------------------------------ matériaux

def fabric_image():
    img = Image.new("RGB", (1024, 1024), (46, 92, 168))
    d = ImageDraw.Draw(img)
    rng = np.random.default_rng(3)
    arr = np.asarray(img, np.float32)
    arr *= (0.92 + 0.12 * rng.random((1024, 1024, 1)))
    img = Image.fromarray(np.clip(arr, 0, 255).astype(np.uint8))
    d = ImageDraw.Draw(img)
    step = 128
    for k in range(-1024, 2048, step):
        d.line([(k, 0), (k + 1024, 1024)], fill=(34, 70, 130), width=3)
        d.line([(k, 1024), (k + 1024, 0)], fill=(34, 70, 130), width=3)
    return img


def wall_image():
    """Parois : panneaux d'isolation gris clair, joints, rivets, carrés de velcro bleus."""
    rng = np.random.default_rng(5)
    base = np.full((1024, 1024, 3), (196, 199, 202), np.float32)
    base *= 0.95 + 0.06 * rng.random((1024, 1024, 1))
    img = Image.fromarray(base.astype(np.uint8))
    d = ImageDraw.Draw(img)
    for k in (0, 512):
        d.line([(k, 0), (k, 1024)], fill=(140, 144, 150), width=4)
        d.line([(0, k), (1024, k)], fill=(140, 144, 150), width=4)
        for t in range(16, 1024, 48):
            d.ellipse([k + 10, t, k + 18, t + 8], fill=(150, 154, 160))
            d.ellipse([t, k + 10, t + 8, k + 18], fill=(150, 154, 160))
    for _ in range(9):
        x, y = rng.integers(40, 960, 2)
        s = int(rng.integers(30, 60))
        d.rectangle([x, y, x + s, y + s], fill=(84, 120, 176))
    return img


def floor_image():
    rng = np.random.default_rng(6)
    base = np.full((1024, 1024, 3), (120, 124, 128), np.float32)
    base *= 0.9 + 0.12 * rng.random((1024, 1024, 1))
    img = Image.fromarray(base.astype(np.uint8))
    d = ImageDraw.Draw(img)
    for x in range(0, 1024, 64):
        for y in range(0, 1024, 64):
            d.ellipse([x + 28, y + 28, x + 36, y + 36], fill=(80, 82, 86))
    d.rectangle([0, 0, 1023, 1023], outline=(70, 72, 76), width=6)
    return img


def locker_image():
    img = Image.new("RGB", (1024, 1024), (178, 182, 186))
    d = ImageDraw.Draw(img)
    for i in range(4):
        for j in range(2):
            x0, y0 = i * 256 + 8, j * 512 + 8
            d.rectangle([x0, y0, x0 + 240, y0 + 496], outline=(110, 114, 120), width=6)
            d.rectangle([x0 + 90, y0 + 220, x0 + 150, y0 + 260], fill=(60, 62, 66))
            d.text((x0 + 20, y0 + 20), f"MF{14 + i}{'KN'[j]}", fill=(30, 30, 30))
    return img


class Kit:
    def __init__(self):
        self.mesh = Mesh()
        self.wall = Material("poste_paroi", image=wall_image(), roughness=0.8)
        self.floor = Material("poste_sol", image=floor_image(), roughness=0.9)
        self.fabric = Material("poste_tissu", image=fabric_image(), roughness=0.95)
        self.locker = Material("poste_casiers", image=locker_image(), roughness=0.8)
        self.panel_side = Material("poste_tranche", color=(0.38, 0.42, 0.47), roughness=0.7)
        self.structure = Material("poste_structure", color=(0.62, 0.64, 0.66), roughness=0.7)
        self.dark = Material("poste_noir", color=(0.07, 0.07, 0.08), roughness=0.8)
        self.glare = Material("poste_pare_soleil", color=(0.13, 0.13, 0.14), roughness=0.9)
        self.metal = Material("poste_metal", color=(0.62, 0.63, 0.65), metallic=1.0, roughness=0.35)
        self.lever = Material("poste_levier", color=(0.78, 0.79, 0.8), metallic=1.0, roughness=0.3)
        self.knob = Material("poste_bouton", color=(0.11, 0.115, 0.12), finish="paint", roughness=0.4)
        self.key = Material("poste_touche", color=(0.82, 0.83, 0.82), finish="paint", roughness=0.5)
        self.strap = Material("poste_sangle", color=(0.25, 0.26, 0.28), roughness=0.9)
        self.glass = Material("poste_verre", color=(0.7, 0.8, 0.85), finish="glass", roughness=0.05)
        self.lamp = Material("poste_lampe", color=(1.0, 0.93, 0.8), finish="emissive", emissive=(1, 0.93, 0.8))
        self.crt = Material("poste_ecran", image=pn.screen_image(4), finish="emissive", emissive=(0.3, 1, 0.5))
        self.screen_mats = {"crt": [self.crt],
                            "pfd": [Material(f"poste_pfd{k}", image=pn.meds_image("pfd", k), finish="emissive") for k in range(2)],
                            "sys": [Material(f"poste_sys{k}", image=pn.meds_image("sys", k), finish="emissive") for k in range(4)]}
        self.backlit = False  # panneaux émissifs : la navette seulement
        self.panels = 0


# ------------------------------------------------------------------ panneaux

def panel(kit, art, top_left, u_axis, v_axis, eye, depth=0.025):
    """Panneau texturé : face avant (UV de l'image), tranches, relief des éléments."""
    u_axis, v_axis = unit(u_axis), unit(v_axis)
    o = np.asarray(top_left, float)
    n = unit(np.cross(v_axis, u_axis))
    center = o + u_axis * art.w / 2 + v_axis * art.h / 2
    if np.dot(n, np.asarray(eye) - center) < 0:
        print(f"[poste] attention : le panneau {art.ident} tourne le dos à l'œil")
    kit.panels += 1
    # Panneaux rétroéclairés (émissifs) : les inscriptions se lisent dans le noir.
    mat = Material(f"poste_{art.ident.lower()}", image=art.image(), color=(0.82, 0.82, 0.82),
                   finish="emissive" if getattr(kit, "backlit", False) else None, roughness=0.7)
    a, b = o, o + u_axis * art.w
    c, d = b + v_axis * art.h, o + v_axis * art.h
    quad(kit.mesh, mat, a, b, c, d, uv=((0, 0), (1, 0), (1, 1), (0, 1)), normal=n)
    back = -n * depth
    for p0, p1 in ((a, b), (b, c), (c, d), (d, a)):
        quad(kit.mesh, kit.panel_side, p1, p0, p0 + back, p1 + back)
    lift = -v_axis  # leviers relevés vers le haut du panneau
    for kind, x, y, r in art.elements:
        p = o + u_axis * x + v_axis * y + n * 0.0015
        if kind in ("toggle", "guarded"):
            tip = p + unit(n * math.cos(0.45) + lift * math.sin(0.45)) * 0.019
            cylinder(kit.mesh, kit.lever, p, tip, 0.0024, segs=6)
            cylinder(kit.mesh, kit.lever, tip - unit(tip - p) * 0.004, tip + unit(tip - p) * 0.002, 0.0034, segs=6)
            if kind == "guarded":
                for s in (-1, 1):
                    box(kit.mesh, kit.panel_side, p + u_axis * s * 0.0095 + n * 0.012, (u_axis, -v_axis, n), (0.002, 0.03, 0.024))
        elif kind == "knob":
            cylinder(kit.mesh, kit.knob, p, p + n * 0.016, r * 0.85, segs=12)
            box(kit.mesh, kit.lever, p + n * 0.0165 + lift * r * 0.4, (u_axis, -v_axis, n), (r * 0.18, r * 0.8, 0.002))
        elif kind == "breaker":
            cylinder(kit.mesh, kit.dark, p, p + n * 0.011, r, segs=8)
        elif kind == "push":
            box(kit.mesh, kit.panel_side, p + n * 0.003, (u_axis, -v_axis, n), (r * 2.1, r * 1.6, 0.006))
        elif kind == "key":
            box(kit.mesh, kit.key, p + n * 0.004, (u_axis, -v_axis, n), (r * 1.6, r * 1.6, 0.008))
    for k, (x, y, w, h, *kind) in enumerate(art.screens):
        mats = getattr(kit, "screen_mats", {}).get(kind[0] if kind else "crt", [kit.crt])
        s0 = o + u_axis * x + v_axis * y + n * 0.002
        quad(kit.mesh, mats[(k + art.rng.randrange(7)) % len(mats)], s0, s0 + u_axis * w, s0 + u_axis * w + v_axis * h,
             s0 + v_axis * h, normal=n)
    return center, n


# ------------------------------------------------------------------ dessins

def art_f6(ident, seed, mirror=False):
    """F6 (commandant) / F8 (pilote) : deux écrans MEDS (PFD et systèmes), sélecteurs
    d'affichage, aiguilles de secours, interrupteurs du poste."""
    a = new_art(0.87, 0.79, ident, seed)
    xs = (0.06, 0.45) if not mirror else (0.12, 0.51)
    for k, x in enumerate(xs):
        a.screen(x, 0.05, 0.30, 0.28, kind="pfd" if k == (0 if not mirror else 1) else "sys")
    a.group(0.02, 0.40, 0.83, 0.13, "DISPLAY / FLT CNTLR")
    for k in range(9):
        a.toggle(0.07 + k * 0.088, 0.47, states=a.rng.choice(pn.STATES))
    a.group(0.02, 0.56, 0.40, 0.20, "ANNUN")
    a.lights(0.05, 0.59, 8, 4, w=0.042, h=0.034)
    a.group(0.45, 0.56, 0.40, 0.20, "STBY INSTR")
    for k in range(3):
        cx = 0.52 + k * 0.13
        a.d.ellipse(a.R(cx - 0.045, 0.6, 0.09, 0.09), fill=(16, 16, 18), outline=a.LINE)
        a.text(cx, 0.73, ("AMI", "AVVI", "RDR ALT")[k], size=0.0065)
    a.frame()
    return a


def art_f7(ident, seed, canvas_w, canvas_h):
    a = new_art(0.86, 0.79, ident, seed)
    # Cadre de la toile (écrans interactifs) en haut ; le bas porte alarmes et minuterie.
    a.d.rectangle(a.R(0.01, 0.03, 0.84, canvas_h + 0.012), fill=(40, 44, 50))
    a.group(0.02, canvas_h + 0.06, 0.82, 0.17, "CAUTION / WARNING")
    a.lights(0.04, canvas_h + 0.08, 20, 4, w=0.028, h=0.016)
    a.digits(0.60, canvas_h + 0.155, 0.14, 0.035, "00:00")
    a.push(0.78, canvas_h + 0.17, w=0.04, h=0.03, txt="MSTR", color=(220, 40, 30))
    a.frame()
    return a


def art_glareshield(ident, seed):
    a = new_art(2.70, 0.075, ident, seed, longest=2048)
    for x in (0.25, 2.45):
        a.push(x, 0.035, w=0.05, h=0.03, txt="MASTER", color=(215, 40, 30))
    for k in range(18):
        x = 0.42 + k * 0.105
        if 1.2 < x < 1.5:
            continue
        a.push(x, 0.035, w=0.03, h=0.022, txt=a.word()[:4])
    a.frame()
    return a


def art_center(ident, seed, w, h, keyboards):
    a = new_art(w, h, ident, seed)
    if keyboards:
        for x0 in (0.03, w - 0.03 - 4 * 0.026):
            a.group(x0 - 0.008, 0.02, 4 * 0.026 + 0.012, 8 * 0.026 + 0.03, "KEYBOARD")
            a.keypad(x0, 0.04, 4, 8, pitch=0.026, legends=["FAULT", "SYS", "MSG", "ACK", "GPC", "IO", "ITEM", "EXEC",
                                                             "OPS", "SPEC", "RESUME", "CLEAR", "7", "8", "9", "+",
                                                             "4", "5", "6", "-", "1", "2", "3", ".", "0", "PRO",
                                                             "A", "B", "C", "D", "E", "F"])
        a.fill_switches(0.17, 0.03, w - 0.34, 0.13, "CRT SEL")
        a.fill_knobs(0.17, 0.18, w - 0.34, 0.08, "BRIGHT")
        a.auto(0.02, 0.27, w - 0.04, h - 0.30, kinds=("sw", "tb"), cell=(0.18, 0.11))
    else:
        a.auto(0.02, 0.01, w - 0.04, h - 0.05, kinds=("sw", "sw", "kn", "tb"), cell=(0.19, 0.12))
    a.frame()
    return a


def art_generic(ident, seed, w, h, kinds=("sw", "sw", "sw", "kn", "tb", "vm"), cell=(0.2, 0.13)):
    a = new_art(w, h, ident, seed)
    a.auto(0.01, 0.01, w - 0.02, h - 0.04, kinds=kinds, cell=cell)
    a.frame()
    return a


def art_aft(ident, seed, w, h):
    a = new_art(w, h, ident, seed)
    a.auto(0.01, 0.01, w * 0.6, h - 0.04, kinds=("sw", "kn", "tb", "sw"), cell=(0.2, 0.15))
    a.screen(w * 0.66, 0.05, 0.28, 0.21)
    a.screen(w * 0.66, 0.34, 0.28, 0.21)
    a.fill_switches(w * 0.64, 0.62, w * 0.34, h - 0.68, "CCTV")
    a.frame()
    return a


# ------------------------------------------------------------------ coque

def shell(kit, quads):
    """Fuselage intérieur (12 cm en retrait) au-dessus du plancher, percé aux vitres."""
    ys = np.arange(-0.38, 4.33, 0.03)
    us = np.linspace(0, 1, 361)
    P = orb.FWD_S.points(ys, us)
    _, _, _, L, zc = orb.FWD_S.dense(ys)
    du = np.gradient(P, axis=1)
    dv = np.gradient(P, axis=0)
    N = np.cross(dv, du)
    out = np.stack([P[..., 0], np.zeros_like(P[..., 0]), P[..., 2] - zc[:, None]], -1)
    N[(N * out).sum(-1) < 0] *= -1
    N /= np.maximum(np.linalg.norm(N, axis=-1, keepdims=True), 1e-9)
    inner = P - N * INSET
    rows, cols = inner.shape[:2]
    tris = grid_triangles(rows, cols, flip=False)
    pos = inner.reshape(-1, 3)
    nrm = (-N).reshape(-1, 3)
    # Triangles à garder : au-dessus du plancher, hors des vitres.
    Yg, Ug = np.meshgrid(ys, us, indexing="ij")
    Lg = np.repeat(L[:, None], cols, 1)
    hole = np.zeros(Yg.shape, bool)
    for q in quads:
        for mirror in (False, True):
            hole |= in_quad(q, mirror, Yg, Ug, Lg, 0.012)
    centroid = pos[tris].mean(1)
    keep = centroid[:, 2] > FLOOR - 0.05
    flat_hole = hole.reshape(-1)
    keep &= ~(flat_hole[tris].sum(1) >= 1)
    tris = tris[keep]
    # Sens : normales vers l'intérieur.
    f = np.cross(pos[tris[:, 1]] - pos[tris[:, 0]], pos[tris[:, 2]] - pos[tris[:, 0]])
    flip = (f * nrm[tris[:, 0]]).sum(1) < 0
    tris[flip] = tris[flip][:, ::-1]
    uv = np.stack([(Ug * Lg).ravel() / 1.2, Yg.ravel() / 1.2], 1)
    kit.mesh.add(kit.wall, pos, nrm, uv, tris)
    # Embrasures et cadres noirs des vitres.
    for q in quads:
        for mirror in (False, True):
            window_well(kit, q, mirror)


def in_quad(quad, mirror, Y, U, L, grow):
    ys = np.array([q[0] for q in quad])
    us = np.array([q[1] for q in quad])
    if mirror:
        us = 1 - us
    yc, uc = ys.mean(), us.mean()
    Lc = float(np.interp(yc, [orb.Y_STEP, orb.Y_NOSE], [L.min(), L.max()]))
    qa, qb = (us - uc) * Lc, ys - yc
    A, B = (U - uc) * Lc, Y - yc
    inside = np.ones(Y.shape, bool)
    cx, cy = qa.mean(), qb.mean()
    for k in range(4):
        x0, y0, x1, y1 = qa[k], qb[k], qa[(k + 1) % 4], qb[(k + 1) % 4]
        nx, ny = y1 - y0, -(x1 - x0)
        ln = math.hypot(nx, ny)
        nx, ny = nx / ln, ny / ln
        if (cx - x0) * nx + (cy - y0) * ny > 0:
            nx, ny = -nx, -ny
        inside &= ((A - x0) * nx + (B - y0) * ny) < grow
    return inside


def surface_point(y, u):
    u = min(max(u, 2e-3), 1 - 2e-3)
    p = orb.FWD_S.points([y], [u - 1e-3, u, u + 1e-3])[0]
    q = orb.FWD_S.points([y - 1e-3, y + 1e-3], [u])[:, 0]
    n = unit(np.cross(p[2] - p[0], q[1] - q[0]))
    _, _, _, _, zc = orb.FWD_S.dense([y])
    if np.dot(n, [p[1][0], 0, p[1][2] - zc[0]]) < 0:
        n = -n
    return p[1], n


def window_well(kit, quad, mirror, samples=10):
    (y0, u0), (y1, u1), (y2, u2), (y3, u3) = quad
    corners = [(y0, u0), (y1, u1), (y2, u2), (y3, u3)]
    yc = np.mean([c[0] for c in corners])
    uc = np.mean([c[1] for c in corners])
    ring = []
    for k in range(4):
        ya, ua = corners[k]
        yb, ub = corners[(k + 1) % 4]
        for t in np.linspace(0, 1, samples, endpoint=False):
            ring.append((ya + (yb - ya) * t, ua + (ub - ua) * t))
    ring.append(ring[0])
    outer, inner, frame_out, frame_in = [], [], [], []
    for (y, u) in ring:
        uu = 1 - u if mirror else u
        p, n = surface_point(y, uu)
        outer.append(p)
        inner.append(p - n * INSET)
        # Cadre : 5 cm vers l'extérieur du trou, 2,5 cm vers l'intérieur (masque l'escalier).
        L = float(orb.FWD_S.dense([y])[3][0])
        dy, dm = y - yc, (u - uc) * L
        lm = math.hypot(dy, dm) or 1.0
        for grow, lst in ((0.035, frame_out), (-0.015, frame_in)):
            yy = y + dy / lm * grow
            u2 = min(max(u + dm / lm * grow / L, 2e-3), 0.498)
            pp, nn = surface_point(yy, 1 - u2 if mirror else u2)
            lst.append(pp - nn * (INSET + 0.006))
    outer, inner = np.array(outer), np.array(inner)
    strip_between(kit.mesh, kit.dark, outer, inner)
    strip_between(kit.mesh, kit.dark, np.array(frame_out), np.array(frame_in))
    # Vitre (sur la peau extérieure).
    center = outer[:-1].mean(0)
    pos = np.concatenate([[center], outer])
    tri = np.array([(0, i + 1, i + 2) for i in range(len(outer) - 1)])
    kit.mesh.add(kit.glass, pos, np.tile(unit(center - inner[:-1].mean(0)), (len(pos), 1)), np.zeros((len(pos), 2)), tri)


def strip_between(mesh, mat, a, b):
    n = len(a)
    pos = np.concatenate([a, b])
    tris = []
    for i in range(n - 1):
        tris += [(i, i + 1, n + i), (i + 1, n + i + 1, n + i)]
    tris = np.array(tris)
    nrm = smooth_normals(pos, tris)
    mesh.add(mat, pos, nrm, np.zeros((len(pos), 2)), tris)


# ------------------------------------------------------------------ mobilier

def seat(kit, x, y_back, z_pan, crew=True):
    """Siège : assise, dossier incliné de 10°, appui-tête, accoudoirs, piètement, sangles."""
    back_axes = (V(1, 0, 0), unit((0, math.sin(math.radians(10)), 1)), unit((0, -1, math.sin(math.radians(10)))))
    rounded_box(kit.mesh, kit.fabric, (x, y_back + 0.28, z_pan), AXES, (0.50, 0.50, 0.11))
    rounded_box(kit.mesh, kit.fabric, (x, y_back - 0.02, z_pan + 0.42), back_axes, (0.50, 0.72, 0.12))
    rounded_box(kit.mesh, kit.fabric, (x, y_back - 0.07, z_pan + 0.90), back_axes, (0.30, 0.20, 0.11))
    for s in (-1, 1):
        rounded_box(kit.mesh, kit.fabric, (x + s * 0.28, y_back + 0.25, z_pan + 0.18), AXES, (0.08, 0.36, 0.07), uv_scale=0.3)
        boxat(kit.mesh, kit.structure, x + s * 0.28, y_back + 0.25, z_pan + 0.07, 0.04, 0.06, 0.14)
        boxat(kit.mesh, kit.strap, x + s * 0.12, y_back + 0.03, z_pan + 0.45, 0.05, 0.012, 0.62)
    boxat(kit.mesh, kit.structure, x, y_back + 0.2, (FLOOR + z_pan - 0.06) / 2, 0.36, 0.40, z_pan - 0.06 - FLOOR)
    boxat(kit.mesh, kit.metal, x, y_back + 0.2, FLOOR + 0.02, 0.5, 0.56, 0.04)
    boxat(kit.mesh, kit.strap, x, y_back + 0.48, z_pan + 0.06, 0.06, 0.01, 0.06)


def rhc(kit, x, y, z_base=FLOOR, height=0.42):
    boxat(kit.mesh, kit.structure, x, y, z_base + 0.12, 0.13, 0.13, 0.24)
    boxat(kit.mesh, kit.panel_side, x, y, z_base + 0.25, 0.16, 0.16, 0.03)
    cylinder(kit.mesh, kit.dark, (x, y, z_base + 0.26), (x, y - 0.01, z_base + height - 0.08), 0.016)
    rounded_box(kit.mesh, kit.dark, (x, y - 0.015, z_base + height), AXES, (0.05, 0.07, 0.14), uv_scale=0.2)
    boxat(kit.mesh, kit.knob, x, y + 0.02, z_base + height + 0.05, 0.02, 0.02, 0.02)


def pedals(kit, x, y):
    for s in (-1, 1):
        axes = (V(1, 0, 0), unit((0, 0.35, 1)), unit((0, -1, 0.35)))
        box(kit.mesh, kit.metal, (x + s * 0.14, y, FLOOR + 0.16), axes, (0.10, 0.24, 0.02))
        boxat(kit.mesh, kit.dark, x + s * 0.14, y + 0.08, FLOOR + 0.06, 0.04, 0.04, 0.12)


# ------------------------------------------------------------------ assemblage

def main():
    root = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
    out_dir = sys.argv[1] if len(sys.argv) > 1 else os.path.join(root, "data", "models", "navette")
    os.makedirs(out_dir, exist_ok=True)
    kit = Kit()
    kit.backlit = True
    m = kit.mesh
    quads = orb.window_quads()
    eye = EYE
    pilot = EYE * V(-1, 1, 1)

    print("[poste] coque, vitres…")
    shell(kit, quads)

    # Plancher, accès au pont inférieur.
    quad(m, kit.floor, (-2.4, -0.38, FLOOR), (2.4, -0.38, FLOOR), (2.4, 3.36, FLOOR), (-2.4, 3.36, FLOOR),
         uv=((0, 0), (4.8, 0), (4.8, 3.74), (0, 3.74)), normal=V(0, 0, 1))
    for s in (-1, 1):
        quad(m, kit.dark, (s * 1.25 - 0.3, 0.12, FLOOR + 0.002), (s * 1.25 + 0.3, 0.12, FLOOR + 0.002),
             (s * 1.25 + 0.3, 0.72, FLOOR + 0.002), (s * 1.25 - 0.3, 0.72, FLOOR + 0.002), normal=V(0, 0, 1))
        for k in range(4):
            boxat(m, kit.metal, s * 1.25, 0.2 + k * 0.15, FLOOR - 0.01, 0.5, 0.02, 0.02)

    # Cloison arrière (vers la soute), percée des deux hublots arrière.
    y_aft = -0.37
    zs = [FLOOR, 2.60, 2.88, 3.10]
    xs = [-2.4, -0.76, -0.20, 0.20, 0.76, 2.4]
    for i in range(len(xs) - 1):
        for j in range(len(zs) - 1):
            if j == 1 and i in (1, 3):
                continue  # hublots
            quad(m, kit.wall, (xs[i + 1], y_aft, zs[j]), (xs[i], y_aft, zs[j]), (xs[i], y_aft, zs[j + 1]), (xs[i + 1], y_aft, zs[j + 1]),
                 uv=((xs[i + 1] / 1.2, zs[j] / 1.2), (xs[i] / 1.2, zs[j] / 1.2), (xs[i] / 1.2, zs[j + 1] / 1.2), (xs[i + 1] / 1.2, zs[j + 1] / 1.2)),
                 normal=V(0, 1, 0))
    for s in (-1, 1):
        x0, x1 = sorted((s * 0.20, s * 0.76))
        for (a, b) in (((x0, 2.60), (x1, 2.60)), ((x1, 2.60), (x1, 2.88)), ((x1, 2.88), (x0, 2.88)), ((x0, 2.88), (x0, 2.60))):
            quad(m, kit.dark, (a[0], y_aft, a[1]), (b[0], y_aft, b[1]), (b[0], orb.Y_STEP, b[1]), (a[0], orb.Y_STEP, a[1]))
        quad(m, kit.glass, (x1, orb.Y_STEP + 0.004, 2.60), (x0, orb.Y_STEP + 0.004, 2.60), (x0, orb.Y_STEP + 0.004, 2.88),
             (x1, orb.Y_STEP + 0.004, 2.88), normal=V(0, 1, 0))

    print("[poste] panneaux…")
    # Planche avant : plan incliné, haut (Y 3,42 ; Z 1,83), bas (Y 3,30 ; Z 1,05).
    top, bottom = V(0, 3.42, 1.83), V(0, 3.30, 1.05)
    v_down = unit(bottom - top)
    canvas_scale = 0.75
    canvas_w, canvas_h = 1.12 * canvas_scale, 0.74 * canvas_scale
    f6 = art_f6("F6", 61)
    panel(kit, f6, V(-1.30, 0, 0) + top, V(1, 0, 0), v_down, eye)
    f7 = art_f7("F7", 71, canvas_w, canvas_h)
    f7_center, f7_n = panel(kit, f7, V(-0.43, 0, 0) + top, V(1, 0, 0), v_down, eye)
    f8 = art_f6("F8", 81, mirror=True)
    panel(kit, f8, V(0.43, 0, 0) + top, V(1, 0, 0), v_down, pilot)
    for s in (-1, 1):  # F2 / F4 : petits panneaux d'angle, tournés vers chaque siège
        art = art_generic("F2" if s < 0 else "F9", 90 + s, 0.30, 0.62, kinds=("sw", "kn", "tb"), cell=(0.14, 0.12))
        corner = V(s * 1.30, 3.42, 1.83)
        u_axis = unit((1.0, -0.45 * s * -1 if s < 0 else -0.45, 0)) if s > 0 else unit((1.0, 0.45, 0))
        tl = corner if s > 0 else corner - u_axis * 0.30
        panel(kit, art, tl, u_axis, v_down, eye if s < 0 else pilot)
    panel_center = top + V(0, 0, 0) + v_down * (0.03 + 0.006 + canvas_h / 2)
    panel_center = panel_center + f7_n * 0.0
    # Pied de planche (genoux) et cloison avant.
    quad(m, kit.panel_side, (-1.60, 3.30, FLOOR), (1.60, 3.30, FLOOR), (1.60, 3.30, 1.05), (-1.60, 3.30, 1.05), normal=V(0, -1, 0))
    quad(m, kit.dark, (-2.4, 3.55, FLOOR), (2.4, 3.55, FLOOR), (2.4, 3.55, 1.84), (-2.4, 3.55, 1.84), normal=V(0, -1, 0))

    # Pare-soleil et son bandeau d'alarmes (F1/F3), pieds des collimateurs tête haute.
    boxat(m, kit.glare, 0.0, 3.30, 1.875, 2.76, 0.30, 0.07)
    gs = art_glareshield("F3", 33)
    panel(kit, gs, V(-1.35, 3.148, 1.912), V(1, 0, 0), V(0, 0, -1), eye, depth=0.005)
    quad(m, kit.lamp, (-1.3, 3.16, 1.838), (1.3, 3.16, 1.838), (1.3, 3.20, 1.838), (-1.3, 3.20, 1.838), normal=V(0, 0, -1))
    for x in (EYE[0], -EYE[0]):
        boxat(m, kit.dark, x, 3.36, 1.925, 0.14, 0.08, 0.03)

    # Console centrale : C2 (claviers, incliné) puis C3 (presque à plat).
    c2_top, c2_bot = V(0, 2.92, 1.14), V(0, 3.29, 1.03)
    # Lus de haut : bord avant en haut de l'image.
    c2 = art_center("C2", 21, 0.60, float(np.linalg.norm(c2_bot - c2_top)), keyboards=True)
    panel(kit, c2, V(-0.30, 0, 0) + c2_bot, V(1, 0, 0), unit(c2_top - c2_bot), eye)
    c3_top, c3_bot = V(0, 2.02, 1.10), V(0, 2.92, 1.14)
    c3 = art_center("C3", 31, 0.60, float(np.linalg.norm(c3_bot - c3_top)), keyboards=False)
    panel(kit, c3, V(-0.30, 0, 0) + c3_bot, V(1, 0, 0), unit(c3_top - c3_bot), eye)
    boxat(m, kit.panel_side, 0.0, 2.66, (FLOOR + 1.08) / 2, 0.60, 1.27, 1.08 - FLOOR)

    # Consoles latérales (L : commandant, R : pilote), panneaux verticaux au-dessus.
    throttle = None
    for s, ident, view in ((-1, "L2", eye), (1, "R2", pilot)):
        inner, outer = V(s * 1.05, 0, 1.28), V(s * 1.80, 0, 1.50)
        length = 1.30
        v_ax = unit(inner - outer)
        u_ax = V(0, 1, 0) if s < 0 else V(0, -1, 0)
        tl = outer + (V(0, 2.0, 0) if s < 0 else V(0, 3.30, 0))
        art = art_generic(ident, 40 + s, length, float(np.linalg.norm(inner - outer)), kinds=("sw", "sw", "kn", "tb", "cb", "vm"))
        c, n = panel(kit, art, tl, u_ax, v_ax, view)
        boxat(m, kit.panel_side, s * 1.42, 2.65, (FLOOR + 1.30) / 2, 0.76, 1.30, 1.30 - FLOOR)
        # L1/R1 contre la paroi, qui s'incurve vers le nez et s'écarte vers le bas :
        # coins relevés sur la coque intérieure (Y 2,25 → 2,95 ; Z 1,88 → 1,52), 1 cm devant.
        back_top, front_top = V(s * 2.10, 2.25, 1.88), V(s * 1.86, 2.95, 1.88)
        back_bot = V(s * 2.27, 2.25, 1.52)
        u1 = unit(front_top - back_top) if s < 0 else unit(back_top - front_top)
        v1 = unit(back_bot - back_top)
        art1 = art_generic("L1" if s < 0 else "R1", 50 + s, float(np.linalg.norm(front_top - back_top)),
                           float(np.linalg.norm(back_bot - back_top)), kinds=("sw", "vm", "tb"), cell=(0.2, 0.17))
        panel(kit, art1, back_top if s < 0 else front_top, u1, v1, view)
        # Tablette entre la console et la paroi (sous L1/R1).
        quad(m, kit.panel_side, (s * 1.80, 2.0, 1.50), (s * 2.27, 2.0, 1.50), (s * 2.27, 3.30, 1.50), (s * 1.80, 3.30, 1.50),
             normal=V(0, 0, 1))
        if s < 0:
            # Manette de poussée / aérofrein (SBTC) sur la console gauche, vers l'avant.
            tcenter = c + n * 0.0 + u_ax * 0.18 + v_ax * 0.12
            ty = u_ax
            tz = n
            tx = np.cross(ty, tz)
            throttle = (tcenter, tx, ty, tz)
            box(m, kit.dark, tcenter + tz * 0.01, (tx, ty, tz), (0.10, 0.34, 0.02))

    # Plafond (d'après la photo du poste) : rangée arrière O14/O15/O16, rangée médiane
    # O6/O7/O8 inclinée vers l'avant, panneaux d'angle suivant la pente du toit, et le
    # bandeau O1-O3 suspendu au-dessus des vitres avant ; 3 cm sous le toit intérieur.
    def overhead(ident, a_in, a_out, f_in, f_out, seed, kinds=("sw", "sw", "kn", "tb", "cb", "vm"), cell=(0.20, 0.14)):
        """Panneau quadrilatère (coins arrière/avant, côtés intérieur/extérieur)."""
        u_ax = unit(a_out - a_in)
        width = float(np.linalg.norm(a_out - a_in))
        v_ax = unit(f_in - a_in)
        v_ax = unit(v_ax - u_ax * np.dot(v_ax, u_ax))
        length = float(np.linalg.norm(f_in - a_in))
        art = art_generic(ident, seed, width, length, kinds=kinds, cell=cell)
        if np.dot(unit(np.cross(v_ax, u_ax)), eye - a_in) < 0:
            u_ax = -u_ax
            panel(kit, art, a_out, u_ax, v_ax, eye)
        else:
            panel(kit, art, a_in, u_ax, v_ax, eye)

    # Rangée arrière.
    overhead("O15", V(-0.32, 1.84, 2.84), V(0.32, 1.84, 2.84), V(-0.32, 2.30, 2.81), V(0.32, 2.30, 2.81), 15)
    for s, ident in ((-1, "O14"), (1, "O16")):
        overhead(ident, V(s * 0.34, 1.84, 2.83), V(s * 0.90, 1.84, 2.75), V(s * 0.34, 2.30, 2.80), V(s * 0.90, 2.30, 2.70), 14 + s)
    # Rangée médiane, inclinée vers l'avant.
    overhead("O7", V(-0.34, 2.34, 2.78), V(0.34, 2.34, 2.78), V(-0.34, 2.86, 2.60), V(0.34, 2.86, 2.60), 7)
    for s, ident in ((-1, "O6"), (1, "O8")):
        overhead(ident, V(s * 0.36, 2.34, 2.77), V(s * 0.92, 2.34, 2.66), V(s * 0.36, 2.86, 2.59), V(s * 0.92, 2.86, 2.47), 7 + s)
    # Bandeau O1-O3 suspendu (instruments et minuteries), tourné vers l'arrière.
    o1 = new_art(1.24, 0.20, "O1-O3", 3)
    for k in range(3):
        x0 = 0.02 + k * 0.41
        a_ = o1
        a_.group(x0, 0.02, 0.38, 0.15, ("TACAN", "ATTITUDE REF", "RADAR ALT")[k])
        for j in range(4):
            a_.meter(x0 + 0.03 + j * 0.06, 0.035, 0.035, 0.09)
        a_.knob(x0 + 0.31, 0.09, r=0.014)
    o1.frame()
    o1_top, o1_bot = V(-0.62, 2.97, 2.49), V(-0.62, 2.91, 2.29)
    panel(kit, o1, o1_top, V(1, 0, 0), unit(o1_bot - o1_top), eye)
    boxat(m, kit.dark, 0.0, 2.95, 2.58, 1.10, 0.06, 0.18)  # support vers le toit
    for s in (-1, 1):
        quad(m, kit.lamp, (s * 0.25 - 0.12, 1.70, 2.90), (s * 0.25 + 0.12, 1.70, 2.90),
             (s * 0.25 + 0.12, 1.74, 2.90), (s * 0.25 - 0.12, 1.74, 2.90), normal=V(0, 0, -1))

    # Poste arrière : panneau sous les hublots, tablette (A7/A8), casiers, panneaux latéraux.
    a_art = art_aft("A1", 11, 2.0, 0.92)
    panel(kit, a_art, V(1.0, y_aft + 0.004, 2.56), V(-1, 0, 0), V(0, 0, -1), V(0, 1.0, 2.2))
    shelf_aft, shelf_fwd = V(0, y_aft + 0.01, 1.62), V(0, 0.02, 1.52)
    shelf = art_generic("A7", 17, 2.0, float(np.linalg.norm(shelf_fwd - shelf_aft)), kinds=("sw", "tb", "kn"), cell=(0.2, 0.18))
    panel(kit, shelf, V(1.0, 0, 0) + shelf_aft, V(-1, 0, 0), unit(shelf_fwd - shelf_aft), V(0, 1.0, 2.2))
    quad(m, kit.locker, (1.0, 0.02, FLOOR), (-1.0, 0.02, FLOOR), (-1.0, 0.02, 1.52), (1.0, 0.02, 1.52), normal=V(0, 1, 0))
    rhc(kit, 0.45, -0.05, z_base=1.55, height=0.25)
    for s, ident in ((-1, "L10"), (1, "R11")):
        art = art_generic(ident, 70 + s, 1.2, 0.9, kinds=("cb", "cb", "sw", "tb"), cell=(0.24, 0.18))
        u_ax = V(0, 1, 0) if s < 0 else V(0, -1, 0)
        tl = V(s * 1.86, -0.25 if s < 0 else 0.95, 2.20)
        panel(kit, art, tl, u_ax, V(0, 0, -1), V(0, 0.4, 1.9))

    print("[poste] sièges, manches…")
    for x in (EYE[0], -EYE[0]):
        seat(kit, x, EYE[1] - 0.28, EYE[2] - 0.80)
        rhc(kit, x, 2.95)
        pedals(kit, x, 3.18)
    for x in (-0.45, 0.45):
        seat(kit, x, 1.05, 1.22)

    path = os.path.join(out_dir, "poste.glb")
    m.write(path, "poste")
    tcenter, tx, ty, tz = throttle
    anchors = {
        "eye": EYE.round(4).tolist(),
        "look": LOOK.tolist(),
        "up": [0.0, 0.0, 1.0],
        "panel_center": (panel_center + f7_n * 0.003).round(4).tolist(),
        "panel_x": [1.0, 0.0, 0.0],
        "panel_y": (-v_down).round(5).tolist(),
        "panel_z": f7_n.round(5).tolist(),
        "panel_scale": canvas_scale,
        "throttle_center": tcenter.round(4).tolist(),
        "throttle_x": tx.round(5).tolist(),
        "throttle_y": ty.round(5).tolist(),
        "throttle_z": tz.round(5).tolist(),
    }
    with open(os.path.join(out_dir, "poste.json"), "w") as f:
        json.dump(anchors, f, indent="\t")
    print(f"[poste] {path} ({kit.panels} panneaux)")
    print("[poste] cockpit de navette_nez : \"eye\":", anchors["eye"], "\"look\":", anchors["look"])


if __name__ == "__main__":
    main()

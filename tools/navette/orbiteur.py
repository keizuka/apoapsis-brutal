"""Orbiteur de la navette spatiale, modèle et textures générés (aucune donnée externe).

    python3 tools/navette/orbiteur.py [dossier]     # défaut : data/models/navette

Écrit orbiteur.glb (fuselage, ailes, dérive, nacelles OMS, volet, vitres), ssme.glb et
oms.glb dans le repère du jeu (mètres, +X tribord, +Y nez, +Z dessus ; l'orbiteur est
placé comme la pièce navette_nez à l'origine du plan « navette »), et affiche les
boîtes de découpe des gouvernes à reporter dans navette_elevon.json / navette_derive.json.

Cotes : celles de l'orbiteur réel (longueur 37,2 m, envergure 23,8 m, soute 18,3 m,
dérive 8 m), sections du fuselage en superellipses interpolées, aile double delta
(81° puis 45°), dièdre 3,5°. Textures : chaque texel connaît sa position réelle, d'où
des tuiles à la bonne taille et des limites noir/blanc placées comme sur l'original.
"""
import math
import os
import sys

import numpy as np

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from glb import Material, Mesh, grid_triangles, smooth_normals  # noqa: E402
import textures as tx  # noqa: E402

TEX = 1024  # taille des couches de texture du jeu

# --------------------------------------------------------------------------- fuselage

# Y, demi-largeur, bas, ligne de plus grande largeur, haut, exposant dessus, exposant dessous
FORWARD = np.array([
    (8.19, 0.00, -1.00, -1.00, -1.00, 2.0, 2.0),
    (8.15, 0.20, -1.17, -1.01, -0.86, 2.0, 2.0),
    (8.10, 0.30, -1.25, -1.02, -0.78, 2.0, 2.0),
    (8.00, 0.44, -1.40, -1.02, -0.62, 2.0, 2.1),
    (7.80, 0.64, -1.64, -1.00, -0.40, 2.0, 2.2),
    (7.50, 0.87, -1.92, -0.95, -0.12, 2.0, 2.4),
    (7.00, 1.19, -2.28, -0.85, 0.25, 2.05, 2.7),
    (6.00, 1.70, -2.78, -0.64, 0.86, 2.1, 3.4),
    (5.00, 2.06, -3.08, -0.44, 1.36, 2.15, 4.2),
    (4.30, 2.27, -3.22, -0.30, 1.72, 2.2, 5.0),
    (3.50, 2.44, -3.33, -0.14, 2.38, 2.3, 6.0),
    (2.80, 2.54, -3.39, 0.00, 2.90, 2.4, 7.0),
    (2.00, 2.61, -3.42, 0.10, 3.06, 2.5, 7.5),
    (1.00, 2.65, -3.43, 0.20, 3.08, 2.5, 8.0),
    (0.00, 2.68, -3.43, 0.26, 3.04, 2.4, 8.0),
    (-0.49, 2.69, -3.43, 0.30, 3.00, 2.3, 8.0),
])
MID = np.array([
    (-0.49, 2.69, -3.43, 0.30, 2.57, 2.0, 8.0),
    (-19.14, 2.69, -3.43, 0.30, 2.57, 2.0, 8.0),
])
AFT = np.array([
    (-19.14, 2.69, -3.43, 0.30, 2.57, 2.0, 8.0),
    (-20.50, 2.72, -3.42, 0.25, 2.50, 2.1, 8.0),
    (-22.50, 2.78, -3.38, 0.15, 2.40, 2.2, 8.0),
    (-24.40, 2.82, -3.32, 0.05, 2.30, 2.3, 8.0),
])
Y_NOSE, Y_STEP, Y_BAY_AFT, Y_BASE = 8.19, -0.49, -19.14, -24.40


def pchip(xs, ys, x):
    """Interpolation cubique monotone (Fritsch-Carlson) ; xs décroissants acceptés."""
    xs, ys, x = np.asarray(xs, float), np.asarray(ys, float), np.asarray(x, float)
    if xs[0] > xs[-1]:
        xs, ys = xs[::-1], ys[::-1]
    if len(xs) == 2:
        return np.interp(x, xs, ys)
    h = np.diff(xs)
    d = np.diff(ys) / h
    m = np.zeros_like(ys)
    for k in range(1, len(xs) - 1):
        if d[k - 1] * d[k] > 0:
            w1, w2 = 2 * h[k] + h[k - 1], h[k] + 2 * h[k - 1]
            m[k] = (w1 + w2) / (w1 / d[k - 1] + w2 / d[k])
    m[0], m[-1] = d[0], d[-1]
    k = np.clip(np.searchsorted(xs, x) - 1, 0, len(xs) - 2)
    t = (x - xs[k]) / h[k]
    h00, h10 = 2 * t ** 3 - 3 * t ** 2 + 1, t ** 3 - 2 * t ** 2 + t
    h01, h11 = -2 * t ** 3 + 3 * t ** 2, t ** 3 - t ** 2
    return h00 * ys[k] + h10 * h[k] * m[k] + h01 * ys[k + 1] + h11 * h[k] * m[k + 1]


class Section:
    """Fuselage défini par un tableau de sections ; u = abscisse curviligne normalisée
    du profil, 0 au sommet, croissante vers tribord (+X), 0,5 sous le ventre."""

    DENSE = 2048

    def __init__(self, table):
        self.table = table

    def params(self, y):
        return [pchip(self.table[:, 0], self.table[:, c], y) for c in range(1, 7)]

    def dense(self, y):
        """Profils denses : X, Z (lignes × DENSE+1), abscisse S, périmètre L, zc."""
        y = np.atleast_1d(np.asarray(y, float))
        hw, zb, zc, zt, nt, nb = [np.asarray(p)[:, None] for p in self.params(y)]
        th = math.pi / 2 - 2 * math.pi * np.linspace(0, 1, self.DENSE + 1)[None, :]
        c, s = np.cos(th), np.sin(th)
        upper = s >= 0
        n = np.where(upper, nt, nb)
        x = hw * np.sign(c) * np.abs(c) ** (2 / n)
        z = np.where(upper, zc + (zt - zc) * np.abs(s) ** (2 / n), zc - (zc - zb) * np.abs(s) ** (2 / n))
        seg = np.hypot(np.diff(x, axis=1), np.diff(z, axis=1))
        S = np.concatenate([np.zeros((len(y), 1)), np.cumsum(seg, axis=1)], axis=1)
        return x, z, S, S[:, -1], zc[:, 0]

    def points(self, y, u):
        """Positions (len(y), len(u), 3) à abscisse normalisée u."""
        y = np.atleast_1d(np.asarray(y, float))
        x, z, S, L, _ = self.dense(y)
        out = np.zeros((len(y), len(u), 3))
        for r in range(len(y)):
            target = np.asarray(u) * L[r]
            out[r, :, 0] = np.interp(target, S[r], x[r])
            out[r, :, 2] = np.interp(target, S[r], z[r])
            out[r, :, 1] = y[r]
        return out

    def u_where(self, y, value, axis):
        """u sur le quart supérieur tribord où la coordonnée axis (0 = x, 2 = z) vaut value."""
        x, z, S, L, _ = self.dense([y])
        quarter = self.DENSE // 4 + 1
        coord = (x if axis == 0 else z)[0, :quarter]
        s = S[0, :quarter]
        order = np.argsort(coord)
        return float(np.interp(value, coord[order], s[order]) / L[0])


FWD_S, MID_S, AFT_S = Section(FORWARD), Section(MID), Section(AFT)


def outward(pos, nrm, tris, axis_point):
    """Normales et sens des triangles tournés vers l'extérieur (le jeu élimine les faces
    dont la normale s'éloigne de la caméra) ; axis_point(pos) donne le point de l'axe
    de la surface en face de chaque sommet."""
    radial = pos - axis_point(pos)
    if np.sum(nrm * radial, axis=1).mean() < 0:
        return -nrm, tris[:, ::-1].copy()
    return nrm, tris


def loft(section, ys, around=160):
    u = np.linspace(0, 1, around + 1)
    P = section.points(ys, u)
    rows, cols = P.shape[:2]
    tris = grid_triangles(rows, cols, flip=True)
    pos = P.reshape(-1, 3)
    nrm = smooth_normals(pos, tris).reshape(rows, cols, 3)
    seam = nrm[:, 0] + nrm[:, -1]
    seam /= np.maximum(np.linalg.norm(seam, axis=1, keepdims=True), 1e-9)
    nrm[:, 0] = nrm[:, -1] = seam
    _, _, _, _, zc = section.dense(ys)
    axis = np.repeat(np.stack([np.zeros(rows), ys, zc], 1), cols, axis=0)
    flat, tris = outward(pos, nrm.reshape(-1, 3), tris, lambda q: axis)
    nrm = flat.reshape(rows, cols, 3)
    # Pointe du nez : normale vers l'avant.
    if section is FWD_S:
        nrm[0] = (0.0, 1.0, 0.0)
    return P, nrm.reshape(-1, 3), u, tris


def fuselage_uv(ys, u, y_front, y_back):
    v = (y_front - np.asarray(ys)) / (y_front - y_back)
    uu, vv = np.meshgrid(u, v)
    return np.stack([uu.ravel(), vv.ravel()], axis=1)


def texel_grid(section, y_front, y_back):
    """Pour chaque texel : position, normale, abscisse curviligne (m), taille de pixel."""
    v = (np.arange(TEX) + 0.5) / TEX
    u = (np.arange(TEX) + 0.5) / TEX
    ys = y_front + (y_back - y_front) * v
    P = section.points(ys, u)
    _, _, _, L, zc = section.dense(ys)
    du = np.gradient(P, axis=1)
    dv = np.gradient(P, axis=0)
    N = np.cross(dv, du)
    out = np.stack([P[..., 0], np.zeros_like(P[..., 0]), P[..., 2] - zc[:, None]], axis=-1)
    flip = (N * out).sum(-1) < 0
    N[flip] *= -1
    N /= np.maximum(np.linalg.norm(N, axis=-1, keepdims=True), 1e-9)
    S = u[None, :] * L[:, None]
    px_a = L[:, None] / TEX * np.ones((1, TEX))
    px_b = abs(y_back - y_front) / TEX
    return P, N, S, np.maximum(px_a, 1e-3), px_b, L


# --------------------------------------------------------------------------- vitres

def window_quads():
    """Vitres (coins en (Y, u) sur le fuselage avant), tribord ; bâbord par symétrie u → 1 − u."""
    def ux(y, x):
        return FWD_S.u_where(y, x, 0)

    def uz(y, z):
        return FWD_S.u_where(y, z, 2)

    quads = [
        # W3 / W4 : pare-brise central
        [(3.95, ux(3.95, 0.07)), (3.95, ux(3.95, 0.90)), (3.02, ux(3.02, 0.86)), (3.02, ux(3.02, 0.07))],
        # W2 / W5 : avant latéral
        [(3.86, ux(3.86, 1.00)), (3.74, ux(3.74, 1.72)), (2.98, ux(2.98, 1.86)), (3.00, ux(3.00, 0.98))],
        # W1 / W6 : latéral
        [(3.58, uz(3.58, 1.98)), (3.52, uz(3.52, 1.42)), (2.80, uz(2.80, 1.46)), (2.84, uz(2.84, 2.28))],
        # W7 / W8 : plafond
        [(1.78, ux(1.78, 0.26)), (1.78, ux(1.78, 0.86)), (0.86, ux(0.86, 0.86)), (0.86, ux(0.86, 0.26))],
    ]
    return quads


def quad_patch(section, quad, mirror, offset=0.012, n=8):
    """Petite grille épousant le fuselage dans le quadrilatère (Y, u) donné."""
    (y0, u0), (y1, u1), (y2, u2), (y3, u3) = quad
    pts, nrm, uvs = [], [], []
    for i in range(n + 1):
        a = i / n
        for j in range(n + 1):
            b = j / n
            # bilinéaire : 0-1 bord avant, 3-2 bord arrière
            y = (1 - b) * ((1 - a) * y0 + a * y1) + b * ((1 - a) * y3 + a * y2)
            u = (1 - b) * ((1 - a) * u0 + a * u1) + b * ((1 - a) * u3 + a * u2)
            if mirror:
                u = 1 - u
            p = section.points([y], [u - 1e-3, u, u + 1e-3])[0]
            q = section.points([y - 1e-3, y + 1e-3], [u])[:, 0]
            nn = np.cross(p[2] - p[0], q[1] - q[0])
            if mirror:
                nn = -nn
            out = np.array([p[1][0], 0.0, p[1][2]])
            if np.dot(nn, out) < 0:
                nn = -nn
            nn /= np.linalg.norm(nn)
            pts.append(p[1] + nn * offset)
            nrm.append(nn)
            uvs.append((a, b))
    tris = grid_triangles(n + 1, n + 1, flip=not mirror)
    return np.array(pts), np.array(nrm), np.array(uvs), tris


# --------------------------------------------------------------------------- ailes

X_ROOT, X_TIP = 2.30, 11.90
DIHEDRAL = math.radians(3.5)


def wing_le(x):
    x = np.asarray(x, float)
    glove = 1.0 - (x - 2.69) * math.tan(math.radians(81))
    y_break = 1.0 - (4.9 - 2.69) * math.tan(math.radians(81))
    main = y_break - (x - 4.9)
    le = np.where(x < 4.9, glove, main)
    return np.where(x < 2.69, 1.0 + (2.69 - x) * 6.0, le)


def wing_te(x):
    return -24.0 + (np.asarray(x, float) - X_ROOT) * (1.7 / (X_TIP - X_ROOT))


def wing_thickness(x):
    return np.interp(x, [X_ROOT, 4.9, 8.0, X_TIP], [1.55, 1.05, 0.62, 0.22])


def wing_zmid(x):
    return -3.24 + (np.asarray(x, float) - X_ROOT) * math.tan(DIHEDRAL)


def airfoil(c, cm):
    """Épaisseur relative (0..1) le long de la corde c (0 = bord d'attaque)."""
    c = np.asarray(c, float)
    front = np.sqrt(np.clip(1 - (1 - c / cm) ** 2, 0, 1))
    back = 1 - 0.93 * np.clip((c - cm) / (1 - cm), 0, 1) ** 1.6
    return np.where(c < cm, front, back)


def wing_surface(x, c, upper):
    """Point de l'aile tribord : x (envergure), c (corde 0..1)."""
    le, te = wing_le(x), wing_te(x)
    y = le + (te - le) * c
    cm = np.interp(x, [X_ROOT, 4.9, X_TIP], [0.62, 0.32, 0.30])
    t = wing_thickness(x) * airfoil(c, cm)
    z = wing_zmid(x) + (0.86 * t if upper else -0.14 * t)
    return np.stack([x, y, z], axis=-1)


def elevon_hinge_y(x):
    return wing_te(x) + np.interp(x, [3.3, 11.6], [2.1, 1.4])


def build_wing(mesh, mat_up, mat_down, mirror):
    ns, nc = 64, 72
    xs = X_ROOT + (X_TIP - X_ROOT) * np.linspace(0, 1, ns)
    cs = 0.5 - 0.5 * np.cos(np.linspace(0, math.pi, nc))  # resserré aux bords
    X, C = np.meshgrid(xs, cs, indexing="ij")
    sign = -1.0 if mirror else 1.0
    for upper, mat in ((True, mat_up), (False, mat_down)):
        P = wing_surface(X, C, upper)
        tris = grid_triangles(ns, nc, flip=(upper != mirror))
        pos = P.reshape(-1, 3).copy()
        if mirror:
            pos[:, 0] *= -1
        nrm = smooth_normals(pos, tris)
        uv = np.stack([(X.ravel() - X_ROOT) / (X_TIP - X_ROOT), (1.0 - pos[:, 1]) / 25.0], axis=1)
        # Côté bâbord : même texture du dessous (miroir), dessus propre à chaque aile.
        mesh.add(mat, pos, nrm, uv, tris)
    # Bord de fuite (épaisseur résiduelle) et saumon.
    up = wing_surface(xs, np.ones_like(xs), True)
    lo = wing_surface(xs, np.ones_like(xs), False)
    strip(mesh, mat_down, up, lo, sign, (0, -1, 0))
    tip_up = wing_surface(np.full(nc, X_TIP), cs, True)
    tip_lo = wing_surface(np.full(nc, X_TIP), cs, False)
    strip(mesh, mat_up, tip_lo, tip_up, sign, (1, 0, 0))


def strip(mesh, mat, a, b, sign, normal):
    """Bande entre deux polylignes (même nombre de points), normale fixe."""
    a, b = np.array(a, float), np.array(b, float)
    if sign < 0:
        a[:, 0] *= -1
        b[:, 0] *= -1
    n = len(a)
    pos = np.concatenate([a, b])
    nn = np.array(normal, float)
    nn[0] *= sign
    nrm = np.tile(nn, (2 * n, 1))
    tris = []
    for i in range(n - 1):
        tris += [(i, i + 1, n + i), (i + 1, n + i + 1, n + i)]
    tris = np.array(tris)
    # Orientation : la normale géométrique doit suivre la normale voulue.
    p = pos
    f = np.cross(p[tris[0, 1]] - p[tris[0, 0]], p[tris[0, 2]] - p[tris[0, 0]])
    if np.dot(f, nn) < 0:
        tris = tris[:, ::-1]
    uv = np.zeros((2 * n, 2))
    mesh.add(mat, pos, nrm, uv + 0.999, tris)


# --------------------------------------------------------------------------- dérive

TAIL_ROOT_Z, TAIL_TIP_Z = 2.15, 10.5


def tail_le(z):
    return -19.1 - (np.asarray(z, float) - 2.5) * 1.0


def tail_te(z):
    return -25.92 - (np.asarray(z, float) - 2.5) * 0.494


def tail_surface(z, c, side):
    le, te = tail_le(z), tail_te(z)
    y = le + (te - le) * c
    t = np.interp(z, [TAIL_ROOT_Z, TAIL_TIP_Z], [0.78, 0.26]) * airfoil(c, 0.35)
    return np.stack([side * 0.5 * t, y, z], axis=-1)


def rudder_hinge_y(z):
    le, te = tail_le(z), tail_te(z)
    return le + (te - le) * 0.63


def build_tail(mesh, mat):
    nz, nc = 40, 64
    zs = np.linspace(TAIL_ROOT_Z, TAIL_TIP_Z, nz)
    cs = 0.5 - 0.5 * np.cos(np.linspace(0, math.pi, nc))
    Z, C = np.meshgrid(zs, cs, indexing="ij")
    for side in (1.0, -1.0):
        P = tail_surface(Z, C, side)
        tris = grid_triangles(nz, nc, flip=(side < 0))
        pos = P.reshape(-1, 3)
        nrm = smooth_normals(pos, tris)
        uv = np.stack([(-19.1 - pos[:, 1]) / 11.0, (TAIL_TIP_Z + 0.2 - pos[:, 2]) / 11.0], axis=1)
        mesh.add(mat, pos, nrm, uv, tris)
    top_r = tail_surface(np.full(nc, TAIL_TIP_Z), cs, 1.0)
    top_l = tail_surface(np.full(nc, TAIL_TIP_Z), cs, -1.0)
    strip(mesh, mat, top_l, top_r, 1.0, (0, 0, 1))
    te_r = tail_surface(zs, np.ones_like(zs), 1.0)
    te_l = tail_surface(zs, np.ones_like(zs), -1.0)
    strip(mesh, mat, te_r, te_l, 1.0, (0, -1, 0))


# --------------------------------------------------------------------------- nacelles OMS

POD_X, POD_Z = 2.45, 2.30
POD_FRONT, POD_BACK = -18.30, -24.35


def pod_radius(y):
    t = np.clip((POD_FRONT - np.asarray(y, float)) / 2.6, 0, 1)
    shape = np.sqrt(1 - (1 - t) ** 2)
    return 1.02 * shape, 1.18 * shape


def build_pod(mesh, mat, cap_mat, mirror):
    ys = np.concatenate([POD_FRONT - 2.6 * (1 - np.cos(np.linspace(0, math.pi / 2, 16))),
                         np.linspace(POD_FRONT - 2.7, POD_BACK, 12)])
    na = 64
    a = np.linspace(0, 2 * math.pi, na + 1)
    rx, rz = pod_radius(ys)
    rx = np.maximum(rx, 1e-3)
    P = np.zeros((len(ys), na + 1, 3))
    P[..., 0] = POD_X + rx[:, None] * np.sin(a)[None, :]
    P[..., 1] = ys[:, None]
    P[..., 2] = POD_Z + rz[:, None] * np.cos(a)[None, :]
    tris = grid_triangles(len(ys), na + 1, flip=True)
    pos = P.reshape(-1, 3).copy()
    nrm = smooth_normals(pos, tris)
    nrm, tris = outward(pos, nrm, tris, lambda q: np.stack([np.full(len(q), POD_X), q[:, 1], np.full(len(q), POD_Z)], 1))
    nrm[: na + 1] = (0, 1, 0)
    uv = np.stack([np.tile(a / (2 * math.pi), len(ys)), np.repeat((POD_FRONT + 0.1 - ys) / 6.3, na + 1)], axis=1)
    if mirror:
        pos[:, 0] *= -1
        nrm[:, 0] *= -1
        tris = tris[:, ::-1]
    mesh.add(mat, pos, nrm, uv, tris)
    # Culot arrière.
    ring = P[-1]
    center = np.array([[POD_X, POD_BACK, POD_Z]])
    cpos = np.concatenate([center, ring])
    tr = np.array([(0, i + 2, i + 1) for i in range(na)])
    if mirror:
        cpos[:, 0] *= -1
        tr = tr[:, ::-1]
    cuv = np.concatenate([[[0.5, 0.5]], 0.5 + 0.5 * np.stack([np.sin(a), np.cos(a)], 1)])
    mesh.add(cap_mat, cpos, np.tile([0, -1, 0], (len(cpos), 1)), cuv, tr)


# --------------------------------------------------------------------------- volet de corps

def build_body_flap(mesh, mat):
    ys = np.linspace(-24.25, -26.55, 10)
    w = 3.05
    # Section : rectangle aux coins arrondis, s'affinant vers l'arrière.
    na = 48
    t = np.linspace(0, 2 * math.pi, na + 1)
    P = np.zeros((len(ys), na + 1, 3))
    for i, y in enumerate(ys):
        f = (ys[0] - y) / (ys[0] - ys[-1])
        h = 0.26 * (1 - 0.55 * f)
        zc = -3.08 - 0.1 * f
        c, s = np.cos(t), np.sin(t)
        P[i, :, 0] = w * np.sign(c) * np.abs(c) ** 0.2
        P[i, :, 1] = y
        P[i, :, 2] = zc + h * np.sign(s) * np.abs(s) ** 0.2
    tris = grid_triangles(len(ys), na + 1, flip=False)
    pos = P.reshape(-1, 3)
    nrm = smooth_normals(pos, tris)
    nrm, tris = outward(pos, nrm, tris, lambda q: np.stack([np.zeros(len(q)), q[:, 1], np.full(len(q), -3.12)], 1))
    uv = np.stack([pos[:, 0] / 4.0, pos[:, 1] / 4.0 + pos[:, 2] / 4.0], axis=1)
    mesh.add(mat, pos, nrm, uv, tris)
    # Bout arrière.
    ring = P[-1]
    center = ring.mean(axis=0, keepdims=True)
    cpos = np.concatenate([center, ring])
    tr = np.array([(0, i + 1, i + 2) for i in range(na)])
    mesh.add(mat, cpos, np.tile([0, -1, 0], (len(cpos), 1)), cpos[:, [0, 2]] / 4.0, tr)


# --------------------------------------------------------------------------- textures

def paint_forward(quads):
    P, N, S, px_a, px_b, L = texel_grid(FWD_S, Y_NOSE, Y_STEP)
    x, y, z = P[..., 0], P[..., 1], P[..., 2]
    a, b = S, y
    px = np.maximum(px_a, px_b)
    black = tx.hrsi(a, b, px)
    white = tx.lrsi(a, b, px)
    quilt = tx.afrsi(a, b, px)
    # Limite basse du blanc : remonte vers le nez.
    zline = np.interp(y, [-0.5, 1.0, 3.0, 5.0, 7.0, 8.2], [-2.70, -2.62, -2.30, -1.60, -0.70, -0.30])
    belly = tx.smoothstep(0.03, -0.03, z - zline)
    col = tx.blend(white, black, belly)
    # Dessus du poste (derrière les vitres) : couvertures.
    roof = tx.smoothstep(1.9, 2.2, z) * tx.smoothstep(2.75, 2.5, y)
    col = tx.blend(col, quilt, roof)
    # Masque noir des vitres : pare-brise entier et bandeau latéral.
    mask = (tx.smoothstep(4.55, 4.4, y) * tx.smoothstep(2.35, 2.55, y) * tx.smoothstep(1.2, 1.4, z)
            * tx.smoothstep(2.45, 2.30, np.abs(x)))
    col = tx.blend(col, black, mask)
    # Nez en carbone-carbone.
    nose = tx.smoothstep(7.48, 7.55, y)
    col = tx.blend(col, tx.rcc(a, b, px), nose)
    # Vitres : cadre sombre.
    u = (np.arange(TEX) + 0.5) / TEX
    for quad in quads:
        for mirror in (False, True):
            frame = quad_mask(quad, mirror, y, u, L, 0.07)
            col = tx.blend(col, black * 0.6, frame)
            pane = quad_mask(quad, mirror, y, u, L, 0.0)
            col = tx.blend(col, np.array([0.02, 0.025, 0.03]), pane)
    # Trappe d'équipage (bâbord) : cercle et charnières.
    hatch = np.hypot((y - 1.55) / 0.52, (z + 0.15) / 0.52)
    side_port = N[..., 0] < -0.5
    ring = (np.abs(hatch - 1.0) < 0.03 / 0.52) & side_port
    col[ring] *= 0.45
    # Propulseurs RCS avant : trous sombres sur les côtés et le dessus.
    for (ry, rz, side) in [(7.05, -0.25, 1), (6.80, -0.25, 1), (6.55, -0.25, 1),
                           (7.05, -0.25, -1), (6.80, -0.25, -1), (6.55, -0.25, -1)]:
        d = np.hypot(y - ry, z - rz)
        hole = (d < 0.085) & (np.sign(x) == side) & (np.abs(N[..., 0]) > 0.4)
        col[hole] = (0.015, 0.015, 0.015)
    for (ry, rx) in [(6.95, 0.33), (6.68, 0.33), (6.95, -0.33), (6.68, -0.33)]:
        d = np.hypot(y - ry, x - rx)
        hole = (d < 0.08) & (N[..., 2] > 0.5)
        col[hole] = (0.015, 0.015, 0.015)
    # Portes du train avant (ventre).
    door = ((np.abs(np.abs(x) - 0.55) < 0.012) & (y < 5.7) & (y > 3.5)) | \
           ((np.abs(y - 5.7) < 0.012) & (np.abs(x) < 0.55)) | ((np.abs(y - 3.5) < 0.012) & (np.abs(x) < 0.55))
    col[door & (N[..., 2] < -0.6)] = tx.HRSI_GAP
    # Logo NASA sous le pare-brise latéral, les deux côtés.
    meat = tx.meatball_image(512)
    for side in (1, -1):
        m = (np.sign(N[..., 0]) == side) & (np.abs(N[..., 0]) > 0.5)
        col = tx.apply_decal(col, side * y, z, m, meat, (side * 1.8, 0.75), (0.95, 0.95))
    return tx.to_image(col)


def quad_mask(quad, mirror, y, u, L, grow):
    """Couverture du quadrilatère (Y, u) agrandi de grow mètres (approximation)."""
    ys = np.array([q[0] for q in quad])
    us = np.array([q[1] for q in quad])
    if mirror:
        us = 1 - us
    # Repère local en mètres autour du centre.
    yc, uc = ys.mean(), us.mean()
    Lc = float(np.interp(yc, [Y_STEP, Y_NOSE], [L[-1], L[0]]))
    qa = (us - uc) * Lc
    qb = ys - yc
    A = (u[None, :] - uc) * Lc
    B = (y - yc)
    inside = np.ones(y.shape, bool)
    cx, cy = qa.mean(), qb.mean()
    for k in range(4):
        x0, y0 = qa[k], qb[k]
        x1, y1 = qa[(k + 1) % 4], qb[(k + 1) % 4]
        ex, ey = x1 - x0, y1 - y0
        nx, ny = ey, -ex
        ln = math.hypot(nx, ny)
        nx, ny = nx / ln, ny / ln
        if (cx - x0) * nx + (cy - y0) * ny > 0:
            nx, ny = -nx, -ny
        d = (A - x0) * nx + (B - y0) * ny
        inside &= d < grow
    return inside.astype(float)


def paint_mid():
    P, N, S, px_a, px_b, L = texel_grid(MID_S, Y_STEP, Y_BAY_AFT)
    x, y, z = P[..., 0], P[..., 1], P[..., 2]
    px = np.maximum(px_a, px_b)
    a, b = S, y
    black = tx.hrsi(a, b, px, seed=21)
    white = tx.lrsi(a, b, px, seed=22)
    quilt = tx.afrsi(a, b, px, seed=23)
    doors = z > 0.30
    col = np.where(doors[..., None], quilt, white)
    belly = tx.smoothstep(0.03, -0.03, z + 2.75)
    col = tx.blend(col, black, belly)
    # Ligne de charnière des portes, axe central, joints entre les 5 panneaux.
    hinge = (np.abs(z - 0.30) < 0.02) & (np.abs(x) > 2.0)
    col[hinge] *= 0.35
    center = np.abs(x) < 0.015
    col[center & doors] *= 0.4
    for k in range(1, 5):
        yk = Y_STEP + (Y_BAY_AFT - Y_STEP) * k / 5
        seam = (np.abs(y - yk) < 0.02) & doors
        col[seam] *= 0.45
    # Drapeau et « United States » (les deux flancs, lisibles de chaque côté).
    flag = tx.flag_image()
    words = tx.text_image("United States", 260)
    aspect = words.width / words.height
    for side in (1, -1):
        m = (np.sign(N[..., 0]) == side) & (np.abs(N[..., 0]) > 0.6)
        col = tx.apply_decal(col, side * y, z, m, flag, (side * -1.95, -0.85), (1.9, 1.0))
        col = tx.apply_decal(col, side * y, z, m, words, (side * -6.2, -0.85), (0.8 * aspect, 0.8))
    return tx.to_image(col)


def paint_aft():
    P, N, S, px_a, px_b, L = texel_grid(AFT_S, Y_BAY_AFT, Y_BASE)
    x, y, z = P[..., 0], P[..., 1], P[..., 2]
    px = np.maximum(px_a, px_b)
    a, b = S, y
    black = tx.hrsi(a, b, px, seed=31)
    white = tx.lrsi(a, b, px, seed=32)
    col = white
    belly = tx.smoothstep(0.03, -0.03, z + 2.70)
    col = tx.blend(col, black, belly)
    # Portes des liaisons ombilicales du réservoir externe (ventre arrière).
    for side in (1, -1):
        door = (np.abs(x - side * 1.55) < 0.62) & (y < -19.7) & (y > -21.6) & (N[..., 2] < -0.7)
        edge = door & ((np.abs(np.abs(x - side * 1.55) - 0.62) < 0.03) | (np.abs(y + 19.7) < 0.03) | (np.abs(y + 21.6) < 0.03))
        col[door] = col[door] * 1.25
        col[edge] = tx.HRSI_GAP * 0.8
    return tx.to_image(col)


def wing_texel_grid():
    u = (np.arange(TEX) + 0.5) / TEX
    v = (np.arange(TEX) + 0.5) / TEX
    X = X_ROOT + (X_TIP - X_ROOT) * u[None, :] * np.ones((TEX, 1))
    Y = 1.0 - 25.0 * v[:, None] * np.ones((1, TEX))
    return X, Y, (X_TIP - X_ROOT) / TEX, 25.0 / TEX


def paint_wing(upper, decal):
    X, Y, pxa, pxb = wing_texel_grid()
    px = max(pxa, pxb)
    le, te = wing_le(X), wing_te(X)
    chord_from_le = le - Y
    if upper:
        col = tx.afrsi(X, Y, px, seed=41)
        tiles = tx.lrsi(X, Y, px, seed=42)
        # Volets (élevons) en tuiles blanches, liseré sombre de la charnière.
        hinge = elevon_hinge_y(X)
        flap = (Y < hinge) & (X > 3.3)
        col = np.where(flap[..., None], tiles, col)
        line = (np.abs(Y - hinge) < 0.03) & (X > 3.3)
        split = (np.abs(X - 7.4) < 0.025) & flap
        col[line | split] = (0.18, 0.18, 0.18)
        # Bande noire derrière le bord d'attaque.
        band = tx.smoothstep(0.55, 0.62, chord_from_le) * tx.smoothstep(1.05, 0.95, chord_from_le)
        col = tx.blend(col, tx.hrsi(X, Y, px, seed=43), band)
        if decal == "flag":
            col = tx.apply_decal(col, X, Y, np.ones_like(X, bool), tx.flag_image(), (7.6, -17.7), (2.2, 1.16))
            usa = tx.text_image("USA", 400)
            col = tx.apply_decal(col, X, Y, np.ones_like(X, bool), usa, (7.6, -19.4), (2.0, 2.0 * usa.height / usa.width))
        elif decal == "nasa":
            # Côté bâbord : l'image est vue en miroir (u = |x|), on la retourne.
            col = tx.apply_decal(col, X, Y, np.ones_like(X, bool), tx.meatball_image(), (7.6, -18.3), (2.4, 2.4), flip_a=True)
    else:
        col = tx.hrsi(X, Y, px, seed=44)
        # Portes du train principal.
        door = (X > 3.35) & (X < 4.65) & (Y < -16.3) & (Y > -20.6)
        edge = door & ((np.abs(X - 3.35) < 0.025) | (np.abs(X - 4.65) < 0.025) | (np.abs(Y + 16.3) < 0.025) | (np.abs(Y + 20.6) < 0.025))
        col[edge] = tx.HRSI_GAP
        hinge = elevon_hinge_y(X)
        line = (np.abs(Y - hinge) < 0.03) & (X > 3.3)
        col[line] = (0.2, 0.2, 0.2)
    # Bord d'attaque en carbone-carbone.
    rccband = tx.smoothstep(0.62, 0.55, chord_from_le)
    col = tx.blend(col, tx.rcc(X, Y, px), rccband)
    return tx.to_image(col)


def paint_tail():
    u = (np.arange(TEX) + 0.5) / TEX
    v = (np.arange(TEX) + 0.5) / TEX
    Y = -19.1 - 11.0 * u[None, :] * np.ones((TEX, 1))
    Z = TAIL_TIP_Z + 0.2 - 11.0 * v[:, None] * np.ones((1, TEX))
    px = 11.0 / TEX
    col = tx.afrsi(Y, Z, px, seed=51)
    le = tail_le(Z)
    from_le = le - Y
    band = tx.smoothstep(0.45, 0.4, from_le)
    col = tx.blend(col, tx.hrsi(Y, Z, px, seed=52), band)
    hinge = rudder_hinge_y(Z)
    line = np.abs(Y - hinge) < 0.03
    col[line] = (0.25, 0.25, 0.25)
    rudder = Y < hinge
    col[rudder] = col[rudder] * 0.96
    # Joint des deux moitiés de la gouverne / aérofrein (3 segments).
    for zk in (4.8, 7.4):
        seg = (np.abs(Z - zk) < 0.025) & rudder
        col[seg] *= 0.5
    return tx.to_image(col)


def paint_pod():
    u = (np.arange(TEX) + 0.5) / TEX
    v = (np.arange(TEX) + 0.5) / TEX
    ang = 2 * math.pi * u[None, :] * np.ones((TEX, 1))
    Y = POD_FRONT + 0.1 - 6.3 * v[:, None] * np.ones((1, TEX))
    rx, rz = pod_radius(Y)
    A = ang * (rx + rz) / 2
    px = max(2 * math.pi * 1.1 / TEX, 6.3 / TEX)
    col = tx.lrsi(A, Y, px, seed=61)
    # Avant des nacelles en tuiles noires, dessous aussi.
    front = tx.smoothstep(POD_FRONT - 1.0, POD_FRONT - 0.85, Y)
    col = tx.blend(col, tx.hrsi(A, Y, px, seed=62), front)
    down = np.cos(ang) < -0.55
    col[down] = tx.hrsi(A, Y, px, seed=63)[down]
    # Propulseurs RCS arrière (côté extérieur, trous) et trappe OMS.
    for yk in (-23.55, -23.85):
        for ak in (1.35, 1.75):
            d = np.hypot((ang - ak) * 1.05, Y - yk)
            col[d < 0.09] = (0.015, 0.015, 0.015)
    return tx.to_image(col)


def generic_tiles(kind):
    u = (np.arange(TEX) + 0.5) / TEX * 4.0
    A, B = np.meshgrid(u, u)
    if kind == "hrsi":
        return tx.to_image(tx.hrsi(A, B, 4.0 / TEX, seed=71))
    return tx.to_image(tx.afrsi(A, B, 4.0 / TEX, seed=72))


# --------------------------------------------------------------------------- moteurs

def bell(n_along, r_throat, r_exit, y_throat, y_exit, power=2.2):
    t = np.linspace(0, 1, n_along)
    r = r_throat + (r_exit - r_throat) * (1 - (1 - t) ** power)
    y = y_throat + (y_exit - y_throat) * t
    return y, r


def revolve(mesh, mat, ys, rs, na=72, inside=False, v_range=None, center=(0.0, 0.0)):
    a = np.linspace(0, 2 * math.pi, na + 1)
    P = np.zeros((len(ys), na + 1, 3))
    P[..., 0] = center[0] + rs[:, None] * np.cos(a)[None, :]
    P[..., 1] = np.asarray(ys)[:, None]
    P[..., 2] = center[1] + rs[:, None] * np.sin(a)[None, :]
    tris = grid_triangles(len(ys), na + 1, flip=not inside)
    pos = P.reshape(-1, 3)
    nrm = smooth_normals(pos, tris)
    # Le sens des triangles dépend de la pente du profil : on aligne les normales sur
    # la direction radiale (dehors, ou dedans pour une paroi intérieure).
    radial = np.stack([pos[:, 0] - center[0], np.zeros(len(pos)), pos[:, 2] - center[1]], 1)
    want = -1 if inside else 1
    if (np.sum(nrm * radial, axis=1) * want).mean() < 0:
        tris = tris[:, ::-1]
        nrm = -nrm
    v0, v1 = v_range or (0.0, 1.0)
    vv = np.linspace(v0, v1, len(ys))
    uv = np.stack([np.tile(a / (2 * math.pi), len(ys)), np.repeat(vv, na + 1)], 1)
    mesh.add(mat, pos, nrm, uv, tris)


def tube(mesh, mat, path, radius, n=16):
    """Tuyau de section circulaire le long d'une polyligne."""
    path = np.asarray(path, float)
    rings = []
    for k in range(len(path)):
        t = path[min(k + 1, len(path) - 1)] - path[max(k - 1, 0)]
        t /= np.linalg.norm(t)
        ref = np.array([0.0, 0.0, 1.0]) if abs(t[2]) < 0.9 else np.array([1.0, 0.0, 0.0])
        a = np.cross(t, ref)
        a /= np.linalg.norm(a)
        b = np.cross(t, a)
        ang = np.linspace(0, 2 * math.pi, n + 1)
        rings.append(path[k] + radius * (np.cos(ang)[:, None] * a + np.sin(ang)[:, None] * b))
    P = np.array(rings)
    tris = grid_triangles(len(path), n + 1)
    pos = P.reshape(-1, 3)
    nrm = smooth_normals(pos, tris)
    center = np.repeat(path, n + 1, axis=0)
    if (np.sum(nrm * (pos - center), axis=1)).mean() < 0:
        tris = tris[:, ::-1]
        nrm = -nrm
    mesh.add(mat, pos, nrm, np.zeros((len(pos), 2)), tris)


def paint_nozzle(outside):
    u = (np.arange(TEX) + 0.5) / TEX
    v = (np.arange(TEX) + 0.5) / TEX
    U, V = np.meshgrid(u, v)
    tubes = 0.5 + 0.5 * np.cos(U * 2 * math.pi * 270)
    if outside:
        base = np.array([0.66, 0.66, 0.64])
        col = base[None, None, :] * (0.88 + 0.12 * tubes[..., None])
        col *= (0.9 + 0.15 * tx.fbm(U * 12, V * 4, 0.7, 4, 81))[..., None]
        for vk, w in ((0.18, 0.010), (0.42, 0.012), (0.68, 0.012), (0.985, 0.015)):
            band = np.abs(V - vk) < w
            col[band] = np.array([0.38, 0.33, 0.28]) * (0.9 + 0.1 * tubes[band][:, None])
        # Coulures de chaleur près de la sortie.
        heat = tx.smoothstep(0.75, 1.0, V)[..., None]
        col = col * (1 - 0.25 * heat) + np.array([0.45, 0.32, 0.22]) * 0.25 * heat
    else:
        base = np.array([0.20, 0.14, 0.10])
        col = base[None, None, :] * (0.8 + 0.3 * tubes[..., None])
        col *= (0.85 + 0.3 * tx.fbm(U * 8, V * 3, 0.5, 4, 82))[..., None]
        throat = tx.smoothstep(0.25, 0.0, V)[..., None]
        col = col * (1 - throat) + np.array([0.36, 0.30, 0.25]) * throat
    return tx.to_image(col)


def build_ssme(out_dir, metal_out, metal_in):
    mesh = Mesh()
    outer = Material("ssme_tuyere", image=metal_out, metallic=1.0, roughness=0.35)
    inner = Material("ssme_interieur", image=metal_in, roughness=0.8)
    grey = Material("ssme_tete", color=(0.55, 0.55, 0.56), metallic=1.0, roughness=0.4)
    dark = Material("ssme_tubes", color=(0.30, 0.30, 0.31), metallic=1.0, roughness=0.5)
    boot = Material("ssme_bouclier", image=generic_tiles("afrsi"), roughness=0.9)
    # Tuyère : de la gorge (Y 0,72) à la sortie (Y −2,15), paroi de 3 cm, lèvre.
    ys, rs = bell(48, 0.135, 1.15, 0.72, -2.15)
    revolve(mesh, outer, ys, rs + 0.03, v_range=(0.0, 1.0))
    revolve(mesh, inner, ys, rs, inside=True, v_range=(0.0, 1.0))
    lip_y = np.array([-2.15, -2.15])
    revolve(mesh, dark, lip_y, np.array([1.15, 1.205]))
    revolve(mesh, dark, np.array([-2.10, -2.18, -2.18, -2.10]), np.array([1.19, 1.19, 1.24, 1.24]))
    # Chambre de combustion et tête (injecteur, collecteur des gaz chauds).
    revolve(mesh, grey, np.array([0.72, 0.95, 1.30, 1.35]), np.array([0.165, 0.25, 0.25, 0.20]))
    revolve(mesh, grey, np.array([1.30, 1.40, 1.85, 2.0, 2.15]), np.array([0.20, 0.46, 0.46, 0.30, 0.18]))
    # Turbopompes haute pression (combustible / oxydant) et conduits.
    for side in (1, -1):
        cx = side * 0.52
        revolve(mesh, grey, np.array([0.95, 1.05, 1.75, 1.85]), np.array([0.12, 0.21, 0.21, 0.14]), na=32, center=(cx, -0.05))
        revolve(mesh, dark, np.array([1.20, 1.60]), np.array([0.235, 0.235]), na=32, center=(cx, -0.05))
    revolve(mesh, dark, np.array([1.55, 1.95]), np.array([0.10, 0.10]), na=24, center=(0.0, 0.42))
    # Conduit d'hydrogène (« corne ») de la tête vers le collecteur de la tuyère, et
    # trois retours de refroidissement.
    def nozzle_r(y):
        return float(np.interp(y, ys[::-1], rs[::-1])) + 0.03

    horn = [(0.50, 1.55, 0.20), (0.62, 1.20, 0.30), (0.66, 0.70, 0.36)]
    for y in np.linspace(0.40, -0.35, 6):
        r = nozzle_r(y) + 0.09
        horn.append((r * 0.85, y, r * 0.53))
    tube(mesh, dark, horn, 0.075)
    for ang in (2.2, 3.4, 4.6):
        line = [(0.28 * math.cos(ang), 1.30, 0.28 * math.sin(ang))]
        for y in np.linspace(0.85, -0.55, 6):
            r = nozzle_r(y) + 0.04
            line.append((r * math.cos(ang), y, r * math.sin(ang)))
        tube(mesh, dark, line, 0.03, n=10)
    # Bouclier thermique souple autour de la tête (contre le culot).
    revolve(mesh, boot, np.array([1.55, 1.85, 2.15]), np.array([0.55, 0.66, 0.78]), v_range=(0.0, 0.25))
    mesh.write(os.path.join(out_dir, "ssme.glb"), "ssme")


def build_oms(out_dir, metal_out, metal_in):
    mesh = Mesh()
    outer = Material("oms_tuyere", color=(0.42, 0.40, 0.42), image=metal_out, metallic=1.0, roughness=0.5)
    inner = Material("oms_interieur", image=metal_in, roughness=0.8)
    grey = Material("oms_tete", color=(0.5, 0.5, 0.52), metallic=1.0, roughness=0.45)
    ys, rs = bell(32, 0.10, 0.50, 0.40, -0.75, power=2.0)
    revolve(mesh, outer, ys, rs + 0.015)
    revolve(mesh, inner, ys, rs, inside=True)
    revolve(mesh, grey, np.array([0.40, 0.55, 0.75]), np.array([0.11, 0.16, 0.16]), na=32)
    mesh.write(os.path.join(out_dir, "oms.glb"), "oms")


# --------------------------------------------------------------------------- assemblage

def main():
    root = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
    out_dir = sys.argv[1] if len(sys.argv) > 1 else os.path.join(root, "data", "models", "navette")
    os.makedirs(out_dir, exist_ok=True)
    quads = window_quads()

    print("[navette] textures du fuselage…")
    m_fwd = Material("fuselage_avant", image=paint_forward(quads), roughness=0.8)
    m_mid = Material("fuselage_soute", image=paint_mid(), roughness=0.8)
    m_aft = Material("fuselage_arriere", image=paint_aft(), roughness=0.8)
    print("[navette] textures des ailes, de la dérive, des nacelles…")
    m_wing_r = Material("aile_dessus_tribord", image=paint_wing(True, "flag"), roughness=0.8)
    m_wing_l = Material("aile_dessus_babord", image=paint_wing(True, "nasa"), roughness=0.8)
    m_wing_d = Material("aile_dessous", image=paint_wing(False, None), roughness=0.85)
    m_tail = Material("derive", image=paint_tail(), roughness=0.8)
    m_pod = Material("nacelle_oms", image=paint_pod(), roughness=0.8)
    m_hrsi = Material("tuiles_noires", image=generic_tiles("hrsi"), roughness=0.85)
    m_quilt = Material("couverture", image=generic_tiles("afrsi"), roughness=0.9)
    m_glass = Material("verre_hublots", color=(0.03, 0.04, 0.05), roughness=0.05)
    m_base = Material("culot", color=(0.55, 0.55, 0.55), image=generic_tiles("afrsi"), roughness=0.9)

    mesh = Mesh()
    print("[navette] géométrie…")
    # Fuselage avant (pointe resserrée), soute, arrière.
    ys_f = np.concatenate([Y_NOSE - np.array([0, 0.005, 0.02, 0.045, 0.08, 0.13, 0.19, 0.27, 0.37, 0.5, 0.65]),
                           np.linspace(7.4, Y_STEP, 58)])
    for section, ys, y0, y1, mat in ((FWD_S, ys_f, Y_NOSE, Y_STEP, m_fwd),
                                     (MID_S, np.linspace(Y_STEP, Y_BAY_AFT, 26), Y_STEP, Y_BAY_AFT, m_mid),
                                     (AFT_S, np.linspace(Y_BAY_AFT, Y_BASE, 22), Y_BAY_AFT, Y_BASE, m_aft)):
        P, nrm, u, tris = loft(section, ys)
        mesh.add(mat, P.reshape(-1, 3), nrm, fuselage_uv(ys, u, y0, y1), tris)
    # Marche entre le toit du poste et les portes de soute (vitres arrière).
    u = np.linspace(0, 1, 161)
    hi = FWD_S.points([Y_STEP], u)[0]
    lo = MID_S.points([Y_STEP], u)[0]
    keep = hi[:, 2] > 0.6
    hi, lo = hi[keep], lo[keep]
    strip(mesh, m_quilt, hi, lo, 1.0, (0, -1, 0))
    # Culot arrière.
    ring = AFT_S.points([Y_BASE], np.linspace(0, 1, 161))[0]
    center = np.array([[0.0, Y_BASE, -0.5]])
    cpos = np.concatenate([center, ring])
    tr = np.array([(0, i + 1, i + 2) for i in range(160)])
    mesh.add(m_base, cpos, np.tile([0, -1, 0], (len(cpos), 1)), cpos[:, [0, 2]] / 4.0, tr)
    # Vitres.
    for quad in quads:
        for mirror in (False, True):
            p, n, t, tri = quad_patch(FWD_S, quad, mirror)
            mesh.add(m_glass, p, n, t, tri)
    for side in (1, -1):
        # Vitres arrière du poste (sur la marche, vers la soute).
        x0, x1 = sorted((side * 0.22, side * 0.74))
        quad = np.array([(x0, Y_STEP - 0.006, 2.62), (x1, Y_STEP - 0.006, 2.62),
                         (x1, Y_STEP - 0.006, 2.86), (x0, Y_STEP - 0.006, 2.86)])
        mesh.add(m_glass, quad, np.tile([0, -1, 0], (4, 1)), np.zeros((4, 2)), np.array([(0, 2, 1), (0, 3, 2)]))
    # Ailes, dérive, nacelles, volet.
    build_wing(mesh, m_wing_r, m_wing_d, mirror=False)
    build_wing(mesh, m_wing_l, m_wing_d, mirror=True)
    build_tail(mesh, m_tail)
    build_pod(mesh, m_pod, m_base, mirror=False)
    build_pod(mesh, m_pod, m_base, mirror=True)
    build_body_flap(mesh, m_hrsi)
    path = os.path.join(out_dir, "orbiteur.glb")
    mesh.write(path, "orbiteur")
    print(f"[navette] {path}")

    print("[navette] moteurs…")
    nozzle_out, nozzle_in = paint_nozzle(True), paint_nozzle(False)
    build_ssme(out_dir, nozzle_out, nozzle_in)
    build_oms(out_dir, nozzle_out, nozzle_in)

    # Gouvernes : boîtes et charnières dans le repère des pièces (plan « navette »).
    elevon_pos = np.array([6.1, -28.55, -2.4])
    h0 = np.array([3.3, float(elevon_hinge_y(3.3)), float(wing_zmid(3.3)) + 0.12])
    h1 = np.array([11.75, float(elevon_hinge_y(11.75)), float(wing_zmid(11.75)) + 0.05])
    box0 = np.array([3.3, -24.4, -3.8]) - elevon_pos
    box1 = np.array([12.3, -20.3, -1.4]) - elevon_pos
    r = lambda v: [round(float(c), 3) for c in v]  # noqa: E731
    print('navette_elevon "box":', r(box0) + r(box1), '"hinge":', r(h0 - elevon_pos) + r(h1 - elevon_pos))
    tail_pos = np.array([0.0, -24.5, 6.6])

    def tail_local(p):  # (X, Y, Z) plan → repère de la dérive (tournée de −90° autour de Y)
        return np.array([p[2] - tail_pos[2], p[1] - tail_pos[1], -(p[0] - tail_pos[0])])

    t0 = np.array([0.0, float(rudder_hinge_y(2.7)), 2.7])
    t1 = np.array([0.0, float(rudder_hinge_y(10.45)), 10.45])
    b0 = tail_local(np.array([0.6, -31.0, 2.62]))
    b1 = tail_local(np.array([-0.6, -21.0, 10.7]))
    lo_, hi_ = np.minimum(b0, b1), np.maximum(b0, b1)
    print('navette_derive "box":', r(lo_) + r(hi_), '"hinge":', r(tail_local(t0)) + r(tail_local(t1)))


if __name__ == "__main__":
    main()

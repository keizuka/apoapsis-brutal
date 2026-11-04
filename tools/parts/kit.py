"""Kit de géométrie pour les modèles procéduraux des pièces d'Apoapsis.

Repère du jeu : mètres, +Y = nez, +Z = dessus, origine au centre de la pièce.
Les volumes sont construits en Python (pas de Blender), écrits en glTF 2.0 binaire
par tools/navette/glb.py. Tout est produit par le projet : aucune ressource
externe, donc compatible GPL v3.
"""
import math
import sys
from pathlib import Path

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "navette"))
from glb import Material  # noqa: E402

TAU = 2.0 * math.pi


# --------------------------------------------------------------------------- matières
def _name(kind, rgb):
    """Nom unique par couleur : le maillage regroupe ses triangles par nom de matière."""
    return f"{kind}-{int(round(rgb[0] * 255)):02x}{int(round(rgb[1] * 255)):02x}{int(round(rgb[2] * 255)):02x}"


def paint(rgb):
    return Material(_name("peinture", rgb), tuple(rgb), metallic=0.0, roughness=0.55, finish="paint")


def metal(rgb, roughness=0.35):
    return Material(_name("metal", rgb), tuple(rgb), metallic=0.9, roughness=roughness, finish="metal")


def matte(rgb):
    return Material(_name("mat", rgb), tuple(rgb), metallic=0.0, roughness=0.85, finish="matte")


def glass(rgb=(0.10, 0.16, 0.22)):
    return Material(_name("verre", rgb), tuple(rgb), metallic=0.0, roughness=0.08, finish="glass")


def emissive(rgb):
    return Material(_name("feu", rgb), tuple(rgb), metallic=0.0, roughness=0.5, finish="emissive")


# Palette commune (les familles surchargent la teinte du corps).
WHITE = paint((0.90, 0.90, 0.87))
BLACK = matte((0.07, 0.07, 0.08))
DARK = matte((0.16, 0.16, 0.18))
GREY = paint((0.62, 0.63, 0.65))
SILVER = metal((0.74, 0.75, 0.77))
STEEL = metal((0.50, 0.51, 0.54))
TITANE = metal((0.58, 0.60, 0.64), roughness=0.45)
NOZZLE = metal((0.30, 0.29, 0.28), roughness=0.42)
COPPER = metal((0.62, 0.38, 0.22), roughness=0.40)
GOLD = metal((0.78, 0.60, 0.28), roughness=0.34)
MLI = metal((0.86, 0.68, 0.32), roughness=0.50)
RED = matte((0.62, 0.10, 0.10))
ORANGE = paint((0.85, 0.46, 0.12))
BLUE = matte((0.10, 0.18, 0.42))
ABLATOR = matte((0.24, 0.21, 0.19))
BEIGE = matte((0.72, 0.68, 0.58))


class Kit:
    """Accumule des triangles par matière puis écrit un GLB."""

    def __init__(self):
        self.batches = {}

    # ------------------------------------------------------------------ bas niveau
    def _add(self, mat, positions, normals, triangles):
        entry = self.batches.setdefault(mat.name, [mat, [], [], [], []])
        base = len(entry[1])
        entry[1].extend(positions)
        entry[2].extend(normals)
        # Dépliage cylindrique (u = azimut, v = hauteur brute, normalisée à l'écriture) :
        # une peau de coque se peint ainsi comme une planche à plat.
        entry[3].extend((0.5 - math.atan2(q[2], q[0]) / TAU, q[1]) for q in positions)
        entry[4].extend((base + a, base + b, base + c) for a, b, c in triangles)

    def tri(self, mat, a, b, c, na, nb, nc):
        self._add(mat, [a, b, c], [na, nb, nc], [(0, 1, 2)])

    def quad(self, mat, a, b, c, d, na, nb, nc, nd):
        self._add(mat, [a, b, c, d], [na, nb, nc, nd], [(0, 1, 2), (0, 2, 3)])

    # ------------------------------------------------------------------ révolution
    def lathe(self, profile, mat, segs=48, cap_bottom=True, cap_top=True, smooth=True,
              phase=0.0, arc=None, center=(0.0, 0.0, 0.0)):
        """Solide de révolution autour de Y. profile = [(rayon, y), ...] du bas vers le haut."""
        pts = [(float(r), float(y)) for r, y in profile if r >= 0.0]
        if len(pts) < 2:
            return
        a0, a1 = arc if arc else (0.0, TAU)
        closed = arc is None
        count = segs if closed else segs + 1
        angles = [phase + a0 + (a1 - a0) * k / segs for k in range(count)]

        # Normales du profil (normale extérieure dans le plan (r, y)).
        nrm = []
        for i in range(len(pts)):
            if i == 0:
                dr, dy = pts[1][0] - pts[0][0], pts[1][1] - pts[0][1]
            elif i == len(pts) - 1:
                dr, dy = pts[-1][0] - pts[-2][0], pts[-1][1] - pts[-2][1]
            else:
                dr = pts[i + 1][0] - pts[i - 1][0]
                dy = pts[i + 1][1] - pts[i - 1][1]
            ln = math.hypot(dr, dy) or 1.0
            nrm.append((dy / ln, -dr / ln))

        def pos(k, i):
            r, y = pts[i]
            return (center[0] + r * math.cos(angles[k]), center[1] + y,
                    center[2] + r * math.sin(angles[k]))

        def nor(k, i):
            nr, ny = nrm[i]
            return (nr * math.cos(angles[k]), ny, nr * math.sin(angles[k]))

        for i in range(len(pts) - 1):
            for k in range(segs):
                k2 = (k + 1) % count if closed else k + 1
                if not closed and k2 >= count:
                    continue
                A, B = pos(k, i), pos(k2, i)
                C, D = pos(k2, i + 1), pos(k, i + 1)
                nA, nB, nC, nD = nor(k, i), nor(k2, i), nor(k2, i + 1), nor(k, i + 1)
                if not smooth:
                    n = _face_normal(A, B, C)
                    nA = nB = nC = nD = n
                r0, r1 = pts[i][0], pts[i + 1][0]
                if r0 <= 1e-9 and r1 <= 1e-9:
                    continue
                if r0 <= 1e-9:
                    self.tri(mat, A, D, C, nA, nD, nC)
                elif r1 <= 1e-9:
                    self.tri(mat, A, D, B, nA, nD, nB)
                else:
                    self.quad(mat, A, D, C, B, nA, nD, nC, nB)

        if cap_bottom and pts[0][0] > 1e-9:
            self._cap(pts[0], angles, closed, mat, -1.0, center)
        if cap_top and pts[-1][0] > 1e-9:
            self._cap(pts[-1], angles, closed, mat, 1.0, center)

    def _cap(self, pr, angles, closed, mat, sign, center):
        r, y = pr
        c = (center[0], center[1] + y, center[2])
        n = (0.0, sign, 0.0)
        ring = [(center[0] + r * math.cos(a), center[1] + y, center[2] + r * math.sin(a)) for a in angles]
        last = len(ring) if closed else len(ring) - 1
        for k in range(last):
            a, b = ring[k], ring[(k + 1) % len(ring)]
            if sign < 0:
                self.tri(mat, c, a, b, n, n, n)
            else:
                self.tri(mat, c, b, a, n, n, n)

    def cylinder(self, r, y0, y1, mat, segs=32, caps=True):
        self.lathe([(r, y0), (r, y1)], mat, segs=segs, cap_bottom=caps, cap_top=caps)

    def cone(self, r0, r1, y0, y1, mat, segs=32, caps=True):
        self.lathe([(r0, y0), (r1, y1)], mat, segs=segs, cap_bottom=caps, cap_top=caps)

    def band(self, r, y, h, mat, segs=48, grow=0.006):
        """Cerclage : anneau légèrement saillant."""
        rr = r + grow
        self.lathe([(rr, y - h / 2), (rr, y + h / 2)], mat, segs=segs)

    def torus(self, major, minor, y, mat, segs=48, sides=10):
        prof = []
        for j in range(sides + 1):
            a = TAU * j / sides
            prof.append((major + minor * math.cos(a), y + minor * math.sin(a)))
        self.lathe(prof, mat, segs=segs, cap_bottom=False, cap_top=False)

    def sphere(self, center, radius, mat, segs=16, rings=8):
        prof = [(radius * math.sin(math.pi * j / rings),
                 center[1] - radius * math.cos(math.pi * j / rings)) for j in range(rings + 1)]
        self.lathe(prof, mat, segs=segs, cap_bottom=False, cap_top=False, center=center)

    def disc(self, center, normal, radius, mat, segs=20):
        """Disque plein orienté selon normal."""
        u, v = _basis(normal)
        n = _unit(normal)
        pts = [(center[0] + radius * (math.cos(TAU * k / segs) * u[0] + math.sin(TAU * k / segs) * v[0]),
                center[1] + radius * (math.cos(TAU * k / segs) * u[1] + math.sin(TAU * k / segs) * v[1]),
                center[2] + radius * (math.cos(TAU * k / segs) * u[2] + math.sin(TAU * k / segs) * v[2]))
               for k in range(segs)]
        for k in range(segs):
            a, b = pts[k], pts[(k + 1) % segs]
            self.tri(mat, center, b, a, n, n, n)

    def strut(self, a, b, radius, mat, segs=8, caps=True):
        d = _sub(b, a)
        ln = _len(d)
        if ln < 1e-6:
            return
        u = _unit(d)
        v, w = _basis(u)
        ring0 = [(a[0] + radius * (math.cos(TAU * k / segs) * v[0] + math.sin(TAU * k / segs) * w[0]),
                  a[1] + radius * (math.cos(TAU * k / segs) * v[1] + math.sin(TAU * k / segs) * w[1]),
                  a[2] + radius * (math.cos(TAU * k / segs) * v[2] + math.sin(TAU * k / segs) * w[2]))
                 for k in range(segs)]
        ring1 = [_add(p, d) for p in ring0]
        for k in range(segs):
            k2 = (k + 1) % segs
            n0 = _unit(_sub(ring0[k], _project(ring0[k], a, u)))
            n1 = _unit(_sub(ring0[k2], _project(ring0[k2], a, u)))
            self.quad(mat, ring0[k], ring1[k], ring1[k2], ring0[k2], n0, n0, n1, n1)
        if caps:
            n = _mul(u, -1.0)
            for k in range(segs):
                k2 = (k + 1) % segs
                self.tri(mat, a, ring0[k], ring0[k2], n, n, n)
            n = u
            for k in range(segs):
                k2 = (k + 1) % segs
                self.tri(mat, b, ring1[k], ring1[k2], n, n, n)

    # ------------------------------------------------------------------ boîtes
    def box(self, center, size, mat, angle=0.0):
        """Boîte alignée sur Y, tournée de angle autour de Y."""
        c, s = math.cos(angle), math.sin(angle)
        u = (c, 0.0, s)          # X local
        w = (-s, 0.0, c)         # Z local
        self.box_basis(center, u, (0.0, 1.0, 0.0), w, size, mat)

    def box_basis(self, center, u, v, w, size, mat):
        sx, sy, sz = (size[0] / 2, size[1] / 2, size[2] / 2)
        corners = {}
        for i in (-1, 1):
            for j in (-1, 1):
                for k in (-1, 1):
                    corners[(i, j, k)] = _add3(center,
                                               _mul(u, i * sx), _mul(v, j * sy), _mul(w, k * sz))
        faces = [
            ((1, 0, 0), u, [(1, -1, -1), (1, 1, -1), (1, 1, 1), (1, -1, 1)]),
            ((-1, 0, 0), _mul(u, -1), [(-1, -1, 1), (-1, 1, 1), (-1, 1, -1), (-1, -1, -1)]),
            ((0, 1, 0), v, [(-1, 1, -1), (-1, 1, 1), (1, 1, 1), (1, 1, -1)]),
            ((0, -1, 0), _mul(v, -1), [(-1, -1, 1), (-1, -1, -1), (1, -1, -1), (1, -1, 1)]),
            ((0, 0, 1), w, [(-1, -1, 1), (1, -1, 1), (1, 1, 1), (-1, 1, 1)]),
            ((0, 0, -1), _mul(w, -1), [(1, -1, -1), (-1, -1, -1), (-1, 1, -1), (1, 1, -1)]),
        ]
        for _, n, quad in faces:
            p = [corners[q] for q in quad]
            self.quad(mat, p[0], p[1], p[2], p[3], n, n, n, n)

    def radial_box(self, angle, radius, y, radial, tangential, height, mat, inward=0.0):
        """Boîte posée contre la coque, orientée radialement."""
        c, s = math.cos(angle), math.sin(angle)
        u = (c, 0.0, s)
        w = (-s, 0.0, c)
        center = (radius * c - inward * c, y, radius * s - inward * s)
        self.box_basis(center, u, (0.0, 1.0, 0.0), w, (radial, height, tangential), mat)

    # ------------------------------------------------------------------ écriture
    def bounds(self):
        '''Boîte englobante verticale des sommets (m), pour caler le dépliage.'''
        ys = [q[1] for b in self.batches.values() for q in b[1]]
        return (min(ys), max(ys)) if ys else (0.0, 1.0)

    def write(self, path, name="piece"):
        from glb import Mesh
        mesh = Mesh()
        ymin, ymax = self.bounds()
        span = (ymax - ymin) or 1.0
        for mat, pos, nrm, uv, idx in self.batches.values():
            if not idx:
                continue
            u = np.array([q[0] for q in uv], np.float64)
            v = (ymax - np.array([q[1] for q in uv], np.float64)) / span
            # Couture du tour : on déroule chaque triangle autour de son premier sommet,
            # sinon la face qui chevauche u = 0 traverse toute la planche.
            for a, b, c in idx:
                ua = u[a]
                for j in (b, c):
                    d = u[j] - ua
                    if d > 0.5:
                        u[j] -= 1.0
                    elif d < -0.5:
                        u[j] += 1.0
            mesh.add(mat, np.asarray(pos, np.float32), np.asarray(nrm, np.float32),
                     np.stack([u, v], axis=1).astype(np.float32), np.asarray(idx, np.int64))
        Path(path).parent.mkdir(parents=True, exist_ok=True)
        mesh.write(str(path), name=name)
        return sum(len(v[4]) for v in self.batches.values())


# --------------------------------------------------------------------------- utilitaires
def _unit(v):
    ln = math.sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2])
    return (v[0] / ln, v[1] / ln, v[2] / ln) if ln > 1e-12 else (0.0, 1.0, 0.0)


def _len(v):
    return math.sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2])


def _sub(a, b):
    return (a[0] - b[0], a[1] - b[1], a[2] - b[2])


def _add(a, b):
    return (a[0] + b[0], a[1] + b[1], a[2] + b[2])


def _add3(a, b, c, d):
    return (a[0] + b[0] + c[0] + d[0], a[1] + b[1] + c[1] + d[1], a[2] + b[2] + c[2] + d[2])


def _mul(v, k):
    return (v[0] * k, v[1] * k, v[2] * k)


def _dot(a, b):
    return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]


def _project(p, origin, axis):
    t = _dot(_sub(p, origin), axis)
    return _add(origin, _mul(axis, t))


def _basis(n):
    n = _unit(n)
    helper = (0.0, 0.0, 1.0) if abs(n[2]) < 0.9 else (1.0, 0.0, 0.0)
    u = _unit(_cross(helper, n))
    v = _cross(n, u)
    return u, v


def _cross(a, b):
    return (a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0])


def _face_normal(a, b, c):
    n = _cross(_sub(b, a), _sub(c, a))
    return _unit(n)

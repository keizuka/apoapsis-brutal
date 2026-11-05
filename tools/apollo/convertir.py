"""Convertit les maillages Apollo extraits (.npz) en GLB pour Apoapsis.

    python3 tools/apollo/convertir.py --exterieur /tmp/apollo_ext.npz \
        --interieur /tmp/apollo_int.npz --sortie data/models/apollo

ou, directement depuis l'archive Smithsonian (Blender requis dans le PATH) :

    python3 tools/apollo/convertir.py --zip ~/Downloads/cm_combined-full-resolution.zip \
        --sortie data/models/apollo

Les textures d'origine (2k extérieur, intérieur) sont découpées sur l'emprise UV
réellement utilisée par chaque matériau, puis rassemblées en atlas 1024² : le jeu
range chaque image dans une couche d'un tableau de textures de 1024². Les UV sont
réécrites dans leur rectangle d'atlas. Les matériaux sans texture restent des
couleurs unies ; le verre est séparé pour que le poste le dessine en dernier.

Le maillage extérieur reçoit une sonde d'amarrage simple (le scan s'arrête au haut
du tunnel, à +1,234 m ; la pièce mesure 3,014 m, soit +1,507 m).
"""
import argparse
import io
import json
import math
import os
import shutil
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path

import numpy as np
from PIL import Image

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "navette"))
from glb import Material, Mesh  # noqa: E402

Image.MAX_IMAGE_PIXELS = None

TILE = 1024
MARGE = 4
FILL = 0.85

# Repères du poste (repère de la pièce : X droite, Y tête, Z arrière), calculés sur
# le siège central et la planche principale du scan. Voir poste.json.
EYE = (-0.0025, -0.383, -0.8135)
LOOK = (0.0, 0.948534, 0.316673)
UP = (0.0, 0.0, -1.0)
PANEL_CENTRE = (-0.005391, 0.132241, -0.641480)
PANEL_X = (-1.0, 0.0, 0.0)
PANEL_Y = (0.0, 0.316673, -0.948534)
PANEL_Z = (0.0, -0.948534, -0.316673)
PANEL_ECHELLE = 0.62
THROTTLE_CENTRE = (-0.34, -0.04, -0.19)
THROTTLE_X = (-0.879427, 0.0, -0.476033)
THROTTLE_Y = (0.0, 1.0, 0.0)
THROTTLE_Z = (0.476033, 0.0, -0.879427)
THROTTLE_COURSE = 0.14


# --------------------------------------------------------------------------- atlas

class Noeud:
    """Nœud d'un arbre de découpe pour ranger des rectangles dans une tuile."""

    __slots__ = ("x", "y", "w", "h", "used", "right", "down")

    def __init__(self, x, y, w, h):
        self.x, self.y, self.w, self.h = x, y, w, h
        self.used = False
        self.right = None
        self.down = None

    def trouver(self, w, h):
        if self.used:
            if self.right is not None:
                n = self.right.trouver(w, h)
                if n is not None:
                    return n
            if self.down is not None:
                return self.down.trouver(w, h)
            return None
        if w <= self.w and h <= self.h:
            return self
        return None

    def decouper(self, w, h):
        self.used = True
        reste_w, reste_h = self.w - w, self.h - h
        if reste_w > reste_h:
            self.right = Noeud(self.x + w, self.y, reste_w, self.h)
            self.down = Noeud(self.x, self.y + h, w, reste_h)
        else:
            self.right = Noeud(self.x + w, self.y, reste_w, h)
            self.down = Noeud(self.x, self.y + h, self.w, reste_h)


def ranger(rects, max_tuiles):
    """Ranger (w, h, nom) dans des tuiles 1024² ; None si le budget est dépassé."""
    arbres, tuiles = [], []
    for w, h, nom in sorted(rects, key=lambda r: (-max(r[0], r[1]), -r[0] * r[1])):
        if w > TILE or h > TILE:
            return None
        place = None
        for i, arbre in enumerate(arbres):
            noeud = arbre.trouver(w, h)
            if noeud is not None:
                noeud.decouper(w, h)
                tuiles[i].append((noeud.x, noeud.y, w, h, nom))
                place = i
                break
        if place is None:
            if len(arbres) >= max_tuiles:
                return None
            arbre = Noeud(0, 0, TILE, TILE)
            noeud = arbre.trouver(w, h)
            noeud.decouper(w, h)
            arbres.append(arbre)
            tuiles.append([(noeud.x, noeud.y, w, h, nom)])
    return tuiles


def poids(nom, interieur):
    n = nom.lower()
    if interieur:
        if any(k in n for k in ("ctrl_panel", "dials", "painted_switch", "lambert103",
                                "switch", "push_button", "button", "gauge", "instrument")):
            return 2.5
        if any(k in n for k in ("seat", "headrest", "sextant")):
            return 1.3
        if any(k in n for k in ("wall", "floor", "back", "pole", "tunnel", "hatch",
                                "window", "quad", "divider", "cloth")):
            return 0.6
        return 1.0
    if "outershell" in n:
        return 1.3
    if any(k in n for k in ("top_cyl", "top_ring")):
        return 0.8
    return 1.0


def _taille_rect(m, densite, interieur):
    u0, v0 = m["uv_min"]
    u1, v1 = m["uv_max"]
    su = max(u1 - u0, 1e-6)
    sv = max(v1 - v0, 1e-6)
    aspect = min(max(su / sv, 0.1), 10.0)
    aire = max(m["area"], 1e-6) * poids(m["name"], interieur) * densite
    w = math.sqrt(aire * aspect)
    h = math.sqrt(aire / aspect)
    maxi = TILE - 2.0 * MARGE
    # Garder le rapport largeur/hauteur du rectangle (donc du découpage) : sans
    # cela, les grands matériaux sont étirés quand une seule dimension bute.
    if w > maxi or h > maxi:
        facteur = min(maxi / w, maxi / h)
        w *= facteur
        h *= facteur
    if w < 16.0 or h < 16.0:
        if w < 16.0:
            w = 16.0
            h = w / aspect
        if h < 16.0:
            h = 16.0
            w = h * aspect
        if w > maxi or h > maxi:
            facteur = min(maxi / w, maxi / h)
            w *= facteur
            h *= facteur
    return math.ceil(w), math.ceil(h)


def _somme_rects(materiaux, densite, interieur):
    return sum(_taille_rect(m, densite, interieur)[0] * _taille_rect(m, densite, interieur)[1]
               for m in materiaux)


def _densite(materiaux, tuiles, interieur, remplissage):
    cible = tuiles * TILE * TILE * remplissage
    bas, haut = 0.0, 1e9
    for _ in range(50):
        milieu = (bas + haut) * 0.5
        if _somme_rects(materiaux, milieu, interieur) < cible:
            bas = milieu
        else:
            haut = milieu
    return bas


def _fond_damier():
    """Fond neutre en damier : évite que ModelLibrary.KeyBackground ne le rende
    transparent (il ne transparentise qu'une couleur de coin couvrant >85 %)."""
    y, x = np.mgrid[0:TILE, 0:TILE]
    damier = ((x // 16 + y // 16) % 2).astype(np.uint8)
    arr = np.where(damier[..., None] == 1, 96, 80).astype(np.uint8)
    return Image.fromarray(np.repeat(arr, 3, axis=2), "RGB")


def _decouper(img, u0, v0, u1, v1):
    """Découpe l'image sur l'emprise UV (V déjà retourné, origine en haut).

    L'emprise peut sortir de [0, 1] : les textures sont alors répétées (UDIM et
    cylindre du tunnel dont le V couvre 1,06)."""
    W, H = img.size
    su, sv = max(u1 - u0, 1e-6), max(v1 - v0, 1e-6)
    x0, y0 = u0 * W, v0 * H
    cw = max(1, int(math.ceil(su * W)))
    ch = max(1, int(math.ceil(sv * H)))
    ix, iy = int(math.floor(x0)), int(math.floor(y0))
    if ix >= 0 and iy >= 0 and ix + cw <= W and iy + ch <= H:
        return img.crop((ix, iy, ix + cw, iy + ch))
    # Répétition des textures : on pave la zone demandée.
    out = Image.new("RGB", (cw, ch))
    sx = -(ix % W)
    sy = -(iy % H)
    for x in range(sx, cw, W):
        for y in range(sy, ch, H):
            out.paste(img, (x, y))
    return out


def construire_atlas(materiaux, interieur, tuiles_max):
    textures = [m for m in materiaux
                if m.get("image") and not m.get("glass") and m.get("area", 0.0) > 0.0
                and os.path.isfile(m["image"])]
    if not textures:
        return [], {}

    # Chercher une densité qui remplit le budget sans dépasser le nombre de tuiles.
    fill = FILL
    for _ in range(60):
        densite = _densite(textures, tuiles_max, interieur, fill)
        rects = [(w, h, m["name"]) for m in textures
                 for w, h in [_taille_rect(m, densite, interieur)]]
        tuiles = ranger(rects, tuiles_max)
        if tuiles is not None:
            break
        fill -= 0.01
        if fill < 0.5:
            raise SystemExit("atlas impossible : réduire --tuiles ou la densité")
    else:
        raise SystemExit("atlas impossible après plusieurs essais")

    placements = {}
    for ti, rects_tuile in enumerate(tuiles):
        for x, y, w, h, nom in rects_tuile:
            placements[nom] = (ti, x, y, w, h)

    images = [_fond_damier() for _ in tuiles]
    for m in textures:
        ti, x, y, w, h = placements[m["name"]]
        u0, v0 = m["uv_min"]
        u1, v1 = m["uv_max"]
        # PIL : origine en haut ; Blender : V vers le haut.
        vt0, vt1 = 1.0 - v1, 1.0 - v0
        try:
            with Image.open(m["image"]) as source:
                img = source.convert("RGB")
        except Exception as exc:  # texture illisible : couleur unie de repli
            print(f"[apollo] texture illisible {m['image']} : {exc}", flush=True)
            m["_sans_texture"] = True
            continue
        crop = _decouper(img, u0, vt0, u1, vt1)
        crop = crop.resize((w, h), Image.LANCZOS)
        # L'éclairage du musée tire la coque vers le brun : pour l'extérieur, on
        # éclaircit et on neutralise la dominante (APOLLO_LUM / APOLLO_SAT).
        if not interieur:
            from PIL import ImageEnhance
            lum = float(os.environ.get("APOLLO_LUM", "1.0"))
            sat = float(os.environ.get("APOLLO_SAT", "1.0"))
            if lum != 1.0:
                crop = ImageEnhance.Brightness(crop).enhance(lum)
            if sat != 1.0:
                crop = ImageEnhance.Color(crop).enhance(sat)
        images[ti].paste(crop, (x, y))
        m["_atlas"] = (ti, x, y, w, h, u0, vt0, u1 - u0, vt1 - vt0)
        del img, crop, source

    atlas = [Material(f"apollo_{'int' if interieur else 'ext'}_atlas_{i:02d}",
                      image=image, finish="matte")
             for i, image in enumerate(images)]
    print(f"[apollo] atlas : {len(textures)} matériaux, {len(tuiles)} tuiles "
          f"1024², densité {densite:.0f} px/m² pondérée", flush=True)
    return atlas, placements


# --------------------------------------------------------------------------- maillage

def _materiau_solide(m):
    base = m.get("base") or [0.72, 0.72, 0.72]
    if isinstance(base, (int, float)):
        base = [float(base)] * 3
    couleur = tuple(float(x) for x in base[:3])
    nom = m["name"].lower()
    if m.get("glass"):
        return Material(m["name"], color=(0.62, 0.72, 0.80), finish="glass")
    fini = "metal" if (m.get("metallic", 0.0) >= 0.5 or "metal" in nom or "switch" in nom) else "matte"
    return Material(m["name"], color=couleur, finish=fini)


def _uv_atlas(m, uv):
    """Réécrit les UV (Blender, V vers le haut) dans le rectangle d'atlas."""
    if "_atlas" not in m:
        return np.zeros_like(uv)
    ti, x, y, w, h, u0, vt0, su, sv = m["_atlas"]
    u = np.clip((uv[:, 0] - u0) / max(su, 1e-9), 0.0, 1.0)
    # V Blender (vers le haut) -> V PIL/glTF (vers le bas, origine en haut).
    v = np.clip(((1.0 - uv[:, 1]) - vt0) / max(sv, 1e-9), 0.0, 1.0)
    marge = MARGE
    px = x + marge + u * (w - 2.0 * marge)
    py = y + marge + v * (h - 2.0 * marge)
    return np.stack([px / TILE, py / TILE], axis=1)


def ajouter_sonde(mesh):
    """Sonde d'amarrage simple : le scan s'arrête à +1,234 m, la pièce à +1,507 m."""
    mat = Material("sonde_amarrage", color=(0.52, 0.53, 0.56), finish="metal")
    pos, nrm, uv, tri = [], [], [], []
    seg = 16
    y0, y1, y2 = 1.16, 1.47, 1.505
    r0, r1 = 0.032, 0.004

    def ajouter_sommets(p, n):
        i = len(pos)
        pos.append(p)
        nrm.append(n)
        uv.append((0.0, 0.0))
        return i

    for i in range(seg):
        a = 2.0 * math.pi * i / seg
        b = 2.0 * math.pi * (i + 1) / seg
        ca, sa, cb, sb = math.cos(a), math.sin(a), math.cos(b), math.sin(b)
        # fût
        p0 = ajouter_sommets((r0 * ca, y0, r0 * sa), (ca, 0.0, sa))
        p1 = ajouter_sommets((r0 * cb, y0, r0 * sb), (cb, 0.0, sb))
        p2 = ajouter_sommets((r0 * cb, y1, r0 * sb), (cb, 0.0, sb))
        p3 = ajouter_sommets((r0 * ca, y1, r0 * sa), (ca, 0.0, sa))
        tri += [(p0, p2, p1), (p0, p3, p2)]
        # cône
        pente = r0 / (y2 - y1)
        n0 = np.array((ca, pente, sa), np.float64)
        n1 = np.array((cb, pente, sb), np.float64)
        n0 /= np.linalg.norm(n0)
        n1 /= np.linalg.norm(n1)
        q0 = ajouter_sommets((r0 * ca, y1, r0 * sa), tuple(n0))
        q1 = ajouter_sommets((r0 * cb, y1, r0 * sb), tuple(n1))
        q2 = ajouter_sommets((r1 * cb, y2, r1 * sb), tuple(n1))
        q3 = ajouter_sommets((r1 * ca, y2, r1 * sa), tuple(n0))
        tri += [(q0, q2, q1), (q0, q3, q2)]
    # disque de base
    c = ajouter_sommets((0.0, y0, 0.0), (0.0, -1.0, 0.0))
    for i in range(seg):
        a = 2.0 * math.pi * i / seg
        b = 2.0 * math.pi * (i + 1) / seg
        p0 = ajouter_sommets((r0 * math.cos(a), y0, r0 * math.sin(a)), (0.0, -1.0, 0.0))
        p1 = ajouter_sommets((r0 * math.cos(b), y0, r0 * math.sin(b)), (0.0, -1.0, 0.0))
        tri.append((c, p1, p0))
    mesh.add(mat, pos, nrm, uv, tri)
    print(f"[apollo] sonde d'amarrage : {len(pos)} sommets, {len(tri)} triangles", flush=True)


def convertir(npz, sortie, interieur, tuiles, sonde=False):
    d = np.load(npz)
    pos = d["pos"].astype(np.float64)
    nrm = d["nrm"].astype(np.float64)
    uv = d["uv"].astype(np.float64)
    tri = d["tri"].astype(np.int64)
    tri_mat = d["tri_mat"].astype(np.int64)
    vert_mat = d["vert_mat"].astype(np.int64)
    materiaux = json.loads(str(d["materials"]))
    print(f"[apollo] {npz} : {len(pos)} sommets, {len(tri)} triangles, "
          f"{len(materiaux)} matériaux", flush=True)

    atlas, _ = construire_atlas(materiaux, interieur, tuiles)
    mesh = Mesh()
    solides = {}
    for m in materiaux:
        nom = m["name"]
        indices = np.nonzero(vert_mat == m["index"])[0]
        if indices.size == 0:
            continue
        debut = int(indices[0])
        count = int(indices.size)
        # Les sommets d'un matériau sont contigus (extraire.py les ajoute par seau).
        if not np.array_equal(indices, np.arange(debut, debut + count)):
            raise SystemExit(f"sommets non contigus pour {nom}")
        t = tri[tri_mat == m["index"]] - debut
        p = pos[debut:debut + count]
        n = nrm[debut:debut + count]
        u = uv[debut:debut + count]

        if m.get("glass"):
            mat = solides.setdefault("__glass__", _materiau_solide(m))
            mesh.add(mat, p, n, np.zeros_like(u), t)
        elif "_atlas" in m and not m.get("_sans_texture"):
            ti, x, y, w, h, u0, vt0, su, sv = m["_atlas"]
            mesh.add(atlas[ti], p, n, _uv_atlas(m, u), t)
        else:
            mat = solides.setdefault(nom, _materiau_solide(m))
            mesh.add(mat, p, n, np.zeros_like(u), t)

    if sonde:
        ajouter_sonde(mesh)

    sortie = Path(sortie)
    sortie.parent.mkdir(parents=True, exist_ok=True)
    mesh.write(str(sortie), name=sortie.stem)
    print(f"[apollo] {sortie} : {sum(len(v[1]) for v in mesh.parts.values())} primitives", flush=True)


def ecrire_reperes(sortie):
    poste = {
        "eye": list(EYE),
        "look": list(LOOK),
        "up": list(UP),
        "panel_center": list(PANEL_CENTRE),
        "panel_x": list(PANEL_X),
        "panel_y": list(PANEL_Y),
        "panel_z": list(PANEL_Z),
        "panel_scale": PANEL_ECHELLE,
        "throttle_center": list(THROTTLE_CENTRE),
        "throttle_x": list(THROTTLE_X),
        "throttle_y": list(THROTTLE_Y),
        "throttle_z": list(THROTTLE_Z),
        "throttle_travel": THROTTLE_COURSE,
    }
    chemin = Path(sortie) / "poste.json"
    chemin.parent.mkdir(parents=True, exist_ok=True)
    chemin.write_text(json.dumps(poste, indent="\t", ensure_ascii=False) + "\n", encoding="utf-8")
    print(f"[apollo] {chemin}", flush=True)


# --------------------------------------------------------------------------- archive

def _extraire_zip(archive, dossier):
    with zipfile.ZipFile(archive) as z:
        for nom in z.namelist():
            if nom.endswith(".blend") and nom.startswith("cm_") and "combined" not in nom:
                z.extract(nom, dossier)
            elif nom.startswith("textures/2k/") or nom.startswith("textures/interior/"):
                z.extract(nom, dossier)
    return Path(dossier)


def _blender(npz, blend, ratio):
    blender = os.environ.get("BLENDER", "blender")
    script = Path(__file__).with_name("extraire.py")
    cmd = [blender, "-b", "--factory-startup", "-P", str(script), "--",
           str(blend), str(npz), "--ratio", str(ratio)]
    print("[apollo] " + " ".join(cmd), flush=True)
    subprocess.run(cmd, check=True)


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--exterieur", help=".npz du maillage extérieur")
    p.add_argument("--interieur", help=".npz du maillage intérieur")
    p.add_argument("--zip", help="archive Smithsonian cm_combined-full-resolution.zip")
    p.add_argument("--sortie", default="data/models/apollo", help="dossier de sortie")
    p.add_argument("--tuiles-ext", type=int, default=16)
    p.add_argument("--tuiles-int", type=int, default=24)
    p.add_argument("--ratio-ext", type=float, default=0.25)
    p.add_argument("--ratio-int", type=float, default=0.08)
    p.add_argument("--sans-sonde", action="store_true")
    args = p.parse_args()

    temporaire = None
    try:
        if args.zip:
            temporaire = tempfile.mkdtemp(prefix="apollo_")
            dossier = _extraire_zip(args.zip, temporaire)
            ext_npz = Path(temporaire) / "apollo_ext.npz"
            int_npz = Path(temporaire) / "apollo_int.npz"
            _blender(ext_npz, dossier / "cm_exterior-render_ready.blend", args.ratio_ext)
            _blender(int_npz, dossier / "cm_interior-render_ready.blend", args.ratio_int)
            args.exterieur, args.interieur = str(ext_npz), str(int_npz)

        if not args.exterieur and not args.interieur:
            p.error("donner --exterieur/--interieur ou --zip")

        sortie = Path(args.sortie)
        if args.exterieur:
            convertir(args.exterieur, sortie / "cm_exterieur.glb", False,
                      args.tuiles_ext, sonde=not args.sans_sonde)
        if args.interieur:
            convertir(args.interieur, sortie / "poste.glb", True, args.tuiles_int)
        ecrire_reperes(sortie)
    finally:
        if temporaire:
            shutil.rmtree(temporaire, ignore_errors=True)


if __name__ == "__main__":
    main()

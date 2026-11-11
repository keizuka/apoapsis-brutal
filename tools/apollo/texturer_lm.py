
#!/usr/bin/env python3
"""Peint les textures du module lunaire Apollo (NINATOR, Sketchfab, CC BY 4.0).

Trois planches de 2048² (ramenées à 1024², la taille des couches du jeu) : étage de
remontée, étage de descente, pieds. Les feuilles isolantes froissées tirent leurs plis
des cartes de normales CC0 d'ambientCG (tools/apollo/feuilles), cuits dans la couleur
(le jeu n'a pas de cartes de normales) ; descente et pieds ont le fini métal.

    tools/apollo/texturer_lm.py data/models/apollo_new/apollo_lm.glb [sortie.glb]

Le modèle n'a qu'un matériau gris et pas de vraies textures. Blender (5.x) joint
les maillages, les range en trois groupes et déplie chacun (smart UV project) ; ce script
cuit ensuite une planche 2048² en projetant chaque texel sur la position 3D :
étage de descente en feuille d'or, étage de remontée en panneaux clairs, pieds,
porche et échelle métalliques, et le marquage « UNITED STATES » de la face avant.
Le GLB final est écrit dans le repère du jeu (mètres, +Y en haut), un matériau par groupe.
"""
import json
import math
import os
import shutil
import struct
import subprocess
import sys
import tempfile
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parents[2]
SIZE = 2048
SEPARATION = 0.98   # plan de séparation des étages (hauteur dans le fichier source)
RAYON_CORPS = 2.75  # rayon des coins de l'octogone de l'étage de descente (fichier source)
FEUILLES = ROOT / "tools" / "apollo" / "feuilles"
FONT = "/usr/share/fonts/liberation/LiberationSans-Bold.ttf"

BLENDER_UNWRAP = r'''
import bpy, sys, math
src, dst = sys.argv[-2], sys.argv[-1]
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=src)
meshes = [o for o in bpy.data.objects if o.type == 'MESH']
bpy.ops.object.select_all(action='DESELECT')
for o in meshes:
    o.select_set(True)
bpy.context.view_layer.objects.active = meshes[0]
if len(meshes) > 1:
    bpy.ops.object.join()
obj = bpy.context.view_layer.objects.active
# Morceaux disjoints (le modèle en compte des milliers), rangés en trois groupes qui
# auront chacun leur planche : étage de remontée (au-dessus du plan de séparation),
# pieds (ce qui déborde de l'octogone de l'étage de descente), étage de descente.
bpy.ops.object.mode_set(mode='EDIT')
bpy.ops.mesh.select_all(action='SELECT')
bpy.ops.mesh.separate(type='LOOSE')
bpy.ops.object.mode_set(mode='OBJECT')
groupes = {"LM_Montee": [], "LM_Descente": [], "LM_Pieds": []}
for o in [o for o in bpy.data.objects if o.type == 'MESH']:
    vs = [o.matrix_world @ v.co for v in o.data.vertices]
    if not vs:
        continue
    zc = sum(v.z for v in vs) / len(vs)
    rmax = max(math.hypot(v.x, v.y) for v in vs)
    nom = "LM_Montee" if zc >= SEPARATION else "LM_Pieds" if rmax > RAYON_CORPS else "LM_Descente"
    groupes[nom].append(o)
for nom, objets in groupes.items():
    bpy.ops.object.select_all(action='DESELECT')
    for o in objets:
        o.select_set(True)
    bpy.context.view_layer.objects.active = objets[0]
    bpy.ops.object.join()
    g = bpy.context.view_layer.objects.active
    g.name = g.data.name = nom
    mat = bpy.data.materials.new(nom)
    g.data.materials.clear()
    g.data.materials.append(mat)
    bpy.ops.object.mode_set(mode='EDIT')
    bpy.ops.mesh.select_all(action='SELECT')
    bpy.ops.uv.smart_project(angle_limit=1.1519, island_margin=0.002,
                             area_weight=0.0, correct_aspect=True, scale_to_bounds=False)
    bpy.ops.object.mode_set(mode='OBJECT')
    print("[LM]", nom, len(g.data.polygons), "faces")
bpy.ops.object.select_all(action='SELECT')
bpy.ops.export_scene.gltf(filepath=dst, export_format='GLB', export_apply=False, export_yup=True)
'''


def unwrap(src, dst):
    blender = os.environ.get("BLENDER") or shutil.which("blender")
    if not blender:
        raise SystemExit("Blender 5.x est requis (BLENDER=/chemin/blender).")
    with tempfile.NamedTemporaryFile("w", suffix=".py", delete=False) as f:
        f.write(BLENDER_UNWRAP.replace("SEPARATION", repr(SEPARATION)).replace("RAYON_CORPS", repr(RAYON_CORPS)))
        script = f.name
    try:
        run = subprocess.run([blender, "-b", "--python", script, "--", str(src), str(dst)],
                             capture_output=True, text=True)
    finally:
        Path(script).unlink(missing_ok=True)
    if run.returncode != 0 or not Path(dst).exists():
        sys.stderr.write(run.stdout[-3000:] + run.stderr[-3000:])
        raise SystemExit("dépliage Blender impossible")


# --------------------------------------------------------------------------- lecture
COMP = {5126: ("f", 4), 5123: ("H", 2), 5125: ("I", 4)}
NCOMP = {"SCALAR": 1, "VEC2": 2, "VEC3": 3}


def lire_glb(path):
    data = path.read_bytes()
    pos, doc, binoff = 12, None, None
    while pos < len(data):
        length, kind = struct.unpack_from("<II", data, pos)
        if kind == 0x4E4F534A:
            doc = json.loads(data[pos + 8:pos + 8 + length])
        elif kind == 0x004E4942:
            binoff = pos + 8
        pos += 8 + ((length + 3) & ~3)
    if doc is None:
        raise SystemExit(f"{path} : GLB sans JSON")

    def acc(index):
        a = doc["accessors"][index]
        view = doc["bufferViews"][a["bufferView"]]
        off = binoff + view.get("byteOffset", 0) + a.get("byteOffset", 0)
        count = a["count"] * NCOMP[a["type"]]
        fmt, _ = COMP[a["componentType"]]
        arr = np.frombuffer(data, dtype=np.dtype(fmt).newbyteorder("<"), count=count, offset=off)
        return arr.reshape(-1, NCOMP[a["type"]]).astype(np.float64)

    def matrice(node):
        if "matrix" in node:
            return np.array(node["matrix"], float).reshape(4, 4).T
        m = np.eye(4)
        t = node.get("translation", [0, 0, 0])
        s = node.get("scale", [1, 1, 1])
        x, y, z, w = node.get("rotation", [0, 0, 0, 1])
        rot = np.array([
            [1 - 2 * (y*y + z*z), 2 * (x*y - z*w), 2 * (x*z + y*w)],
            [2 * (x*y + z*w), 1 - 2 * (x*x + z*z), 2 * (y*z - x*w)],
            [2 * (x*z - y*w), 2 * (y*z + x*w), 1 - 2 * (x*x + y*y)]])
        m[:3, :3] = rot @ np.diag(s)
        m[:3, 3] = t
        return m

    world = {}

    def visit(index, parent):
        node = doc["nodes"][index]
        m = parent @ matrice(node)
        if "mesh" in node:
            world[node["mesh"]] = m
        for child in node.get("children", []):
            visit(child, m)

    for root in doc["scenes"][doc.get("scene", 0)]["nodes"]:
        visit(root, np.eye(4))
    return doc, acc, world


def groupes(doc, acc, world):
    """{nom du matériau : (positions, normales, uv, triangles)} dans le repère du fichier."""
    sortie = {}
    for mesh_index, mesh in enumerate(doc["meshes"]):
        for prim in mesh["primitives"]:
            nom = doc["materials"][prim["material"]]["name"] if "material" in prim else mesh.get("name", "?")
            p = acc(prim["attributes"]["POSITION"])
            n = acc(prim["attributes"]["NORMAL"])
            t = acc(prim["attributes"]["TEXCOORD_0"])
            i = acc(prim["indices"]).astype(np.int64).ravel().reshape(-1, 3)
            m = world[mesh_index]
            p = (np.c_[p, np.ones(len(p))] @ m.T)[:, :3]
            n = (np.c_[n, np.zeros(len(n))] @ m.T)[:, :3]
            if nom in sortie:
                P, N, T, I = sortie[nom]
                sortie[nom] = (np.vstack([P, p]), np.vstack([N, n]), np.vstack([T, t]), np.vstack([I, i + len(P)]))
            else:
                sortie[nom] = (p, n, t, i)
    return sortie


# --------------------------------------------------------------------------- bruit
def _hash(i, j, seed=0):
    h = (i.astype(np.int64) * 73856093) ^ (j.astype(np.int64) * 19349663) ^ (seed * 83492791)
    h = (h ^ (h >> 13)) * 1274126177
    h = h ^ (h >> 16)
    return (h & 0xFFFF) / 65535.0


def bruit(a, b, echelle, seed=0):
    x, y = a / echelle, b / echelle
    xi, yi = np.floor(x), np.floor(y)
    fx, fy = x - xi, y - yi
    fx, fy = fx * fx * (3 - 2 * fx), fy * fy * (3 - 2 * fy)
    xi, yi = xi.astype(np.int64), yi.astype(np.int64)
    v00, v10 = _hash(xi, yi, seed), _hash(xi + 1, yi, seed)
    v01, v11 = _hash(xi, yi + 1, seed), _hash(xi + 1, yi + 1, seed)
    return (v00 * (1 - fx) + v10 * fx) * (1 - fy) + (v01 * (1 - fx) + v11 * fx) * fy


def fbm(a, b, echelle, octaves=4, seed=0):
    total, amp, norm = 0.0, 1.0, 0.0
    for o in range(octaves):
        total += amp * bruit(a, b, echelle / (2 ** o), seed + o)
        norm += amp
        amp *= 0.5
    return total / norm


# --------------------------------------------------------------------------- cuisson
def rasteriser(pos, nrm, uv, idx, size=SIZE):
    pos_buf = np.full((size, size, 3), np.nan, np.float32)
    nrm_buf = np.full((size, size, 3), np.nan, np.float32)
    px = uv[:, 0] * size
    py = uv[:, 1] * size
    for a, b, c in idx:
        x0, y0 = px[a], py[a]
        x1, y1 = px[b], py[b]
        x2, y2 = px[c], py[c]
        xmin = max(int(math.floor(min(x0, x1, x2))), 0)
        xmax = min(int(math.ceil(max(x0, x1, x2))), size - 1)
        ymin = max(int(math.floor(min(y0, y1, y2))), 0)
        ymax = min(int(math.ceil(max(y0, y1, y2))), size - 1)
        if xmax < xmin or ymax < ymin:
            continue
        aire = (x1 - x0) * (y2 - y0) - (x2 - x0) * (y1 - y0)
        if abs(aire) < 1e-9:
            continue
        xs = np.arange(xmin, xmax + 1) + 0.5
        ys = np.arange(ymin, ymax + 1) + 0.5
        X, Y = np.meshgrid(xs, ys)
        l0 = ((x1 - X) * (y2 - Y) - (x2 - X) * (y1 - Y)) / aire
        l1 = ((x2 - X) * (y0 - Y) - (x0 - X) * (y2 - Y)) / aire
        l2 = 1.0 - l0 - l1
        dedans = (l0 >= -0.02) & (l1 >= -0.02) & (l2 >= -0.02)
        if not dedans.any():
            continue
        q = l0[..., None] * pos[a] + l1[..., None] * pos[b] + l2[..., None] * pos[c]
        n = l0[..., None] * nrm[a] + l1[..., None] * nrm[b] + l2[..., None] * nrm[c]
        pos_buf[ymin:ymax + 1, xmin:xmax + 1][dedans] = q[dedans]
        nrm_buf[ymin:ymax + 1, xmin:xmax + 1][dedans] = n[dedans]
    return pos_buf, nrm_buf


# --------------------------------------------------------------------------- feuilles
def carte_normales(nom, taille=256):
    """Carte de normales (OpenGL) d'ambientCG, en vecteurs de l'espace tangent. Réduite
    à « taille » : un texel de la carte doit couvrir à peu près un texel de la planche
    (4 à 8 mm), sinon les plis fins se replient en stries (repliement de spectre)."""
    img = Image.open(FEUILLES / nom).convert("RGB").resize((taille, taille), Image.LANCZOS)
    img = np.asarray(img, np.float32) / 127.5 - 1.0
    return img / np.maximum(np.linalg.norm(img, axis=-1, keepdims=True), 1e-6)


def plis(carte, pos, nrm, maille):
    """
    Ombrage des plis d'une feuille froissée : la carte est plaquée en projection
    triplanaire (axe dominant de la normale), carreau de « maille » m, puis éclairée
    par une lumière rasante fixe. Renvoie (ombre ~0,5..1,4, reflet 0..1).
    """
    h, w, _ = carte.shape
    axe = np.argmax(np.abs(nrm), axis=-1)
    a = np.where(axe == 0, pos[..., 1], pos[..., 0])
    b = np.where(axe == 2, pos[..., 1], pos[..., 2])
    # Décalage par face : les trois projections ne montrent pas le même carreau.
    a = a + axe * 0.37
    i = ((b / maille) % 1.0 * h).astype(int) % h
    j = ((a / maille) % 1.0 * w).astype(int) % w
    t = carte[i, j]
    lumiere = np.array([0.42, 0.55, 0.72])
    lumiere /= np.linalg.norm(lumiere)
    d = t @ lumiere
    plat = lumiere[2]
    ombre = 1.0 + 2.2 * (d - plat)
    reflet = np.clip(d - 0.93, 0, 1) / 0.07
    return np.clip(ombre, 0.35, 1.5), reflet ** 3


def dilater(col, valide, fond):
    """Étend les couleurs dans les marges : pas de couture sombre au filtrage."""
    size = col.shape[0]
    etendu = valide.copy()
    for _ in range(6):
        acc = np.zeros_like(col)
        cnt = np.zeros((size, size))
        for dy, dx in ((1, 0), (-1, 0), (0, 1), (0, -1)):
            dec = np.roll(col, (dy, dx), (0, 1))
            vu = np.roll(etendu, (dy, dx), (0, 1))
            acc += np.where(vu[..., None], dec, 0.0)
            cnt += vu
        a_remplir = (~etendu) & (cnt > 0)
        col[a_remplir] = acc[a_remplir] / cnt[a_remplir][..., None]
        etendu |= a_remplir
    img = np.clip(col * 255.0, 0, 255).astype(np.uint8)
    img[~etendu] = fond
    return Image.fromarray(img, "RGB")


def feuille(teinte, carte, pos, nrm, maille, eclat=(1.0, 0.93, 0.70), contraste=1.0):
    """Feuille isolante froissée de la teinte donnée."""
    ombre, reflet = plis(carte, pos, nrm, maille)
    ombre = 1.0 + (ombre - 1.0) * contraste
    col = np.asarray(teinte, np.float64) * ombre[..., None]
    return col * (1 - 0.6 * reflet[..., None]) + np.asarray(eclat) * (0.6 * reflet[..., None])


def peindre_descente(pos_buf, nrm_buf):
    """Étage de descente : feuille dorée (Kapton) froissée, dessous en feuille noire,
    marquage « UNITED STATES » sur la face avant."""
    valide = ~np.isnan(pos_buf[..., 0])
    pos = np.nan_to_num(pos_buf)
    nrm = np.nan_to_num(nrm_buf)
    px, py, pz = pos[..., 0], pos[..., 1], pos[..., 2]
    or_ = carte_normales("foil002_normal.jpg")
    argent = carte_normales("foil003_normal.jpg")
    # Plaques de feuille : teinte un peu différente de l'une à l'autre (feuilles posées
    # par morceaux), du doré clair à l'ambre.
    plaque = _hash(np.floor(px / 0.7 + 3 * np.floor(pz / 0.9)), np.floor(py / 0.6), 4)
    teinte = np.stack([0.80 + 0.10 * plaque, 0.56 + 0.10 * plaque, 0.16 + 0.08 * plaque], axis=-1)
    col = feuille(teinte, or_, pos, nrm, 1.2)
    # Dessous et faces tournées vers le bas : feuille noire (H-film) aux reflets gris.
    dessous = nrm[..., 1] < -0.55
    noir = feuille((0.07, 0.07, 0.075), argent, pos, nrm, 1.2, eclat=(0.55, 0.55, 0.58), contraste=1.4)
    col[dessous] = noir[dessous]
    # Marquage sur la face avant.
    etiq = valide & (pz > 1.45) & (np.abs(px) < 1.15) & (-0.35 < py) & (py < 0.55) & (nrm[..., 2] > 0.35)
    if etiq.any():
        tw, th = 1024, 96
        timg = Image.new("L", (tw, th), 0)
        dessin = ImageDraw.Draw(timg)
        try:
            police = ImageFont.truetype(FONT, 62)
        except OSError:
            police = ImageFont.load_default()
        texte = "UNITED STATES"
        largeur = dessin.textlength(texte, font=police)
        dessin.text(((tw - largeur) / 2, 12), texte, font=police, fill=255)
        tb = np.asarray(timg, np.float32) / 255.0
        du = np.clip((px[etiq] + 1.0) / 2.0, 0, 0.9999)
        dv = np.clip((0.34 - py[etiq]) / 0.56, 0, 0.9999)
        alpha = tb[(dv * th).astype(int), (du * tw).astype(int)][:, None]
        col[etiq] = col[etiq] * (1 - alpha) + np.array([0.10, 0.09, 0.08]) * alpha
    return dilater(col, valide, (150, 105, 40))


def peindre_pieds(pos_buf, nrm_buf):
    """Jambes enveloppées de feuille dorée plus sombre ; patins en feuille argentée."""
    valide = ~np.isnan(pos_buf[..., 0])
    pos = np.nan_to_num(pos_buf)
    nrm = np.nan_to_num(nrm_buf)
    py = pos[..., 1]
    or_ = carte_normales("foil002_normal.jpg")
    argent = carte_normales("foil003_normal.jpg")
    col = feuille((0.72, 0.50, 0.15), or_, pos, nrm, 0.8)
    patins = py < -1.95
    alu = feuille((0.70, 0.70, 0.72), argent, pos, nrm, 0.9, eclat=(1.0, 1.0, 1.0))
    col[patins] = alu[patins]
    return dilater(col, valide, (130, 95, 40))


def peindre_montee(pos_buf, nrm_buf):
    """Étage de remontée : panneaux d'aluminium gris clair anodisé, joints et rivets ;
    capot du moteur et dessus en feuille noire."""
    valide = ~np.isnan(pos_buf[..., 0])
    pos = np.nan_to_num(pos_buf)
    nrm = np.nan_to_num(nrm_buf)
    px, py, pz = pos[..., 0], pos[..., 1], pos[..., 2]
    nx, ny = nrm[..., 0], nrm[..., 1]
    r = np.hypot(px, pz)
    az = np.arctan2(pz, px)
    base = fbm(px * 3.0, pz * 3.0, 0.5, 3, 12)
    alu = np.stack([0.74 + 0.05 * (base - 0.5), 0.735 + 0.05 * (base - 0.5),
                    0.71 + 0.05 * (base - 0.5)], axis=-1)
    ring = np.abs(py / 0.62 - np.round(py / 0.62)) * 0.62
    arc = np.abs((az * r) / 0.75 - np.round((az * r) / 0.75)) * 0.75
    d = np.minimum(ring, arc)
    joint = np.clip(1.0 - d / 0.014, 0, 1)
    alu *= (1.0 - 0.20 * joint)[..., None]
    pi, pj = np.floor(py / 0.62), np.floor((az * r) / 0.75)
    alu *= (0.96 + 0.07 * _hash(pi, pj, 9))[..., None]
    alu[(np.abs(nx) > 0.6) & (py > 1.2)] *= 0.94
    col = alu
    # Dessus du capot et du tunnel : feuille noire.
    argent = carte_normales("foil003_normal.jpg")
    noir = feuille((0.08, 0.08, 0.085), argent, pos, nrm, 1.0, eclat=(0.5, 0.5, 0.52), contraste=1.3)
    capot = (ny > 0.75) & (py > 4.05) & (r < 0.75)
    col[capot] = noir[capot]
    # Bas de l'étage (au-dessus du plan de séparation) : feuille argentée.
    bas = py < 1.25
    alu_f = feuille((0.62, 0.62, 0.64), argent, pos, nrm, 1.0, eclat=(1.0, 1.0, 1.0))
    col[bas] = alu_f[bas]
    crasse = fbm(px * 1.5, py * 1.5, 0.9, 3, 21)
    col *= (1.0 - 0.06 * np.clip(crasse - 0.45, 0, 1))[..., None]
    return dilater(col, valide, (150, 150, 145))


PEINTRES = {
    # nom du groupe : (peintre, fini dans le jeu)
    "LM_Montee": (peindre_montee, "paint"),
    "LM_Descente": (peindre_descente, "metal"),
    "LM_Pieds": (peindre_pieds, "metal"),
}


def ecrire_glb(path, morceaux):
    """morceaux : [(nom, pos, nrm, uv, idx, image, fini)] → un matériau texturé par groupe."""
    sys.path.insert(0, str(ROOT / "tools" / "navette"))
    import glb
    mesh = glb.Mesh()
    for nom, pos, nrm, uv, idx, image, fini in morceaux:
        mat = glb.Material(nom, (1.0, 1.0, 1.0), image=image.resize((1024, 1024), Image.LANCZOS),
                           metallic=0.9 if fini == "metal" else 0.0, roughness=0.45 if fini == "metal" else 0.6,
                           finish=fini)
        mesh.add(mat, pos, nrm, uv, idx)
    mesh.write(str(path), name="apollo_lm")


def main():
    if len(sys.argv) == 3 and sys.argv[1] == "--check":
        doc, _, _ = lire_glb(Path(sys.argv[2]))
        noms = {m.get("name") for m in doc.get("materials", [])}
        raise SystemExit(0 if doc.get("images") and set(PEINTRES) <= noms else 1)
    if len(sys.argv) not in (2, 3):
        raise SystemExit(__doc__)
    src = Path(sys.argv[1])
    dst = Path(sys.argv[2]) if len(sys.argv) == 3 else src
    with tempfile.TemporaryDirectory() as tmp:
        brut = Path(tmp) / "lm_uv.glb"
        print(f"[LM] dépliage Blender de {src.name}…")
        unwrap(src, brut)
        doc, acc, world = lire_glb(brut)
        morceaux = []
        for nom, (pos, nrm, uv, idx) in groupes(doc, acc, world).items():
            peintre, fini = PEINTRES[nom]
            print(f"[LM] {nom} : {len(pos)} sommets, {len(idx)} triangles")
            pos_buf, nrm_buf = rasteriser(pos, nrm, uv, idx)
            image = peintre(pos_buf, nrm_buf)
            morceaux.append((nom, pos, nrm, uv, idx, image, fini))
        ecrire_glb(dst, morceaux)
        print(f"[LM] écrit {dst} ({dst.stat().st_size / 1e6:.1f} Mo)")


if __name__ == "__main__":
    main()


#!/usr/bin/env python3
"""Peint les textures du module lunaire Apollo (NINATOR, Sketchfab, CC BY 4.0).

    tools/apollo/texturer_lm.py data/models/apollo_new/apollo_lm.glb [sortie.glb]

Le modèle n'a qu'un matériau gris et pas de vraies textures. Blender (5.x) joint
les deux maillages et les déplie (smart UV project, îlots disjoints) ; ce script
cuit ensuite une planche 2048² en projetant chaque texel sur la position 3D :
étage de descente en feuille d'or, étage de remontée en panneaux clairs, pieds,
porche et échelle métalliques, et le marquage « UNITED STATES » de la face avant.
Le GLB final est écrit dans le repère du jeu (mètres, +Y en haut), matériau unique.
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
FONT = "/usr/share/fonts/liberation/LiberationSans-Bold.ttf"

BLENDER_UNWRAP = r'''
import bpy, sys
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
bpy.ops.object.mode_set(mode='EDIT')
bpy.ops.mesh.select_all(action='SELECT')
bpy.ops.uv.smart_project(angle_limit=1.1519, island_margin=0.0015,
                         area_weight=0.0, correct_aspect=True, scale_to_bounds=False)
bpy.ops.object.mode_set(mode='OBJECT')
bpy.ops.export_scene.gltf(filepath=dst, export_format='GLB', export_apply=False, export_yup=True)
'''


def unwrap(src, dst):
    blender = os.environ.get("BLENDER") or shutil.which("blender")
    if not blender:
        raise SystemExit("Blender 5.x est requis (BLENDER=/chemin/blender).")
    with tempfile.NamedTemporaryFile("w", suffix=".py", delete=False) as f:
        f.write(BLENDER_UNWRAP)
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


def positions_et_normales(doc, acc, world):
    pos, nrm, uv, idx = [], [], [], []
    offset = 0
    for mesh_index, mesh in enumerate(doc["meshes"]):
        for prim in mesh["primitives"]:
            p = acc(prim["attributes"]["POSITION"])
            n = acc(prim["attributes"]["NORMAL"])
            t = acc(prim["attributes"]["TEXCOORD_0"])
            i = acc(prim["indices"]).astype(np.int64).ravel().reshape(-1, 3)
            m = world[mesh_index]
            pos.append((np.c_[p, np.ones(len(p))] @ m.T)[:, :3])
            nrm.append((np.c_[n, np.zeros(len(n))] @ m.T)[:, :3])
            uv.append(t)
            idx.append(i + offset)
            offset += len(p)
    return np.vstack(pos), np.vstack(nrm), np.vstack(uv), np.vstack(idx)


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


def peindre(pos_buf, nrm_buf, size=SIZE):
    valide = ~np.isnan(pos_buf[..., 0])
    px, py, pz = pos_buf[..., 0], pos_buf[..., 1], pos_buf[..., 2]
    nx, ny, nz = nrm_buf[..., 0], nrm_buf[..., 1], nrm_buf[..., 2]
    r = np.hypot(px, pz)
    az = np.arctan2(pz, px)
    col = np.zeros((size, size, 3), np.float64)
    col[:] = (0.45, 0.42, 0.36)
    sep = 0.98
    descente = valide & (py < sep)
    montee = valide & (py >= sep)

    amb = fbm(px * 4.0, pz * 4.0, 0.35, 4, 3) + 0.6 * fbm(px * 4.0, py * 4.0, 0.18, 3, 8)
    amb = np.clip(amb - 0.5, -1, 1)
    or_ = np.stack([0.86 + 0.20 * amb, 0.64 + 0.16 * amb, 0.24 + 0.10 * amb], axis=-1)
    ring = np.abs(py / 0.55 - np.round(py / 0.55)) * 0.55
    arc = np.abs((az * r) / 0.60 - np.round((az * r) / 0.60)) * 0.60
    d = np.minimum(ring, arc)
    joint = np.clip(1.0 - d / 0.012, 0, 1)
    or_ *= (1.0 - 0.26 * joint)[..., None]
    pi, pj = np.floor(py / 0.55), np.floor((az * r) / 0.60)
    or_ *= (0.94 + 0.10 * _hash(pi, pj, 5))[..., None]
    or_ *= (1.0 - 0.16 * np.clip((0.1 - py) / 2.0, 0, 1))[..., None]
    col[descente] = or_[descente]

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
    alu[(ny > 0.75) & (py > 4.05) & (r < 0.75)] = (0.18, 0.18, 0.19)
    col[montee] = alu[montee]

    pieds = valide & (r > 3.55) & (py < 1.2)
    col[pieds] = np.stack([0.62 + 0.05 * (base[pieds] - 0.5)] * 3, axis=-1)
    porche = valide & (pz > 2.25) & (0.45 < py) & (py < 1.35)
    col[porche] = np.stack([0.52 + 0.06 * (base[porche] - 0.5)] * 3, axis=-1)

    # « UNITED STATES » sur la face avant de l'étage de descente.
    etiq = valide & (pz > 1.45) & (np.abs(px) < 1.15) & (-0.35 < py) & (py < 0.55) & (nz > 0.35)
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
        encre = np.stack([0.16, 0.15, 0.13], axis=-1)
        col[etiq] = col[etiq] * (1 - alpha) + encre * alpha

    crasse = fbm(px * 1.5, py * 1.5, 0.9, 3, 21)
    col *= (1.0 - 0.06 * np.clip(crasse - 0.45, 0, 1))[..., None]

    # Dilatation dans les marges : pas de couture sombre au filtrage.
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
    img[~etendu] = (72, 66, 54)
    return Image.fromarray(img, "RGB")


def ecrire_glb(path, pos, nrm, uv, idx, image):
    sys.path.insert(0, str(ROOT / "tools" / "navette"))
    import glb
    mesh = glb.Mesh()
    mat = glb.Material("LM Apollo", (1.0, 1.0, 1.0), image=image.resize((1024, 1024), Image.LANCZOS),
                       metallic=0.0, roughness=0.6, finish="paint")
    mesh.add(mat, pos, nrm, uv, idx)
    mesh.write(str(path), name="apollo_lm")


def main():
    if len(sys.argv) == 3 and sys.argv[1] == "--check":
        doc, _, _ = lire_glb(Path(sys.argv[2]))
        raise SystemExit(0 if doc.get("images") else 1)
    if len(sys.argv) not in (2, 3):
        raise SystemExit(__doc__)
    src = Path(sys.argv[1])
    dst = Path(sys.argv[2]) if len(sys.argv) == 3 else src
    with tempfile.TemporaryDirectory() as tmp:
        brut = Path(tmp) / "lm_uv.glb"
        print(f"[LM] dépliage Blender de {src.name}…")
        unwrap(src, brut)
        doc, acc, world = lire_glb(brut)
        pos, nrm, uv, idx = positions_et_normales(doc, acc, world)
        print(f"[LM] {len(pos)} sommets, {len(idx)} triangles")
        pos_buf, nrm_buf = rasteriser(pos, nrm, uv, idx)
        image = peindre(pos_buf, nrm_buf)
        ecrire_glb(dst, pos, nrm, uv, idx, image)
        print(f"[LM] écrit {dst} ({dst.stat().st_size / 1e6:.1f} Mo)")


if __name__ == "__main__":
    main()


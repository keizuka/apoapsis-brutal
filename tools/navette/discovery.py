"""Orbiteur Discovery (OV-103) numérisé par le Smithsonian, converti pour le jeu.

    python3 tools/navette/discovery.py archive.zip [dossier]   # défaut : data/models/navette

L'archive est celle du site du Smithsonian (orbiter-space-shuttle-ov-103-discovery.zip,
« Low resolution 3D mesh » : 150 000 faces, texture 4096²), domaine public (CC0) :
https://3d.si.edu/object/3d/orbiter-space-shuttle-ov-103-discovery:d8c636ce-4ebc-11ea-b77f-2e728ce88125

Conversion :
- repère : la numérisation a +Y en haut, +Z vers le nez ; elle repose sur ses trains,
  cabrée de 2,41° (mesuré sur la ligne des portes de soute) : redressée, puis passée au
  repère du jeu (+X tribord, +Y nez, +Z dessus), nez à Y 8,19 et dessus des portes de
  soute à Z 2,57 comme le plan « navette » ;
- trains d'atterrissage : sortis au musée, retirés (les pièces gear_lourd du jeu les
  remplacent, rentrables) ;
- texture : le jeu range les textures en couches de 1024² ; la 4096² est découpée en
  4 × 4 tuiles (chacune avec 2 % de marge sur ses voisines), chaque triangle prend la
  tuile de son centre : la netteté d'origine est gardée.
"""
import io
import json
import math
import os
import struct
import sys
import zipfile

import numpy as np
from PIL import Image

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from glb import Material, Mesh  # noqa: E402

PITCH = math.radians(2.415)
NOSE_Y = 8.19
BAY_TOP_Z = 2.57
BAY_TOP_SCAN = 0.818  # dessus des portes, une fois redressé
TILES = 4
MARGIN = 0.02

# Trains retirés : boîtes (repère du jeu) sous le ventre.
GEAR_BOXES = [
    ((-0.9, 3.4, -9.0), (0.9, 6.2, -3.88)),     # avant
    ((2.0, -17.6, -9.0), (5.2, -11.6, -3.96)),  # principal tribord
    ((-5.2, -17.6, -9.0), (-2.0, -11.6, -3.96)),  # principal bâbord
]


def load(archive):
    outer = zipfile.ZipFile(archive)
    inner_name = next(n for n in outer.namelist() if n.endswith(".zip"))
    inner = zipfile.ZipFile(io.BytesIO(outer.read(inner_name)))
    names = inner.namelist()
    gltf_name = next(n for n in names if n.endswith(".gltf"))
    j = json.loads(inner.read(gltf_name))
    base = os.path.dirname(gltf_name)
    buf = inner.read(os.path.join(base, j["buffers"][0]["uri"]))
    image = Image.open(io.BytesIO(inner.read(next(n for n in names if n.endswith("-diffuse.jpg"))))).convert("RGB")

    def acc(i, n, dt):
        a = j["accessors"][i]
        v = j["bufferViews"][a["bufferView"]]
        return np.frombuffer(buf, dt, a["count"] * n, v.get("byteOffset", 0) + a.get("byteOffset", 0)).reshape(-1, n)

    prim = j["meshes"][0]["primitives"][0]
    pos = acc(prim["attributes"]["POSITION"], 3, np.float32).astype(float)
    nrm = acc(prim["attributes"]["NORMAL"], 3, np.float32).astype(float)
    uv = acc(prim["attributes"]["TEXCOORD_0"], 2, np.float32).astype(float)
    a = j["accessors"][prim["indices"]]
    dt = {5125: np.uint32, 5123: np.uint16}[a["componentType"]]
    idx = acc(prim["indices"], 1, dt).reshape(-1, 3).astype(np.int64)
    return pos, nrm, uv, idx, image


def to_game(v, translate=True):
    """Numérisation → repère du jeu (rotation propre : pas de miroir)."""
    x, y, z = v[:, 0], v[:, 1], v[:, 2]
    c, s = math.cos(PITCH), math.sin(PITCH)
    y2 = y * c - z * s
    z2 = y * s + z * c
    out = np.stack([-x, z2, y2], 1)
    return out


def main():
    archive = sys.argv[1]
    root = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
    out_dir = sys.argv[2] if len(sys.argv) > 2 else os.path.join(root, "data", "models", "navette")
    os.makedirs(out_dir, exist_ok=True)
    pos, nrm, uv, idx, image = load(archive)

    G = to_game(pos)
    G[:, 2] += BAY_TOP_Z - BAY_TOP_SCAN
    G[:, 1] += NOSE_Y - G[:, 1].max()
    N = to_game(nrm)

    # Trains retirés.
    centroid = G[idx].mean(1)
    keep = np.ones(len(idx), bool)
    for lo, hi in GEAR_BOXES:
        inside = np.all((centroid >= lo) & (centroid <= hi), axis=1)
        keep &= ~inside
    print(f"[discovery] trains : {np.count_nonzero(~keep)} triangles retirés sur {len(idx)}")
    idx = idx[keep]

    # Tuiles de texture.
    W, H = image.size
    tile_px = W // TILES
    m_px = int(round(tile_px * MARGIN))
    mesh = Mesh()
    tcent = uv[idx].mean(1)
    tu = np.clip((tcent[:, 0] * TILES).astype(int), 0, TILES - 1)
    tv = np.clip((tcent[:, 1] * TILES).astype(int), 0, TILES - 1)
    for i in range(TILES):
        for k in range(TILES):
            sel = (tu == i) & (tv == k)
            if not sel.any():
                continue
            box = (max(i * tile_px - m_px, 0), max(k * tile_px - m_px, 0),
                   min((i + 1) * tile_px + m_px, W), min((k + 1) * tile_px + m_px, H))
            tile = image.crop(box).resize((1024, 1024), Image.LANCZOS)
            tris = idx[sel]
            used, inverse = np.unique(tris.ravel(), return_inverse=True)
            t_uv = uv[used].copy()
            t_uv[:, 0] = (t_uv[:, 0] * W - box[0]) / (box[2] - box[0])
            t_uv[:, 1] = (t_uv[:, 1] * H - box[1]) / (box[3] - box[1])
            mat = Material(f"discovery_{i}{k}", image=tile, roughness=0.8)
            mesh.add(mat, G[used], N[used], t_uv, inverse.reshape(-1, 3))
    path = os.path.join(out_dir, "discovery.glb")
    mesh.write(path, "discovery")
    print(f"[discovery] {path} : {len(G)} sommets, {len(idx)} triangles")


if __name__ == "__main__":
    main()

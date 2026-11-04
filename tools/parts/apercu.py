#!/usr/bin/env python3
"""Planche de contrôle des modèles procéduraux : aperçu 3/4 de chaque GLB.

Rendu logiciel (projection orthographique + peintre) pour vérifier la géométrie
sans lancer le jeu : une case par pièce, nom en légende.

    tools/parts/apercu.py [sortie.png] [filtre]
"""
import json
import math
import struct
import sys
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parents[2]
SRC = ROOT / "data" / "models" / "proc"


def load_glb(path):
    data = path.read_bytes()
    jlen = struct.unpack_from("<I", data, 12)[0]
    doc = json.loads(data[20:20 + jlen])
    bin_off = 20 + jlen + 8
    binary = data[bin_off:]
    prims = []
    for mesh in doc.get("meshes", []):
        for prim in mesh.get("primitives", []):
            attrs = prim["attributes"]
            def acc(i, n):
                a = doc["accessors"][i]
                v = doc["bufferViews"][a["bufferView"]]
                off = v.get("byteOffset", 0) + a.get("byteOffset", 0)
                dtype = {5126: np.float32, 5125: np.uint32, 5123: np.uint16, 5121: np.uint8}[a["componentType"]]
                arr = np.frombuffer(binary, dtype=dtype, count=a["count"] * n, offset=off)
                return arr.reshape(-1, n).astype(np.float64 if dtype == np.float32 else np.int64)
            pos = acc(attrs["POSITION"], 3)
            nrm = acc(attrs["NORMAL"], 3) if "NORMAL" in attrs else None
            idx = acc(prim["indices"], 1).reshape(-1) if "indices" in prim else np.arange(len(pos))
            mat = doc["materials"][prim.get("material", 0)] if "materials" in doc else {}
            col = mat.get("pbrMetallicRoughness", {}).get("baseColorFactor", [1, 1, 1])[:3]
            prims.append((pos, nrm, idx.reshape(-1, 3), np.array(col, float)))
    return prims


def render(prims, size=(190, 200), eye=(0.85, 0.35, 0.55)):
    w, h = size
    eye = np.array(eye, float); eye /= np.linalg.norm(eye)
    fwd = -eye
    right = np.cross(np.array([0.0, 1.0, 0.0]), fwd)
    if np.linalg.norm(right) < 1e-6:
        right = np.array([1.0, 0.0, 0.0])
    right /= np.linalg.norm(right)
    up = np.cross(fwd, right)
    light = np.array([0.5, 0.8, 0.6]); light /= np.linalg.norm(light)
    allpos = np.concatenate([p[0] for p in prims]) if prims else np.zeros((1, 3))
    lo, hi = allpos.min(0), allpos.max(0)
    center = (lo + hi) / 2
    extent = max(hi - lo) or 1.0
    img = Image.new("RGB", (w, h), (26, 30, 36))
    draw = ImageDraw.Draw(img)
    tris = []
    for pos, nrm, idx, col in prims:
        a = pos[idx[:, 0]] - center
        b = pos[idx[:, 1]] - center
        c = pos[idx[:, 2]] - center
        n = np.cross(b - a, c - a)
        ln = np.linalg.norm(n, axis=1, keepdims=True)
        n = np.divide(n, np.maximum(ln, 1e-12))
        depth = (a + b + c) @ fwd / 3
        shade = np.clip(0.30 + 0.70 * np.abs(n @ light), 0.0, 1.35)
        for k in range(len(idx)):
            tris.append((depth[k], a[k], b[k], c[k],
                         tuple(np.clip(np.array(col) * shade[k] * 255, 0, 255).astype(int))))
    tris.sort(key=lambda t: -t[0])
    scale = min(w, h) * 0.82 / extent
    for _, a, b, c, col in tris:
        pts = []
        for q in (a, b, c):
            x = q @ right * scale + w / 2
            y = -q @ up * scale + h / 2
            pts.append((x, y))
        draw.polygon(pts, fill=col, outline=col)
    return img


def main():
    out = Path(sys.argv[1]) if len(sys.argv) > 1 else Path("/tmp/planche_pieces.png")
    only = sys.argv[2] if len(sys.argv) > 2 else ""
    files = sorted(p for p in SRC.glob("*.glb") if only in p.stem)
    cols = 13
    cw, ch = 190, 216
    rows = (len(files) + cols - 1) // cols
    sheet = Image.new("RGB", (cols * cw, rows * ch), (18, 20, 24))
    font = ImageFont.load_default()
    for i, path in enumerate(files):
        prims = load_glb(path)
        tile = render(prims)
        x, y = (i % cols) * cw, (i // cols) * ch
        sheet.paste(tile, (x, y))
        name = path.stem.replace("fasa_", "").replace("fasaapallolt", "fasa_apollo_")[:30]
        ImageDraw.Draw(sheet).text((x + 4, y + 200), name, fill=(200, 205, 210), font=font)
    sheet.save(out)
    print(out, sheet.size, len(files), "modèles")


if __name__ == "__main__":
    main()

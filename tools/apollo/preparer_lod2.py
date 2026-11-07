#!/usr/bin/env python3
"""Prepare un export GLB d'apollo_cm_mdc pour le jeu.

Le projet apollo_cm_mdc exporte en Y-up (glTF standard) avec un nœud par pièce et
des transformations sur les attaches d'amarrage. Les outils de coque du jeu
(deplier_coque.py, texturer_coque.py) travaillent dans l'ancien repère du scan :
Z = axe long, nez vers -Z, bouclier vers +Z.

Ce script :
  1. cuit les transformations des nœuds dans les sommets ;
  2. tourne le modèle dans l'ancien repère : (x, y, z) -> (x, z, 0.97 - y) ;
  3. retire les primitives d'équipement de cabine (plaques grises) ;
  4. place le maillage Hull en premier et sa coque en première primitive ;
  5. réécrit le GLB.

    python3 tools/apollo/preparer_lod2.py entree.glb sortie.glb
"""
import math
import sys
from pathlib import Path

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
from deplier_coque import Glb  # noqa: E402

CABINE = ("straps_mat", "quad_front_sm_parts", "divider_", "cloth_", "cables_mat",
          "buckets_mat", "alu_main_parts", "green_ano_parts")

# Le bouclier est à y = 0.44 dans l'export ; z = -y le place à -0.44, la
# référence des anciens modèles (bas de coque).
DECALAGE_Z = 0.0


def quat_rotate(q, v):
    x, y, z, w = q
    v = np.asarray(v, np.float64)
    t = 2.0 * np.cross(np.array([x, y, z]), v)
    return v + w * t + np.cross(np.array([x, y, z]), t)


def points(glb, index):
    acc = glb.json["accessors"][index]
    vue = glb.json["bufferViews"][acc["bufferView"]]
    fmt = {5126: "f", 5123: "H", 5125: "I"}[acc["componentType"]]
    n = {"VEC2": 2, "VEC3": 3, "SCALAR": 1}[acc["type"]]
    depart = vue.get("byteOffset", 0) + acc.get("byteOffset", 0)
    arr = np.frombuffer(glb.bin, dtype=np.dtype(fmt).newbyteorder("<"),
                        count=acc["count"] * n, offset=depart)
    return arr.reshape(-1, n).copy()


def nouvelle_vue(glb, arr):
    """Ajoute un bloc binaire et renvoie l'index d'accesseur."""
    while len(glb.bin) % 4:
        glb.bin += b"\0"
    depart = len(glb.bin)
    donnees = arr.astype("<f4").tobytes()
    glb.bin += donnees
    glb.json["bufferViews"].append(
        {"buffer": 0, "byteOffset": depart, "byteLength": len(donnees)})
    vue = len(glb.json["bufferViews"]) - 1
    kind = "VEC3" if arr.shape[1] == 3 else "VEC2"
    acc = {"bufferView": vue, "componentType": 5126, "count": int(arr.shape[0]),
           "type": kind}
    if kind == "VEC3":
        acc["min"] = [float(x) for x in arr.min(axis=0)]
        acc["max"] = [float(x) for x in arr.max(axis=0)]
    glb.json["accessors"].append(acc)
    return len(glb.json["accessors"]) - 1


def main():
    entree, sortie = sys.argv[1], sys.argv[2]
    glb = Glb(entree)
    racine = glb.json

    # 1. Transformations des nœuds, cuites dans les maillages.
    for noeud in racine["nodes"]:
        if "mesh" not in noeud:
            continue
        t = np.array(noeud.get("translation", [0.0, 0.0, 0.0]), np.float64)
        q = noeud.get("rotation")
        mesh = racine["meshes"][noeud["mesh"]]
        for prim in mesh["primitives"]:
            attrs = prim["attributes"]
            pos = points(glb, attrs["POSITION"]).astype(np.float64)
            if q is not None:
                pos = np.array([quat_rotate(q, p) for p in pos]) + t
            else:
                pos = pos + t
            attrs["POSITION"] = nouvelle_vue(glb, pos)
            if "NORMAL" in attrs:
                nor = points(glb, attrs["NORMAL"]).astype(np.float64)
                if q is not None:
                    nor = np.array([quat_rotate(q, n) for n in nor])
                attrs["NORMAL"] = nouvelle_vue(glb, nor)
        noeud.pop("translation", None)
        noeud.pop("rotation", None)
        noeud.pop("matrix", None)
        noeud.pop("scale", None)

    # 2. Repère du jeu : (x, y, z) -> (x, z, decalage - y).
    for mesh in racine["meshes"]:
        for prim in mesh["primitives"]:
            attrs = prim["attributes"]
            pos = points(glb, attrs["POSITION"]).astype(np.float64)
            pos = np.stack([pos[:, 0], pos[:, 2], DECALAGE_Z - pos[:, 1]], -1)
            attrs["POSITION"] = nouvelle_vue(glb, pos)
            if "NORMAL" in attrs:
                nor = points(glb, attrs["NORMAL"]).astype(np.float64)
                nor = np.stack([nor[:, 0], nor[:, 2], -nor[:, 1]], -1)
                attrs["NORMAL"] = nouvelle_vue(glb, nor)

    # 3. Équipement de cabine retiré (plaques grises vues de l'extérieur).
    noms = [m["name"] for m in racine["materials"]]
    retires = 0
    for mesh in racine["meshes"]:
        avant = len(mesh["primitives"])
        mesh["primitives"] = [p for p in mesh["primitives"]
                              if "material" not in p
                              or not any(k in noms[p["material"]] for k in CABINE)]
        retires += avant - len(mesh["primitives"])
    print("   cabine retiree :", retires, "primitives")

    # 4. La coque d'abord : meshes[0] = Hull, primitive 0 = Extérieur.
    index_hull = next(i for i, m in enumerate(racine["meshes"]) if m.get("name") == "Hull")
    hull = racine["meshes"][index_hull]
    ext = [p for p in hull["primitives"]
           if noms[p["material"]].startswith(("Exterior.", "outershell_mat"))]
    hull["primitives"] = ext + [p for p in hull["primitives"] if p not in ext]
    ordre = [index_hull] + [i for i in range(len(racine["meshes"])) if i != index_hull]
    remap = {ancien: nouveau for nouveau, ancien in enumerate(ordre)}
    racine["meshes"] = [racine["meshes"][i] for i in ordre]
    for noeud in racine["nodes"]:
        if "mesh" in noeud:
            noeud["mesh"] = remap[noeud["mesh"]]

    glb.ecrire(sortie)
    print("   ecrit :", sortie, "(%d Ko)" % (Path(sortie).stat().st_size // 1024))


if __name__ == "__main__":
    main()

"""Remplace le dépliage du scan (photogrammétrie, îlots qui se chevauchent) par un
dépliage cylindrique propre : u = azimut (0..1), v = hauteur (0 au nez, 1 au bouclier).

Les sommets sont recopiés par coin de triangle pour que la couture d'azimut ne
déchire pas la texture. À lancer avant tools/apollo/texturer_coque.py.

    python3 tools/apollo/deplier_coque.py data/models/apollo/cm_bloc2_propre.glb
"""
import json
import math
import struct
import sys

import numpy as np


class Glb:
    def __init__(self, chemin):
        brut = open(chemin, "rb").read()
        _, _, longueur = struct.unpack("<III", brut[:12])
        offset, self.json, self.bin = 12, None, b""
        while offset < longueur:
            taille, type_ = struct.unpack("<II", brut[offset:offset + 8])
            donnees = brut[offset + 8:offset + 8 + taille]
            if type_ == 0x4E4F534A:
                self.json = json.loads(donnees)
            elif type_ == 0x004E4942:
                self.bin = donnees
            offset += 8 + taille + (-taille % 4)

    def lire(self, index):
        acc = self.json["accessors"][index]
        vue = self.json["bufferViews"][acc["bufferView"]]
        n = {"VEC2": 2, "VEC3": 3, "SCALAR": 1}[acc["type"]]
        fmt = {5126: "f", 5123: "H", 5125: "I"}[acc["componentType"]]
        depart = vue.get("byteOffset", 0) + acc.get("byteOffset", 0)
        arr = np.frombuffer(self.bin, dtype=np.dtype(fmt).newbyteorder("<"),
                            count=acc["count"] * n, offset=depart)
        return arr.reshape(-1, n)

    def ajouter(self, donnees, cible):
        """Ajoute un bloc binaire aligné de 4 octets et renvoie sa bufferView."""
        while len(self.bin) % 4:
            self.bin += b"\0"
        depart = len(self.bin)
        self.bin = self.bin + donnees
        self.json["bufferViews"].append(
            {"buffer": 0, "byteOffset": depart, "byteLength": len(donnees)})
        return len(self.json["bufferViews"]) - 1

    def ecrire(self, chemin):
        self.json["buffers"] = [{"byteLength": len(self.bin)}]
        js = json.dumps(self.json, separators=(",", ":")).encode()
        js += b" " * (-len(js) % 4)
        binaire = bytes(self.bin)
        while len(binaire) % 4:
            binaire += b"\0"
        entete = struct.pack("<III", 0x46546C67, 2,
                             12 + 8 + len(js) + 8 + len(binaire))
        with open(chemin, "wb") as f:
            f.write(entete)
            f.write(struct.pack("<II", len(js), 0x4E4F534A)); f.write(js)
            f.write(struct.pack("<II", len(binaire), 0x004E4942)); f.write(binaire)


def main():
    chemin = sys.argv[1]
    glb = Glb(chemin)
    prim = glb.json["meshes"][0]["primitives"][0]
    pos = glb.lire(prim["attributes"]["POSITION"])
    nor = glb.lire(prim["attributes"]["NORMAL"])
    idx = glb.lire(prim["indices"]).ravel().astype(np.int64)

    x, y, z = pos[:, 0], pos[:, 1], pos[:, 2]
    u = np.arctan2(y, x) / (2 * math.pi) + 0.5
    zmin, zmax = z.min(), z.max()
    v = (z - zmin) / (zmax - zmin)

    coins = idx.reshape(-1, 3)
    uc = u[coins]
    # couture : les u d'un triangle restent groupés autour de leur moyenne
    ecart = uc.max(axis=1) - uc.min(axis=1)
    decalage = (ecart > 0.5).astype(np.float64)
    uc = uc + decalage[:, None] * np.where(uc < 0.5, 1.0, 0.0)

    n_tris = len(coins)
    nouvelles_pos = pos[coins].reshape(-1, 3).astype(np.float32)
    nouvelles_nor = nor[coins].reshape(-1, 3).astype(np.float32)
    nouvelles_uv = np.stack([uc.reshape(-1), v[coins].reshape(-1)], -1).astype(np.float32)
    nouveaux_idx = np.arange(n_tris * 3, dtype=np.uint32)

    def accesseur(tableau, type_, cible):
        vue = glb.ajouter(tableau.tobytes(), cible)
        composantes = {"VEC2": 2, "VEC3": 3, "SCALAR": 1}[type_]
        acc = {"bufferView": vue, "componentType": 5126 if tableau.dtype == np.float32 else 5125,
               "count": len(tableau), "type": type_}
        if type_ in ("VEC2", "VEC3"):
            acc["min"] = tableau.min(axis=0).tolist()
            acc["max"] = tableau.max(axis=0).tolist()
        glb.json["accessors"].append(acc)
        return len(glb.json["accessors"]) - 1

    prim["attributes"]["POSITION"] = accesseur(nouvelles_pos, "VEC3", 34962)
    prim["attributes"]["NORMAL"] = accesseur(nouvelles_nor, "VEC3", 34962)
    prim["attributes"]["TEXCOORD_0"] = accesseur(nouvelles_uv, "VEC2", 34962)
    prim["indices"] = accesseur(nouveaux_idx, "SCALAR", 34963)

    glb.ecrire(chemin)
    print("   %d triangles, %d sommets ; u 0..1 (azimut), v 0..1 (nez -> bouclier)"
          % (n_tris, len(nouvelles_pos)))
    print("   ecrit :", chemin)


if __name__ == "__main__":
    main()

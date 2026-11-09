"""Peint l'atlas de la coque Apollo (scan Bloc II) et l'écrit dans le GLB.

Remplacé depuis la version 0.46 (données 32) par tools/apollo/coque_scan.py : la coque
propre reprend les textures du scan, éclaircies. Gardé pour l'aspect Mylar.

Le scan du Smithsonian arrive en blanc uni (matériau « Exterior.CleanWhite », sans
image). Le dépliage d'origine (photogrammétrie) est fait d'îlots qui se chevauchent :
le script suppose donc le dépliage cylindrique de tools/apollo/deplier_coque.py
(u = azimut, v = hauteur, 0 au nez, 1 au bouclier) et peint l'image texel par texel :

- flanc : ruban d'aluminium Mylar (aspect d'un CM Bloc II en vol), posé en bandes
  de ≈ 25 cm aux reflets inégaux, froissé, joints de tôle tous les 0,9 m et 20° (fini
  « paint » : le fini « metal » du jeu s'éclaire surtout par l'environnement, noir dans l'espace) ;
- bouclier (v au-delà de la jonction) : ablatif gris sombre, sillons tous les 7 cm ;
- jonction bouclier/flanc et collier du tunnel : bandes métalliques.

    python3 tools/apollo/deplier_coque.py data/models/apollo/cm_bloc2_propre.glb
    python3 tools/apollo/texturer_coque.py data/models/apollo/cm_bloc2_propre.glb --sans-cabine

Le GLB est réécrit sur place (sauvegarde .glb.bak) avec l'image en baseColorTexture
du matériau de coque ; les autres matériaux (trappe, poignées, verre) sont intacts.
"""
import io
import json
import math
import os
import struct
import sys

import numpy as np
from PIL import Image

TAILLE = 1024
Z_BOUCLIER = -1.05      # au-delà, l'extrémité large est le bouclier
Z_NEZ = -2.95           # collier métallique du tunnel d'amarrage
Z_NEZ_MIN = -3.17
Z_BOUCLIER_MAX = -0.44


def _hash01(i, j, graine):
    h = (i.astype(np.int64) * 73856093) ^ (j.astype(np.int64) * 19349663) ^ (graine * 2654435761)
    h = (h ^ (h >> 13)) * 1274126177
    return ((h ^ (h >> 16)) & 0xFFFF) / 65535.0


def _bruit(u, v, echelle, graine=0):
    x, y = u / echelle, v / echelle
    xi, yi = np.floor(x), np.floor(y)
    fx, fy = x - xi, y - yi
    fx, fy = fx * fx * (3 - 2 * fx), fy * fy * (3 - 2 * fy)
    xi, yi = xi.astype(np.int64), yi.astype(np.int64)
    v00, v10 = _hash01(xi, yi, graine), _hash01(xi + 1, yi, graine)
    v01, v11 = _hash01(xi, yi + 1, graine), _hash01(xi + 1, yi + 1, graine)
    return (v00 * (1 - fx) + v10 * fx) * (1 - fy) + (v01 * (1 - fx) + v11 * fx) * fy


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


def peindre(entete_v=0.0):
    """Atlas cylindrique 1024x1024 : x = azimut, y = hauteur (nez en haut)."""
    S = TAILLE
    u = (np.arange(S)[None, :] + 0.5) / S
    v = (np.arange(S)[:, None] + 0.5) / S
    z = Z_NEZ_MIN + v * (Z_BOUCLIER_MAX - Z_NEZ_MIN)
    U = np.broadcast_to(u, (S, S))
    V = np.broadcast_to(v, (S, S))

    grain = _bruit(U, V, 0.015, 3)
    marbrure = _bruit(U, V, 0.08, 7)
    salissure = _bruit(U, V, 0.2, 11)

    # Mylar aluminisé : bandes de ruban (72 sur le tour, coupées tous les 0,9 m), chacune
    # d'un reflet un peu différent, froissures fines et bord de recouvrement plus sombre.
    bande = _hash01(np.floor(U * 72), np.floor((z + 3.17) / 0.9), 5)
    froisse = _bruit(U, V, 0.004, 13) - 0.5
    pli = np.abs(_bruit(U, V, 0.03, 17) - 0.5) * 2.0
    recouvre = np.clip(1.0 - (U * 72 - np.floor(U * 72)) / 0.08, 0, 1)
    eclat = (0.80 + 0.12 * (bande - 0.5) + 0.10 * froisse - 0.08 * pli
             - 0.06 * recouvre + 0.03 * (marbrure - 0.5))
    blanc = np.stack([eclat * 1.00, eclat * 1.005, eclat * 1.02], -1)

    # Joints de tôle : un anneau tous les 0,9 m, une génératrice tous les 20°.
    anneaux = np.abs((z + 3.17) / 0.9 - np.round((z + 3.17) / 0.9)) * 0.9
    gene = np.abs(U * 18 - np.round(U * 18)) / 18.0
    joint = np.minimum(anneaux, gene * 3.9 * math.pi * 0.35)
    trait = np.clip(1.0 - joint / 0.004, 0, 1)
    blanc *= (1.0 - 0.45 * trait)[..., None]

    # Coulures verticales discrètes et poussière au pied du flanc.
    coulure = np.clip(1.0 - np.abs(U * 90 - np.round(U * 90)) * 12.0, 0, 1)
    coulure *= np.clip((-z - 1.0) * 0.8, 0, 1)
    blanc *= (1.0 - 0.05 * coulure * salissure)[..., None]
    pied = np.clip((-1.05 - z) / 0.25, 0, 1)
    blanc *= (1.0 - 0.08 * pied * salissure)[..., None]

    # Bouclier : ablatif sombre, sillons concentriques (≈ horizontaux ici).
    ablatif = np.stack([0.19 + 0.05 * marbrure, 0.185 + 0.05 * marbrure,
                        0.175 + 0.045 * marbrure], -1)
    sillon = np.abs((z + 1.05) / 0.07 - np.round((z + 1.05) / 0.07)) * 0.07
    creux = np.clip(1.0 - sillon / 0.005, 0, 1)
    ablatif *= (1.0 - 0.30 * creux)[..., None]

    # Bandes métalliques.
    metal = np.array([0.42, 0.42, 0.43])
    bande_joint = np.clip(1.0 - np.abs(z - Z_BOUCLIER) / 0.03, 0, 1)
    bande_nez = np.clip(1.0 - np.abs(z - Z_NEZ) / 0.05, 0, 1)

    zz = z + np.zeros_like(U)
    couleur = np.where((zz > Z_BOUCLIER)[..., None], ablatif, blanc)
    couleur = couleur * (1.0 - bande_joint[..., None]) + metal * bande_joint[..., None]
    couleur = couleur * (1.0 - bande_nez[..., None]) + metal * bande_nez[..., None]
    return (np.clip(couleur, 0, 1) * 255).astype(np.uint8)


def ajouter_texture(glb, nom_materiau, png, nom_image="Coque.png"):
    racine = glb.json
    idx = next(i for i, m in enumerate(racine["materials"]) if m["name"] == nom_materiau)
    while len(glb.bin) % 4:
        glb.bin += b"\0"
    depart = len(glb.bin)
    glb.bin += png
    racine["bufferViews"].append(
        {"buffer": 0, "byteOffset": depart, "byteLength": len(png)})
    racine.setdefault("images", []).append(
        {"bufferView": len(racine["bufferViews"]) - 1, "mimeType": "image/png",
         "name": nom_image})
    racine.setdefault("textures", []).append(
        {"sampler": 0, "source": len(racine["images"]) - 1})
    pbr = racine["materials"][idx]["pbrMetallicRoughness"]
    ancienne = racine["images"][racine["textures"][pbr["baseColorTexture"]["index"]]["source"]] \
        if "baseColorTexture" in pbr else None
    if ancienne is not None and ancienne.get("name") == nom_image:
        ancienne["bufferView"] = len(racine["bufferViews"]) - 1
        racine["images"].pop()
        racine["textures"].pop()
    else:
        pbr["baseColorTexture"] = {"index": len(racine["textures"]) - 1}
    pbr["baseColorFactor"] = [1, 1, 1, 1]
    pbr["roughnessFactor"] = 0.35
    pbr["metallicFactor"] = 1.0
    racine["materials"][idx].setdefault("extras", {})["finish"] = "paint"


CABINE = ("straps_mat", "quad_front_sm_parts", "divider_", "cloth_", "cables_mat",
          "buckets_mat", "alu_main_parts", "green_ano_parts")


def retirer_cabine(glb):
    """Retire les primitives d'équipement de cabine, visibles par l'écoutille."""
    noms = [m["name"] for m in glb.json["materials"]]
    mesh = glb.json["meshes"][0]
    avant = len(mesh["primitives"])
    mesh["primitives"] = [p for p in mesh["primitives"]
                          if not any(k in noms[p["material"]] for k in CABINE)]
    print("   cabine retiree : %d primitives sur %d" % (avant - len(mesh["primitives"]), avant))


def main():
    if len(sys.argv) < 2:
        print(__doc__)
        sys.exit(1)
    chemin = sys.argv[1]
    glb = Glb(chemin)
    if "--sans-cabine" in sys.argv:
        retirer_cabine(glb)
    img = peindre()
    tampon = io.BytesIO()
    Image.fromarray(img).save(tampon, format="PNG")
    noms = [m["name"] for m in glb.json["materials"]]
    cible = "Exterior.CleanWhite" if "Exterior.CleanWhite" in noms else noms[0]
    ajouter_texture(glb, cible, tampon.getvalue())
    sauvegarde = chemin + ".bak"
    if not os.path.exists(sauvegarde):
        os.replace(chemin, sauvegarde)
        print("   sauvegarde :", sauvegarde)
    glb.ecrire(chemin)
    print("   ecrit :", chemin, "(%d Ko)" % (os.path.getsize(chemin) // 1024))


if __name__ == "__main__":
    main()

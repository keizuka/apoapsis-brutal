"""Prépare les GLB Apollo de Sketchfab pour Apoapsis (sans Blender).

    python3 tools/apollo/preparer.py saturn entree.glb sortie.glb
    python3 tools/apollo/preparer.py lm entree.glb sortie.glb

Saturn V : l'archive Sketchfab présente l'Interstage, le S-II_Top et l'Instrument_Unit
détachés à 20 m sur le côté (translation Z = −2 000 cm dans leurs nœuds). On remet ces
trois pièces dans l'axe du lanceur (Z = 0) ; rien d'autre n'est touché, donc l'échelle
et les repères du fichier restent ceux de la source.

Le modèle d'origine laisse aussi ses étages espacés d'environ 1 m en Y (Interstage
1,00 m au-dessus du S-IC, S-II_Top 1,00 m au-dessus du S-II, Instrument_Unit 0,90 m
au-dessus du S-IVB) : à l'assemblage on voyait le ciel ou l'intérieur des réservoirs
entre les pièces. On referme ces trois jeux en descendant les nœuds d'autant.

Lunar Module : le matériau unique n'a pas de couleur de base (rendu blanc pur). On lui
donne un gris lunaire, faute de textures dans le modèle.
"""
import json
import struct
import sys
from pathlib import Path


def lire(chemin):
    donnees = Path(chemin).read_bytes()
    if donnees[:4] != b"glTF":
        raise SystemExit(f"{chemin} : ce n'est pas un GLB")
    position = 12
    morceaux = []
    while position < len(donnees):
        longueur, type_ = struct.unpack_from("<II", donnees, position)
        morceaux.append((type_, donnees[position + 8:position + 8 + longueur]))
        position += 8 + ((longueur + 3) & ~3)
    for type_, contenu in morceaux:
        if type_ == 0x4E4F534A:  # JSON
            return json.loads(contenu), morceaux
    raise SystemExit(f"{chemin} : GLB sans JSON")


def ecrire(chemin, document, morceaux):
    sortie = bytearray()
    for type_, contenu in morceaux:
        if type_ == 0x4E4F534A:
            contenu = json.dumps(document, separators=(",", ":")).encode()
            contenu += b" " * ((4 - len(contenu) % 4) % 4)
        sortie += struct.pack("<II", len(contenu), type_) + contenu
    entete = b"glTF" + struct.pack("<II", 2, 12 + len(sortie))
    Path(chemin).write_bytes(entete + sortie)


def saturn(document):
    """Remet dans l'axe les trois pièces détachées de la Saturn V et referme les jeux."""
    # Jeu axial (Y, cm) entre chaque pièce et celle du dessous dans le modèle source.
    jeux = {"Interstage": -100.0, "S-II_Top": -100.0, "Instrument_Unit": -90.0}
    noms = {"Interstage", "S-II_Top", "Instrument_Unit"}
    for noeud in document.get("nodes", []):
        if noeud.get("name") in noms and "matrix" in noeud:
            matrice = noeud["matrix"]
            if abs(matrice[14]) > 1.0:  # translation Z en centimètres
                print(f"[apollo] {noeud['name']} : Z {matrice[14]:+.0f} cm -> 0")
                matrice[14] = 0.0
            jeu = jeux.get(noeud["name"], 0.0)
            if jeu:
                print(f"[apollo] {noeud['name']} : Y {matrice[13]:+.1f} cm -> {matrice[13] + jeu:+.1f}")
                matrice[13] += jeu


def lm(document):
    """Donne une couleur de base au matériau unique du module lunaire."""
    for materiau in document.get("materials", []):
        pbr = materiau.setdefault("pbrMetallicRoughness", {})
        if "baseColorTexture" not in pbr and "baseColorFactor" not in pbr:
            pbr["baseColorFactor"] = [0.72, 0.72, 0.70, 1.0]
            print(f"[apollo] {materiau.get('name', '?')} : gris lunaire")


def main():
    if len(sys.argv) != 4 or sys.argv[1] not in ("saturn", "lm"):
        raise SystemExit(__doc__)
    document, morceaux = lire(sys.argv[2])
    {"saturn": saturn, "lm": lm}[sys.argv[1]](document)
    ecrire(sys.argv[3], document, morceaux)
    print(f"[apollo] écrit {sys.argv[3]}")


if __name__ == "__main__":
    main()

#!/usr/bin/env python3
"""Prepare l'intérieur jouable de la MDC (export apollo_cm_mdc LOD1) : poste.glb.

Le projet apollo_cm_mdc exporte la capsule complète en Y-up, un nœud par pièce :
la cabine scannée (Cabin), les équipements intérieurs (nœuds dans Hull) et la
console modélisée (P1..P8, DSKY compris), plus la coque extérieure et l'amarrage.

Ce script :
  1. garde la coque extérieure (primitive Exterior.CleanWhite de Hull) mais la
     peint en gris sombre sans texture : vue de l'intérieur, elle ferme les vides
     laissés derrière les panneaux latéraux remodelés (on y voyait l'espace) ;
  2. retire l'amarrage (nœuds Docking.*), qui est dehors ;
  3. place le tout dans le repère de la pièce (Y = axe, avant = -Z comme
     l'ancien poste.glb) : rotation de 180° autour de Y puis y' = y - 1.9446.
     Une vraie rotation (déterminant +1) garde les textures à l'endroit ; un
     miroir les retournait (tous les libellés à l'envers).
     La matrice est posée sur CAPSULE_ROOT : les sommets et les nœuds (donc les
     futurs interrupteurs cliquables) restent intacts.

    python3 tools/apollo/preparer_poste.py entree.glb sortie.glb
"""
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from deplier_coque import Glb  # noqa: E402

# Bouclier de l'export à y = 0.44 -> plancher du poste à y = -1.5046 comme
# l'ancien poste.glb (et l'œil de poste.json à -0.383).
DECALAGE_Y = -1.9446

# Matériaux de la coque extérieure (primitives de Hull peintes en fond de cabine).
COQUE = ("Exterior.",)
FOND = [0.18, 0.18, 0.17, 1.0]

# Console scannée : le projet MDC a remodelé tous les panneaux par-dessus le scan.
# Garder les deux surfaces à quelques millimètres l'une de l'autre fait gagner le
# scan au test de profondeur (plaque noire devant la console modélisée) : on
# retire donc du maillage Cabin les primitives de la planche d'origine.
PLANCHE = ("ctrl_panel_", "switch_rails_left_mat", "switch_cover_main_mat",
           "painted_switch_rails_mat", "tunnel_switch_rails_mat",
           "black_push_buttons", "lower_push_buttons_mat",
           "main_cp_wheels_mat", "lambert103", "lambert112",
           "long_switch_0Shape1_lambert1", "dials_t2_mat", "dials_main_mat",
           "copper_parts_mat", "random_small_parts_mat.002")


def retire_noeuds(json, prefixe):
    """Retire les nœuds dont le nom commence par <prefixe> de toute la scène."""
    morts = {i for i, n in enumerate(json["nodes"]) if (n.get("name") or "").startswith(prefixe)}
    for n in json["nodes"]:
        if "children" in n:
            n["children"] = [c for c in n["children"] if c not in morts]
    for scene in json.get("scenes", []):
        scene["nodes"] = [r for r in scene["nodes"] if r not in morts]
    return len(morts)


def peint_coque(json):
    """Peint la coque extérieure en fond de cabine (gris sombre, sans texture ni fini).
    À appeler après habille_materiaux, qui éclaircirait ce gris."""
    n = 0
    for m in json["materials"]:
        if m.get("name", "").startswith(COQUE):
            pbr = m.setdefault("pbrMetallicRoughness", {})
            pbr.pop("baseColorTexture", None)
            pbr["baseColorFactor"] = list(FOND)
            m.pop("extras", None)
            n += 1
    return n


def retire_planche(json):
    """Retire les primitives de la planche scannée du maillage Cabin."""
    n = 0
    for noeud in json["nodes"]:
        if noeud.get("name") != "Cabin" or "mesh" not in noeud:
            continue
        mesh = json["meshes"][noeud["mesh"]]
        garde = []
        for prim in mesh["primitives"]:
            mat = json["materials"][prim.get("material", 0)].get("name", "")
            if mat.startswith(PLANCHE):
                n += 1
                continue
            garde.append(prim)
        mesh["primitives"] = garde
    return n


# Verre et métal : le jeu n'a pas de PBR, il lit extras.finish (posé par nos
# générateurs). Sans cela le verre des hublots sort en aplat opaque.
VERRE = ("glass",)
METAL = ("chrome", "brass", "copper", "steel", "alu", "ano", "metal")


def habille_materiaux(json):
    """Fini du jeu, et exposition : le projet MDC est éclairé en studio, ses plaques
    de console (0,10) sortent noires sous la lampe de cabine du jeu."""
    for m in json["materials"]:
        nom = m.get("name", "").lower()
        pbr = m.setdefault("pbrMetallicRoughness", {})
        if m.get("extensions", {}).get("KHR_materials_transmission"):
            m["extras"] = {"finish": "glass"}
        elif any(k in nom for k in VERRE):
            m["extras"] = {"finish": "glass"}
        elif any(k in nom for k in METAL):
            m["extras"] = {"finish": "metal"}
        # Racine carrée des facteurs sans texture : relève les gris sombres sans
        # toucher aux textures (le facteur module déjà l'image).
        if "baseColorTexture" not in pbr:
            f = pbr.get("baseColorFactor", [1.0, 1.0, 1.0, 1.0])
            pbr["baseColorFactor"] = [round(min(1.0, v) ** 0.30, 4) for v in f[:3]] + [f[3]]


def main():
    entree, sortie = sys.argv[1], sys.argv[2]
    glb = Glb(entree)
    json = glb.json

    noeuds = retire_noeuds(json, "Docking.")
    planche = retire_planche(json)
    habille_materiaux(json)
    prims = peint_coque(json)

    racine = next(n for n in json["nodes"] if n.get("name") == "CAPSULE_ROOT")
    for cle in ("translation", "rotation", "scale"):
        racine.pop(cle, None)
    # glTF : matrice en colonnes ; miroir Z (les deux coques du jeu étaient déjà
    # dans ce repère) et décalage du bouclier.
    racine["matrix"] = [-1, 0, 0, 0,
                        0, 1, 0, 0,
                        0, 0, -1, 0,
                        0, DECALAGE_Y, 0, 1]

    glb.ecrire(sortie)
    triangles = 0
    for noeud in json["nodes"]:
        if "mesh" in noeud:
            for prim in json["meshes"][noeud["mesh"]]["primitives"]:
                if "indices" in prim:
                    triangles += json["accessors"][prim["indices"]]["count"] // 3
    print(f"[poste] {noeuds} nœuds d'amarrage retirés, {prims} matériau(x) de coque peint(s), "
          f"{planche} de planche scannée")
    print(f"[poste] {triangles} triangles, {Path(sortie).stat().st_size / 1e6:.1f} Mo -> {sortie}")


if __name__ == "__main__":
    main()

#!/usr/bin/env python3
"""Adaptateur du LM (SLA, Spacecraft-LM Adapter) de la Saturn V, généré sans Blender.

    python3 tools/apollo/sla.py [sortie.glb]     (défaut : data/models/proc/apollo_sla.glb)

Tronc de cône de 8,53 m entre l'IU (rayon 3,57 m, celui du modèle de la Saturn V) et le
module de service (rayon 1,96 m). La partie basse (2,13 m) reste sur le S-IVB ; les quatre
panneaux du haut (6,40 m) s'ouvrent en pivotant sur leur bord inférieur pour libérer le
CSM puis le LM. Chaque panneau est un nœud nommé « SLA.Panneau<n> » dont l'origine est
le milieu de sa charnière : la pièce les articule avec des joints « hinge » (voir
Apoapsis.Core/Data/parts/apollo_sla.json). Repère du jeu (+Y = nez), origine au centre.
"""
import math
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools" / "parts"))
sys.path.insert(0, str(ROOT / "tools" / "navette"))

from glb import Mesh, write_scene  # noqa: E402
from kit import BLACK, STEEL, TAU, Kit, metal, paint  # noqa: E402

HAUTEUR = 8.53
R_BAS = 3.57
R_HAUT = 1.96
FIXE = 2.13          # hauteur de la partie basse, qui ne s'ouvre pas
EPAISSEUR = 0.05
PANNEAUX = 4

PEAU = paint((0.88, 0.88, 0.85))
INTERIEUR = metal((0.62, 0.63, 0.64), roughness=0.55)
JOINT = paint((0.55, 0.55, 0.55))

Y0 = -HAUTEUR / 2
Y_CHARNIERE = Y0 + FIXE


def rayon(y):
    return R_BAS + (R_HAUT - R_BAS) * (y - Y0) / HAUTEUR


def coque(k, y0, y1, arc=None, segs=64):
    """Peau extérieure, face intérieure (normales retournées) et tranches."""
    k.lathe([(rayon(y0), y0), (rayon(y1), y1)], PEAU, segs=segs, cap_bottom=False, cap_top=False, arc=arc)
    # Profil parcouru du haut vers le bas : normales tournées vers l'axe.
    k.lathe([(rayon(y1) - EPAISSEUR, y1), (rayon(y0) - EPAISSEUR, y0)], INTERIEUR, segs=segs,
            cap_bottom=False, cap_top=False, arc=arc)
    for y in (y0, y1):
        k.lathe([(rayon(y) - EPAISSEUR, y), (rayon(y), y)], JOINT, segs=segs,
                cap_bottom=False, cap_top=False, arc=arc)


def bas():
    k = Kit()
    coque(k, Y0, Y_CHARNIERE)
    # Cadre d'interface avec l'IU et cerclage sous les charnières.
    k.band(rayon(Y0 + 0.06), Y0 + 0.06, 0.12, STEEL, segs=64, grow=0.01)
    k.band(rayon(Y_CHARNIERE - 0.05), Y_CHARNIERE - 0.05, 0.10, JOINT, segs=64, grow=0.008)
    # Ferrures de charnière, deux par panneau.
    for n in range(PANNEAUX):
        milieu = TAU * n / PANNEAUX
        for d in (-0.28, 0.28):
            a = milieu + d
            k.radial_box(a, rayon(Y_CHARNIERE), Y_CHARNIERE - 0.08, 0.12, 0.18, 0.22, STEEL)
    return k


def panneau(n):
    """Panneau n (centré sur l'azimut 2πn/4), en coordonnées relatives à sa charnière."""
    k = Kit()
    milieu = TAU * n / PANNEAUX
    jeu = 0.004  # fente entre panneaux
    arc = (milieu - TAU / (2 * PANNEAUX) + jeu, milieu + TAU / (2 * PANNEAUX) - jeu)
    coque(k, Y_CHARNIERE, Y0 + HAUTEUR, arc=arc, segs=24)
    # Bords longitudinaux : lisses sombres le long des fentes (cordons pyrotechniques).
    for a in arc:
        c, s = math.cos(a), math.sin(a)
        haut = Y0 + HAUTEUR
        k.strut((rayon(Y_CHARNIERE) * c, Y_CHARNIERE, rayon(Y_CHARNIERE) * s),
                (rayon(haut) * c, haut, rayon(haut) * s), 0.025, BLACK, segs=6)
    # Anneau de raidissement à mi-hauteur.
    y = (Y_CHARNIERE + Y0 + HAUTEUR) / 2
    k.lathe([(rayon(y) + 0.008, y - 0.05), (rayon(y + 0.05) + 0.008, y + 0.05)], JOINT, segs=24,
            cap_bottom=False, cap_top=False, arc=arc)
    pivot = (rayon(Y_CHARNIERE) * math.cos(milieu), Y_CHARNIERE, rayon(Y_CHARNIERE) * math.sin(milieu))
    return k, pivot


def maillage(k, origine=(0.0, 0.0, 0.0)):
    """Mesh glb depuis un Kit, sommets décalés de -origine."""
    import numpy as np
    m = Mesh()
    ymin, ymax = k.bounds()
    for mat, pos, nrm, uv, idx in k.batches.values():
        if not idx:
            continue
        p = np.asarray(pos, np.float64) - np.asarray(origine)
        v = (ymax - np.array([q[1] for q in uv])) / ((ymax - ymin) or 1.0)
        u = np.array([q[0] for q in uv])
        m.add(mat, p.astype(np.float32), np.asarray(nrm, np.float32),
              np.stack([u, v], axis=1).astype(np.float32), np.asarray(idx, np.int64))
    return m


def main():
    sortie = Path(sys.argv[1]) if len(sys.argv) > 1 else ROOT / "data" / "models" / "proc" / "apollo_sla.glb"
    noeuds = [("SLA.Bas", maillage(bas()), None)]
    for n in range(PANNEAUX):
        k, pivot = panneau(n)
        noeuds.append((f"SLA.Panneau{n + 1}", maillage(k, pivot), pivot))
    sortie.parent.mkdir(parents=True, exist_ok=True)
    write_scene(str(sortie), noeuds, name="apollo_sla")
    for n in range(PANNEAUX):
        a = TAU * n / PANNEAUX
        print(f"[sla] SLA.Panneau{n + 1} : axe de charnière [{math.sin(a):.4f}, 0, {-math.cos(a):.4f}]")
    print(f"[sla] écrit {sortie}")


if __name__ == "__main__":
    main()

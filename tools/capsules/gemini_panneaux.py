"""Panneaux du poste Gemini, ajoutés à l'intérieur Bluedog (dont les instruments étaient
des accessoires de KSP, absents ici).

    python3 tools/capsules/gemini_panneaux.py [dossier]     # défaut : data/models/capsules

Écrit gemini_panneaux.glb dans le repère de la pièce gemini_capsule (le même que
bluedog/gemini/gemini_poste.glb). Les emplacements sont ceux des accessoires de
l'intérieur Bluedog (Gemini_Crew_A_Interior.cfg), passés de l'espace intérieur de KSP
au repère de la pièce. Panneaux noirs à inscriptions blanches, comme sur Gemini :
instruments du pilote (ADI, altimètre, vitesse verticale, horloge), console centrale
(interrupteurs à garde, voyants d'événements), panneaux d'interrupteurs latéraux.
"""
import os
import sys

import numpy as np

here = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(here, "..", "navette"))
import panneaux as pn  # noqa: E402
import poste as ps  # noqa: E402

K = 1.512
OZ = 0.04652 * K
BG = (34, 36, 40)


def g(x, y, z):
    """Espace intérieur de KSP → repère de la pièce (mètres)."""
    return np.array([x * K, -z * K - OZ, -y * K])


def d(x, y, z):
    v = np.array([x, -z, -y], float)
    return v / np.linalg.norm(v)


RIGHT = d(-1, 0, 0)   # droite à l'écran (main gauche de KSP)
DOWN = d(0, -1, 0)
EYE_PILOT = g(-0.287, 0.17, 0.37)
EYE_CMD = g(0.287, 0.17, 0.37)


def art_flight(ident, seed):
    a = pn.Art(0.29 * K, 0.25 * K, ident, seed, bg=BG)
    w, h = a.w, a.h
    a.adi(w * 0.5, h * 0.36, 0.075)
    a.tape(0.03, 0.05, 0.03, 0.22, "ALT")
    a.tape(w - 0.06, 0.05, 0.03, 0.22, "RATE")
    for k, lab in enumerate(["ALTITUDE", "VERT SPEED", "ACCEL"]):
        x = 0.08 + k * (w - 0.16) / 2
        a.d.ellipse(a.R(x - 0.035, h - 0.11, 0.07, 0.07), fill=(14, 14, 16), outline=(150, 150, 150))
        a.text(x, h - 0.03, lab, size=0.0065)
    a.digits(w * 0.5 - 0.06, h * 0.62, 0.12, 0.026, "02:41:17")
    a.text(w * 0.5, h * 0.62 + 0.035, "EVENT TIMER", size=0.006)
    a.frame()
    return a


def art_center():
    a = pn.Art(0.24 * K, 0.28 * K, "CTR", 611, bg=BG)
    a.lights(0.02, 0.02, 6, 3, w=0.055, h=0.022)
    for k in range(5):
        a.toggle(0.04 + k * 0.07, 0.13, label=["SEP", "RETRO", "ARM", "SQUIB", "BUS"][k], states=("ARM", "SAFE"), guarded=True)
    a.fill_switches(0.015, 0.19, a.w - 0.03, a.h - 0.23, "ATTITUDE")
    a.frame()
    return a


def art_side(ident, seed):
    a = pn.Art(0.24 * K, 0.17 * K, ident, seed, bg=BG)
    a.auto(0.01, 0.01, a.w - 0.02, a.h - 0.03, kinds=("cb", "sw", "cb"), cell=(0.17, 0.12))
    a.frame()
    return a


def main():
    out_dir = sys.argv[1] if len(sys.argv) > 1 else os.path.join(here, "..", "..", "data", "models", "capsules")
    os.makedirs(out_dir, exist_ok=True)
    kit = ps.Kit()
    # Instruments du pilote (siège droit), mêmes emplacements que ceux du commandant
    # (ses instruments sont remplacés par les écrans du jeu).
    ps.panel(kit, art_flight("PLT", 601), g(-0.14, 0.33, -0.062), RIGHT, DOWN, EYE_PILOT)
    # Console centrale.
    ps.panel(kit, art_center(), g(0.12, 0.34, 0.02), RIGHT, DOWN, EYE_CMD)
    # Panneaux latéraux (disjoncteurs, interrupteurs), tournés vers l'intérieur.
    for side, ident in ((1, "L"), (-1, "R")):
        art = art_side(ident, 620 + side)
        normal = d(-side, 0, 0)              # vers l'intérieur de l'habitacle
        u = d(0, 0, -side)                   # texte lisible de chaque côté
        v = np.cross(u, normal)              # vers le bas (n = v × u)
        center = g(side * 0.6, 0.08, 0.16)
        ps.panel(kit, art, center - u * art.w / 2 - v * art.h / 2, u, v, EYE_CMD if side > 0 else EYE_PILOT)
    path = os.path.join(out_dir, "gemini_panneaux.glb")
    kit.mesh.write(path, "gemini_panneaux")
    print(f"[gemini] {path}")


if __name__ == "__main__":
    main()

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
EYE_PILOT = g(-0.287, 0.17, 0.31)
EYE_CMD = g(0.287, 0.17, 0.31)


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


# Surfaces de la coque Bluedog, relevées par lancer de rayons depuis l'œil vers chaque
# accessoire KSP (repère de la pièce, mètres) : planche des instruments (plan y = 0,054),
# console centrale en saillie (y = −0,043), bandeau incliné à 60° sous la planche, face
# basse des manettes (y = −0,116), parois latérales obliques.
PANEL_Y = 0.0537
CONSOLE_Y = -0.0433
SLOPE_N = np.array([0.0, -0.867, -0.499])
SLOPE_P = np.array([0.0, -0.0817, -0.1653])
LOW_Y = -0.1157
WALL_N = np.array([-0.933, -0.339, 0.123])
WALL_P = np.array([0.886, -0.339, -0.113])
UP = np.array([0.0, 0.0, -1.0])          # haut à l'écran
LIFT = 0.003                              # au ras de la surface


def frame_on(normal, up=UP):
    """Axes (droite, bas) d'un panneau de normale donnée (n = bas × droite)."""
    n = normal / np.linalg.norm(normal)
    v = -(up - n * np.dot(up, n))
    v /= np.linalg.norm(v)
    u = np.cross(n, v)
    return u, v, n


def place(kit, art, center, normal, eye):
    u, v, n = frame_on(normal)
    ps.panel(kit, art, center + n * LIFT - u * art.w / 2 - v * art.h / 2, u, v, eye)


def art_strip(ident, seed, w, h, kinds=("sw", "kn")):
    a = pn.Art(w, h, ident, seed, bg=BG)
    a.auto(0.005, 0.004, w - 0.01, h - 0.012, kinds=kinds, cell=(0.12, h - 0.012))
    a.frame()
    return a


def art_console(w, h):
    a = pn.Art(w, h, "CTR", 611, bg=BG)
    a.screen(0.03, 0.02, w - 0.06, 0.07)
    a.text(w / 2, 0.105, "DIGITAL COMMAND", size=0.0065)
    a.lights(0.02, 0.125, 5, 3, w=(w - 0.04) / 5, h=0.018)
    labels = ["SEP SPCFT", "JETT EQUIP", "ARM RETRO", "FIRE RETRO", "JETT RETRO", "DROGUE", "MAIN", "LDG ATT"]
    for k, lab in enumerate(labels):
        y = 0.20 + k * (h - 0.24) / len(labels)
        a.toggle(w * 0.25, y, states=("ARM", "SAFE"), guarded=True)
        a.text(w * 0.62, y, lab, size=0.0062)
    a.frame()
    return a


def main():
    out_dir = sys.argv[1] if len(sys.argv) > 1 else os.path.join(here, "..", "..", "data", "models", "capsules")
    os.makedirs(out_dir, exist_ok=True)
    kit = ps.Kit()
    front = np.array([0.0, -1.0, 0.0])
    # Instruments du pilote (siège droit) ; ceux du commandant sont les écrans du jeu.
    pilot = art_flight("PLT", 601)
    place(kit, pilot, np.array([-0.43, PANEL_Y, -0.37]), front, EYE_PILOT)
    # Console centrale en saillie : affichage, voyants, colonne des séquences gardées.
    console = art_console(0.27, 0.40)
    place(kit, console, np.array([0.0, CONSOLE_Y, -0.45]), front, EYE_CMD)
    # Bandeau incliné sous la planche (trois tronçons) et face basse.
    for x, w, ident, eye in ((0.42, 0.44, "LS", EYE_CMD), (0.0, 0.26, "CS", EYE_CMD), (-0.42, 0.44, "RS", EYE_PILOT)):
        place(kit, art_strip(ident, 640 + int(x * 10), w, 0.085), SLOPE_P + np.array([x, 0, 0]), SLOPE_N, eye)
    for x, ident, eye in ((0.45, "LL", EYE_CMD), (-0.45, "RL", EYE_PILOT)):
        place(kit, art_strip(ident, 650 + int(x * 10), 0.36, 0.07, kinds=("tb", "sw")), np.array([x, LOW_Y, -0.06]), front, eye)
    # Parois latérales : disjoncteurs et interrupteurs.
    for side, ident in ((1, "L"), (-1, "R")):
        n = WALL_N * np.array([side, 1, 1])
        c = WALL_P * np.array([side, 1, 1])
        place(kit, art_side(ident, 620 + side), c, n, EYE_CMD if side > 0 else EYE_PILOT)
    # Socle de la manette (accoudoir gauche du commandant).
    base = np.array([0.6785, LOW_Y - 0.004, -0.02])
    ps.box(kit.mesh, kit.panel_side, base, (np.array([1.0, 0, 0]), np.array([0, 0, -1.0]), front), (0.06, 0.12, 0.008))
    path = os.path.join(out_dir, "gemini_panneaux.glb")
    kit.mesh.write(path, "gemini_panneaux")
    print(f"[gemini] {path}")


if __name__ == "__main__":
    main()

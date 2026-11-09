"""Coque propre du CM Apollo avec les textures du scan du Smithsonian, éclaircies.

La variante « rentrée » (cm_bloc2_rentree.glb) garde les matériaux du scan de Columbia
avec leurs UV d'origine (outershell_*, top_*, cadre d'écoutille, hublots…), brûlés par la
rentrée. On en tire la capsule propre : chaque texture extérieure est remplacée par son
original 2k (ref/smithsonian/textures/2k du projet apollo_cm_mdc, même dépliage),
désaturée et éclaircie vers le blanc sale d'un CM avant vol, les taches et joints du scan
restant visibles. La calotte et le complément de coque (Exterior.Charred, sans texture)
passent au même blanc ; l'équipement de cabine visible par l'écoutille est retiré.

    python3 tools/apollo/coque_scan.py data/models/apollo/cm_bloc2_rentree.glb \\
        data/models/apollo/cm_bloc2_propre.glb [--textures <dossier 2k>]

Réglages : APOLLO_SAT (0,25), APOLLO_NOIR (0,06), APOLLO_BLANC (0,50), APOLLO_GAMMA (0,9).
"""
import io
import os
import sys
from pathlib import Path

import numpy as np
from PIL import Image

sys.path.insert(0, str(Path(__file__).parent))
from texturer_coque import CABINE, Glb  # noqa: E402

TEXTURES = Path.home() / "Projects/apollo_cm_mdc/ref/smithsonian/textures/2k"
# Matériaux du scan à garder tels quels (verre, amarrage) ; les autres sont éclaircis.
INTACTS = ("RS_Glass", "Docking.")

# Écoutille (relevée sur son cadre, hatch_frame_mat, repère de ce fichier) : centre de
# l'ouverture, axes du plan, normale vers la cabine. Le scan n'a pas le panneau : la
# coque complétée le bouche ; on y pose le hublot de l'écoutille (même place et même
# taille que dans le poste, CockpitInterior.DressApolloHatch).
ECOUTILLE = np.array([-0.003, 1.1768, -1.904])
ECOUTILLE_X = np.array([0.99945, -0.02898, 0.01621])
ECOUTILLE_Y = np.array([0.0, 0.48824, 0.87271])
ECOUTILLE_N = np.array([-0.03321, -0.87223, 0.48797])
HUBLOT, HUBLOT_R, CADRE = 0.20, 0.05, 0.025


def eclaircir(rgb):
    """Désature et étire les gris du scan (≈ 0,1 à 0,5) vers 0,1 à 0,9."""
    sat = float(os.environ.get("APOLLO_SAT", "0.25"))
    noir = float(os.environ.get("APOLLO_NOIR", "0.06"))
    blanc = float(os.environ.get("APOLLO_BLANC", "0.50"))
    gamma = float(os.environ.get("APOLLO_GAMMA", "0.9"))
    a = rgb.astype(np.float32) / 255.0
    lum = (a * np.array([0.299, 0.587, 0.114], np.float32)).sum(2, keepdims=True)
    c = lum + (a - lum) * sat
    c = np.clip((c - noir) / (blanc - noir), 0.0, 1.0) ** gamma
    c = (0.10 + 0.80 * c) * np.array([1.0, 1.0, 0.975], np.float32)
    return (np.clip(c, 0.0, 1.0) * 255.0 + 0.5).astype(np.uint8)


def compacter(glb):
    """Réécrit le binaire avec les seules vues encore référencées (images remplacées)."""
    racine = glb.json
    utilisees = set()
    for acc in racine.get("accessors", []):
        if "bufferView" in acc:
            utilisees.add(acc["bufferView"])
    for img in racine.get("images", []):
        if "bufferView" in img:
            utilisees.add(img["bufferView"])
    nouvelles, renum, binaire = [], {}, bytearray()
    for i, vue in enumerate(racine["bufferViews"]):
        if i not in utilisees:
            continue
        while len(binaire) % 4:
            binaire += b"\0"
        debut = vue.get("byteOffset", 0)
        morceau = glb.bin[debut:debut + vue["byteLength"]]
        vue = dict(vue, byteOffset=len(binaire))
        binaire += morceau
        renum[i] = len(nouvelles)
        nouvelles.append(vue)
    for acc in racine.get("accessors", []):
        if "bufferView" in acc:
            acc["bufferView"] = renum[acc["bufferView"]]
    for img in racine.get("images", []):
        if "bufferView" in img:
            img["bufferView"] = renum[img["bufferView"]]
    racine["bufferViews"] = nouvelles
    glb.bin = bytes(binaire)


def _ajouter_vue(glb, donnees, cible=None):
    binaire = bytearray(glb.bin)
    while len(binaire) % 4:
        binaire += b"\0"
    vue = {"buffer": 0, "byteOffset": len(binaire), "byteLength": len(donnees)}
    if cible:
        vue["target"] = cible
    binaire += donnees
    glb.bin = bytes(binaire)
    glb.json["bufferViews"].append(vue)
    return len(glb.json["bufferViews"]) - 1


def _arrondi(demi, rayon, pas=6):
    pts = []
    for cx, cy, a0 in ((demi - rayon, demi - rayon, 0), (-demi + rayon, demi - rayon, 90),
                       (-demi + rayon, -demi + rayon, 180), (demi - rayon, -demi + rayon, 270)):
        for k in range(pas + 1):
            a = np.radians(a0 + 90.0 * k / pas)
            pts.append((cx + rayon * np.cos(a), cy + rayon * np.sin(a)))
    # Côtés droits recoupés tous les ≈ 3 cm : plaqués point par point sur la coque bombée.
    dense = []
    for i, p in enumerate(pts):
        q = pts[(i + 1) % len(pts)]
        morceaux = max(1, int(np.hypot(q[0] - p[0], q[1] - p[1]) / 0.03))
        dense += [(p[0] + (q[0] - p[0]) * k / morceaux, p[1] + (q[1] - p[1]) * k / morceaux) for k in range(morceaux)]
    return dense


def hublot_ecoutille(glb):
    """Vitre sombre et cadre du hublot de l'écoutille, plaqués sur la coque complétée."""
    racine = glb.json
    noms = [m["name"] for m in racine["materials"]]
    coque = next(m for m in racine["meshes"] if m["name"] == "Hull")
    def acc(i):
        a = racine["accessors"][i]
        vue = racine["bufferViews"][a["bufferView"]]
        n = {"SCALAR": 1, "VEC3": 3}[a["type"]]
        dt = {5126: np.float32, 5125: np.uint32, 5123: np.uint16}[a["componentType"]]
        r = np.frombuffer(glb.bin, dt, a["count"] * n, vue.get("byteOffset", 0) + a.get("byteOffset", 0))
        return r.reshape(-1, n) if n > 1 else r
    tris = []
    for p in coque["primitives"]:
        if noms[p["material"]] == "Exterior.CleanWhite":
            pos = acc(p["attributes"]["POSITION"]).astype(np.float64)
            tris.append(pos[acc(p["indices"]).reshape(-1, 3)])
    tris = np.concatenate(tris)
    # Triangles dont l'emprise (pas le centre : les bandes de la coque complétée font 30 cm)
    # couvre le hublot, côté écoutille (pas la paroi opposée de la capsule).
    rel = tris - ECOUTILLE
    px, py, pd = rel @ ECOUTILLE_X, rel @ ECOUTILLE_Y, rel @ ECOUTILLE_N
    lim = HUBLOT + CADRE + 0.05
    proches = tris[(px.min(1) < lim) & (px.max(1) > -lim) & (py.min(1) < lim) & (py.max(1) > -lim)
                   & (np.abs(pd).min(1) < 0.5)]

    def plaquer(x, y):
        """Point de la coque sous (x, y) du plan de l'écoutille, 5 mm au-dehors."""
        o = ECOUTILLE + ECOUTILLE_X * x + ECOUTILLE_Y * y
        d = ECOUTILLE_N
        a, b, c = proches[:, 0], proches[:, 1], proches[:, 2]
        e1, e2 = b - a, c - a
        h = np.cross(d, e2)
        det = (e1 * h).sum(1)
        ok = np.abs(det) > 1e-12
        f = np.where(ok, 1.0 / np.where(ok, det, 1.0), 0.0)
        s_ = o - a
        u = f * (s_ * h).sum(1)
        q = np.cross(s_, e1)
        v = f * (q * d).sum(1)
        t = f * (q * e2).sum(1)
        touche = ok & (u >= 0) & (v >= 0) & (u + v <= 1)
        if not touche.any():
            raise SystemExit("hublot de l'écoutille : pas de coque sous (%.2f, %.2f)" % (x, y))
        t = t[touche][np.argmin(np.abs(t[touche]))]
        return o + d * t - ECOUTILLE_N * 0.005

    vitre = _arrondi(HUBLOT, HUBLOT_R)
    cadre = _arrondi(HUBLOT + CADRE, HUBLOT_R + CADRE)
    sortant = (-ECOUTILLE_N).astype(np.float32)
    def primitive(points, indices, couleur, nom):
        points = np.array(points, np.float32)
        normales = np.tile(sortant, (len(points), 1))
        idx = np.array(indices, np.uint32)
        vp = _ajouter_vue(glb, points.tobytes(), 34962)
        vn = _ajouter_vue(glb, normales.tobytes(), 34962)
        vi = _ajouter_vue(glb, idx.tobytes(), 34963)
        a0 = len(racine["accessors"])
        racine["accessors"] += [
            {"bufferView": vp, "componentType": 5126, "count": len(points), "type": "VEC3",
             "min": points.min(0).tolist(), "max": points.max(0).tolist()},
            {"bufferView": vn, "componentType": 5126, "count": len(points), "type": "VEC3"},
            {"bufferView": vi, "componentType": 5125, "count": len(idx), "type": "SCALAR"}]
        racine["materials"].append({"name": nom, "pbrMetallicRoughness": {
            "baseColorFactor": couleur, "metallicFactor": 0.0, "roughnessFactor": 0.3},
            "extras": {"finish": "paint"}})
        coque["primitives"].append({"attributes": {"POSITION": a0, "NORMAL": a0 + 1}, "indices": a0 + 2,
                                    "material": len(racine["materials"]) - 1})

    # Vitre en anneaux concentriques, chaque sommet plaqué : la coque est bombée, un
    # éventail de grands triangles plats passerait dessous au milieu des côtés.
    n = len(vitre)
    anneaux = 8
    pts = [plaquer(0.0, 0.0)] + [plaquer(x * a / anneaux, y * a / anneaux)
                                 for a in range(1, anneaux + 1) for x, y in vitre]
    idx = [i for k in range(n) for i in (0, 1 + k, 1 + (k + 1) % n)]
    for a in range(anneaux - 1):
        b0, b1 = 1 + a * n, 1 + (a + 1) * n
        idx += [i for k in range(n) for i in (b0 + k, b1 + k, b1 + (k + 1) % n, b0 + k, b1 + (k + 1) % n, b0 + (k + 1) % n)]
    primitive(pts, idx, [0.035, 0.045, 0.06, 1.0], "Hatch.Window")
    pts = [plaquer(x, y) for x, y in vitre] + [plaquer(x, y) for x, y in cadre]
    primitive(pts, [i for k in range(n) for i in (k, n + k, n + (k + 1) % n, k, n + (k + 1) % n, (k + 1) % n)],
              [0.30, 0.30, 0.31, 1.0], "Hatch.WindowFrame")
    print("   hublot de l'écoutille posé (%.0f cm)" % (HUBLOT * 200))


def main():
    args = [a for a in sys.argv[1:] if not a.startswith("--")]
    if len(args) != 2:
        print(__doc__)
        sys.exit(1)
    source, sortie = args
    textures = Path(sys.argv[sys.argv.index("--textures") + 1]) if "--textures" in sys.argv else TEXTURES
    glb = Glb(source)
    racine = glb.json
    noms = [m["name"] for m in racine["materials"]]

    for mesh in racine["meshes"]:
        mesh["primitives"] = [p for p in mesh["primitives"]
                              if "material" not in p or not any(k in noms[p["material"]] for k in CABINE)]
    binaire = bytearray(glb.bin)
    remplacees = 0
    teintes = []
    for m in racine["materials"]:
        pbr = m.get("pbrMetallicRoughness", {})
        if m["name"].startswith(INTACTS) or any(k in m["name"] for k in CABINE) or "baseColorTexture" not in pbr:
            continue
        image = racine["images"][racine["textures"][pbr["baseColorTexture"]["index"]]["source"]]
        original = textures / (image["name"] + ".png")
        if original.exists():
            rgb = np.asarray(Image.open(original).convert("RGB"))
        else:
            vue = racine["bufferViews"][image["bufferView"]]
            debut = vue.get("byteOffset", 0)
            rgb = np.asarray(Image.open(io.BytesIO(glb.bin[debut:debut + vue["byteLength"]])).convert("RGB"))
        clair = eclaircir(rgb)
        if m["name"].startswith("outershell"):
            # Teinte du flanc (médiane des texels utilisés) : celle de la calotte.
            teintes.append(clair[rgb.mean(2) > 8].reshape(-1, 3) / 255.0)
        tampon = io.BytesIO()
        Image.fromarray(clair).save(tampon, format="JPEG", quality=88)
        while len(binaire) % 4:
            binaire += b"\0"
        racine["bufferViews"].append({"buffer": 0, "byteOffset": len(binaire), "byteLength": tampon.tell()})
        binaire += tampon.getvalue()
        image["bufferView"] = len(racine["bufferViews"]) - 1
        image["mimeType"] = "image/jpeg"
        remplacees += 1
        print("   %-28s %s" % (m["name"], "2k" if original.exists() else "texture du GLB"))
    teinte = np.median(np.concatenate(teintes), axis=0) if teintes else np.array([0.8, 0.8, 0.78])
    for m in racine["materials"]:
        if m["name"] == "Exterior.Charred":
            m["name"] = "Exterior.CleanWhite"
            m.setdefault("pbrMetallicRoughness", {})["baseColorFactor"] = [round(float(c), 4) for c in teinte] + [1.0]
            m["pbrMetallicRoughness"].pop("baseColorTexture", None)
    print("   calotte et coque complétée : teinte", np.round(teinte, 3))
    glb.bin = bytes(binaire)
    hublot_ecoutille(glb)
    compacter(glb)
    glb.ecrire(sortie)
    print("   %d textures éclaircies -> %s (%d Ko)" % (remplacees, sortie, os.path.getsize(sortie) // 1024))


if __name__ == "__main__":
    main()

#!/usr/bin/env python3
"""Convertit les moteurs texturés F-1, J-2, J-2S et J-2X (archives FBX) en GLB pour le jeu.

    tools/apollo/moteurs.py ~/Work/Saturn5 data/models/moteurs

Chaque archive (f1.zip, j-2.zip, j-2s.zip, j-2x.zip) contient source/*.fbx et des
textures PBR (couleur, normales, rugosité, métal) de 4096². Le jeu n'a ni cartes de
normales ni cartes de rugosité : le relief des normales est cuit dans la couleur
(assombrissement là où la surface s'écarte de la face, comme les plis du LM), la
couleur est ramenée à 1024² (taille des couches du jeu). Le matériau garde le fini mat :
le fini « metal » du jeu délave ces textures sombres.

Le GLB est écrit dans le repère des pièces : mètres, +Y en haut, tuyère vers −Y,
origine au sommet du moteur (point de cardan), dans l'axe de la sortie de tuyère.
Blender (5.x) doit être dans le PATH (ou BLENDER=/chemin/blender).

Licence des modèles : non vérifiée (voir ATTRIBUTION.md).
"""
import os
import shutil
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path

import numpy as np
from PIL import Image

TAILLE = 1024

# archive → (fichier de sortie, préfixe des textures)
MOTEURS = {
    "f1.zip": ("f1.glb", "F1_Edited_Engine_MainMetal_"),
    "j-2.zip": ("j2.glb", "J-2_"),
    "j-2s.zip": ("j2s.glb", "J-2S_"),
    "j-2x.zip": ("j2x.glb", "J-2X_"),
}

BLENDER = r'''
import bpy, sys
import numpy as np
fbx, couleur, metal, rugosite, sortie = sys.argv[-5:]
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.fbx(filepath=fbx)
meshes = [o for o in bpy.data.objects if o.type == 'MESH']
bpy.ops.object.select_all(action='DESELECT')
for o in meshes:
    o.select_set(True)
bpy.context.view_layer.objects.active = meshes[0]
if len(meshes) > 1:
    bpy.ops.object.join()
obj = bpy.context.view_layer.objects.active
bpy.ops.object.parent_clear(type='CLEAR_KEEP_TRANSFORM')
bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
for o in list(bpy.data.objects):
    if o is not obj:
        bpy.data.objects.remove(o)

import mathutils

def sommets():
    v = np.empty(len(obj.data.vertices) * 3)
    obj.data.vertices.foreach_get("co", v)
    return v.reshape(-1, 3)

# Repère Blender : axe du moteur (la plus grande dimension) sur Z, sortie vers −Z
# (−Y une fois exporté en glTF).
v = sommets()
axe = int(np.argmax(v.max(0) - v.min(0)))
if axe == 0:
    obj.data.transform(mathutils.Matrix.Rotation(np.pi / 2, 4, 'Y'))
elif axe == 1:
    obj.data.transform(mathutils.Matrix.Rotation(-np.pi / 2, 4, 'X'))

def bouts():
    v = sommets()
    lo, hi = v[:, 2].min(), v[:, 2].max()
    tranche = 0.04 * (hi - lo)
    return v[v[:, 2] < lo + tranche], v[v[:, 2] > hi - tranche], hi

largeur = lambda p: float((p[:, :2].max(0) - p[:, :2].min(0)).max())
bas, haut, hi = bouts()
# La sortie de tuyère est le bout le plus large : elle doit être en bas.
if largeur(haut) > largeur(bas):
    obj.data.transform(mathutils.Matrix.Rotation(np.pi, 4, 'X'))
    bas, haut, hi = bouts()
# Origine : sommet du moteur, dans l'axe de la sortie de tuyère.
centre = (bas[:, :2].max(0) + bas[:, :2].min(0)) / 2
obj.data.transform(mathutils.Matrix.Translation((-centre[0], -centre[1], -hi)))
obj.data.update()

mat = bpy.data.materials.new("Moteur")
mat.use_nodes = True
bsdf = mat.node_tree.nodes["Principled BSDF"]
tex = mat.node_tree.nodes.new("ShaderNodeTexImage")
tex.image = bpy.data.images.load(couleur)
mat.node_tree.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
bsdf.inputs["Metallic"].default_value = float(metal)
bsdf.inputs["Roughness"].default_value = float(rugosite)
obj.data.materials.clear()
obj.data.materials.append(mat)
obj.name = "Moteur"
bpy.ops.export_scene.gltf(filepath=sortie, export_format='GLB', export_extras=True,
                          export_image_format='JPEG', export_yup=True, use_selection=False)
'''


def blender():
    exe = os.environ.get("BLENDER") or shutil.which("blender")
    if not exe:
        raise SystemExit("Blender introuvable (PATH ou BLENDER=)")
    return exe


def moyenne(chemin):
    return float(np.asarray(Image.open(chemin).convert("L"), dtype=np.float32).mean() / 255.0)


def couleur_cuite(couleur, normales, sortie):
    """Couleur ramenée à TAILLE², assombrie selon l'écart des normales à la face (0,55 à 1)."""
    c = np.asarray(Image.open(couleur).convert("RGB").resize((TAILLE, TAILLE), Image.LANCZOS), dtype=np.float32)
    n = np.asarray(Image.open(normales).convert("RGB").resize((TAILLE, TAILLE), Image.LANCZOS), dtype=np.float32)
    nz = np.clip(n[..., 2] / 127.5 - 1.0, 0.0, 1.0)
    ombre = 0.55 + 0.45 * nz ** 2
    Image.fromarray(np.clip(c * ombre[..., None], 0, 255).astype(np.uint8)).save(sortie, quality=92)


def convertir(archive, dossier_sortie, nom, prefixe, tmp):
    racine = tmp / archive.stem
    with zipfile.ZipFile(archive) as z:
        z.extractall(racine)
    fbx = next((racine / "source").glob("*.fbx"))
    tex = racine / "textures"
    couleur = tex / f"{prefixe}BaseColor.png"
    if not couleur.exists():
        couleur = tex / f"{prefixe}Base_Color.png"
    normales = next(tex.glob(f"{prefixe}Normal*.png"))
    cuite = tmp / f"{archive.stem}_couleur.jpg"
    couleur_cuite(couleur, normales, cuite)
    metal = moyenne(tex / f"{prefixe}Metallic.png")
    rugosite = moyenne(tex / f"{prefixe}Roughness.png")
    script = tmp / "moteur_blender.py"
    script.write_text(BLENDER)
    sortie = dossier_sortie / nom
    subprocess.run([blender(), "-b", "--factory-startup", "--python", str(script), "--",
                    str(fbx), str(cuite), f"{metal:.3f}", f"{rugosite:.3f}", str(sortie)],
                   check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    print(f"moteur {nom} : {sortie.stat().st_size // 1024} Kio (métal {metal:.2f}, rugosité {rugosite:.2f})")


def main():
    if len(sys.argv) != 3:
        raise SystemExit(__doc__)
    source, sortie = Path(sys.argv[1]).expanduser(), Path(sys.argv[2])
    sortie.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory() as t:
        for archive, (nom, prefixe) in MOTEURS.items():
            if (source / archive).exists():
                convertir(source / archive, sortie, nom, prefixe, Path(t))
            else:
                print(f"moteur {nom} : {source / archive} absent")


if __name__ == "__main__":
    main()

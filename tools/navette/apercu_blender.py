"""Aperçus d'un .glb généré, rendus par Blender (sans fenêtre).

    blender -b --python tools/navette/apercu_blender.py -- modele.glb sortie_prefixe [vue ...]

Vues : nom=azimut,élévation,distance[,cibleX,cibleY,cibleZ] (degrés, mètres ; repère du
jeu, +Y nez, +Z dessus). Sans vue : quatre vues d'ensemble.
"""
import math
import sys

import bpy
from mathutils import Vector

argv = sys.argv[sys.argv.index("--") + 1:]
model, prefix = argv[0], argv[1]
views = argv[2:] or ["avant=35,20,48", "arriere=200,15,48", "dessus=90,80,52", "dessous=300,-40,48"]

bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=model)
# Le fichier est en Z vers le haut (repère du jeu) mais l'import glTF suppose Y vers le
# haut et tourne les sommets : on revient au repère du jeu.
for obj in bpy.context.scene.objects:
    if obj.parent is None:
        obj.rotation_mode = "XYZ"
        obj.rotation_euler = (math.radians(-90), 0, 0)

scene = bpy.context.scene
scene.render.engine = "CYCLES"
scene.cycles.samples = 24
scene.cycles.use_denoising = True
scene.render.resolution_x, scene.render.resolution_y = 1280, 720
world = bpy.data.worlds.new("w")
scene.world = world
world.use_nodes = True
world.node_tree.nodes["Background"].inputs[0].default_value = (0.35, 0.42, 0.55, 1)
world.node_tree.nodes["Background"].inputs[1].default_value = 0.6
sun = bpy.data.objects.new("sun", bpy.data.lights.new("sun", "SUN"))
sun.data.energy = 4.0
sun.rotation_euler = (math.radians(40), math.radians(-25), math.radians(30))
scene.collection.objects.link(sun)
cam = bpy.data.objects.new("cam", bpy.data.cameras.new("cam"))
cam.data.lens = 50
cam.data.clip_end = 1000
scene.collection.objects.link(cam)
scene.camera = cam

for view in views:
    name, spec = view.split("=")
    v = [float(x) for x in spec.split(",")]
    az, el, dist = math.radians(v[0]), math.radians(v[1]), v[2]
    target = Vector(v[3:6]) if len(v) >= 6 else Vector((0, -9, 1))
    cam.location = target + Vector((math.cos(el) * math.cos(az), math.cos(el) * math.sin(az), math.sin(el))) * dist
    direction = target - cam.location
    cam.rotation_euler = direction.to_track_quat("-Z", "Y").to_euler()
    scene.render.filepath = f"{prefix}_{name}.png"
    bpy.ops.render.render(write_still=True)

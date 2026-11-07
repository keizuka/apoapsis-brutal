#!/usr/bin/env python3
"""Prepare la coque Atlantis (projet shuttle_cockpit) pour le jeu.

    blender -b ~/Projects/shuttle_cockpit/orbiter.blend -P tools/navette/preparer_coque.py -- <sortie>

Sortie : <sortie>/atlantis_clean.glb et <sortie>/atlantis_worn.glb (defaut :
data/models/navette). Coque seule (sans cabine ni panneaux), decimee et textures
plafonnees comme un LOD2, dans le repere de la piece navette_nez.

Le repere est celui du poste : C = translation(OFFSET) x cabine^-1, la meme
transformation que shuttle_cockpit/export_brutal.py applique a l'interieur. La
coque et le poste tombent donc forcément l'un sur l'autre.
"""
import os
import sys

import bpy
from mathutils import Matrix, Vector

HERE = os.path.dirname(os.path.abspath(__file__))
RACINE = os.path.dirname(os.path.dirname(HERE))
INTERIOR = ("Object_11", "Object_15", "Object_19")
OFFSET = Vector((0.0, 2.60, 0.80))
# Repere du jeu mesure sur discovery.glb (tools/navette/discovery.py) : nez a
# Y 8,19, envergure centree, quille a Z -3,829. On y recale la coque Atlantis.
NEZ_Y = 8.19
QUILLE_Z = -3.829
DECIMATE = 0.25
TEXTURE_MAX = 1024


def nettoyer_coque(objs):
    """Eclaircit la coque (tuiles noires gardees, gris de salissure remontes)."""
    faites = set()
    for o in objs:
        for slot in o.material_slots:
            m = slot.material
            if m is None or m.name in faites or not m.use_nodes:
                continue
            faites.add(m.name)
            nt = m.node_tree
            bsdf = next((n for n in nt.nodes if n.type == "BSDF_PRINCIPLED"), None)
            lien = next((l for l in nt.links if bsdf and l.to_socket == bsdf.inputs["Base Color"]), None)
            if lien is None:
                continue
            cv = nt.nodes.new("ShaderNodeRGBCurve")
            c = cv.mapping.curves[3]
            c.points[0].location = (0.0, 0.0)
            c.points[1].location = (1.0, 1.0)
            c.points.new(0.22, 0.2)
            c.points.new(0.5, 0.82)
            cv.mapping.update()
            nt.links.new(lien.from_socket, cv.inputs["Color"])
            nt.links.new(cv.outputs["Color"], bsdf.inputs["Base Color"])
    print("[coque] eclaircie : %d matieres" % len(faites))


def joindre(objs, nom):
    objs = [o for o in objs if o.type == "MESH"]
    bpy.ops.object.select_all(action="DESELECT")
    for o in objs:
        o.select_set(True)
    bpy.context.view_layer.objects.active = objs[0]
    bpy.ops.object.join()
    ob = bpy.context.view_layer.objects.active
    ob.name = ob.data.name = nom
    return ob


def main():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    sortie = argv[0] if argv else os.path.join(RACINE, "data", "models", "navette")
    global DECIMATE
    if len(argv) > 1:
        DECIMATE = float(argv[1])
    os.makedirs(sortie, exist_ok=True)

    cabine = bpy.data.objects["CABIN_ROOT"]
    C = Matrix.Translation(OFFSET) @ cabine.matrix_world.inverted()
    cabine_enfants = set(cabine.children_recursive)
    coque = [o for o in bpy.data.collections["ATLANTIS_HULL"].objects
             if o.name not in INTERIOR and o not in cabine_enfants]

    net = joindre(coque, "Hull")
    # Transformations cuites en un seul maillage, puis passage au repere du poste.
    for o in bpy.data.objects:
        if o.type == "MESH" and o is not net:
            bpy.data.objects.remove(o, do_unlink=True)
    net.data.transform(C @ net.matrix_world)
    net.parent = None
    net.matrix_world = Matrix.Identity(4)

    # Recadrage sur la boite du Discovery (nez, envergure, quille).
    xs = [v.co.x for v in net.data.vertices]
    ys = [v.co.y for v in net.data.vertices]
    zs = [v.co.z for v in net.data.vertices]
    dx = -(min(xs) + max(xs)) * 0.5
    dy = NEZ_Y - max(ys)
    dz = QUILLE_Z - min(zs)
    print("[coque] bbox brute x[%.2f %.2f] y[%.2f %.2f] z[%.2f %.2f]"
          % (min(xs), max(xs), min(ys), max(ys), min(zs), max(zs)))
    print("[coque] recalage dx=%.3f dy=%.3f dz=%.3f" % (dx, dy, dz))
    net.data.transform(Matrix.Translation(Vector((dx, dy, dz))))

    net.modifiers.new("LOD", "DECIMATE").ratio = DECIMATE
    for img in bpy.data.images:
        if max(img.size) > TEXTURE_MAX:
            f = TEXTURE_MAX / max(img.size)
            img.scale(max(1, int(img.size[0] * f)), max(1, int(img.size[1] * f)))

    for o in [o for o in bpy.data.objects if o.type != "MESH"]:
        bpy.data.objects.remove(o, do_unlink=True)

    def exporter(nom):
        chemin = os.path.join(sortie, nom)
        bpy.ops.export_scene.gltf(filepath=chemin, export_format="GLB", export_yup=False,
                                  export_apply=True, export_cameras=False, export_lights=False,
                                  export_extras=True, export_image_format="JPEG",
                                  export_image_quality=85, export_animations=False)
        dg = bpy.context.evaluated_depsgraph_get()
        me = net.evaluated_get(dg).to_mesh()
        tris = sum(len(p.vertices) - 2 for p in me.polygons)
        net.evaluated_get(dg).to_mesh_clear()
        print("[coque] -> %s : %d triangles" % (chemin, tris))

    exporter("atlantis_worn.glb")
    # Variante propre : la courbe s'ajoute aux matieres, on exporte ensuite.
    nettoyer_coque([net])
    exporter("atlantis_clean.glb")


if __name__ == "__main__":
    main()

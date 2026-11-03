"""Extrait un maillage Apollo (Blender) vers un .npz lisible par convertir.py.

    blender -b --factory-startup -P tools/apollo/extraire.py -- \
        ~/ApoapsisApolloCM/cm_exterior-render_ready.blend /tmp/apollo_ext.npz --ratio 0.25

Les fichiers .blend de la numérisation Smithsonian sont en centimètres, dans le repère
du module (Z vers le haut, -Y vers les fenêtres/écoutille). On les amène dans le repère
de la pièce Apoapsis (mètres, +Y vers le tunnel, -Z vers l'avant) :

    x_piece = -x_scan/100 - 0.0025
    y_piece =  z_scan/100 - 1.943
    z_piece =  y_scan/100 + 0.0065

Le bas du bouclier tombe ainsi à y = -1.507 (bas de la pièce, hauteur 3,014 m) ; le
haut du tunnel extérieur à y = +1.234, les 0,273 m restants étant la sonde d'amarrage.
Les deux fichiers (extérieur et intérieur) partagent ce repère.

Le script joint tous les objets, applique les transformations, décime le maillage
entier, puis écrit les triangles par matériau avec positions/normales/UV et les
métadonnées (texture ambiante, couleur de base, aire, bornes UV). Les UV restent dans
le repère Blender (V vers le haut) ; convertir.py les retourne pour l'atlas.
"""
import json
import os
import sys

import bpy
import numpy as np
from mathutils import Vector


def arg_value(name, default=None):
    if name in sys.argv:
        i = sys.argv.index(name)
        if i + 1 < len(sys.argv):
            return sys.argv[i + 1]
    return default


def base_image(material):
    """Image de couleur branchée sur la couleur de base (et non une normale)."""
    if not material or not material.use_nodes:
        return None
    nodes = material.node_tree.nodes
    links = material.node_tree.links
    principled = next((n for n in nodes if n.type == "BSDF_PRINCIPLED"), None)
    seen = set()

    def walk(socket):
        for link in links:
            if link.to_socket == socket and link.from_node.name not in seen:
                node = link.from_node
                seen.add(node.name)
                if node.type == "TEX_IMAGE" and node.image:
                    return node.image
                # Mix / multiplication / gamma : on cherche des deux côtés.
                for inp in node.inputs:
                    image = walk(inp)
                    if image is not None:
                        return image
        return None

    if principled is not None:
        image = walk(principled.inputs["Base Color"])
        if image is not None:
            return image
    # Repli : une texture « ambient » (les scans nomment ainsi la couleur).
    candidates = [n.image for n in nodes if n.type == "TEX_IMAGE" and n.image]
    for image in candidates:
        name = os.path.basename(image.filepath).lower()
        if "ambient" in name or "albedo" in name or "diffuse" in name:
            return image
    return candidates[0] if candidates else None


def principled_value(material, key, default):
    if material and material.use_nodes:
        node = next((n for n in material.node_tree.nodes if n.type == "BSDF_PRINCIPLED"), None)
        if node is not None and key in node.inputs:
            value = node.inputs[key].default_value
            if hasattr(value, "__len__"):
                return [round(float(x), 4) for x in value]
            return float(value)
    return default


def main():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    if len(argv) < 2:
        raise SystemExit("usage: blender -b -P extraire.py -- <blend> <sortie.npz> [--ratio 0.1]")
    blend, output = argv[0], argv[1]
    ratio = float(arg_value("--ratio", "0.1"))

    bpy.ops.wm.open_mainfile(filepath=blend)
    meshes = [o for o in bpy.data.objects if o.type == "MESH" and len(o.data.vertices) > 0]
    if not meshes:
        raise SystemExit("aucun maillage")
    bpy.ops.object.select_all(action="DESELECT")
    for o in meshes:
        o.hide_set(False)
        o.hide_viewport = False
        o.select_set(True)
    bpy.context.view_layer.objects.active = meshes[0]
    bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
    bpy.ops.object.join()
    obj = bpy.context.view_layer.objects.active
    me = obj.data
    print(f"[apollo] joint : {len(me.vertices)} sommets, {len(me.polygons)} faces, {len(me.materials)} matériaux", flush=True)

    if ratio < 1.0:
        modifier = obj.modifiers.new("decimation", "DECIMATE")
        modifier.ratio = ratio
        modifier.use_collapse_triangulate = True
        bpy.ops.object.modifier_apply(modifier=modifier.name)
    me = obj.data
    me.calc_loop_triangles()
    print(f"[apollo] décimé : {len(me.vertices)} sommets, {len(me.loop_triangles)} triangles", flush=True)

    uv_layer = me.uv_layers.active or (me.uv_layers[0] if me.uv_layers else None)
    if uv_layer is None:
        raise SystemExit("aucune couche UV")
    try:
        corner_normals = me.corner_normals
    except AttributeError:
        corner_normals = None

    # Un seau par matériau : les sommets ne sont partagés qu'à l'intérieur d'un matériau.
    buckets = {}
    material_info = {}
    for poly in me.polygons:
        slot = poly.material_index
        material = me.materials[slot] if slot < len(me.materials) else None
        name = material.name if material is not None else "(sans matériau)"
        if name not in buckets:
            buckets[name] = {"pos": [], "nrm": [], "uv": [], "tri": [], "index": {}, "tris": 0, "area": 0.0}
            image = base_image(material)
            path = None
            size = None
            if image is not None:
                path = os.path.abspath(bpy.path.abspath(image.filepath)) if image.filepath else None
                if path and not os.path.isfile(path):
                    path = None
                if path:
                    size = [int(image.size[0]), int(image.size[1])]
            material_info[name] = {
                "name": name,
                "image": path,
                "image_size": size,
                "base": principled_value(material, "Base Color", [0.72, 0.72, 0.72]),
                "metallic": principled_value(material, "Metallic", 0.0),
                "roughness": principled_value(material, "Roughness", 0.6),
                "glass": bool(material is not None and ("glass" in name.lower() or "vitr" in name.lower())),
            }
        bucket = buckets[name]
        bucket["tris"] += len(poly.vertices) - 2
        bucket["area"] += poly.area * 1e-4  # cm² -> m²

    for lt in me.loop_triangles:
        poly = me.polygons[lt.polygon_index]
        slot = poly.material_index
        material = me.materials[slot] if slot < len(me.materials) else None
        name = material.name if material is not None else "(sans matériau)"
        bucket = buckets[name]
        triangle = []
        for li in lt.loops:
            vi = me.loops[li].vertex_index
            uv = uv_layer.data[li].uv
            if corner_normals is not None:
                normal = corner_normals[li].vector
            else:
                normal = me.vertices[vi].normal
            key = (vi, round(uv.x, 6), round(uv.y, 6),
                   round(normal.x, 4), round(normal.y, 4), round(normal.z, 4))
            index = bucket["index"].get(key)
            if index is None:
                index = len(bucket["pos"])
                bucket["index"][key] = index
                co = me.vertices[vi].co
                bucket["pos"].append((co.x, co.y, co.z))
                bucket["nrm"].append((normal.x, normal.y, normal.z))
                bucket["uv"].append((uv.x, uv.y))
            triangle.append(index)
        bucket["tri"].append(triangle)

    # Repère de la pièce. Les coordonnées du .blend sont en centimètres.
    def position(p):
        x, y, z = p
        return (-x * 0.01 - 0.0025, z * 0.01 - 1.943, y * 0.01 + 0.0065)

    def normal(n):
        x, y, z = n
        return (-x, z, y)

    positions, normals, uvs, triangles, tri_material, vert_material = [], [], [], [], [], []
    materials = []
    for mat_index, (name, bucket) in enumerate(buckets.items()):
        if not bucket["pos"]:
            continue
        info = material_info[name]
        uv_array = np.asarray(bucket["uv"], np.float64)
        info["uv_min"] = [float(uv_array[:, 0].min()), float(uv_array[:, 1].min())]
        info["uv_max"] = [float(uv_array[:, 0].max()), float(uv_array[:, 1].max())]
        info["triangles"] = bucket["tris"]
        info["area"] = round(float(bucket["area"]), 5)
        info["index"] = len(materials)
        materials.append(info)

        base = len(positions)
        positions.extend(position(p) for p in bucket["pos"])
        normals.extend(normal(n) for n in bucket["nrm"])
        uvs.extend(bucket["uv"])
        vert_material.extend([mat_index] * len(bucket["pos"]))
        for tri in bucket["tri"]:
            triangles.append((base + tri[0], base + tri[1], base + tri[2]))
            tri_material.append(mat_index)

    pos = np.asarray(positions, np.float32)
    nrm = np.asarray(normals, np.float32)
    uv = np.asarray(uvs, np.float32)
    tri = np.asarray(triangles, np.int32)
    tri_mat = np.asarray(tri_material, np.int32)
    vert_mat = np.asarray(vert_material, np.int32)
    np.savez(output, pos=pos, nrm=nrm, uv=uv, tri=tri, tri_mat=tri_mat, vert_mat=vert_mat,
             materials=json.dumps(materials, ensure_ascii=False))
    print(f"[apollo] {output} : {len(pos)} sommets, {len(tri)} triangles, {len(materials)} matériaux", flush=True)


if __name__ == "__main__":
    main()

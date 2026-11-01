"""Conversion de pièces Bluedog Design Bureau (KSP, format .mu) en modèles glTF du jeu.

    blender -b --python tools/bluedog/convertir.py -- recette.json dossier_GameData dossier_sortie

La recette (tools/bluedog/<famille>.json) liste les modèles à produire : fichier .mu
source, objets à écarter (variantes non retenues, sac d'atterrissage déployé…),
échelle (Bluedog est à l'échelle de KSP, ≈ 0,64 du réel). Pour chaque modèle : les
maillages gardés (sans les colliders) sont figés dans leur pose, réunis, mis à
l'échelle et centrés (axe de la pièce = +Y du glTF, le nez en haut), leurs textures
DDS converties et embarquées ; un résumé (hauteur, rayons) est écrit dans
<sortie>/resume.json pour les fichiers de pièces.

Bluedog : CC BY-NC-SA 4.0 (CobaltWolf et contributeurs) — voir data/models/ATTRIBUTION.md.
Il faut l'extension Blender io_object_mu (taniwha) pour lire les .mu.
"""
import json
import math
import os
import re
import sys

import addon_utils
import bpy
from mathutils import Matrix, Vector

argv = sys.argv[sys.argv.index("--") + 1:]
recipe_path, gamedata, out_dir = argv[0], argv[1], argv[2]
recipe = json.load(open(recipe_path))
os.makedirs(out_dir, exist_ok=True)


def clean(name):
    """Nom sans les décorations de l'importeur (« ∧ », « .001 », « .skin »)."""
    name = name.replace("∧", "")
    name = re.sub(r"\.\d{3}$", "", name)
    return name


def chain(obj):
    """Noms de l'objet, de ses parents et des os d'armature auxquels il est rattaché."""
    names = []
    while obj is not None:
        names.append(clean(obj.name))
        if obj.parent is not None and obj.parent_type == "BONE" and obj.parent_bone:
            bone = obj.parent.data.bones.get(obj.parent_bone)
            while bone is not None:
                names.append(clean(bone.name))
                bone = bone.parent
        obj = obj.parent
    return names


def base_image(material):
    """Texture de couleur d'un matériau importé (ni normale, ni émission)."""
    if material is None or not material.use_nodes:
        return None
    best = None
    for node in material.node_tree.nodes:
        if node.type == "TEX_IMAGE" and node.image is not None:
            n = node.image.name.lower()
            if any(k in n for k in ("nrm", "normal", "emit", "_em", "spec")):
                continue
            best = best or node.image
    return best


def opaque(image):
    """Copie sans alpha : dans KSP l'alpha porte la brillance, le jeu y lirait une opacité."""
    name = image.name + "_opaque"
    if name in bpy.data.images:
        return bpy.data.images[name]
    w, h = image.size
    px = [0.0] * (w * h * 4)
    image.pixels.foreach_get(px)
    px[3::4] = [1.0] * (w * h)
    out = bpy.data.images.new(name, w, h, alpha=False)
    out.pixels.foreach_set(px)
    out.file_format = "PNG"
    out.pack()
    return out


def simple_material(source, cache):
    image = base_image(source)
    key = image.name if image else (source.name if source else "_sans")
    if key in cache:
        return cache[key]
    mat = bpy.data.materials.new(f"bdb_{key}")
    mat.use_nodes = True
    nodes = mat.node_tree.nodes
    bsdf = nodes.get("Principled BSDF")
    bsdf.inputs["Metallic"].default_value = 0.0
    bsdf.inputs["Roughness"].default_value = 0.6
    if image is not None:
        tex = nodes.new("ShaderNodeTexImage")
        tex.image = opaque(image)
        mat.node_tree.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
    cache[key] = mat
    return mat


def cfg_nodes(cfg):
    """(bas, haut) : Y des nœuds node_stack_bottom / node_stack_top du .cfg."""
    if not os.path.exists(cfg):
        return None
    found = {}
    for line in open(cfg, encoding="utf-8", errors="replace"):
        m = re.match(r"\s*node_stack_(top|bottom)\s*=\s*([-\d.eE]+)\s*,\s*([-\d.eE]+)", line)
        if m and m.group(1) not in found:
            found[m.group(1)] = float(m.group(3))
    if "top" in found and "bottom" in found:
        return found["bottom"], found["top"]
    return None


def parse_cfg(path):
    """Fichier de configuration KSP → arbre de (nom, {clé: [valeurs]}, [enfants])."""
    root = ("ROOT", {}, [])
    stack = [root]
    pending = None
    for raw in open(path, encoding="utf-8", errors="replace"):
        line = raw.split("//", 1)[0].strip()
        if not line:
            continue
        while line:
            if line.startswith("{"):
                node = (pending or "", {}, [])
                stack[-1][2].append(node)
                stack.append(node)
                pending = None
                line = line[1:].strip()
            elif line.startswith("}"):
                if len(stack) > 1:
                    stack.pop()
                line = line[1:].strip()
            elif "=" in line.split("{")[0].split("}")[0]:
                body = re.split(r"[{}]", line, maxsplit=1)[0]
                k, v = body.split("=", 1)
                stack[-1][1].setdefault(k.strip(), []).append(v.strip())
                line = line[len(body):].strip()
            else:
                body = re.split(r"[{}]", line, maxsplit=1)[0]
                pending = body.strip()
                line = line[len(body):].strip()
    return root


def b9_variants(cfg_path, chosen):
    """Transformations à écarter (sous-types non retenus des ModuleB9PartSwitch) et
    nœuds déplacés par les sous-types retenus. chosen : {moduleID: nom du sous-type} ;
    un sélecteur absent garde son premier sous-type (celui de KSP par défaut)."""
    if not os.path.exists(cfg_path):
        return set(), {}
    excluded, kept, nodes = set(), set(), {}

    def walk(node):
        name, keys, children = node
        if name == "MODULE" and keys.get("name", [""])[0] == "ModuleB9PartSwitch":
            mid = keys.get("moduleID", [""])[0]
            subs = [c for c in children if c[0] == "SUBTYPE"]
            want = chosen.get(mid)
            pick = next((c for c in subs if c[1].get("name", [""])[0] == want), subs[0] if subs else None)
            for c in subs:
                transforms = set(c[1].get("transform", []))
                if c is pick:
                    kept.update(transforms)
                    for n in c[2]:
                        if n[0] == "NODE" and "position" in n[1]:
                            y = float(n[1]["position"][0].split(",")[1])
                            nodes[n[1].get("name", [""])[0]] = y
                else:
                    excluded.update(transforms)
        for c in children:
            walk(c)
    walk(parse_cfg(cfg_path))
    return excluded - kept, nodes


def patch_mu_importer():
    """L'importeur .mu abandonne un os d'armature sans composant avec tous ses enfants
    (ex. le cardan des moteurs de l'Atlas et ses tuyères) : on visite quand même ses
    enfants."""
    import importlib
    imm = importlib.import_module(next(m for m in sys.modules if m.endswith("import_mu.import_mu")))
    original = imm.create_object

    def create_object(mu, muobj, parent):
        if (hasattr(muobj, "bone") and not getattr(muobj, "force_import", False)
                and muobj not in mu.imported_objects
                and not any(type(c) in imm.type_handlers for c in muobj.components)):
            mu.imported_objects.add(muobj)
            for child in muobj.children:
                create_object(mu, child, parent)
            return None
        return original(mu, muobj, parent)

    imm.create_object = create_object

    # create_bindPose : sa branche d'erreur cite un attribut absent et plante l'import
    # (LR87 du Titan) ; on la recompile sans ce message.
    import inspect
    import textwrap
    arm = importlib.import_module(next(m for m in sys.modules if m.endswith("import_mu.armature")))
    if not getattr(arm, "_apoapsis_patched", False):
        code = textwrap.dedent(inspect.getsource(arm.create_bindPose))
        code = code.replace('print(f"ERROR: {e}, for armature: {muobj.armature}")', "pass")
        exec(compile(code, arm.__file__, "exec"), arm.__dict__)
        arm._apoapsis_patched = True
        mesh_mod = importlib.import_module(next(m for m in sys.modules if m.endswith("import_mu.mesh")))
        mesh_mod.create_bindPose = arm.create_bindPose  # importée par nom dans mesh.py


summary = {}
for item in recipe["models"]:
    bpy.ops.wm.read_factory_settings(use_empty=True)
    addon_utils.enable("io_object_mu", default_set=True)
    patch_mu_importer()
    src = os.path.join(gamedata, item["mu"])
    bpy.ops.import_object.ksp_mu(filepath=src)
    bpy.context.view_layer.update()

    cfg_path = os.path.join(gamedata, item["cfg"]) if "cfg" in item else os.path.splitext(src)[0] + ".cfg"
    b9_excluded, b9_nodes = b9_variants(cfg_path, item.get("variants", {}))
    exclude = set(item.get("exclude", [])) | b9_excluded
    keep = []
    for obj in list(bpy.context.scene.objects):
        if obj.type != "MESH":
            continue
        names = chain(obj)
        if "collider" in obj.name.lower() or any(n in exclude for n in names):
            continue
        keep.append(obj)
    if not keep:
        print(f"[bluedog] {item['name']} : rien à garder", file=sys.stderr)
        continue

    # Copies figées dans le repère monde (armatures ôtées : pose de repos).
    cache = {}
    frozen = []
    glass_names = set(item.get("glass", []))
    glass_mat = None
    if glass_names:
        glass_mat = bpy.data.materials.new("bdb_verre")
        glass_mat["finish"] = "glass"
        glass_mat.diffuse_color = (0.6, 0.7, 0.75, 1.0)
    for obj in keep:
        mesh = obj.data.copy()
        mesh.transform(obj.matrix_world)
        # Les DDS de KSP sont rangées tête en bas : on retourne les V.
        for layer in mesh.uv_layers:
            for loop in layer.data:
                loop.uv.y = 1.0 - loop.uv.y
        is_glass = glass_mat is not None and any(n in glass_names for n in chain(obj))
        for i, slot in enumerate(mesh.materials):
            mesh.materials[i] = glass_mat if is_glass else simple_material(slot, cache)
        new = bpy.data.objects.new(clean(obj.name), mesh)
        bpy.context.scene.collection.objects.link(new)
        frozen.append(new)
    # Pièces radiales fusionnées (ailerons…) : copies tournées autour de l'axe.
    for extra in item.get("extra", []):
        before = set(bpy.context.scene.objects)
        bpy.ops.import_object.ksp_mu(filepath=os.path.join(gamedata, extra["mu"]))
        bpy.context.view_layer.update()
        ex_exclude = set(extra.get("exclude", []))
        offset = Matrix.Translation(Vector(extra.get("offset", (0, 0, 0))))
        for obj in [o for o in bpy.context.scene.objects if o not in before and o.type == "MESH"]:
            if "collider" in obj.name.lower() or any(n in ex_exclude for n in chain(obj)):
                continue
            for angle in extra.get("rotations", [0]):
                mesh = obj.data.copy()
                mesh.transform(Matrix.Rotation(math.radians(angle), 4, "Z") @ offset @ obj.matrix_world)
                for layer in mesh.uv_layers:
                    for loop in layer.data:
                        loop.uv.y = 1.0 - loop.uv.y
                for i, slot in enumerate(mesh.materials):
                    mesh.materials[i] = simple_material(slot, cache)
                new = bpy.data.objects.new(clean(obj.name), mesh)
                bpy.context.scene.collection.objects.link(new)
                frozen.append(new)
    for obj in list(bpy.context.scene.objects):
        if obj not in frozen:
            bpy.data.objects.remove(obj, do_unlink=True)
    bpy.ops.object.select_all(action="DESELECT")
    for obj in frozen:
        obj.select_set(True)
    bpy.context.view_layer.objects.active = frozen[0]
    if len(frozen) > 1:
        bpy.ops.object.join()
    obj = bpy.context.view_layer.objects.active

    # Intérieur (IVA) : l'espace intérieur de KSP a le nez de la capsule vers −Z ; une
    # rotation de −90° autour de X le ramène dans le repère de la pièce.
    if item.get("rotate_x"):
        obj.data.transform(Matrix.Rotation(math.radians(item["rotate_x"]), 4, "X"))
    # Position du MODEL dans le .cfg (unités KSP, vers le haut).
    if item.get("translate_z"):
        obj.data.transform(Matrix.Translation((0, 0, item["translate_z"])))
    # Échelle, centrage (l'axe de la pièce est Z dans Blender, +Y une fois exporté).
    scale = item.get("scale", recipe.get("scale", 1.0))
    obj.data.transform(Matrix.Scale(scale, 4))
    zs = [v.co.z for v in obj.data.vertices]
    zmin, zmax = min(zs), max(zs)
    # Nœuds d'attache du .cfg (KSP : Y vers le haut) : la pièce est centrée entre eux
    # et sa hauteur est leur écart, pour que l'empilement du jeu retombe juste.
    nodes = cfg_nodes(cfg_path)
    if nodes is not None and ("top" in b9_nodes or "bottom" in b9_nodes):
        nodes = (b9_nodes.get("bottom", nodes[0]), b9_nodes.get("top", nodes[1]))
    if "nodes" in item:
        nodes = tuple(item["nodes"])
    if item.get("center", True) is False:
        nodes = None  # garder l'origine de la pièce (intérieurs)
    if nodes is not None and nodes[1] is None:
        nodes = (nodes[0], zmax / scale)  # pas de nœud haut : le sommet du maillage
    if nodes is not None:
        zc = (nodes[0] + nodes[1]) / 2 * scale
        height = (nodes[1] - nodes[0]) * scale
    elif item.get("center", True) is False:
        # Même origine que le modèle de la pièce, centré entre ses nœuds (origin_z, en
        # unités KSP).
        zc = item.get("origin_z", 0.0) * scale
        height = zmax - zmin
    else:
        zc = (zmin + zmax) / 2
        height = zmax - zmin
    obj.data.transform(Matrix.Translation((0, 0, -zc)))
    obj.data.update()
    radius = max(math.hypot(v.co.x, v.co.y) for v in obj.data.vertices)
    top = [math.hypot(v.co.x, v.co.y) for v in obj.data.vertices if v.co.z > (zmax - zc) - 0.08 * height]
    bottom = [math.hypot(v.co.x, v.co.y) for v in obj.data.vertices if v.co.z < (zmin - zc) + 0.08 * height]

    path = os.path.join(out_dir, item["name"] + ".glb")
    bpy.ops.export_scene.gltf(filepath=path, export_format="GLB", use_selection=False, export_yup=True,
                              export_apply=True, export_image_format="AUTO", export_materials="EXPORT",
                              export_extras=True)
    summary[item["name"]] = {
        "height": round(height, 3),
        "radius": round(radius, 3),
        "radius_top": round(max(top) if top else radius, 3),
        "radius_bottom": round(max(bottom) if bottom else radius, 3),
        "nodes": nodes is not None,
        "z_min": round(zmin - zc, 3),
        "z_max": round(zmax - zc, 3),
    }
    print(f"[bluedog] {item['name']} : {len(obj.data.vertices)} sommets, hauteur {height:.3f} m, rayon {radius:.3f} m")

    # Repères d'un poste intérieur (œil, toile, manette), écrits à côté du modèle pour
    # CockpitInterior : <nom>.json.
    if "anchors" in item:
        with open(os.path.join(out_dir, item["name"] + ".json"), "w") as f:
            json.dump(item["anchors"], f, indent="\t")

with open(os.path.join(out_dir, "resume.json"), "w") as f:
    json.dump(summary, f, indent=1)

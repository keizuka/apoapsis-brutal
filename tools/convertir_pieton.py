# Personnage Mixamo (FBX) → data/models/pieton.glb, tenue de ville du visiteur du centre spatial.
#   blender -b -P tools/convertir_pieton.py -- <entree.fbx> data/models/pieton.glb
# Sans animation (la marche est procédurale, SuitAnimation), textures de couleur seules en 1024,
# cils ôtés, cheveux en découpe alpha (alphaMode MASK → fini Cutout du jeu).
import bpy, sys
out = sys.argv[-1]
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.fbx(filepath=sys.argv[-2])
for a in list(bpy.data.actions):
    bpy.data.actions.remove(a)
arm = [o for o in bpy.data.objects if o.type == 'ARMATURE'][0]
arm.animation_data_clear()
for b in arm.pose.bones:
    b.matrix_basis.identity()
# Cils : minuscules cartes alpha, inutiles à cette distance.
for o in [o for o in bpy.data.objects if o.name.endswith("Eyelashes")]:
    bpy.data.objects.remove(o)
for m in bpy.data.materials:
    nt = m.node_tree
    bsdf = next(n for n in nt.nodes if n.type == 'BSDF_PRINCIPLED')
    base = bsdf.inputs['Base Color'].links[0].from_node if bsdf.inputs['Base Color'].links else None
    alpha = bsdf.inputs['Alpha'].links[0].from_node if bsdf.inputs['Alpha'].links else None
    # Seule la couleur sert au jeu : relief, brillance, spéculaire ôtés.
    for n in list(nt.nodes):
        if n.type in ('TEX_IMAGE', 'NORMAL_MAP') and n not in (base, alpha):
            nt.nodes.remove(n)
    if alpha is not None and alpha is not base:
        nt.links.new(base.outputs['Alpha'], bsdf.inputs['Alpha'])
        nt.nodes.remove(alpha)
    print("MAT", m.name, "alpha" if bsdf.inputs['Alpha'].links else "opaque")
    if bsdf.inputs['Alpha'].links:
        m.blend_method = 'CLIP'
        m.alpha_threshold = 0.5
        try: m.surface_render_method = 'DITHERED'
        except Exception: pass
    bsdf.inputs['Metallic'].default_value = 0.0
for img in bpy.data.images:
    if img.users and img.size[0] > 1024:
        img.scale(1024, 1024)
bpy.ops.export_scene.gltf(filepath=out, export_format='GLB', export_animations=False, export_skins=True,
                          export_yup=True, export_image_format='AUTO', export_morph=False)

# L'exportateur écrit BLEND pour les matériaux à alpha : on le passe en MASK dans le GLB.
import json, struct
b = open(out, 'rb').read()
n = struct.unpack_from('<I', b, 12)[0]
j = json.loads(b[20:20 + n])
rest = b[20 + n:]
for m in j['materials']:
    if m.get('alphaMode') == 'BLEND':
        m['alphaMode'] = 'MASK'
        m['alphaCutoff'] = 0.5
data = json.dumps(j, separators=(',', ':')).encode()
data += b' ' * ((4 - len(data) % 4) % 4)
open(out, 'wb').write(struct.pack('<III', 0x46546C67, 2, 20 + len(data) + len(rest))
                      + struct.pack('<II', len(data), 0x4E4F534A) + data + rest)

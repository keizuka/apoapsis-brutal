"""Retire d'un .glb les images référencées par fichier externe (uri), absentes du dépôt
NASA, et les textures et liens de matériaux qui en dépendent ; le reste est intact.

    python3 tools/glb_sans_images_externes.py entree.glb sortie.glb
"""
import json
import struct
import sys

source, target = sys.argv[1], sys.argv[2]
data = open(source, 'rb').read()
offset, chunks = 12, []
while offset < len(data):
    length, kind = struct.unpack_from('<II', data, offset)
    chunks.append([kind, data[offset + 8:offset + 8 + length]])
    offset += 8 + length

gltf = json.loads(chunks[0][1])
images = gltf.get('images', [])
external = {i for i, image in enumerate(images) if 'uri' in image and not image['uri'].startswith('data:')}
if external:
    keep = [i for i in range(len(images)) if i not in external]
    remap = {old: new for new, old in enumerate(keep)}
    gltf['images'] = [images[i] for i in keep]
    dropped_textures, textures = set(), []
    for index, texture in enumerate(gltf.get('textures', [])):
        sources = [texture.get('source')] + [e.get('source') for e in texture.get('extensions', {}).values()]
        if any(s in external for s in sources if s is not None):
            dropped_textures.add(index)
            continue
        if 'source' in texture:
            texture['source'] = remap[texture['source']]
        for extension in texture.get('extensions', {}).values():
            if 'source' in extension:
                extension['source'] = remap[extension['source']]
        textures.append(texture)
    texture_remap = {old: new for new, old in enumerate(i for i in range(len(gltf.get('textures', []))) if i not in dropped_textures)}
    gltf['textures'] = textures

    def fix(node):
        if isinstance(node, dict):
            for key in list(node):
                value = node[key]
                if isinstance(value, dict) and 'index' in value and key.endswith('Texture'):
                    if value['index'] in dropped_textures:
                        del node[key]
                        continue
                    value['index'] = texture_remap[value['index']]
                fix(value)
        elif isinstance(node, list):
            for item in node:
                fix(item)

    fix(gltf.get('materials', []))
    for key in ('images', 'textures', 'samplers'):
        if not gltf.get(key):
            gltf.pop(key, None)

payload = json.dumps(gltf, separators=(',', ':')).encode()
payload += b' ' * (-len(payload) % 4)
chunks[0][1] = payload
body = b''.join(struct.pack('<II', len(c), kind) + c for kind, c in chunks)
open(target, 'wb').write(struct.pack('<4sII', b'glTF', 2, 12 + len(body)) + body)

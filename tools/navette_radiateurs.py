"""Retire les radiateurs de soute (PLBD.*.Radiator) des GLB de l'orbiteur.

Les panneaux partent des portes de soute ; dessinés à poste fixe, ils ressortaient
à l'intérieur de la soute (et sous la coque). Ils ne sont pas encore déployables :
on les enlève du graphe de scène, sans toucher aux maillages ni aux accesseurs.

    python3 tools/navette_radiateurs.py data/models/navette/atlantis_clean.glb
"""
import json, struct, sys, shutil

for path in sys.argv[1:]:
    raw = open(path, 'rb').read()
    magic, ver, total = struct.unpack('<III', raw[:12])
    assert magic == 0x46546C67, path
    jlen, jtype = struct.unpack('<II', raw[12:20])
    assert jtype == 0x4E4F534A
    js = json.loads(raw[20:20 + jlen])
    rest = raw[20 + jlen:]

    nodes = js['nodes']
    drop = {i for i, n in enumerate(nodes) if n.get('name', '').endswith('.Radiator')}
    if not drop:
        print(f'{path} : rien à retirer')
        continue

    def prune(seq):
        return [i for i in seq if i not in drop]

    for scene in js.get('scenes', []):
        scene['nodes'] = prune(scene.get('nodes', []))
    for node in nodes:
        if 'children' in node:
            node['children'] = prune(node['children'])

    data = json.dumps(js, separators=(',', ':')).encode()
    data += b' ' * (-len(data) % 4)
    out = struct.pack('<III', magic, ver, 12 + 8 + len(data) + len(rest)) + struct.pack('<II', len(data), jtype) + data + rest
    shutil.copy2(path, '/tmp/' + path.rsplit('/', 1)[-1] + '.bak')
    open(path, 'wb').write(out)
    print(f'{path} : {len(drop)} radiateur(s) retiré(s) du graphe')

"""Écriture d'un fichier glTF 2.0 binaire (.glb) minimal : un nœud (ou plusieurs, nommés,
avec write_scene), un maillage par nœud, une primitive par matériau (positions, normales, coordonnées de texture, indices 32 bits),
matériaux PBR avec texture de couleur PNG embarquée.

Repère : celui du jeu tel quel (mètres, +Y = nez, +Z = dessus) — la pièce le lit avec
"axes": ["X", "Y", "Z"] et "scale": 1.
"""
import io
import json
import struct

import numpy as np


class Material:
    def __init__(self, name, color=(1.0, 1.0, 1.0), image=None, metallic=0.0, roughness=0.6, emissive=None,
                 finish=None):
        self.name = name
        # Fini du jeu (extras.finish) : paint, metal, matte, glass, emissive. Sans lui, mat.
        self.finish = finish or ("metal" if metallic >= 0.9 else "glass" if roughness < 0.1 else None)
        self.color = color
        self.image = image          # PIL.Image RGBA/RGB ou None
        self.metallic = metallic
        self.roughness = roughness
        self.emissive = emissive


class Mesh:
    """Accumule des triangles par matériau."""

    def __init__(self):
        self.parts = {}  # nom de matériau → (Material, [pos], [nrm], [uv], [idx], compteur)

    def add(self, material, positions, normals, uvs, triangles):
        positions = np.asarray(positions, np.float32).reshape(-1, 3)
        normals = np.asarray(normals, np.float32).reshape(-1, 3)
        uvs = np.asarray(uvs, np.float32).reshape(-1, 2)
        triangles = np.asarray(triangles, np.int64).reshape(-1, 3)
        entry = self.parts.setdefault(material.name, [material, [], [], [], [], 0])
        base = entry[5]
        entry[1].append(positions)
        entry[2].append(normals)
        entry[3].append(uvs)
        entry[4].append(triangles + base)
        entry[5] = base + len(positions)

    def write(self, path, name="modele"):
        write_scene(path, [(name, self, None)], name)


def write_scene(path, nodes, name="modele"):
    """Écrit plusieurs maillages, chacun sous son nœud nommé : [(nom, Mesh, translation ou None)].
    Les sommets d'un maillage sont exprimés dans le repère de son nœud (translation = pivot
    d'une pièce mobile)."""
    buffer = bytearray()
    views, accessors, materials, textures, images = [], [], [], [], []
    meshes, doc_nodes = [], []

    def view(data, target=None):
        while len(buffer) % 4:
            buffer.append(0)
        offset = len(buffer)
        buffer.extend(data)
        v = {"buffer": 0, "byteOffset": offset, "byteLength": len(data)}
        if target:
            v["target"] = target
        views.append(v)
        return len(views) - 1

    def accessor(array, kind, component=5126, target=34962, minmax=False):
        index = view(array.tobytes(), target)
        a = {"bufferView": index, "componentType": component, "count": int(array.shape[0]), "type": kind}
        if minmax:
            a["min"] = [float(x) for x in array.min(axis=0)]
            a["max"] = [float(x) for x in array.max(axis=0)]
        accessors.append(a)
        return len(accessors) - 1

    known = {}
    for node_name, mesh, translation in nodes:
        primitives = []
        for material, pos, nrm, uv, idx, _ in mesh.parts.values():
            p = np.concatenate(pos).astype(np.float32)
            n = np.concatenate(nrm).astype(np.float32)
            n /= np.maximum(np.linalg.norm(n, axis=1, keepdims=True), 1e-9)
            t = np.concatenate(uv).astype(np.float32)
            i = np.concatenate(idx).astype(np.uint32).reshape(-1)
            if material.name not in known:
                pbr = {"baseColorFactor": [*material.color, 1.0], "metallicFactor": material.metallic,
                       "roughnessFactor": material.roughness}
                if material.image is not None:
                    png = io.BytesIO()
                    material.image.save(png, "PNG", optimize=True)
                    images.append({"name": material.name, "mimeType": "image/png", "bufferView": view(png.getvalue())})
                    textures.append({"sampler": 0, "source": len(images) - 1})
                    pbr["baseColorTexture"] = {"index": len(textures) - 1}
                m = {"name": material.name, "pbrMetallicRoughness": pbr}
                if material.emissive is not None:
                    m["emissiveFactor"] = list(material.emissive)
                if material.finish:
                    m["extras"] = {"finish": material.finish}
                materials.append(m)
                known[material.name] = len(materials) - 1
            primitives.append({
                "attributes": {
                    "POSITION": accessor(p, "VEC3", minmax=True),
                    "NORMAL": accessor(n, "VEC3"),
                    "TEXCOORD_0": accessor(t, "VEC2"),
                },
                "indices": accessor(i, "SCALAR", component=5125, target=34963),
                "material": known[material.name],
            })
        meshes.append({"name": node_name, "primitives": primitives})
        node = {"name": node_name, "mesh": len(meshes) - 1}
        if translation is not None:
            node["translation"] = [float(x) for x in translation]
        doc_nodes.append(node)

    doc = {
        "asset": {"version": "2.0", "generator": "apoapsis tools/navette"},
        "scene": 0,
        "scenes": [{"nodes": list(range(len(doc_nodes)))}],
        "nodes": doc_nodes,
        "meshes": meshes,
        "materials": materials,
        "buffers": [{"byteLength": len(buffer)}],
        "bufferViews": views,
        "accessors": accessors,
    }
    if images:
        doc["images"] = images
        doc["textures"] = textures
        doc["samplers"] = [{"magFilter": 9729, "minFilter": 9987, "wrapS": 10497, "wrapT": 10497}]
    js = json.dumps(doc, separators=(",", ":")).encode()
    js += b" " * (-len(js) % 4)
    while len(buffer) % 4:
        buffer.append(0)
    total = 12 + 8 + len(js) + 8 + len(buffer)
    with open(path, "wb") as f:
        f.write(struct.pack("<III", 0x46546C67, 2, total))
        f.write(struct.pack("<II", len(js), 0x4E4F534A) + js)
        f.write(struct.pack("<II", len(buffer), 0x004E4942) + bytes(buffer))


def smooth_normals(positions, triangles):
    """Normales par sommet : moyenne des normales des faces (pondérées par l'aire)."""
    p = np.asarray(positions, np.float64)
    t = np.asarray(triangles, np.int64)
    face = np.cross(p[t[:, 1]] - p[t[:, 0]], p[t[:, 2]] - p[t[:, 0]])
    n = np.zeros_like(p)
    for k in range(3):
        np.add.at(n, t[:, k], face)
    length = np.linalg.norm(n, axis=1, keepdims=True)
    n = np.where(length > 1e-12, n / np.maximum(length, 1e-12), [0.0, 0.0, 1.0])
    return n


def grid_triangles(rows, cols, wrap=False, flip=False):
    """Triangles d'une grille rows × cols (sommet (r, c) = r * cols + c)."""
    tris = []
    cmax = cols if wrap else cols - 1
    for r in range(rows - 1):
        for c in range(cmax):
            a = r * cols + c
            b = r * cols + (c + 1) % cols
            d = a + cols
            e = b + cols
            if flip:
                tris += [(a, b, d), (b, e, d)]
            else:
                tris += [(a, d, b), (b, d, e)]
    return np.array(tris, np.int64)

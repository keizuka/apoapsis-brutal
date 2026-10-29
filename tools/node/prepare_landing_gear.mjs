// Prépare le train d'atterrissage Sketchfab pour Apoapsis : les transformations
// Blender sont appliquées, les petits doublons soudés et le maillage ramené à un
// budget adapté au rendu temps réel.
//
// node tools/node/prepare_landing_gear.mjs data/models/landing_gear.glb data/models/landing_gear_heavy.glb
import { NodeIO } from '@gltf-transform/core';
import { ALL_EXTENSIONS } from '@gltf-transform/extensions';
import { dedup, flatten, join, prune, simplify, weld } from '@gltf-transform/functions';
import { MeshoptSimplifier } from 'meshoptimizer';

const [input, output] = process.argv.slice(2);
if (!input || !output)
  throw new Error('usage: node tools/node/prepare_landing_gear.mjs <entrée.glb> <sortie.glb>');

await MeshoptSimplifier.ready;
const io = new NodeIO().registerExtensions(ALL_EXTENSIONS);
const document = await io.read(input);

// Conserver les matériaux et textures, mais transformer toute la hiérarchie en un
// seul repère rend l'orientation et le placement de la pièce reproductibles.
await document.transform(flatten(), dedup(), weld(), join({ keepNamed: false }));
const before = triangles(document);
await document.transform(
  simplify({ simplifier: MeshoptSimplifier, ratio: 0.55, error: 0.004 }),
  prune(),
);
const after = triangles(document);
await io.write(output, document);
console.log(`${input} : ${before.toLocaleString('fr-FR')} → ${after.toLocaleString('fr-FR')} triangles`);

function triangles(document) {
  return document.getRoot().listMeshes().flatMap((mesh) => mesh.listPrimitives())
    .reduce((sum, primitive) => sum + (primitive.getIndices()?.getCount() ?? 0) / 3, 0);
}

// Découpe le modèle NASA « ISS (D) (IGOAL) » en modules (un GLB par groupe de nœuds),
// dans le repère commun de la station : posés avec le même décalage, ils se raccordent.
// Textures remplacées par leur couleur moyenne, maillages soudés et simplifiés (meshoptimizer) (le jeu ne lit pas le WebP), Draco retiré.
//
//   node tools/node/iss_modules.mjs <ISS.glb> <dossier de sortie>
import { NodeIO } from '@gltf-transform/core';
import { ALL_EXTENSIONS } from '@gltf-transform/extensions';
import { cloneDocument, prune, getBounds, dedup, weld, simplify, flatten, join } from '@gltf-transform/functions';
import { MeshoptSimplifier } from 'meshoptimizer';
import draco3d from 'draco3dgltf';
import sharp from 'sharp';
import path from 'node:path';

const GROUPS = {
  zarya: ['Zarya_FGB', 'MRM1'],
  unity: ['Node1', 'PMA1', 'Airlock'],
  zvezda: ['Zvezda_SM', 'Russian_RSNode_DockingModule', 'MRM2', 'MLM'],
  destiny: ['USLab'],
  poutre: ['Z1', 'Truss_S0', 'Truss_S1', 'Truss_P1', 'MT_Location', 'SSRMS_Base', 'SPDM_LEE_Base', 'ESP2', 'ESP3', 'ELC_1', 'ELC_2', 'ELC_3', 'ELC_4', 'AMS'],
  panneaux: ['PORT_ALPHA_ROT', 'STBD_ALPHA_ROT', 'Truss_P3', 'Truss_S3'],
  harmony: ['Node2', 'PMA2', 'PMA3'],
  columbus: ['Columbus'],
  kibo: ['JEM_PM', 'JEM_PS', 'JEM_EF'],
  tranquility: ['Node3', 'Cupola', 'PMM', 'BEAM', 'Bishop_Airlock', 'ESP1'],
};

const [input, outDir] = process.argv.slice(2);
const TARGETS = { poutre: 40000, panneaux: 40000 }; // radiateurs et panneaux minces : plus de budget
const TARGET = 13000; // station entière ≈ 140 000 sommets (budget de rendu : 262 144 par image)
await MeshoptSimplifier.ready;
const io = new NodeIO()
  .registerExtensions(ALL_EXTENSIONS)
  .registerDependencies({ 'draco3d.decoder': await draco3d.createDecoderModule() });
const source = await io.read(input);
const root = source.getRoot().getDefaultScene().listChildren()[0];
console.log(`racine ${root.getName()} échelle ${root.getScale()}`);

for (const [name, keep] of Object.entries(GROUPS)) {
  const doc = cloneDocument(source);
  const top = doc.getRoot().getDefaultScene().listChildren()[0];
  for (const child of top.listChildren())
    if (!keep.includes(child.getName())) disposeTree(child);
  // Vue de loin, la station n'a pas besoin de ses textures : chacune devient sa couleur
  // moyenne (facteur de couleur de base), puis UV et normales tombent pour que les
  // sommets se soudent et que la simplification morde ; normales recalculées ensuite.
  for (const mat of doc.getRoot().listMaterials()) {
    const tex = mat.getBaseColorTexture();
    if (tex) {
      const stats = await sharp(Buffer.from(tex.getImage())).stats();
      const mean = stats.channels.slice(0, 3).map((c) => Math.pow(c.mean / 255, 2.2)); // sRGB → linéaire
      const f = mat.getBaseColorFactor();
      mat.setBaseColorFactor([f[0] * mean[0], f[1] * mean[1], f[2] * mean[2], f[3]]);
    }
    mat.setBaseColorTexture(null).setNormalTexture(null).setMetallicRoughnessTexture(null)
      .setOcclusionTexture(null).setEmissiveTexture(null);
  }
  await doc.transform(prune(), dedup(), flatten(), join({ keepNamed: false }));
  for (const prim of doc.getRoot().listMeshes().flatMap((m) => m.listPrimitives()))
    for (const sem of prim.listSemantics())
      if (sem !== 'POSITION') prim.setAttribute(sem, null);
  await doc.transform(weld());
  // Ratio choisi pour ~TARGET sommets par module.
  const welded = countVertices(doc);
  await doc.transform(
    simplify({ simplifier: MeshoptSimplifier, ratio: Math.min(1, (TARGETS[name] ?? TARGET) / welded), error: 0.02 }),
    prune(),
  );
  for (const prim of doc.getRoot().listMeshes().flatMap((m) => m.listPrimitives()))
    smoothNormals(doc, prim);
  for (const ext of doc.getRoot().listExtensionsUsed())
    if (['KHR_draco_mesh_compression', 'EXT_texture_webp', 'KHR_mesh_quantization', 'EXT_meshopt_compression'].includes(ext.extensionName))
      ext.dispose();
  const b = getBounds(doc.getRoot().getDefaultScene());
  const fmt = (v) => v.map((x) => x.toFixed(2)).join(', ');
  const out = path.join(outDir, `iss_${name}.glb`);
  await io.write(out, doc);
  const verts = countVertices(doc);
  console.log(`${name}: ${verts} sommets, ${doc.getRoot().listTextures().length} textures, bornes [${fmt(b.min)}] .. [${fmt(b.max)}]`);
}

function disposeTree(node) {
  for (const c of node.listChildren()) disposeTree(c);
  node.dispose();
}

function countVertices(doc) {
  return doc.getRoot().listMeshes().flatMap((m) => m.listPrimitives()).reduce((n, p) => n + (p.getAttribute('POSITION')?.getCount() ?? 0), 0);
}

/** Normales lissées (moyenne des faces pondérée par leur aire), sommets partagés gardés. */
function smoothNormals(doc, prim) {
  const pos = prim.getAttribute('POSITION');
  const idx = prim.getIndices();
  if (!pos || !idx) return;
  const p = pos.getArray(), ix = idx.getArray();
  const n = new Float32Array(p.length);
  for (let t = 0; t + 2 < ix.length; t += 3) {
    const [a, b, c] = [ix[t] * 3, ix[t + 1] * 3, ix[t + 2] * 3];
    const ux = p[b] - p[a], uy = p[b + 1] - p[a + 1], uz = p[b + 2] - p[a + 2];
    const vx = p[c] - p[a], vy = p[c + 1] - p[a + 1], vz = p[c + 2] - p[a + 2];
    const nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
    for (const k of [a, b, c]) { n[k] += nx; n[k + 1] += ny; n[k + 2] += nz; }
  }
  for (let i = 0; i < n.length; i += 3) {
    const l = Math.hypot(n[i], n[i + 1], n[i + 2]) || 1;
    n[i] /= l; n[i + 1] /= l; n[i + 2] /= l;
  }
  prim.setAttribute('NORMAL', doc.createAccessor().setType('VEC3').setArray(n).setBuffer(pos.getBuffer()));
}

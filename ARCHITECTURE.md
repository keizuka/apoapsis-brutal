# Architecture

Vue d'ensemble pour travailler dans le code. Le [README](README.md) raconte
l'historique des étapes ; ce fichier dit où les choses vivent et comment elles
s'enchaînent.

## Projets

| Projet | Dépend de | Rôle |
| --- | --- | --- |
| `Apoapsis.Core` | — | Maths et données : `DVec3`/`DQuat`, `Orbit`, `CelestialBody`, `SolarSystem`, `Vessel`, `Part`, `PartCatalog`, `Craft`, `DataPaths` |
| `Apoapsis.Render` | — (BRUTAL seul) | Fenêtre Glfw, Vulkan, swapchain, pipelines, shaders, ImGui, terrain GPU, `SceneView` |
| `Apoapsis.Spice` | Core | CSPICE : éphémérides DE440, repères IAU |
| `Apoapsis.Agc` | Core | yaAGC : exécution de Luminary/Comanche, décodage DSKY |
| `Apoapsis.Game` | Core, Render, Spice, Agc | Boucle de jeu, vol, terrain, cockpit, carrière, science, colonies, réseau, sauvegardes |
| `Apoapsis.Editor` | Core, Game, Render | Point d'entrée, caméras, HUD, menus, éditeurs, MFD, DSKY |
| `Apoapsis.Tests` | Core, Game, Spice, Agc | xunit |

`Apoapsis.Render` ne connaît **pas** Core : il ne manipule que des floats et
`SceneView`. Tout ce qui est en doubles (orbites, positions absolues) reste
côté Game.

## Une image, dans l'ordre

1. `Program.cs` : entrées (clavier, souris, manette), puis `game.Update(dt)`.
2. `Game.Update` : physique du vaisseau, orbites, terrain demandé, AGC, carrière.
3. `Game.BuildScene` remplit un `SceneView` :
   - corps (SSBO), lignes d'orbite, maillages de vaisseaux (`VesselMesh`),
     fumée, terrain (`BuildTerrain`), puis le cockpit (`CockpitInterior.Fill`).
4. `Renderer.RenderFrame` enregistre la frame (monde, puis cockpit par-dessus,
   puis ImGui dans une texture pour les écrans de cabine) et présente.

Les positions du monde sont **relatives à la caméra** (en km) pour éviter les
problèmes de précision ; le cockpit, lui, est en **mètres relatifs à l'œil**.

## Repères

- Monde : +Y pôle nord, unités en km pour le rendu, mètres pour les pièces.
- Vaisseau : repère de la pièce racine ; `Vessel.Position` est barycentrique.
- Poste modélisé : repère de la pièce navette_nez/Apollo (X tribord, Y avant,
  Z haut). La cabine est stockée autour de l'œil, dans ce repère, et le renderer
  y ramène visée, haut et Soleil (`SceneView.CockpitSpin`).

## Données

| Chemin | Contenu | Versionné |
| --- | --- | --- |
| `Apoapsis.Core/Data/parts/*.json` | Pièces : masse, modules, modèle, découpes | oui |
| `Apoapsis.Core/Data/crafts/*.json` | Plans d'assemblage | oui |
| `Apoapsis.Core/Data/cockpit/*.json` | Planches de bord éditées | oui |
| `data/models/...` | Modèles glTF (pièces, cabines, débris) | non |
| `data/<corps>/elevation.f32` | Relief (voir `tools/setup_terrain.sh`) | non |
| `data/agc`, `data/spice` | Cordes AGC, noyaux NAIF | non |

Le paquet de données (modèles, relief, textures) est distribué à part :
`Apoapsis.Game/DataPack.cs` porte le numéro de version à incrémenter dès que
ces fichiers changent, pour que le jeu propose la mise à jour.

## Cockpit IVA

`CockpitInterior` construit l'habitacle : soit un modèle 3D (`<id>.glb` +
`<id>.json` pour l'œil et les ancrages), soit un habitacle procédural. Les
instruments vivants (DSKY, voyants, billes FDAI, aiguilles, interrupteurs) sont
redessinés à chaque image dans la partie dynamique ; le reste est mis en cache.

Les nœuds nommés du glTF sont exposés par le lecteur (`ModelNode` : position,
axes, boîte, plage de sommets), ce qui permet d'accrocher un instrument à une
pièce du modèle et de faire tourner ses sommets (billes FDAI, gouvernes).

## AGC

`Apoapsis.Agc` charge `libyaagc.so` et les cordes ; `AgcPilot` relie les
canaux de l'ordinateur au vaisseau (poussée, attitude, DSKY), et `DskyGuide`
traduit l'état de l'AGC en procédures lisibles.

## Tests

`dotnet test Apoapsis.Tests`. Les tests qui dépendent de données absentes
(SPICE, AGC, relief, modèles) s'auto-désactivent : la CI reste verte sur un
dépôt minimal. Les régressions de modèles sont couvertes par `ModelTests`
(découpe des gouvernes, chargement des postes).

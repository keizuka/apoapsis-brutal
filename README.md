# apoapsis-brutal

Port du jeu *apoapsis* (simulation spatiale type KSP) sous Linux, en C#/.NET,
avec le framework [BRUTAL](https://github.com/ahwootech/BRUTAL) — rendu, fenêtre et
UI **uniquement** par ses APIs officielles (enveloppes `Glfw`/`Vulkan`/`ShaderC`/`ImGui`).
Les bibliothèques C que BRUTAL ne couvre pas (CSPICE, yaAGC) sont liées comme BRUTAL
lie les siennes : une `.so` + des `[LibraryImport]` dans un projet dédié.

Le projet Godot d'origine reste la référence pour la logique du jeu :
`~/Projects/apoapsis`.

## Étapes

- **Étape 1 (faite)** — socle officiel BRUTAL : fenêtre Glfw → instance/device
  Vulkan → swapchain + render pass (écrits maison dans le style du
  `VulkanBackend` officiel) → pipeline compilé au lancement par shaderc →
  backends ImGui officiels (`GlfwBackend` + `VulkanBackend`).
- **Étape 2 (faite)** — développement du jeu : système solaire képlérien
  J2000 (10 corps, storage buffer), moteur d'orbites, vaisseau on-rails,
  warp ×1 à ×1 000 000, caméra carte, UI ImGui (télémétrie, rails de
  warp, liste des corps).
- **Étape 3 (faite)** — vol jouable : caméra poursuite/cockpit, HUD orbital
  (apoapse/pérapse, Δv, ergols, boule de navigation), atelier d'assemblage
  (pile de pièces, étagement automatique, plans sauvegardés), mode carte.
- **Étape 4 (faite)** — DSKY ImGui relié à un vrai AGC (yaAGC + Luminary099) qui
  pilote le vaisseau, et relief des corps (ETOPO5/LOLA/MOLA) maillé autour du
  vaisseau, avec test de profondeur.

Reste à faire : terrain voxel (champ de distance + Surface Nets + LOD), puis
collisions et atmosphère.

## Organisation

| Dossier | Rôle |
| --- | --- |
| `Apoapsis.Core` | Maths du vol orbital : `DVec3`, `Orbit` (port de `orbit.gd`), `CelestialBody`, `SolarSystem` (éléments J2000, SOI), `Vessel` |
| `Apoapsis.Tests` | xunit : orbites, système solaire, vaisseau, AGC, relief (33 tests) |
| `Apoapsis.Render` | Chaîne de rendu : fenêtre, Vulkan, swapchain, profondeur, shaders (raytracer SSBO, lignes, terrain), backends ImGui |
| `Apoapsis.Spice` | CSPICE (NASA/NAIF) : éphémérides DE440, repères IAU_* des corps, rayons — branché sur `SolarSystem.Ephemeris` |
| `Apoapsis.Agc` | Ordinateur de guidage Apollo (yaAGC de Virtual AGC) exécutant les vraies cordes d'Apollo 11, + décodage du DSKY |
| `Apoapsis.Game` | Boucle de jeu : système solaire, vaisseau, warp, SOI, terrain, lien AGC ↔ vaisseau, `BuildScene` |
| `Apoapsis.Editor` | Point d'entrée, caméras, HUD, atelier, DSKY (ImGui) |

## Construction

```sh
export DOTNET_ROOT="$HOME/.dotnet"
export PATH="$HOME/.dotnet:$PATH"

tools/setup_spice.sh    # libcspice.so + noyaux NAIF (data/spice)
tools/setup_agc.sh      # libyaagc.so + Luminary099/Comanche055 (data/agc)
tools/setup_terrain.sh  # liens vers le relief du projet Godot (data/<corps>)

dotnet build apoapsis.sln
dotnet test Apoapsis.Tests
dotnet run --project Apoapsis.Editor
```

Les trois scripts sont facultatifs : sans eux, le système solaire reste
képlérien, l'AGC est absent et le relief est procédural ; les tests SPICE, AGC
et terrain passent sans rien vérifier. Rien de ce qu'ils produisent n'est
versionné (`native/build`, `native/linux-x64`, `data/`).

Le relief attendu est celui du projet Godot : `data/<corps>/elevation.f32`
(float32 petit-boutiste en mètres, lignes de +90° à -90°, colonnes de -180° à
+180°) et son `elevation.json` (`width`, `height`). `setup_terrain.sh` crée des
liens symboliques depuis `~/Projects/apoapsis/data` (ou `APOAPSIS_TERRAIN_SRC`).

Licences : CSPICE est libre de droits (NAIF) ; les cordes Luminary/Comanche sont
dans le domaine public ; yaAGC (`agc_engine.c`) est sous **GPL v2**, ce qui
compte si le jeu est un jour distribué : `tools/publier.sh` joint donc le texte
de la GPL et un `licences/LISEZMOI.txt` à l'archive.

## Publication

`tools/publier.sh [version] [--sans-donnees]` fabrique l'archive du launcher
(`build/apoapsis-brutal-<version>-linux.zip`) : publication .NET autonome
linux-x64, exécutable renommé `apoapsis.x86_64`, shaders, `libcspice.so`,
`libyaagc.so`, puis `data/` (éphémérides, cordes, relief) et `licences/`.

Le launcher (`~/Projects/launcher`) lit `catalogue.json` depuis GitHub et
télécharge la dernière release dont le tag commence par `apoapsis-brutal-v`
avec un fichier `*-linux.zip`. Après le build :

```sh
gh release create apoapsis-brutal-v0.4.0 build/apoapsis-brutal-0.4.0-linux.zip \
    --repo keizuka/launcher --title "Apoapsis (BRUTAL) 0.4.0" --notes "…"
```

Les shaders GLSL sont compilés en SPIR-V au lancement (`ShaderCompiler`, via
`Ahwoo.Brutal.ShaderC`), pas de glslangValidator à installer.

## Commandes

| Touche | Effet |
| --- | --- |
| `W` / `S` | tangage (nez haut / bas) |
| `A` / `D` | lacet |
| `Q` / `E` | roulis |
| flèches | translation RCS (droite/gauche, haut/bas, avant/arrière) |
| `Maj` / `Ctrl` | poussée + / − |
| `Z` / `X` | plein gaz / coupe les moteurs |
| `Espace` | étage suivant |
| `T` | SAS (stabilité) |
| `R` | RCS |
| `1`–`7` | mode SAS |
| `C` | vue cockpit / poursuite |
| `V` | recale la caméra |
| `M` | carte orbitale |
| `B` | atelier (VAB) |
| `,` / `.` | warp − / + |
| `Y` | DSKY (AGC) |
| `F1` | panneau de débogage |

Clic droit + glisser = orbite caméra, molette = zoom. En mode carte, `Z` / `X`
changent aussi l'accélération du temps (rails ×1 → ×1 000 000).

## Terrain

Chaque frame, un carré de relief de 96 × 96 sommets est construit sous le
vaisseau (25 km à 900 km de côté selon l'altitude), projeté sur la sphère du
corps et dessiné avec son propre pipeline (test et écriture de profondeur). Les
sommets sont stockés dans le repère du corps puis ramenés en kilomètres relatifs
à la caméra, ce qui garde la précision à l'échelle planétaire. Les triangles qui
traversent le plan proche sont retirés côté CPU. Au-delà de 700 km d'altitude,
seule la sphère du raytracer est dessinée.

Ce n'est pas encore du voxel : la hauteur sert de point de départ au champ de
distance qui alimentera Surface Nets (étape suivante).

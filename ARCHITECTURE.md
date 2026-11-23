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

## Audit du cœur (2026-11-21)

Corrigé :

- **Terrain qui se creuse en dézoomant** : les tronçons grossiers étaient abaissés d'une fois et
  demie leur cellule au-dessus des zones aplanies (pas de tir, pistes, gares, colonies) — fosses de
  17 à 157 m sur la Lune, qui se rebouchaient quand les tronçons fins arrivaient. Les zones aplanies
  lisent maintenant la hauteur exacte (`VoxelTerrain.FaceGrid`) ; test
  `Coarse_Chunks_Keep_Flattened_Zones_At_Their_Level`.
- **Saut entre niveaux de détail** : géomorphing (`TerrainVertex.Morph/Size`, `terrain.vert`) — le
  sommet glisse vers la forme du parent avant la bascule ; la fenêtre suit le facteur de subdivision
  réel (`SceneView.TerrainSplitFactor` dans `misc.x`).
- **Détail près du sol** (facteur de subdivision × 1,5 près du relief) : essayé puis retiré — le sol
  autour du joueur arrivait plus tard (trous en cabine pendant le chargement).
- **Relief grossier autour des zones aplanies** : plafonné au niveau de la zone sur une cellule et demie
  (`TerrainField.ZoneCap`) ; sans cela, en attendant les tronçons fins, la surface grossière recouvrait
  la base et les vaisseaux posés (écran noir intermittent).
- **Creusements calculés partout** dès qu'une zone aplanie existait : seulement pour les tronçons qui
  en touchent un.
- **Poses de personnages en parallèle** : `SkinnedModel.Pose` réutilisait ses tableaux (déformations
  croisées) — tableaux neufs à chaque appel.
- **Vaisseau quitté juste après le lancement** : laissé hors physique non posé, il s'écrasait —
  posé d'office (`Game.BecomeVisitor`).

Vérifié sans défaut : creusements en copie à l'écriture (`_holes`, `_tubes`, `_pads`, `_craters`) lus
sans verrou par les tâches de maillage ; `Revision` = nombre d'entrées de `_craters` (index de
`TouchesEdits`) ; sol des collisions (`GroundDistance`) = champ exact + dalles + ouvrages, cohérent avec
le maillage fin (cellules de 2 m).

À surveiller : finition « peinture » (`Finish.Paint`) qui mouchette les grandes faces (préférer
`Matte`) ; les références de `tools/verif_captures.sh` sont à refaire après chaque série de
changements visuels.

## Colonies au sol et rendu (2026-11-22)

- **Bâtiments** (`PartModel.Ground.cs`) : module posé seul → `BuildingOf(v, part)` (cache par pièce et teinte
  d'astre). Sous-modèles `Lit` / `LitRed` (fenêtres, lampes) dessinés la nuit par `AppendColonyWindows` ;
  `Solids` (boîtes pleines, repère de la pièce) pour `Game.CollideWithBuildings` (vaisseau piloté repoussé) ;
  `Doors` pour les colons (`Game.Walkers.cs`, astronautes transitoires hors flotte) ; `Footprint()` pour le refus
  de chevauchement (`Game.Placement.cs`, avec l'aimantation `Snap`).
- **Textes ImGui** : `TextWrapped`, `TextColored`, `TextDisabled`, `BulletText`, `SetTooltip` de BRUTAL passent
  le texte comme un format printf ; toujours `Safe.*` (les « % » doublés). `ImGui.Text` est sûr.
- **Ombres** : `terrain_shadow.vert` dessine les tronçons proches (1,5 demi-largeur de carte) dans la carte
  d'ombre ; `terrain.frag` la lit (biais 0,004) à moins de 9 km, et ne garde l'ombre en sphère du vaisseau que
  hors des cartes. Carte lointaine (3 km de demi-côté) dans la moitié droite de la même texture, repère en
  1018 (`SceneView.FarShadowSlot`) ; `shadow.vert` choisit la carte par `push.HazeDensity`, le terrain a deux
  pipelines (variante lointaine compilée au lancement depuis une copie de la source à la constante changée).
- **Faisceaux** : emplacements 1019-1020 du tampon des corps (`SceneView.LightDirSlot`) : axe × portée (km),
  cosinus du demi-angle ; les maillages statiques et les os s'arrêtent avant la carte lointaine.

## Aviation (2026-11-22)

- **Réacteurs** (`EngineModule`) : `AirFactor` (oxygène de l'air, densité, Mach), `Rpm` / `Spool`, entrées d'air
  partagées (`Vessel.IntakeShare`, `IntakeModule.AreaAt(mach)`), kérosène (`TankModule.Kerosene`, `Feeds`),
  postcombustion (`Vessel.AfterburnerOn`), moteur combiné (`Combined`, `SwapMode` échange les caractéristiques
  courantes et celles de l'autre mode ; `VacuumMode` pour le bilan des étages). Annonces : `Game.Jets.cs`.
- **Vent** : `Core/Wind.cs`, sans état ; `Vessel.WindVelocity` (mis à jour avec l'environnement) est retranché
  partout où l'aérodynamique prend la vitesse par rapport à l'air.
- **Pistes** : `Game.Runways(body)` (centres et aéroports, `LaunchSite.Airports`, `LaunchComplex` en mode
  aéroport : `BuildRunway(cap, terminal)`), `NearestRunway`, `Approach` (piste dans l'axe), PAPI (`Light.Papi`).
  Le pilote automatique : commande de lacet positive = à gauche. `Approach()` rend un `RunwayApproach` (écarts
  angulaires ILS, balise, DME) ; balises sonores : `SoundLoop.Marker*`. Trafic : `Game.AirTraffic.cs` (vols tirés de
  l'heure, `TrafficAt`, `RestHeight`), dessinés comme les colons ; plein : `Game.ToggleRefuel` / `UpdateRefuel`.
- **Procédures** : `ProcedureCondition` (états attendus), `ProcedureEta` / `WarpToStep` (accéléré jusqu'à l'étape),
  sauvegarde à chaque chapitre (`UpdateProcedurePlan`). Postes : un `CockpitInterior` gardé par pièce (`_decks`),
  leviers conservés quand on change de poste. Contacts : `Vessel.NoContactWith` (étage laissé au sol où l'autre
  s'emboîtait, jusqu'au dégagement) ; délai des ports qui court aussi sur rails. Montée sans atmosphère :
  `Autopilot.AirlessAscent` ; rentrée portante : `AttitudeMode.Entry` (roulis seul, SAS coupé dans l'air, point
  d'amerrissage visé : `Autopilot.SplashTarget`). Navette : `ShuttleEntry` (planification, attitude par incidence et
  inclinaison) et `Autopilot.Shuttle.cs` (rentrée, TAEM, alignement, approche, arrondi) ; `Vessel.HoldAttitude` tient
  une attitude complète (roulis compris), `Vessel.PitchTrim` compense le couple de tangage. Bras : `Game.Rms.cs`
  (charge de la soute `BayCargo`, `RmsToCargo`, `RmsLift`, `RmsHold`, `RmsJog` ; A8U dans `ShuttleSwitchActions`).
  Récapitulatif de mission : `Game.UpdateMissionStats`, `ChecklistRunner.Completed`, inscrit au carnet (`MissionLog`).
  Plans de procédure : `node:`/`burn:` (dont `retour_libre`, `pc2`), `agena:<km>`, `station:<vaisseau>:<km>`,
  `soute:<vaisseau>`, `rms:prendre|lever`, `panne:o2`, `checklist:`. Rendez-vous : `MatchVelocities` freine avant le
  point le plus proche ; l'approche d'un grand vaisseau (navette) se règle sur son temps de retournement et son RCS,
  l'accostage aligne l'axe de n'importe quel port (`Vessel.PortAxis`) et recule de 1,5 fois sa taille avant de corriger.
- **Interface** : `HudSettings` (F1, `hud.json`), `PhotoCamera` (caméra libre, coupe les commandes du vaisseau),
  `CinemaCamera` (plans automatiques du rejeu), `CockpitInterior.AftStation` (vue du poste arrière de la navette),
  `Controls.KeyDown` / `APOAPSIS_TOUCHES` (touches simulées pour les captures).
- **Terrain** : chaque grille de tronçon ne consulte que les zones aplanies à sa portée (`TerrainField.PadsNear`) ;
  hauteur exacte seulement là où les quatre coins de la cellule ne sont pas tous dans la zone.
- **Images d'interface** : `Renderer.UiImage(clé, chargeur)` (texture + `VulkanBackend.AddTexture`) ;
  vignettes de sauvegarde (`Game.Saved` → capture réduite 16:9 de 320 px, `RequestCapture(path, width)`),
  aperçus `PartThumbnail` (rendu logiciel).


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
  (apoapse/pérapse, Δv, ergols, boule de navigation 3D (cap, assiette, roulis, marqueurs prograde/normal/radial/cible/nœud, mode surface ou orbite)), atelier d'assemblage
  (pile de pièces, étagement automatique, plans sauvegardés), mode carte.
- **Étape 4 (faite)** — DSKY ImGui relié à un vrai AGC (yaAGC + Luminary099) qui
  pilote le vaisseau, et relief des corps (ETOPO5/LOLA/MOLA) maillé autour du
  vaisseau, avec test de profondeur.

- **Étape 5 (faite)** — terrain voxel : champ de distance signée (relief réel +
  bruit fractal + creusements), maillé par Surface Nets dans un octree LOD
  jusqu'à des cellules de 2 m, tronçons persistants sur le GPU ; vraies textures
  des corps (Blue Marble, LROC, Viking…) sur le terrain et sur les sphères vues
  de loin ; vaisseau et débris dessinés pièce par pièce, flamme des moteurs.

- **Étape 6 (faite)** — collisions avec le terrain : points de contact sur le
  bord des pièces, ressorts amortis et frottement contre le champ de distance
  (creusements compris), basculement, écrasement au-delà de 15 m/s, état
  « posé » qui suit la rotation du corps pendant l'accélération du temps ;
  altitude radar et vitesses sol au HUD, caméra calée sur l'horizon près du sol.

- **Étape 7 (faite)** — atmosphère : densité tabulée (Terre) ou exponentielle
  (Mars, Vénus), traînée par pièce avec faces couvertes et facteur
  transsonique, corps émoussé stable (capsule bouclier en bas), échauffement
  de Sutton-Graves, bouclier ablatif, pièces détruites par surchauffe ; ciel par
  diffusion simple (Rayleigh, poussières martiennes), halo du limbe, brume du
  terrain canal par canal ; pas de tir aplani pour les départs au sol.

- **Étape 8 (faite)** — MFD : deux écrans ImGui (F2) avec les sept pages du jeu
  Godot — VOL, ORB, SYS, PIL, AMR (cible), MAN (nœuds de manœuvre exécutés
  automatiquement), TRF (transferts d'ergols entre groupes de réservoirs).

- **Étape 9 (faite)** — amarrage : ports (capture < 35 cm, 15°, 1 m/s),
  attraction des ports proches, fusion des deux vaisseaux en un seul (arbre de
  pièces réenraciné, quantité de mouvement conservée), désamarrage à 0,3 m/s ;
  autres vaisseaux sur rails (station Héliade) ; page AMR de port à port. SAS
  refait pour les vaisseaux lourds (Aurore ne pompe plus).

- **Collisions entre vaisseaux** — champ de distance des coques (troncs de cône,
  boîtes), contacts dans les deux sens, réaction transmise aux vaisseaux sur
  rails, pièces cassées au-delà de leur tolérance.

- **Étape 10 (faite)** — cockpit IVA en 3D (touche `C`) : habitacle construit
  comme dans le jeu Godot (coque conique percée de hublots, couchettes, planche,
  console et manette), planche de bord vivante — trois MFD, boule de navigation,
  cadrans, interrupteurs, voyants — rendue par un second contexte ImGui dans une
  texture, cliquable à la souris ; tête au clic droit, zoom à la molette.

## Organisation

Voir [ARCHITECTURE.md](ARCHITECTURE.md) pour la carte du code et [CONTRIBUTING.md](CONTRIBUTING.md) pour construire, tester et publier.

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
tools/setup_textures.sh # textures d'albédo des corps (data/<corps>/albedo.jpg)
tools/setup_windows.sh  # Windows : cspice.dll + yaagc.dll croisés avec zig (native/win-x64)

dotnet build apoapsis.sln
dotnet test Apoapsis.Tests
dotnet run --project Apoapsis.Editor
```

Chaque build Debug écrit aussi `build/dev/apoapsis.x86_64`, un petit lanceur qui
démarre la sortie fraîche de `bin/` avec le bon `DOTNET_ROOT` : c'est le dossier
« local » du launcher dev (plus besoin de republier pour essayer). La CI
(`.github/workflows/build.yml`) compile et lance les tests à chaque push.

Les quatre scripts sont facultatifs : sans eux, le système solaire reste
képlérien, l'AGC est absent, le relief est procédural et les corps sont unis ; les tests SPICE, AGC
et terrain passent sans rien vérifier. Rien de ce qu'ils produisent n'est
versionné (`native/build`, `native/linux-x64`, `data/`).

Le relief attendu est celui du projet Godot : `data/<corps>/elevation.f32`
(float32 petit-boutiste en mètres, lignes de +90° à -90°, colonnes de -180° à
+180°) et son `elevation.json` (`width`, `height`). `setup_terrain.sh` crée des
liens symboliques depuis `~/Projects/apoapsis/data` (ou `APOAPSIS_TERRAIN_SRC`).

## Licence

Le code du jeu est distribué sous **GNU GPL v3 ou ultérieure** — voir `LICENSE`.

Ce choix découle de yaAGC : `agc_engine.c` (Virtual AGC, GPL v2 ou ultérieure)
est compilé dans `libyaagc.so` et lié au jeu par P/Invoke. Sous GPL, l'ensemble
forme une œuvre dérivée ; le jeu est donc distribué sous la même famille de
licence.

Les modèles et textures gardent leurs licences propres, toutes compatibles
GPL v3 : domaine public (NASA 3D Resources, Smithsonian CC0), CC BY 4.0
(Sketchfab, Solar System Scope). Les assets en CC BY-NC-SA 4.0 (Bluedog Design
Bureau) et ceux sans licence vérifiable (FASA) ont été retirés le 2026-11-04 et
mis en quarantaine ; les pièces concernées reçoivent un modèle généré
(`tools/parts/generer.py`, `data/models/proc/`).
Détail dans `ATTRIBUTION.md`.

`tools/publier.sh` joint `LICENSE`, `ATTRIBUTION.md` et `LISEZMOI.txt` à
l'archive.

Textures : Terre (Blue Marble) et Lune (CGI Moon Kit, LROC) sont de la NASA,
domaine public ; Mars et les autres corps viennent de Solar System Scope
(CC BY 4.0, d'après NASA/USGS) — crédit repris dans `licences/LISEZMOI.txt`.

## Publication

`tools/publier.sh [version] [--complet] [--donnees] [--windows] [--sans-verif]` fabrique
l'archive du launcher (`build/apoapsis-brutal-<version>-linux.zip`, ≈ 52 Mo) :
publication .NET autonome linux-x64, exécutable renommé `apoapsis.x86_64`, shaders,
`libcspice.so`, `libyaagc.so` et `licences/`. Avec `--windows` :
`build/apoapsis-brutal-<version>-windows.zip` (`apoapsis.exe`, `cspice.dll`,
`yaagc.dll`, après `tools/setup_windows.sh`), essayé sous Wine ; sous Windows, le
journal va dans `%LOCALAPPDATA%\apoapsis-brutal\journal.txt` et les données
partagées dans `%LOCALAPPDATA%\apoapsis-brutal\data`.

Avant de publier, le script lance les tests et `tools/verif_captures.sh` : il
s'arrête si l'un échoue. Une vue qui a changé exprès se valide avec
`tools/verif_captures.sh --reference` ; `--sans-verif` saute ces contrôles.

Les données (éphémérides, cordes, relief, textures, modèles 3D) forment un paquet
à part, `build/apoapsis-brutal-donnees-<N>.zip` (≈ 365 Mo, N = `DataPack.Version`),
publié une seule fois sous le tag `apoapsis-brutal-donnees-v<N>`. Au premier
lancement, le menu propose de le télécharger dans `~/.local/share/apoapsis-brutal/data`
(`$APOAPSIS_DONNEES` pour un autre dossier), partagé par toutes les versions.
Quand les données changent, on incrémente `DataPack.Version` : le jeu propose la
mise à jour. Un dossier `data/` à côté de l'exécutable ou au-dessus (dépôt de dev,
`--complet`) passe avant le paquet partagé.

Le launcher (`~/Projects/launcher`) lit `catalogue.json` depuis GitHub et
télécharge la dernière release dont le tag commence par `apoapsis-brutal-v`
avec un fichier `*-linux.zip` (`*-windows.zip` sous Windows). Après le build :

```sh
gh release create apoapsis-brutal-donnees-v1 build/apoapsis-brutal-donnees-1.zip \
    --repo keizuka/launcher --title "Apoapsis (BRUTAL) : données 1" --latest=false --notes "…"
gh release create apoapsis-brutal-v0.4.0 build/apoapsis-brutal-0.4.0-linux.zip \
    --repo keizuka/launcher --title "Apoapsis (BRUTAL) 0.4.0" --notes "…"
```

`tools/verif_captures.sh` lance le jeu sur quelques vues fixes (menu, options,
sauvegardes, fenêtres de tir, impact, VAB, gizmo, hangar, carte, tutoriel) et compare chaque capture à sa référence locale
(`--reference` pour les enregistrer) : il signale un plantage, une image vide ou
un écart de plus de 1 % (`SEUIL=…`).

Les shaders GLSL sont compilés en SPIR-V au lancement (`ShaderCompiler`, via
`Ahwoo.Brutal.ShaderC`), pas de glslangValidator à installer.

## Commandes

| Touche | Effet |
| --- | --- |
| `W` / `S` | tangage (W cabre, S pique) |
| `A` / `D` | lacet (A à gauche, D à droite) |
| `Q` / `E` | roulis |
| flèches | translation RCS (droite/gauche, haut/bas, avant/arrière) |
| `Maj` / `Ctrl` | poussée + / − |
| `Z` / `X` | plein gaz / coupe les moteurs |
| `Espace` | étage suivant |
| `T` | SAS (stabilité) |
| `R` | RCS |
| `1`–`7` | mode SAS |
| `C` | vue cockpit (IVA) / poursuite |
| `V` | recale la caméra |
| `M` | carte orbitale |
| `B` (maintenu) | freins des roues (comme KSP) ; `Alt+B` : frein de parc |
| `Maj+B` | atelier (VAB / hangar) |
| `Échap` | menu principal (pause) ; depuis le menu, reprend le vol |
| `Tab` / `Maj+Tab` | vaisseau suivant / précédent (stations, modules séparés) |
| `G` | train d'atterrissage sorti / rentré |
| `F` (maintenu) | freins des roues (aussi) |
| Z / S (ou flèches haut / bas, RCS coupé) | roues motrices (rovers) et traction des trains ; Q / D braquent. Toucher aux commandes d'un train en navette automatique le passe en conduite manuelle |
| `,` / `.` | warp − / + |
| `Y` | DSKY (AGC) |
| `F1` | réglages rapides : HUD, barre du haut, notifications, repères, compteur d'images, mode photo (F1 pour revenir), caméra libre (drone : touches de marche, A/E monter et descendre, clic droit, molette), champs de vision, ombres ; infos techniques |
| `9` | postcombustion des réacteurs qui en ont une |
| `F2` | MFD : 0, 1 ou 2 écrans (un s'allume en vue cockpit) |
| `F3` | fenêtre Colonie (gisement, stocks, machines, fondation, carte des ressources) |
| `F4` | multijoueur : joueurs et chat |
| `F6` | pilote automatique façon MechJeb (onglets) |
| `F7` | contrats et crédits |
| `F8` | science : mesurer, transmettre |
| `H` | sortie extravéhiculaire / retour à bord |
| `F5` / `F9` | sauvegarde / chargement rapides (`~/.local/share/apoapsis/saves/rapide.json`) |

Clic droit + glisser = orbite caméra (en cockpit : tourner la tête), molette =
zoom (distance de poursuite ; en cockpit, champ de vue de 90° à 20°). Les
panneaux du HUD laissent passer la souris. En mode carte, `Z` / `X`
changent aussi l'accélération du temps (rails ×1 → ×1 000 000).

## Terrain

Le sol est un **volume** : `TerrainField` donne une distance signée (négative
dans la roche) = r − (R + h), où h vient du relief réel (ETOPO5, LOLA, MOLA)
plus cinq octaves de bruit de 6 km à 45 m ; les creusements (`Excavate`) sont
soustraits en CSG, ce qu'une carte de hauteur ne permettrait pas.

**Relief fin des sites** : `tools/relief_local.py` (Python pur) télécharge les tuiles
d'altitude Terrarium (AWS Open Data / Tilezen : SRTM, NED, GMTED…) à ~35 m sur ±0,25°
autour de chaque site terrestre et écrit `data/earth/local/<site>.f32` ; `LocalRelief`
les fond dans ETOPO5 (fondu sur le dernier cinquième du bord) en éteignant presque tout
le bruit fractal : la côte de Canaveral, ses lagunes et ses îles barrières au lieu
d'un archipel. Sur la **Lune** et **Mars**, `tools/relief_planetes.py`
lit par plages d'octets le DEM LOLA à 512 px/° (~60 m, PDS) autour de la Mer de la
Tranquillité et la mosaïque HRSC/MOLA à 200 m (USGS) autour de Jezero : quelques
dizaines de Mo lus au lieu de fichiers de 2 et 11 Go.

`VoxelTerrain` pose un octree sur le corps, dans son repère tournant : un nœud se
subdivise quand la caméra est à moins de 2 fois sa taille, jusqu'à des cellules
de ~2 m. Seuls les nœuds qui coupent la coquille locale du relief (pyramide
min/max de la carte) et qui ne sont pas sous l'horizon sont visités. Chaque
tronçon fait 32³ cellules (+ une de recouvrement qui masque les fissures entre
niveaux) ; il est échantillonné via une grille 2D de hauteurs en projection
gnomonique puis maillé par `SurfaceNets` sur le pool de threads. Le maillage
part une fois sur le GPU, dans une arène (vertex buffer 16 o/sommet + index
16 bits) ; chaque frame ne pousse que la position du tronçon relative à la
caméra. Tant que les enfants d'un nœud ne sont pas prêts, le parent reste
affiché. Profondeur inversée à plan lointain infini (D32).

Le shader lit la texture du corps en latitude/longitude (pleine résolution pour
le corps survolé, couche 2048 × 1024 pour les autres), ajoute du grain de près,
de la roche nue sur les pentes, le reflet du Soleil sur la mer (Terre) et une
brume d'épaisseur optique exponentielle (Terre, Mars, Vénus). F1 (Infos techniques) affiche les
statistiques (tronçons, niveau LOD, sommets, temps de maillage).

## Contact avec le sol

`Vessel.Ground` (interface `IGround`) donne la distance signée au sol : en jeu
c'est `TerrainGround`, le même `TerrainField` que le terrain affiché. Chaque
pièce porte des points de contact (anneaux haut et bas des cylindres, coins des
boîtes). Près du sol, la physique passe au pas de 4 ms ; chaque point enfoncé
reçoit un ressort amorti (~2 Hz, amortissement critique) le long de la normale
et un frottement de Coulomb régularisé (μ = 0,8), appliqués au point : le couple
fait basculer un vaisseau posé sur une pente trop forte pour sa base. La vitesse
relative se mesure contre le sol qui tourne (ω × r). Un impact à plus de
15 m/s le long de la normale détruit le vaisseau (« ÉCRASÉ ») ; immobile, il
est « POSÉ » et le warp le fait tourner avec la planète au lieu de le mettre sur
une orbite qui passerait sous terre. Sur rails, une trajectoire qui traverse le
relief se termine aussi en écrasement.

## Menu principal

Au lancement (sans variable de mise au point), la Terre défile vue de l'orbite
haute et le menu propose : reprendre le vol, charger la sauvegarde rapide,
assembler une fusée (VAB), construire un avion (hangar), vol rapide (un plan du
catalogue et un départ), options (volume, MFD), quitter. `Échap` y revient en
pause à tout moment.

## VAB et hangar

`VabEditor` (interface) et `CraftEditor` (logique, testée) : le vaisseau se monte
en 3D dans son bâtiment — le VAB (hall de 110 m, plateforme, passerelles) pour
les fusées, debout ; le hangar pour les avions, à l'horizontale. Une pièce prise
dans le catalogue suit le curseur et s'accroche au point d'attache vert le plus
proche (haut et bas de chaque pièce en pile, face extérieure d'une pièce
radiale) ; une pièce radiale (aileron, aile, train, booster sur découpleur
radial) se pose sur la surface visée, en symétrie 1, 2, 3, 4, 6 ou 8 autour de
l'axe du parent (`X`), ou en **symétrie miroir** gauche / droite (`R`, active
d'office au hangar) : la pièce et son reflet par le plan de l'axe et du dessus
(ailes, roues de part et d'autre d'un châssis), déplacés et tournés en reflet,
gardés dans le plan (`"mirror": true`). Cliquer une pièce posée la reprend avec tout ce qui y est
accroché (et ses copies symétriques) ; `Suppr` la jette. Le bilan (masse, Δv
vide/mer, TWR, étages) suit chaque changement ; l'étagement est automatique.
Les plans s'enregistrent au format 2 du jeu Godot (`editor: "hangar"` pour un
avion), en culture invariante.

## Départ depuis le sol

Le départ se choisit au VAB ou dans le vol rapide : orbite basse (200 km) ou un
site réel (Kourou, Cap Canaveral, Baïkonour… et la mer de la Tranquillité, le
cratère Jezero). Chaque site a un **complexe de lancement** (`LaunchComplex`) :
dalle de béton de 80 m, carneau, tour ombilicale en treillis avec ses bras,
paratonnerres, mâts de projecteurs, blockhaus. Sur Terre s'y ajoute une **piste**
de 2,6 km × 45 m à 3 km du pas de tir, du côté le plus plat et le plus sec :
marquages, numéros 09/27, bandes de seuil, balisage lumineux (bords, seuils
verts, extrémités rouges, rampe d'approche, PAPI), aire de stationnement,
hangar, tour de contrôle et manche à air. Le sol y est aplani en zones
permanentes, avec un « tablier » de 30 cm pour les collisions. La nuit, les
feux grossissent avec la distance pour rester visibles, les obstacles
clignotent et les projecteurs éclairent le lanceur. Une fusée part debout sur la
dalle ; un avion (plan du hangar) part en bout de piste, nez à l'est, sur ses
roues.

Les **réacteurs** (`air_breathing`) brûlent l'oxygène de l'air : ils ne poussent
que dans l'atmosphère terrestre (ni dans le vide, ni sur la Lune, ni dans le CO₂
de Mars ou de Vénus). Leur poussée suit (ρ/ρ₀)^0,7, gagne un peu avec le Mach,
retombe à zéro sur le dernier quart avant `max_mach` et s'éteint sous 3 % de la
densité au sol (vers 26 km). Le régime suit la manette à la vitesse `spool`
(part du plein régime par seconde). Il leur faut des **entrées d'air** :
0,5 m² par 100 kN (`intake_need` pour changer), fournis par les prises d'air du
vaisseau (nez 0,6 m², écope 0,3 m²) ; sans prise d'air, pas de poussée, trop peu
de surface, poussée réduite d'autant (l'atelier le signale). Le Δv affiché à l'atelier est celui du vide :
sans les réacteurs.

- **Kérosène** : les réacteurs brûlent l'ergol `kerosene` (réservoirs de fuselage FS-2 et FS-4, ou réservoir
  perso « Kérosène seul ») et seulement lui ; un moteur-fusée ne peut pas y puiser (pas d'oxydant).
- **Prises d'air** : l'écope (`max_mach` 1,6) étrangle l'air au-delà de son Mach (surface utile divisée par deux
  à chaque Mach de plus) ; la prise à cône du nez reste pleine jusqu'à Mach 3,5.
- **Postcombustion** (`afterburner`, `afterburner_isp`) : touche 9 (ç en AZERTY). Le Foudre passe de 140 à
  210 kN en brûlant trois fois plus, et demande alors 50 % d'entrée d'air de plus.
- **Moteur combiné Sterne** (`rocket_thrust`, `rocket_isp_vac`, `rocket_fuel`) : réacteur dans l'air jusqu'à
  Mach 5, puis moteur-fusée LOX / kérosène quand l'air ne donne plus que 15 % de sa poussée (retour en réacteur
  au-dessus de 35 %) ; le journal annonce la bascule, le Δv de l'atelier est celui de la fusée.
- **Vent** (Terre, Mars ; `Wind`) : vent moyen qui forcit avec l'altitude (courant-jet vers 10 km sur Terre),
  dont la force et la direction changent au fil des jours, rafales sous 400 m. Il s'ajoute à l'air de
  l'aérodynamique ; le panneau Systèmes l'affiche (« Vent 16 km/h du 275° »). `APOAPSIS_VENT=0` le coupe.
- **Approche** : les quatre feux PAPI de chaque seuil virent au rouge sous 3,5°, 3,17°, 2,83° et 2,5° (deux
  blancs, deux rouges sur la pente de 3°) ; dans l'axe d'une piste à moins de 25 km, un indicateur **ILS**
  s'affiche sous la boule (`Game.RunwayApproach`) : aiguille d'alignement (±2,5°, vue de l'antenne au bout de la
  piste, donc plus sensible en approchant) et de pente (±0,7°), DME, voyants et tonalités des balises extérieure
  (7,2 km, 400 Hz en traits), médiane (1 050 m, 1 300 Hz point-trait) et intérieure (300 m, 3 000 Hz en points). Le pilote automatique atterrit en
  suivant la route sol (crabe par vent de travers) et sait **rallier la cible** (onglet Avion).
- **Aéroports réels** (`LaunchSite.Airports`) : Roissy, Blagnac, Marignane, Cayenne, Heathrow, Francfort, JFK,
  LAX, Edwards, la piste de la navette à Kennedy, Haneda, Dubaï, Changi, Sydney, Guarulhos, Johannesburg,
  Keflavík, Cheremetievo. Chacun a une piste à l'emplacement et au cap réels (numéros peints d'après le cap),
  balisage, aire, hangar, tour, manche à air et aérogare ; au hangar, ils servent de site de départ.
- **Plein de kérosène** (`Game.ToggleRefuel`) : à l'arrêt sur une piste, un bouton pompe 60 kg/s dans les réservoirs
  de kérosène (2 crédits le kilo en carrière).
- **Trafic** (`Game.AirTraffic.cs`) : autour de chaque aéroport à moins de 40 km, un décollage puis un atterrissage
  toutes les cinq minutes (Faucons tirés de l'heure, sans physique : roulage, rotation, montée, train rentré ;
  approche sur la pente de 3°, arrondi, freinage). Pas de trafic sur la piste qu'on occupe ou vers laquelle on
  approche, ni en accéléré.
- Train d'avion qui pivote vers l'avant dans son logement ; train verrouillé au sol (poids sur les roues). Volets de
  bord de fuite et becs sortis à basse vitesse (`Vessel.Flaps`, visuels). Traînées de condensation des réacteurs
  au-dessus de 8 km, fumée des pneus au toucher.
- Tutoriel **Premier vol** : décollage du Faucon à Cap Canaveral, montée, approche, atterrissage.

## Colonies et ressources (F3)

Gisements réalistes (`Deposits`) : régolithe partout, glace d'eau dans les
cratères polaires de la Lune et de Mercure et dans les calottes et le sous-sol
martiens, métaux en taches (plus riches dans les mers lunaires), hélium-3 implanté
par le vent solaire (quelques dizaines de ppm). Posées, les **foreuses** extraient
le mélange local vers les conteneurs de brut et **creusent vraiment le terrain**
voxel sous elles ; la **raffinerie** fait des ergols avec la glace, l'**usine** des
matériaux avec le régolithe et les métaux. Tout tourne aussi loin du joueur et en
accéléré. Un module de fondation (Ancre) permet de **fonder** la colonie ; avec un
**chantier**, le VAB peut la choisir comme départ : le vaisseau y est construit,
payé en matériaux (sa masse à vide) et en ergols. Un **spectromètre** en orbite
cartographie les gisements du corps (carte dans la fenêtre Colonie). Plan
d'exemple : « Base Séléné ».

## Interface (2026-11-21)

- **Fenêtre Pilotage** (bouton « Pilotage ») : Vaisseaux, Pilote automatique (F6), Contrats (F7),
  Multijoueur (F4) en onglets ; la touche rouvre ou referme son onglet.
- **Notifications** : chaque message du journal en bulle quelques secondes (vert : réussite, orange :
  problème, bleu : information), en vol, sur la carte et à l'atelier.
- **Menu** : « Continuer : <dernière sauvegarde> » avec son résumé ; résumé de chaque sauvegarde au
  survol (vaisseau, astre, date du jeu, mode) ; options en onglets (Son, Affichage, Commandes).
- **Taille de l'interface** (Options → Affichage) : automatique (100 % en 1080p, suit la hauteur de la
  fenêtre) ou 80 à 200 %.
- **Projecteurs** : les pièces « light » éclairent la nuit, 6 m devant elles ; touche Ù (allumer / éteindre).
- **Gérer une structure posée** : clic dessus dans la scène (ou onglet Objets) → sa fiche, avec sa gestion
  (fonder la colonie, stocks, machines, raccordements, gare, rover) et « Piloter » si elle a un poste de
  commande. L'onglet Colonie reste celui du vaisseau piloté ; la construction est toute dans Construire
  (triches du bac à sable comprises).
- **Colonies vivantes (2026-11-22)** :
  - éclairage des bâtiments la nuit seulement, rouge de secours qui clignote sans courant ;
  - pose guidée : fantôme rouge et refus si la dalle chevauche une structure ou sort de portée, case « Aligner
    sur les voisins » (cap à 90° près et position au mètre, à 45 m), boutons pour raccorder la structure posée
    à ses voisines (60 m) ;
  - on ne traverse plus les bâtiments, à pied ni en rover ;
  - jusqu'à six colons en scaphandre font le tour des portes d'une colonie habitée : ils entrent dans les
    bâtiments et en ressortent, et passent voir les véhicules et chantiers à moins de 150 m ;
  - sol des dalles et butte aux couleurs de l'astre (gris lunaire, ocre martien, béton terrestre) ;
  - projecteurs en vrais faisceaux (portée et ouverture de la pièce), à allumer structure par structure
    (case dans la fiche) ;
  - tutoriels « Extraire et produire » et « Relier par le rail » ; `APOAPSIS_VITRINE=colonie` pose une petite
    colonie habitée.
- **Rendu** : le terrain reçoit les ombres (vaisseaux, bâtiments, relief proche) et le relief proche projette
  les siennes ; chargement du terrain deux fois plus rapide autour des bases (zones aplanies consultées par
  tronçon).
- **Interface** : écrans multifonctions (F2) à la taille d'interface ; vignette de chaque sauvegarde (image de
  la partie, sans l'interface pour une sauvegarde à la main) dans le menu ; aperçu des pièces et véhicules dans
  la fenêtre Surface. Corrigé : les textes contenant un « % » affichaient des bouts d'autres textes (la suite de
  l'onglet Colonie disparaissait), et l'interface du vol se construisait aussi dans l'éditeur de pièces.
- **Tutoriel « Fonder une colonie »** (Jouer → Tutoriels ; `APOAPSIS_TUTORIEL=colonie`) : nouvelle partie bac à
  sable, de jour à la Tranquillité avec le rover Mule ; poser l'Ancre, fonder, conteneur + tuyau, réacteur
  Kilopower + ligne, usine reliée par tuyau et ligne. La fenêtre Surface s'ouvre sur l'Ancre, les consignes
  à droite.
- **Bâtiments au sol** : un module de colonie posé seul n'est plus le cylindre empilable de l'atelier mais
  un bâtiment sur sa dalle de régolithe fritté (habitat semi-enterré sous sa butte, halls d'usine, colonnes de
  raffinerie, serre en tunnels vitrés, silo, réservoirs couchés, réacteurs et radiateurs). Dans un plan à
  plusieurs pièces (base livrée par fusée, colonie orbitale), il garde son modèle d'atelier.
  `APOAPSIS_VITRINE=1` pose un exemplaire de chacun au nord du vaisseau (`=<pièce>` : celle-là seule, à 18 m).
- **Véhicules en bac à sable** : onglet Construire, fin de la liste — tout plan du catalogue (sauf les trains)
  apparaît à la souris ou à côté du vaisseau, réservoirs pleins, sans prendre ses commandes.
- **Éditeur de surface** : annuler / rétablir (Ctrl+Z / Ctrl+Y, 15 actions), sélection multiple dans
  Objets (déplacer de x m vers l'est / le nord, tourner, démolir), outil « Mesurer » sur la carte
  (distance au sol, dénivelé, cap).

## Fenêtre Surface (F3, bouton « Surface »)

Tout ce qui est au sol dans une seule fenêtre à onglets (`SurfaceUi`) :

- **Construire** : catalogue des pièces qui se posent seules au sol (colonie, énergie, support
  de vie, gares, dépôt) avec description, masse, coût, recherche ; orientation ; « Poser à la
  souris » (fantôme, plusieurs à la suite) ou « Poser sur la carte » ; raccorder à la souris
  (tuyau, ligne électrique, couloir, voie ferrée, évitement). Case « Bac à sable : construction
  gratuite » hors carrière.
- **Objets** : structures posées sur l'astre (gare, dépôt, colonie, base, module) avec leur
  description et leurs raccordements ; déplacer à la souris, tourner (±15°, 90°), démolir (ses
  voies, tuyaux et lignes partent avec).
- **Voies** : lignes de gare à gare (à travers les jalons), puis voies à quai ; supprimer une
  ligne, un tronçon ou une partie d'un tronçon (de… à… m) ; passer une ligne en grande vitesse ;
  retoucher le tracé à la souris.
- **Carte**, **Trains**, **Colonie**, **Statistiques**, **Recherche** : les anciennes fenêtres.

Les fenêtres suivent leur taille : le texte se replie, les rangées de boutons passent à la ligne
(`Flow`), les panneaux ont des largeurs proportionnelles. `APOAPSIS_SURFACE=1|objets|voies|carte|trains|colonie`
l'ouvre au lancement.

## Réseau maglev (onglet Carte)

Les trains roulent en lévitation dans une **goulotte en U** de béton blanc (parois basses à
bobines, bandeau lumineux cyan quand la poutre est alimentée, joints tous les 12 m) ; viaducs
et tunnels sur les lignes nivelées. Rames maglev sans roues : jupe qui plonge dans la goulotte,
modules de lévitation, bandeau lumineux, soufflets. Gares à quai blanc, façade de quai vitrée,
colonnes lumineuses, écrans, verrière courbe ou halle ; dépôt en bardage blanc. Aiguillages à
tronçon mobile, signaux lumineux.

Deux classes de ligne : **normale** (120 km/h au plus) et **grande vitesse** (`Track.HighSpeed` :
pas de plafond hors courbes, dévers à 2 m/s², jalons espacés d'au moins 2 km, tracé moins
sensible au relief, +50 % de matériaux). Matériel : motrice régionale L-1 (120 km/h) et motrice
**MGV-500** (500 km/h, alimentée par induction depuis la poutre) avec ses voitures (recherche
« Maglev à grande vitesse »). Les limites de vitesse se lisent aussi sur les voies suivantes de
l'itinéraire : une rame lancée freine à temps pour la courbe ou la gare d'après.

**Carte du réseau** (onglet Carte de la fenêtre Surface, F3) : fond en relief, gares,
voies, trains, colonies. Outils : « Choisir / relier » (une gare puis une autre : aperçu du tracé
automatique, puis « Construire ce tracé » ; case « Grande vitesse »), « Poser une gare » (type),
« Poser un dépôt », « Déplacer » ; le quai s'oriente vers la gare la plus proche ou au cap choisi.
Depuis la carte, on construit n'importe où à moins de 300 km d'une gare ou d'une colonie posée
(de proche en proche), plus seulement à 10 km du vaisseau.

## Électricité

Batteries (Wh) et sources : panneaux solaires (2 kW face au Soleil à 1 UA, selon
leur orientation et la distance au Soleil, rien dans l'ombre d'une planète),
réacteur Kilopower (10 kW constants), piles du module de service Apollo, réacteur
intégré au module de fondation des colonies. Consomment : les sondes sans équipage,
les antennes (davantage pour les relais et les paraboles), les foreuses et les
usines. À sec, les machines s'arrêtent, les antennes se taisent et une sonde ne
répond plus. Le HUD donne la charge et le bilan en watts.

## Réseau de communication

Comme CommNet de KSP : deux antennes de puissances P₁ et P₂ se joignent jusqu'à
√(P₁·P₂) si aucun corps ne s'interpose, avec une force qui baisse avec la
distance. Le signal part des stations au sol (Goldstone, Madrid, Canberra, Kourou)
et ne passe que par les **relais**. Antennes : intégrée aux modules de commande
(≈ 35 000 km d'une station), fouet A-1 (la Lune), relais R-1, parabole P-1 (Mars)
et parabole relais R-2. Une **sonde sans équipage coupée du sol ne répond plus**
(seuls la vue, le SAS et le changement de vaisseau restent) ; un vaisseau habité
reste pilotable. Le HUD donne la force du signal et le chemin ; la carte montre les
liaisons (du rouge au vert) et les stations.

## Multijoueur (coop)

Un joueur **héberge** (menu → Multijoueur → Héberger, port TCP 27450 par défaut ;
par Internet, ouvrir ce port sur la box), les autres le **rejoignent** par son
adresse IP. **Sans ouvrir de port** : un relais tourne sur une machine joignable
(VPS, serveur d'un ami) avec `Apoapsis.Editor --relais [port]` (27451 par défaut,
sans fenêtre) ; l'hôte choisit « Héberger via le relais », reçoit un code de salon
et les invités rejoignent avec `CODE@relais[:port]`. Tout le monde se connecte en
sortie ; le relais raccorde les connexions sans lire le jeu. **Serveur dédié** (monde persistant) :
`Apoapsis.Editor --serveur [port] [--relais adresse] [--partie fichier.json]` fait
tourner l'univers sans fenêtre et sans joueur à lui ; l'accéléré suit les joueurs
connectés (×1 quand personne n'est là), les vaisseaux d'un joueur qui part restent en
orbite et il les retrouve en revenant ; le monde est sauvegardé chaque minute et à
l'arrêt (Ctrl+C), et repris au lancement suivant. Univers partagé : chacun pilote et simule ses propres vaisseaux et les
diffuse (état du vaisseau actif 10 fois par seconde, plan complet quand ses pièces
changent, colonies et stations chaque seconde) ; l'hôte relaie tout, tient l'heure
de l'univers et l'**accéléré, qui suit le joueur le plus lent**. Les vaisseaux des
autres apparaissent en vol et sur la carte (« Nom (joueur) »), se ciblent pour un
rendez-vous et prolongent le réseau de communication avec leurs relais ; entre deux
messages ils suivent leur orbite. En session, l'univers ne se met pas en pause au
menu ni au VAB. `F4` : joueurs et chat.

**Amarrage entre joueurs** : celui qui s'amarre garde le vaisseau combiné ; l'autre
devient **passager** (caméra à bord, sans les commandes ; Tab pour repartir sur un
autre de ses vaisseaux). Chaque pièce se souvient du joueur qui l'a construite : au
désamarrage, la moitié de l'autre joueur **lui est rendue** et il la pilote de
nouveau. **Sauvegarde de l'hôte** : F5 chez l'hôte enregistre aussi les vaisseaux
des autres joueurs ; quand un joueur revient sous le même nom, il les retrouve (Tab).
Le passager peut, depuis `F4`, **demander le désamarrage** ou **demander les commandes**
(le pilote devient alors passager). **Sauvegarde de l'invité** : F5 chez un invité garde
ses propres vaisseaux (`invite-<hôte>.json`) ; en rejoignant ce même hôte, ceux qu'il
n'avait pas lui reviennent (F9 est désactivé : le monde est celui de l'hôte). Protocole : messages JSON préfixés de leur
longueur (`Apoapsis.Game/Net`).

## Coiffes

Les bases de coiffe (1,25, 2,5 et 4 m, catégorie Découpleurs) enveloppent
automatiquement tout ce qui est posé au-dessus d'elles : évasement jusqu'à la
largeur de la charge, cylindre, puis ogive allongée jusqu'à la couvrir ; sans
rien dessus, elles forment un simple cône (comme les coiffes de KSP). Tant
qu'elle est en place, la charge est à l'abri du vent et de l'échauffement (la
traînée est celle de l'ogive). L'étagement automatique la largue à son propre
étage — après l'allumage de l'étage qui la porte, avant la séparation de la
charge — en deux demi-coques écartées de côté. Au VAB, seule la moitié du fond est
dessinée pour voir la charge. Plan d'exemple : « Aurore Sonde ».

## Modèles 3D de la NASA

`tools/setup_models.sh` télécharge des modèles du dépôt **NASA 3D Resources**
(sans droits d'auteur : https://github.com/nasa/NASA-3D-Resources) et les
décompresse (Draco → maillages simples, avec `npx @gltf-transform/cli`) dans
`data/models`. Le jeu les lit avec son propre lecteur glTF binaire (`Gltf`) :
hiérarchie de nœuds, maillages, matériaux et **vraies textures** (JPEG/PNG
embarqués, rangés dans un tableau de textures 1024² du renderer). Une pièce peut
porter un modèle (`"model": {"file", "scale", "axes", "offset"}`, plusieurs fichiers
séparés par « ; ») et une pièce peut être cachée (`"hidden": true`) quand le modèle
d'une autre la couvre : l'orbiteur de la navette est entier sur son nez (avec ses
portes de soute), le réservoir externe et les propulseurs d'appoint ont les leurs ;
les autres pièces de l'orbiteur gardent leur physique (ailes, gouvernes, dérive,
OMS) sans être dessinées. Sans `data/models`, tout reste procédural.

`data/models/f1_rocketdyne_engine.glb` est le modèle F-1 Rocketdyne de
[Rowen Halpern sur Sketchfab](https://sketchfab.com/3d-models/f1-rocketdyne-engine-9d84d45055094a06bf75a232b36713ba),
employé sous licence [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).
Il est conservé comme source de référence à simplifier avant son intégration : ses
2,6 millions de triangles dépassent le budget de rendu d'une pièce de jeu.

Le train d'atterrissage de [Victor Garrido sur Sketchfab](https://sketchfab.com/3d-models/landing-gear-c46a2d86dc6e41c98db7b004337247a6)
(CC BY 4.0) est préparé par `tools/node/prepare_landing_gear.mjs`. Le script applique
les transformations Blender, soude les doublons et le ramène de 53 612 à 32 923
triangles. Le résultat `landing_gear_heavy.glb` équipe le **Train lourd TL-4** ; son
orientation, son échelle et son point de fixation sont adaptés à la physique des roues
du jeu.

Une **Saturn V** jouable vient du modèle Sketchfab de devPilot (CC BY 4.0),
découpé par tranches de hauteur (`"clip"`) : S-IC, S-II, S-IVB (avec la case à
équipements), module de service, module de commande (bouclier, parachutes) et tour
de sauvetage, avec leurs masses, ergols, poussées et Isp réels et une flamme par
moteur (`"nozzles"`). L'archive Sketchfab présente l'Interstage, le S-II_Top et
l'Instrument_Unit détachés à 20 m sur le côté : `tools/apollo/preparer.py` les
remet dans l'axe du lanceur avant l'intégration. Le **LM Apollo** (`apollo_lm`)
vient du modèle Sketchfab de NINATOR, coupé de même en étage de descente (DPS
réglable de 10 à 100 %, 8,2 t d'ergols, pieds) et étage de remontée (APS 15,6 kN,
2 places) qui repart seul. **Hubble** (`hubble`) vient des modèles NASA.

Le **module de commande Apollo** (`apollo_cm`), le **module de service**
(`apollo_sm`) et la **tour de sauvetage** (`apollo_les`) utilisent des modèles
générés par le projet (`tools/parts/generer.py`) : coque conique à bouclier plat,
hublots, écoutille, blocs RCS, tuyère SPS et treillis de sauvetage, aux cotes
exactes des pièces. Le poste intérieur reste la numérisation 3D Smithsonian du
module Columbia (Apollo 11, domaine public), convertie par
`tools/apollo/convertir.py` en `apollo/poste.glb` (avec `poste.json` : œil,
planche, manette) ; l'intérieur sert de poste IVA à trois places.


**ISS modulaire** : `tools/node/iss_modules.mjs` (gltf-transform, lancé par
`setup_models.sh`) découpe le modèle NASA « ISS IGOAL » (96 Mo) en dix modules dans le
repère commun de la station — Zarya, Unity, Zvezda, Destiny, Harmony, Columbus, Kibo,
Tranquility/Cupola, poutre centrale, panneaux solaires — textures remplacées par leur
couleur moyenne, maillages soudés et simplifiés (meshoptimizer, ~200 000 sommets pour
la station entière). `station_iss` est la station complète ; pour **l'assembler en
orbite**, `iss_depart` (Zarya + Unity) puis un vaisseau par module, chacun avec un port
caché à son interface. Ces ports « align » calent aussi le roulis à l'amarrage : chaque
module retombe exactement à sa place.
Les décalques sur fond uni (drapeaux, inscriptions) laissent voir la couleur du
matériau. À **Cap Canaveral**, le vrai VAB, une table de lancement mobile et un
transporteur sont posés à 5 km à l'ouest-sud-ouest du pas de tir 39A ; la station
MILA de Merritt Island relaie le signal.

Le **poste de pilotage de la navette** (`style: "navette"`) est à part : cabine de
2,7 m, quatre hublots avant et deux latéraux sous l'auvent, hublots de plafond et
arrière (sur la soute), tableau avant MEDS à six écrans (deux écrans de vol
primaires avec boule, bandes de vitesse et d'altitude ; orbite ; VOL, SYS, PIL),
panneaux F2/F8 à cadrans, panneau de plafond et consoles latérales couverts
d'interrupteurs (caches rouges, disjoncteurs), console centrale à claviers, deux
sièges et leurs manches, manette de poussée à gauche du commandant ; l'œil est
derrière les vrais hublots du modèle NASA.

Le **poste d'avion** (`style: "avion"`, Faucon et Condor) : baquet, siège éjectable
(ou deux sièges côte à côte), verrière à arceaux sur ses rails, casquette et viseur
tête haute, tableau incliné (écran de vol primaire, VOL, EICAS ; instruments de
secours à aiguilles, trois vertes du train, freins), consoles latérales,
manche central, manette des gaz à gauche, palonnier. À l'extérieur, la même verrière
en verre teinté dépasse du dos du fuselage.

**Équipage visible** : les astronautes à bord sont assis à leur poste (modèle NASA de
l'astronaute replié en position assise, mains vers les commandes) — vus de l'extérieur à
travers la verrière des avions (désormais vraiment transparente, dessinée dans la passe
transparente) et les hublots, et depuis l'intérieur pour le copilote et les passagers.

La **cabine du LM** (`style: "lm"`, étage de remontée) : équipage debout retenu par
des câbles, deux hublots triangulaires (côté vertical à l'extérieur, cadres sombres)
et le hublot d'amarrage au plafond au-dessus du commandant, panneaux 1 et 2 avec
leurs boules FDAI et indicateurs croisés, toile des instruments au centre, DSKY
dessous, manche ACA et manette TTCA de chaque côté, capot du moteur de remontée au
fond ; le regard plonge vers le sol par le hublot du commandant.

## Pièces FASA (Kerbal Space Program)

> **Retiré le 2026-11-05.** FASA n'a pas de licence vérifiable : les 148 pièces
> `fasa_*` (définitions comprises) ont été supprimées du jeu, en plus des modèles
> déjà mis en quarantaine le 2026-11-04. Les vaisseaux historiques (Mercury,
> Gemini, Atlas, Titan, Saturn, Apollo) reposent sur les pièces maison
> (`mercury_*`, `gemini_*`, `atlas_*`, `titan_*`, `saturn_*`, `apollo_*`) aux
> modèles procéduraux GPL. La chaîne de conversion FASA reste documentée pour
> mémoire ci-dessous.

Le mod **FASA Light** fournissait 148 pièces historiques (Mercury, Gemini, Apollo,
Saturn V, sondes Explorer et Agena, RCS, découpleurs, panneaux solaires,
amarrages, instruments). Ses modèles étaient au format KSP `.mu`, convertis en
`.glb` avec textures embarquées. Le dossier de conversion `~/ApoapsisFASA`
(`batch.py`, `make_manifest.py`, `make_parts.py`) n'est plus utilisé : tout est
retiré du catalogue.

## Modèles générés (Apollo, Mercury, Gemini, Atlas, Titan)

`tools/parts/generer.py` construit les modèles procéduraux des pièces dont le
fichier KSP d'origine a été retiré (Bluedog / FASA). Chaque pièce reçoit un
archétype paramétré par ses cotes et ses
modules : réservoir (cerclages, longerons, lignes de panneaux, motif de roulis),
moteur (cloche, chambres, turbopompe), capsule (bouclier, hublots, écoutille,
RCS), module de service (SPS, radiateurs), découpleur, coiffe, aileron, panneau
solaire, antenne, tour de sauvetage, tour/clamp de lancement, sonde, instrument.
Tout est géométrie calculée (numpy + `tools/navette/glb.py`), sans texture ni
ressource externe : les fichiers sont donc sous **GPL v3** comme le reste du jeu.

Les GLB vont dans `data/models/proc/<id>.glb` et le bloc `model` de chaque JSON
pointe dessus (`scale: 1`, axes du jeu). `--force` ne régénère que les pièces
déjà remplacées, jamais celles qui ont encore un modèle externe valide.
`tools/parts/apercu.py` rend une planche de contrôle de tous les modèles.

## Modèles des pièces

Les pièces de révolution peuvent définir leur propre maillage avec `radial_profile` dans
leur JSON. Chaque point est `[rayon_normalisé, hauteur_normalisée]` : le rayon est
multiplié par `radius`, la hauteur par `height` et va de `-0.5` (bas) à `+0.5` (haut).
Deux points au minimum sont requis. Cela permet de dessiner un fuselage, un réservoir
bombé ou un cône de nez par une suite de sections, sans fichier de modèle externe :

```json
"height": 4.0,
"radius": 1.0,
"radial_profile": [[0.8, -0.5], [1.0, -0.4], [1.0, 0.2], [0.65, 0.4], [0.0, 0.5]]
```

Les ailes utilisent déjà `shape: "wing"`, `size: [envergure, corde_emplanture, épaisseur]`,
`tip_chord` et `sweep`. Les coiffes restent générées depuis la charge utile par le module
`fairing`; leur profil est calculé automatiquement dans l'atelier.

**Mode carrière** (menu → Nouvelle carrière, 100 000 crédits) : chaque pièce a un
prix (`"cost"` dans son JSON, sinon calculé : masse sèche, poussée, ergols, places,
équipements) et un palier qui la débloque (contrats « Premier saut », « Ligne de
Kármán », « Mise en orbite », « Vers la Lune ») ; le VAB affiche le prix du vaisseau et
grise les pièces verrouillées, le lancement se paie, et un vaisseau posé sur Terre se
**récupère** à 80 % de son prix (F7). Hors carrière, tout reste libre et gratuit.

**Science** (`F8`) : instruments (catégorie Science : thermomètre, baromètre,
magnétomètre, caméra) ; une mesure vaut par instrument, corps et situation (au sol, en
vol dans l'atmosphère, espace proche, espace lointain), une seule fois — le baromètre
veut de l'air, le magnétomètre l'espace ; la Lune vaut ×4, Mars ×8. Les données restent
à bord jusqu'à leur **transmission** par le réseau d'antennes (liaison et courant) ou la
récupération du vaisseau ; en carrière, chaque point rapporte 2 000 crédits. Contrats
« Premières données » et « Science lunaire ».

**Rovers** : le **LRV** d'Apollo (modèle procédural : plateau, sièges, console,
antenne parapluie, caméra ; 4 roues motrices à 4 m/s, 8,7 kWh) voyage replié sur
l'étage de descente du `apollo_lm_lrv` ; LM posé, `J` le déploie à côté. Il part vide :
un astronaute y monte (`H`), ou on le pilote depuis la Terre quand l'antenne a la
liaison (flèches, RCS coupé). **Perseverance** (modèle NASA, 6 roues, générateur de
110 W, caméras et station météo pour la science) se pose sur Mars. Un engin du hangar
démarrant au sol est posé à plat sur ses roues.

**Support de vie** : chaque poste habité emporte de l'oxygène, de l'eau, des vivres et
des cartouches de CO2 (14 jours par place, 120 à 180 pour les habitats et l'ISS) ; chaque
astronaute consomme par jour 0,84 kg d'O2, 3 kg d'eau, 1,5 kg de vivres et rejette 1 kg de
CO2 (chiffres NASA). Un **recycleur ECLSS** alimenté (1,5 kW) récupère 90 % de l'eau, refait
la moitié de l'oxygène et absorbe le CO2. Les réserves se complètent depuis les réservoirs
du vaisseau (`reservoir_eau`, `reservoir_oxygene`, `magasin_vivres`, livrés pleins ; le
cargo `ravitailleur` en porte 6 t) et, au sol, depuis une colonie à moins de 500 m, qui
produit eau et oxygène (`usine_vie`, à partir de glace) et vivres (`serre_s1`). Sans air
l'équipage meurt en 10 min, sans eau en 3 jours, sans vivres en 20 jours. Ligne « Vie »
du tableau de vol : jours de réserves restants.

**Sortie extravéhiculaire** (`H`) : un astronaute (modèle NASA, 220 kg, jetpack RCS
de 6 kg d'azote) sort à côté du poste habité. Au sol il marche (flèches, 1,4 m/s) et
saute (Page↑) ; `H` près d'un vaisseau habité le fait remonter à bord. L'**équipage est
compté** (plein au lancement ; sortir libère une place, remonter en reprend une ; un
vaisseau vidé redevient une sonde qui a besoin du réseau). Le scaphandre a **7 h
d'oxygène** (temps simulé, alerte à 30 min). Au sol, `P` plante un **drapeau** et `K`
prélève un **échantillon** (un par cellule de 1°) ; rangés à bord en remontant, ils
paient en récupérant le vaisseau sur Terre (Lune 150 000 cr., Mars 600 000 cr.).
Contrats « Un petit pas » (drapeau lunaire) et « Pierres de Lune ».

**Rentrée** : dans la gaine de plasma (flux thermique fort), la radio est coupée
(« Signal coupé : plasma de rentrée ») : une sonde n'obéit plus jusqu'à la sortie du
plasma. Au-delà de Mach 2, une capsule à bouclier émoussé porte (finesse 0,3) du côté
de son axe Z : en roulant, on dirige sa dérive latérale ou on allonge/raccourcit la rentrée.

**Contrats** (`F7`) : une suite de jalons du premier saut à Mars (Kármán, orbite,
vol habité, amarrage, géostationnaire, Lune : survol, orbite, alunissage, retour ;
sortie extravéhiculaire, colonie, Mars), chacun proposé quand le précédent est rempli,
vérifié chaque seconde sur le vaisseau actif et payé en crédits (sauvegardés).

**MechJeb** (`F6`, onglets) : ascension, atterrissages (dont l'alunissage guidé) ;
**planificateur** (circulariser, changer apoapse ou périapse, inclinaison aux nœuds sur
l'équateur, transfert de Hohmann vers la cible au bon angle de phase, égaliser les
vitesses au plus proche, exécuter ou supprimer le nœud) ; **rendez-vous et amarrage** ;
**Smart A.S.S.** (prograde, rétrograde, normales, radiales, prograde/rétrograde sol,
vertical, vers/dos à la cible, vitesse relative ±, cap et assiette donnés) ; **avion** :
tenue du cap, de l'altitude et de la vitesse, **atterrissage automatique sur la piste**
la plus proche (ralliement à 8 km dans l'axe, plan de 3°, arrondi, roulage freiné) ;
**Translatron** (vitesse verticale tenue, vol stationnaire) ; **accéléré** jusqu'à
l'apoapse, au périapse ou au nœud ; **infos** (orbite, surface, vaisseau, cible et
rencontre la plus proche) ; étagement automatique.

**Gouvernes animées** : les élevons et la gouverne de direction sont découpés dans le
modèle NASA de l'orbiteur (`model_cut` : boîte et charnière dans le repère de la gouverne ;
les triangles sont coupés le long de la charnière) et braqués avec les commandes.

**Pilote automatique** (`F6`, à vitesse réelle) : mise en orbite (montée verticale,
virage gravitationnel vers l'est, nez relevé si l'apoapse arrive trop vite, roue libre,
circularisation vers la vitesse circulaire, étages largués d'eux-mêmes) et atterrissage
(rétrograde sol, vitesse de descente réglée sur la distance d'arrêt, train sorti sous 2 km). **Alunissage
guidé à la manière d'Apollo** (corps sans atmosphère) : P63 freinage vers la porte haute,
P64 approche, P66 descente verticale, chaque phase suivant la loi de guidage quadratique
d'Apollo (a = 6(r_T − r)/t² − (4v + 2v_T)/t + g) ; c'est une réimplémentation de ses
lois, pas le code de Luminary. Depuis 15 km d'orbite, le LM se pose en ~13 min.
**Rendez-vous et amarrage** avec la cible (moins de ~50 km) : approche au moteur puis
au RCS, alignement sur le port libre le plus proche, accostage à 0,1–0,8 m/s.

**Menu des pièces (clic droit bref, sans glisser)**, en vol et à l'atelier, appliqué à
la pièce et à ses symétriques : limiteur de poussée et de cardan, moteur allumé ;
gouvernes : débattement, angle de déploiement et volet déployé, inversion, axes servis
(tangage, lacet, roulis) ; roues : freins, moteur, direction et son inversion ; limiteur
RCS ; réservoirs : remplissage (atelier) et verrouillage ; parachutes : altitude et
pression d'ouverture ; force d'éjection des découpleurs ; antennes et machines. En vol :
larguer, ouvrir le parachute, mesurer, désamarrer. Les réglages s'enregistrent dans le
plan (`"settings"`) et dans les sauvegardes.

**Peau d'avion** (`pattern: "avion"`) : fuselage en panneaux rectangulaires rivetés,
liseré bleu et filet rouge sur les flancs, ventre gris ; voilure en panneaux, longerons
rivetés, bord d'attaque en métal nu et fente des gouvernes ; tuyères de réacteur à
volets et anneau de post-combustion ; entrées d'air latérales à lèvres, conduit sombre,
rampe et séparateur sur entretoises. **Train d'atterrissage** : fût peint, tige chromée qui
rentre avec la compression, compas, essieu, pneus arrondis et jantes à moyeu, roues
jumelées pour les gros trains ; roues motrices de rover à pneus sculptés en chevrons,
écrous et carter de moteur-roue à ailettes. Les roues sont dessinées pareil à l'atelier.
Une roue posée sur le flanc d'un châssis (sa jambe à l'horizontale) sort au bout d'un
essieu et sa suspension descend (`Vessel.WheelFrame`). Direction : chaque roue braque
selon sa place (avant dans le sens de la commande, arrière à l'inverse, milieu presque
pas) ; un véhicule à roues motrices limite son braquage en vitesse sous le seuil de
renversement (demi-voie / hauteur du centre de masse).

**Personnages** (`Characters`) : partout les deux modèles articulés qui marchent — le
scaphandre pour les équipages (assis aux commandes dans les cockpits) et la tenue de ville
pour le visiteur du centre spatial et les collègues du centre de mission (assis au pupitre ou
debout) ; la pose est appliquée au squelette puis figée en maillage allégé. Axes des
articulations Mixamo : jambes autour de X (cuisse en avant positive, genou plié négatif),
bras abaissés autour de X et portés en avant autour de Z (+ à gauche, − à droite).

**Fumée et vapeur** (`Smoke`) : particules dessinées en dernier dans une passe
transparente (mélange alpha, profondeur testée sans écriture, triées de loin en près) :
nuage qui roule autour du pas de tir au décollage (poussière qui retombe sur un corps
sans air), traînée de condensation dans l'atmosphère (épaisse pour la poudre), sillage
de plasma lumineux en rentrée. **Ciel** : la Voie lactée suit le vrai plan galactique
(pôle et centre J2000 convertis dans le repère écliptique du jeu), renflée et dorée vers
le Sagittaire, avec ses bandes de poussière.

**Ombres projetées** : avant la passe principale, une carte de profondeur de 2048²
vue du Soleil (orthographique, centrée sur le vaisseau, élargie au pas de tir quand
il est posé) ; `mesh.frag` la lit avec un filtrage 3 × 3. Le repère d'ombre voyage
dans le dernier emplacement du tampon des corps. Près du sol, une **carte lointaine** de 6 km de côté
occupe la moitié droite de la même texture (emplacement 1018) : relief et bâtiments au-delà de la carte
proche. Le terrain a un pipeline d'ombre par carte (constante compilée, variante lointaine générée au
lancement). Coupée en qualité basse ou par `APOAPSIS_OMBRE_LOINTAINE=0`.

`PartModel` construit une fois par type de pièce un modèle détaillé : tuyères
en cloche (intérieur sombre, lèvre) et grappes de moteurs (« grappe de 5 »),
chambres, turbopompes et conduites, anneaux de jonction et cerclages des
réservoirs, segments et jupe des propulseurs à poudre, ogives en loi de
puissance, capsules à hublots, tunnel et blocs RCS, ports d'amarrage à pétales,
ailes trapézoïdales à profil NACA, réacteurs avec soufflante et cône
d'échappement, pieds, conteneurs de parachute, panneaux solaires. La finition
(peinture à jointures, métal, mat, verre, émissif) est codée dans l'alpha des
sommets ; une lumière de ciel (couleur de l'atmosphère, selon l'heure) éclaire
les faces à l'ombre. Les modèles sont figés en tableaux float et recopiés avec
une matrice par pièce (≈ 0,3 ms par frame pour un lanceur).

Les textures sont des **matériaux procéduraux** calculés dans `mesh.frag` à
partir de la position dans la pièce (aucune image à charger) : panneaux rivetés
et patinés, mousse isolante du réservoir externe, tuiles noires (ventre, décidé
dans le repère du vaisseau) et couvertures blanches matelassées de l'orbiteur,
métal brossé, ablateur carbonisé en nid d'abeilles, cellules solaires, tuyères à
tubes de refroidissement teintées par la chaleur, pneus. Le métal et le verre
reflètent le ciel et le sol. Les cockpits d'avion ont un nez effilé et une
verrière ; les hublots extérieurs des capsules et des cockpits sont posés
exactement sur ceux de l'habitacle IVA.

## Atmosphère

`Atmosphere` (Core) reprend les données du jeu Godot : table de densité de
l'atmosphère standard pour la Terre, modèle exponentiel pour Mars et Vénus,
pression, γ, coefficient de chauffe. Par pièce : traînée axiale (Cd nez ou culot,
nulle sur une face couverte par la pièce voisine) et latérale, ×1 à ×2,1 autour
de Mach 1 ; sur un bouclier émoussé, la force suit le vent et passe par le centre
de courbure (`blunt_offset`) — la capsule se retourne seule bouclier en bas.
L'air tourne avec le corps. Échauffement q = k √(ρ/rₙ) v³ sur la face exposée,
sillage protégé derrière une face plus large, rayonnement, bouclier ablatif ;
au-delà de `max_temp`, la pièce est détruite et ses morceaux deviennent des
débris. Les pièces chaudes rougeoient. Pas de rails sous le sommet de
l'atmosphère ; le départ par défaut est à 200 km (à 80 km on serait en pleine
rentrée).

Le ciel est une diffusion simple calculée dans le raytracer (16 échantillons,
ombre de la planète, transmission solaire de Chapman) : bleu de jour, Soleil
rougi à l'horizon, halo vu d'orbite, ocre sur Mars, opaque sur Vénus.

## MFD

Port des écrans multifonctions du jeu Godot (`core/cockpit/mfd`), dessinés en
ImGui (draw list, vert phosphore) :

| Page | Contenu |
| --- | --- |
| VOL | rubans vitesse sol / altitude, V/S, Mach, Q, g, radar, tangage, cap, poussée, TWR, chrono de mission |
| ORB | apoapse, périapse, temps jusqu'aux apsides, inclinaison, excentricité, période, schéma de l'orbite |
| SYS | étage, ergols par groupe, état des moteurs ; ARMER puis ÉTAGE > |
| PIL | SAS et ses modes, dont NOEUD (vise la poussée du nœud) |
| AMR | cible (vaisseau ou débris), vue depuis notre port : croix = écart latéral du port cible, losange = désalignement ; distance, approche, vitesses latérales ; STATION (bac à sable), VISER, DESAMARRER |
| MAN | nœuds à l'apoapse / au périapse, circularisation exacte, réglage PRO/NRM/RAD, exécution automatique (allumage à mi-combustion, fin dosée) |
| TRF | transferts d'ergols et de monergol entre groupes de réservoirs |

La police par défaut d'ImGui ne couvre que le Latin-1 : les libellés évitent
`▶`, `Δ`, `Œ`, `→` (remplacés par `>`, `dV`, `OE`, `->`).

## Amarrage

Un port (`docking_port`) a sa face au sommet de la pièce (+Y). Le module de commande
Apollo en porte un au nez (tunnel d'amarrage) et le LM au sommet de son étage de
remontée, au sommet d'un tunnel de 0,8 m qui porte la drogue à entonnoir
(`apollo_drogue`) : les deux faces se présentent l'une contre l'autre.
Entre le vaisseau
actif et un autre vaisseau proche, deux ports libres à moins de 1,5 m et 25°
s'attirent (force et couple d'alignement sur le vaisseau actif ; l'autre reste
sur rails). Sous les seuils des deux ports (35 cm, 15°, 1 m/s), `Vessel.Merge`
aligne exactement l'autre vaisseau (faces confondues, axes opposés), réenracine
son arbre sur son port, l'accroche au nôtre et conserve la quantité de
mouvement. `Vessel.Undock` sépare la moitié « enfant » avec l'impulsion qui donne
0,3 m/s de vitesse relative ; les ports ne recapturent pas avant 10 s.

Les coques se repoussent (`Vessel.Collision.cs`) : chaque vaisseau expose une
distance signée à ses pièces ; les points de contact de l'un enfoncés dans
l'autre reçoivent un ressort amorti sur la masse réduite et un frottement, la
réaction change la vitesse (donc l'orbite) de l'autre vaisseau ; au-delà de la
tolérance d'impact, la pièce est détruite.

Pour s'entraîner : `APOAPSIS_VAISSEAU=mistral_amarrage APOAPSIS_STATION=60`, ou
le bouton STATION de la page AMR.

## Cockpit IVA

`CockpitInterior` reprend `cockpit_builder.gd` pour toute pièce à module
`cockpit` (capsule Mistral, cabine Séléné, cockpits d'avion) : coque intérieure
de 72 × 20 facettes percée de hublots avec embrasures, plancher, plafond percé,
couchettes, planche de bord à 0,72 m de l'œil, console avec la manette des gaz
qui suit la poussée, lampes de cabine. Le maillage est dessiné en dernier, la
profondeur effacée, avec un plan proche à 2 cm : le monde (Terre, station, ses
propres pièces) ne se voit qu'à travers les hublots.

La planche est une toile de 1 792 × 1 184 px (1 600 px/m) dessinée par
`CockpitPanelUi` dans un **second contexte ImGui** dont le backend Vulkan
officiel rend dans une image hors écran, plaquée ensuite sur la planche. Le
curseur est projeté sur la planche (rayon caméra → plan) et sert de souris à ce
contexte : les onglets et boutons des MFD, les interrupteurs SAS/RCS et le bouton
d'étage se cliquent directement. Une fenêtre du contexte principal placée hors
écran ne marche pas : ImGui découpe toute fenêtre racine au viewport.

Les hublots ont une vitre (deuxième pipeline, mélange alpha, sans écriture de
profondeur) avec reflet de Fresnel. La planche porte aussi le **DSKY de l'AGC** :
voyants et afficheurs à sept segments en haut à gauche, clavier cliquable en haut
à droite (les touches partent vers l'AGC émulé). La poignée des gaz se **saisit à
la souris** (clic gauche puis glisser le long de sa course, surbrillance au
survol), et un réticule vert marque la direction du nez à l'écran (amarrage).

La planche 3D du poste Apollo (`APOAPSIS_PLANCHE=1`, ou `console3d` dans les
tests) est décrite par **données** : `Apoapsis.Core/Data/cockpit/apollo.json`
liste chaque contrôle avec son type (`toggle` pour l'instant), sa position `u`/`v`
sur la planche (mètres, origine au centre), son action (`sas`, `rcs`, `gear`,
`brakes`, `ap`, `stage`, `abort`, `none`) et son libellé. Le jeu dessine le plot,
le capot rouge des actions dangereuses et l'étiquette, puis expose la zone
cliquable. Le fichier est embarqué (`Data/cockpit/*.json`), relu au chargement du
poste ; un nouveau poste ajoute simplement son JSON avec un `id` unique
(`apollo/poste`). Les types bouton, rotatif, levier et écran seront pris en
charge par l'éditeur de poste.

Le **poste Apollo modélisé** (console MDC de `apollo/poste.glb`) a ses propres
commandes : chaque levier, cache et bouton du fichier (`<nom>.Lever`, `.Cover`,
`.Button`) est cliquable, avec sa table de positions dans
`Apoapsis.Core/Data/switches/apollo_mdc.json` (générée par
`tools/apollo/interrupteurs.py` depuis le projet `apollo_cm_mdc`). Un levier à deux
positions bascule ; à trois positions, il monte ou descend d'un cran selon la moitié
visée ; un cache s'ouvre, et en se fermant il remet son levier sur OFF. Les états sont
gardés dans le fichier d'interrupteurs de la pièce. Effets en vol
(`Apoapsis.Game/ApolloSwitchActions.cs`) : SC CONT + CMC MODE (CMC/AUTO donne la
main à l'AGC, HOLD ou SCS maintient l'attitude, FREE libère), AUTO RCS SELECT (RCS en
service tant qu'un jet est sélectionné), ΔV THRUST A/B (armement du SPS ; tous deux
sur OFF, poussée coupée), THRUST ON (allume le SPS armé) et SPS GIMBAL MOTORS (cardan
bloqué sans moteur de tangage ou de lacet). Séparations, pyrotechnie armée (SECS PYRO
ARM A ou B) : TWR JETT et LES MOTOR FIRE (tour), CM/SM SEP, CSM/LV SEP, CSM/LM FINAL SEP
(désamarrage), APEX COVER JETT (calotte), DROGUE et MAIN DEPLOY (calotte larguée), MAIN
RELEASE, ELS AUTO + ELS LOGIC (séquence automatique armée). Énergie : FC REACTANTS et
FC MAIN BUS branchent les 3 piles du SM (production au prorata) ; AC INVERTER et AC BUS
alimentent les instruments — sans eux le DSKY s'éteint, les billes FDAI se figent et le
poste (`draw` : 1 200 W dans `apollo_cm.json`) ne consomme plus que 35 %. Les leviers
suivent aussi le clavier et l'AGC. Les billes FDAI tournent en cap, tangage et roulis vus de l'équipage.

**Animations et effets** :
- Pas de tir : le bras d'accès de l'équipage (nœud `Pad.CrewArm` du modèle, dessiné à part) pivote de 75° vers la tour à
  l'allumage ; les lanceurs de plus de 500 t restent tenus 2 s par les attaches (`Game.HoldDown`) ; colonne de vapeur
  du déluge d'eau.
- Flammes selon l'ergol (`plume` des moteurs : kerolox, hydrolox, hypergolique, solide, reacteur, nucleaire) : couleurs,
  longueurs, losanges de choc sous 50 % de pression, évasement dans le vide ; traînée sombre du kérosène, légère de
  l'hydrogène. Postcombustion à anneaux, soufflante des réacteurs qui tourne avec le régime, inverseurs de poussée
  (aérofrein au sol : 45 % de la poussée vers l'avant).
- Séparations (`Game.Separations.cs`) : rétrofusées du S-IC, moteurs de tassement du S-II, interétage qui tourne, tour
  de sauvetage emportée par son moteur.
- LM : jambes repliées dans le SLA, déployées en 5 s après l'extraction (`LmLegs`, modèle découpé à 2,65 m de l'axe ;
  `APOAPSIS_JAMBES=0..1` pour les captures). Sonde d'amarrage du CM qui coulisse (articulation `slide`, leviers DOCKING
  PROBE). Hublots du LM transparents (`LmWindows` : les deux facettes avant inclinées, à hauteur des yeux, passent en
  verrière) avec l'équipage debout derrière, un fond sombre et un plafonnier à faisceau court ;
  `APOAPSIS_LM_HUBLOTS=rouge|ouvert` pour la mise au point. Hublots du CM transparents (`CmWindows` : le verre du
  modèle, cinq vitres) avec un fond sombre, un éclairage de cabine et les casques de l'équipage allongé.
- Échelle du LM (jambe avant, `LmLegs.Ladder`) : la sortie commence sur le porche, on descend barreau par barreau
  (reculer), on saute sur le patin puis le sol ; pour remonter, avancer face à l'échelle. Le sac dorsal ne tire plus
  ses jets quand on marche ou qu'on tient une échelle. Salut au drapeau une fois la hampe plantée.
- Personnages (`SuitAnimation`) : accroupi pour un échantillon, geste du drapeau, caisse portée à deux mains, pas
  sautillant en faible gravité, regard qui balaie au repos ; colons au travail près des chantiers, qui montent dans les
  véhicules à cabine (ils disparaissent le temps de l'arrêt) ; les sas des bâtiments s'ouvrent quand un colon arrive
  ou ressort (`Game.DoorsNear`, `PartModel.OpenDoor`).
- Roues qui tournent avec le roulement (`WheelModule.Spin`), empreintes dans le régolithe (Lune, Mars, Mercure ; 5 000 au
  plus) ; portes des voitures de voyageurs ouvertes à quai ; grue du rover qui accroche, porte et repose les caisses.
- Rentrée : calotte de choc incandescente devant le bouclier et lueur visible de loin.

**Mission Apollo 11 guidée** (`Data/checklists/apollo_mission.json`, tutoriel « Apollo 11 : la Lune et retour »,
ou planchette → Procédures) : une seule procédure du pas de tir à la récupération, par chapitres (pré-lancement,
lancement, orbite terrestre, transposition et amarrage, croisière, insertion en orbite lunaire, descente, sur la Lune,
remontée, rendez-vous, retour vers la Terre, rentrée). Chaque chapitre commence par une sauvegarde automatique ; une
étape qui attend que le temps passe (altitude, sphère d'influence) offre « Accélérer jusqu'à l'étape »
(`Game.ProcedureEta`). Retour : sortie (`eva`), drapeau, échantillons, remontée à bord ; ABORT STAGE puis montée
guidée sans atmosphère (`Autopilot.AirlessAscent` : vertical 60 m, puis presque tout à l'horizontale dans le plan de la
cible, coupure à la vitesse orbitale) ; transfert, égalisation des vitesses, amarrage automatique ; passage au CM,
largage du LM, TEI, correction du périgée à 40 km, séparation CM/SM (le SM s'écarte), rentrée guidée
(`AttitudeMode.Entry` : portance vers le haut, inclinée si la capsule remonte : 7 g au lieu de 50 en balistique),
ELS, amerrissage et récupération des échantillons. Le test `ApolloMissionTests` joue toute la mission. Les étapes désignent
les commandes du poste (surbrillance, CM puis LM) ou attendent un état du vol (`cond` : `liftoff`, `absent:saturn_s1c`,
`orbit:earth:150&autopilot:off`, `encounter:moon`, `docked`, `soi:moon`, `cockpit:apollo_lm_remontee`, `landed:moon`…,
voir `Game.ProcedureCondition`) et se valident d'elles-mêmes ; les étapes `plan` calculent la manœuvre (TLI, correction
de trajectoire, DOI) ou insèrent la poussée guidée P30/P40 (LOI). La **correction à mi-parcours** (`mcc`) se fait côté
Terre juste après l'injection (la plus petite poussée qui amène le périlune de la rencontre prévue à 110 km, Gauss-Newton
sur les trois axes : une quinzaine de m/s), puis un ajustement fin à l'arrivée (quelques m/s). La descente motorisée
attend le périlune de 15 km. Dans un vaisseau à plusieurs postes, clic droit
→ « S'installer à ce poste » : l'ordinateur suit (Comanche au CM, Luminary au LM) et le désamarrage garde la moitié où
l'on est installé. Le S-IVB pèse 15,5 t à vide (AS-506) : il met en orbite puis assure la TLI.

**Mission STS guidée** (`Data/checklists/navette_mission.json`, tutoriel « Navette : lancement et mise en orbite »,
ou planchette de l'orbiteur → Procédures) : bus et GPC, OPS 101 au clavier C2 (`cond` `ops:101`), PITCH et ROLL/YAW
AUTO, lancement au pilote automatique (montée de la navette : une fois l'apogée visée atteinte, les SSME poussent à
l'horizontale jusqu'au MECO, quand le périgée sort du sol), boosters séparés à l'épuisement de leur poudre, ET SEP en
MAN, OPS 104, OMS-2 à l'apogée (`node:circ_apo`), OPS 201, DAP LVLH, ouverture de la soute. Le test
`ShuttleMissionTests` vole toute la procédure (MECO ≈ 219 × 41 km, orbite de 219 km).

**Retour de la navette** (`ShuttleEntry`, `Autopilot.Shuttle.cs`, procédure `sts_retour`, onglet Navette du pilote
automatique) : désorbitation aux OMS (`node:desorbitation_piste` : périgée à 30 km, au passage qui amène Kennedy ou Edwards
à 9 000 km devant l'interface d'entrée et à moins de 500 km de côté) ; rentrée à 40° d'incidence (trim du volet de corps :
`Vessel.PitchTrim` annule le couple de tangage de l'air), part verticale de la portance tirée de la loi du vol plané
d'équilibre (finesse mesurée en vol, calage ×1,5), virages en S ; TAEM vers un point de l'axe 15 km avant l'entrée de
l'approche (virages en S si trop haut, aérofrein au-delà de 250 m/s), alignement sur l'axe, approche à 20°, arrondi à
1 000 m, contact vers 100 m/s, parachute de freinage et freins. Le test `ShuttleReturnTests` vole la procédure jusqu'à
l'arrêt sur la piste de Kennedy. Allègement de la charge : l'incidence baisse au-delà de 2,5 g, l'aérofrein ne sort
qu'en subsonique et l'incidence commandée varie de 2°/s au plus : pic ≈ 3,8 g (la vraie navette restait sous 3 g).

**Bras robotique** (`Game.Rms.cs`, onglet Navette) : Canadarm à six articulations (4°/s), épaule au bord gauche de la
soute, rangé le long du longeron, sorti soute ouverte ; commande articulation par articulation ou « pince vers la
cible » (cinématique inverse), saisie d'un vaisseau libre à 2 m, libération à 5 cm/s. `APOAPSIS_RMS=1` pour les captures
(`APOAPSIS_RMS_HUBBLE=1` : Hubble dans la soute ; `APOAPSIS_POSTE_ARRIERE=1` : vue du poste arrière). Commandes du
panneau A8U : AUTO SEQ PROCEED (vers l'attache de la charge de la soute, puis levée) / STOP, BRAKES, SAFING, END EFF
RIGID (saisie) / DERIGID, PAYLOAD RELEASE, DIRECT DRIVE et SINGLE DIRECT DRIVE (épaule, 5° par appui). Vue du poste
arrière (case de l'onglet Navette) : debout face à A8U et aux hublots qui donnent sur la soute. Charge de la soute
(`Game.BayCargo`, plan `soute:<vaisseau>`) : tenue par les verrous, libérée quand la pince la saisit.

**Missions navette** (`navette_mission.json`, tutoriels) : `sts31` (STS-31, Hubble dans la soute, saisi au bras depuis
A8U, levé, lâché), `sts_iss` (rendez-vous à 400 km, plan `station:station_iss:400`, amarrage du système d'amarrage
de l'orbiteur, port APAS à l'avant de la soute ; RCS avant et nacelles OMS/RCS de l'orbiteur), `sts41b` (STS-41-B :
sortie par le sas sur le MMU, `Vessel.Mmu`, vol libre à 50 m, condition `loin:50`, retour à bord). Les SSME ne brûlent
que l'hydrolox du réservoir externe ; les OMS, leurs hypergoliques.

**Missions Mercury et Gemini** (`Data/checklists/mercury_mission.json`, `gemini_mission.json`, tutoriels « Friendship 7 »
et « Gemini 12 », planchette → Procédures) : Friendship 7 (Atlas, trois orbites, RETRO SEQ, FIRE RETRO, parachutes,
récupération), Gemini 12 (Titan II, Agena sur une orbite de 230 km par l'étape `agena:230`, rattrapage au transfert
et au freinage de l'OAMS — ses propulseurs arrière s'allument avec CNTL PWR OAMS —, amarrage, périgée abaissé à
l'OAMS, retour) et Vostok 1 (vaisseau `vostok` : Vostok-K à quatre blocs latéraux largués vides, Block E, sphère et
module d'équipement ; un tour, TDU-1, rentrée balistique, parachute largué au contact du sol ; départ de Baïkonour).
Test `CapsuleMissionTests`.

**Apollo 13** (`apollo13`, tutoriel) : la procédure d'Apollo 11 jusqu'à la croisière, puis l'explosion (`panne:o2` :
réservoir du SM verrouillé, SPS coupé, piles à combustible et batterie du SM à zéro, voix « probleme »), le LM en
canot de sauvetage, retour libre au moteur de descente (`node:retour_libre:40` : Δv 3 axes qui donne, après le survol
de la Lune, un périgée de 40 km), poussée PC+2 (`burn:pc2:40`), correction à 35 km, CM/SM SEP, largage d'Aquarius,
rentrée. La rentrée guidée ne relève plus la portance quand la capsule remonte au-dessus de 55 km plus vite que la
vitesse circulaire (garde anti-rebond) et la relève au-delà de 5 g (Apollo 11 ≈ 8,6 g, Apollo 13 ≈ 6 g).

**Carnet de vol** (`MissionLog`, `carnet.json` du dossier de configuration ; menu Archives → Carnet de vol) : chaque
mission guidée menée au bout, avec sa date et son récapitulatif. **Rejeu en film** : case « Caméra de cinéma » de la
barre de lecture (`CinemaCamera`) : un plan toutes les 9 s (poursuite, profil, contre-plongée, nez, plan fixe au sol
près du sol).

**Procédures** : sauvegarde à chaque chapitre, « Accélérer jusqu'à l'étape », Entrée valide une étape à faire soi-même,
coupure radio de la rentrée (`blackout`, `contact`), récapitulatif de fin de mission (durée, Δv, accélération la plus
forte, précision du posé). Apollo : la rentrée (`AttitudeMode.Entry`) vise un point d'amerrissage fixé à l'entrée dans
l'air (demi-portance) et y mène par la part verticale de la portance (prédicteur de GeminiEntry) : quelques km d'écart.

Le **poste de Friendship 7** (`capsules/friendship7.glb`, projet `mercury_cockpit`) utilise
le même mécanisme avec la table `Data/switches/mercury_ma6.json`
(`tools/apollo/interrupteurs.py ~/Projects/mercury_cockpit mercury_ma6 "*.json"`), qui
ajoute les poignées en T (`.Handle`, tirées) et les glissières (`.Slider`, un cran par clic
selon la moitié visée). Effets (`Apoapsis.Game/MercurySwitchActions.cs`) : ABORT, JETT
TOWER, SEP CAPSULE, RETRO SEQ / RETRO ATT (SAS rétrograde), FIRE RETRO, JETT RETRO,
DROGUE / MAIN / RESERVE (squibs armés par SQUIB), poignées en T de secours qui doublent la
colonne, ASCS MODE SELECT (AUTO ou AUX DAMP : maintien d'attitude) et poignée MANUAL (RCS).
Instruments vivants (`CockpitInterior` : aiguilles `.Needle` / `.Needle2`, attitude
`.NeedleRoll/Pitch/Yaw`, horloge `.HandHour/Min/Sec`, globe `.Globe`) : accéléromètre,
variomètre, altimètre, tensions et intensité d'après le vaisseau (environnement : valeurs
nominales), globe tourné vers le point survolé, voyants de séquence verts une fois l'étape
faite. Les postes sont exportés en glTF Y-haut : axe Y d'un nœud = haut du panneau,
−Z = ligne de visée.

L'éditeur s'ouvre avec `APOAPSIS_VUE=poste` : plan à l'échelle (1,44 × 0,86 m),
grille de 5 cm, contrôle sélectionné au clic puis déplacé à la souris avec
aimantation au demi-centimètre, panneau de propriétés (libellé, action, u/v) et
boutons Ajouter / Dupliquer / Supprimer / Annuler / Enregistrer. L'enregistrement
réécrit `Apoapsis.Core/Data/cockpit/apollo.json` dans le dépôt ; relancer le poste
reconstruit la planche 3D à partir du fichier.

Chaque contrôle porte un **nom d'action** en clair, exécuté par
`CockpitActions` : `none`, `sas`, `rcs`, `gear`, `brakes`, `ap`, `stage`,
`abort`, `mfd`, `dsky`, `transfer`. Le champ `param` (entier) passe la page du
MFD (0 = VOL, 1 = ORB, 2 = SYS, 3 = PIL, 4 = AMR, 5 = MAN, 6 = TRF) ; les noms
inconnus ne font rien. Un contrôle de type `screen` dessine un écran de planche
avec sa télémesure vivante : `arg` choisit la page (`VOL`, `SYS`, `TEL`) et
`w`/`h` sa taille en mètres.

`APOAPSIS_POSTE=chemin.json` charge une planche hors assembly (essais, mods) ;
sans cette variable, le jeu lit le JSON embarqué. L'éditeur utilise le même
paramètre comme chemin d'enregistrement quand il est posé.

Le contenu des écrans est dessiné par ImGui dans la **toile hors écran** du
cockpit (tuile 420 × 300 px par écran, `CockpitInterior.ScreenTile`), puis
échantillonné par le quad 3D du verre : titre, cadre et barre restent nets, et
les valeurs numériques restent en géométrie 3D par-dessus. La toile n'est
rendue que si la planche porte au moins un écran.

## Son

`FlightAudio` (Brutal.OpenAl, OpenAL Soft livré dans le paquet) joue six
boucles **générées au lancement** par `SoundSynth`, sans aucun fichier audio :
grondement des moteurs (bruit brun pulsé), vent (bruit en passe-bande à
rafales), rentrée (grondement grave, souffle rugueux et crépitements), ambiance
de cabine (ronflement électrique et ventilation), **grésillement radio** pendant
la coupure de rentrée (souffle de bande étroite haché, bribes de porteuse) et
**poste de la navette** (ventilation, avionique 400 Hz, sifflement des APU, plus
aigu en vol plané, tic des relais) à la place de l'ambiance des capsules. `SoundMix` règle volume et hauteur selon le vol :
moteurs selon la poussée réelle (étouffés dans le vide, plus discrets en
cockpit), vent selon la pression dynamique et le Mach, plasma selon
l'échauffement, cabine en vue intérieure ; tout se tait en accéléré. Sans
périphérique audio, le son se désactive simplement.

## Variables d'environnement (mise au point)

| Variable | Effet |
| --- | --- |
| `APOAPSIS_DEPART=lune:3000[:90]` | départ autour d'un autre corps, à 3 000 m au-dessus du relief, décalé de 90° le long de l'orbite ; altitude 0 = posé debout sur un pas de tir aplani |
| `APOAPSIS_DEBUG=1` | ouvre les réglages rapides (F1) au lancement |
| `APOAPSIS_CAMERA_LIBRE=1` | caméra libre (mode photo) dès le départ |
| `APOAPSIS_VENT=0` | pas de vent |
| `APOAPSIS_OMBRE_LOINTAINE=0` | pas de carte d'ombre lointaine |
| `APOAPSIS_TOUCHES=87:6-19,65:12-15` | touches GLFW tenues de t1 à t2 s après le lancement (vérifier les commandes en capture sans le vrai clavier) |
| `APOAPSIS_SITE=kourou` | départ sur le pas de tir d'un site (kourou, canaveral, baikonour, vandenberg, starbase, wenchang, tanegashima, sriharikota, tranquillite, jezero) |
| `APOAPSIS_MFD=VOL,ORB` | ouvre les deux MFD au lancement sur ces pages |
| `APOAPSIS_VAISSEAU=mistral_amarrage` | autre plan au départ (identifiant du catalogue) |
| `APOAPSIS_STATION=150` | station Héliade à 150 m devant, ciblée (rendez-vous) |
| `APOAPSIS_SON=0` | coupe le son |
| `APOAPSIS_AUTOSAVE=0` | coupe la sauvegarde automatique (toutes les 5 min en vol, trois générations `auto*.json`) |
| `APOAPSIS_COCKPIT=1` | démarre en vue intérieure (cockpit IVA) |
| `APOAPSIS_VUE=carte` | démarre sur la carte (`menu` : force le menu ; `options` / `sauvegardes` : ces pages ; `atelier` / `hangar` : l'éditeur ; `centre` : assis au poste FLIGHT, ou `APOAPSIS_PUPITRE`, de la salle du centre de mission) |
| `APOAPSIS_VUE=poste` | ouvre l'éditeur de planche de poste (plan 2D, glisser-déposer, enregistrement dans `Data/cockpit/apollo.json`) |
| `APOAPSIS_CAMERA=60,40,-10` | caméra poursuite au départ : distance (m), lacet et tangage (degrés) |
| `APOAPSIS_HEBERGER=1` / `APOAPSIS_REJOINDRE=ip[:port]` | session multijoueur dès le lancement (`APOAPSIS_JOUEUR=nom`) |
| `APOAPSIS_COLONIE=1` | ouvre la fenêtre Colonie au lancement |
| `APOAPSIS_PROFIL=1` | temps moyens par image (scène, interface, rendu, physique) dans la console |
| `APOAPSIS_CAMERA_LOCAL=x,y,z` | caméra à ce décalage (m, repère du vaisseau) de la pièce `APOAPSIS_CAMERA_PIECE`, tournée vers elle (captures d'une face) |
| `APOAPSIS_CAPTURE=chemin.png` | capture PNG de l'image rendue après `APOAPSIS_CAPTURE_DELAY` s (15 par défaut), puis quitte |
| `APOAPSIS_DEPLOIEMENT=0..1` / `APOAPSIS_CARDAN=degrés` / `APOAPSIS_VISEE=degrés` | articulations des modèles forcées (antenne du module de service Apollo dépliée, tuyère braquée, lacet de l'antenne) pour les captures |
| `APOAPSIS_TERRAIN=dossier` | autre dossier de données (`<dossier>/<corps>/…`) |
| `APOAPSIS_DONNEES=dossier` / `APOAPSIS_DONNEES_URL=url` | autre dossier pour le paquet de données partagé / autre adresse pour le télécharger |
| `APOAPSIS_TUTORIEL=orbite` | démarre un tutoriel (`orbite`, `amarrage`, `lune`, `alunissage`, `rover`, `rentree`, `capsule`, `colonie`, `production`, `rail`) |
| `APOAPSIS_VITRINE=1` | un exemplaire de chaque bâtiment au sol (`=<pièce>` : celle-là, `=colonie` : petite colonie habitée) |
| `APOAPSIS_INTERFACE=150` | taille d'interface imposée (captures) |
| `APOAPSIS_SAUVER=nom` | sauvegarde nommée au bout de 5 s (vignette) |
| `APOAPSIS_TRANSFERT=mars` | carte : ouvre les fenêtres de tir vers ce corps, diagramme calculé |
| `APOAPSIS_VOL=fichier.json` | rejoue un vol enregistré (à mi-parcours, en pause) |
| `APOAPSIS_JOURNAL=fichier` | écrit le journal dans ce fichier (toujours le cas sous Windows) |
| `APOAPSIS_GIZMO=2` | VAB : outil déplacer (2) ou tourner (3) sur la dernière pièce |
| `APOAPSIS_CARTE_DISTANCE=150000` | recul de la caméra de la carte (km) au départ |

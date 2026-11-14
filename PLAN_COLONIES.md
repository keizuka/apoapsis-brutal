# Colonies : prospection, rovers, tuyaux et lignes électriques

But : le joueur met une sonde en orbite, elle cartographie la planète et signale où sont
les gisements ; il choisit où se poser selon ce dont il a besoin, y dépose des modules
séparés (foreuses, conteneurs, usines, générateurs) et les relie par des tuyaux
(ressources) et des lignes électriques (courant). Les rovers transportent et posent.

## Règles communes

- Dans un même vaisseau, les pièces restent reliées d'office (tuyauterie interne) : la
  Base Séléné d'un seul tenant marche comme avant.
- Entre vaisseaux posés : rien ne passe sans tuyau ni ligne. Un **réseau** est un ensemble
  de vaisseaux posés reliés (tuyaux pour les ressources, lignes pour le courant).
- Tuyaux et lignes coûtent des matériaux au mètre, ont une longueur maximale, se
  sauvegardent avec la partie et passent en multijoueur comme les vaisseaux.

## Phase 1 — Station orbitale (faite le 2026-11-14)

Fait : `colonie_orbitale` en croix (axe : port, chantier, habitat, matériaux, réservoir-moyeu,
berceau ; poutre P-3 de panneaux solaires ; bras raffinerie + minerai, fonderie + eau/O2).
Poutres P-3 et BR-2 dessinées en treillis. Test : Orbital_Station_Holds_Orbit_And_Builds.


- `colonie_orbitale` repensée en station : moyeu d'habitation, ports d'amarrage, poutre
  portant panneaux et radiateurs, chantier et berceau d'un côté, stocks et usines de l'autre.
- Tests : la station se lance, tient en orbite, son chantier construit.

## Phase 2 — Pièces de rover (faite le 2026-11-14)

Fait : châssis C-1 et C-2, cabine Nomade (2 places, suitports), ordinateur OR-1, roue RT-2,
RTG G-1 (1,5 kW, module `solar` constant), benne BR-3 (3 t brut), plateau PF-4 (4 t matériaux),
foreuse FR-0 ; modèles dans PartModel.Rover.cs. Plans `rover_prospecteur`, `rover_mule`.
Corrigé : un plan du hangar lancé d'un site sans piste (Lune) est posé à plat, plus debout.
Test : Colony_Rovers_Drive_On_The_Moon (roule, s'arrête posé).
Grue GR-4 (module `crane` : 4 t, 8 m, crochet) et plan `rover_grue` : F3 « Soulever » / « Déposer »,
le module suit le crochet (Game.Crane.cs, Carried sauvegardé), redéposé debout (PlaceOnGround).
Test : Crane_Rover_Carries_A_Module_And_Sets_It_Down. La charge ne pèse pas sur le rover.


- Châssis (petit / grand), cabine pressurisée, roues de tailles différentes, phares,
  RTG, batterie de rover, antenne, plateau de chargement, foreuse mobile, bras de grue.
- RTG : courant constant sans Soleil (module `generator`), aussi utile aux modules au sol.
- Plans : rover de prospection, rover cargo.

## Phase 3 — Sonde de prospection (faite le 2026-11-14)

Fait : ResourceSurvey (cases de 2°, teneurs relevées, gisements remarquables, sauvegarde en
base 64 ; anciennes sauvegardes « scanned » = tout relevé). Bande au sol selon l'altitude
(champ de 30°, au plus 12°), échantillonnée le long de l'orbite pour tous nos vaisseaux, même
en accéléré ; spectromètre alimenté (40 W). Journal : « Prospection Lune : Glace d'eau 34 % à
89° N, 121° E ». F3 : carte révélée, gisements avec « Viser », clic = cible ; panneau de vol :
distance et cap de la cible. Plan `sonde_prospection` (Argos). Test : Prospecting_Probe_….
Repère de la cible au HUD : losange au sol, balise de 300 m et libellé ; hors champ, flèche
au bord de l'écran.


- La cartographie n'est plus instantanée : le spectromètre balaie une bande sous la trace
  au sol (largeur selon l'altitude et l'inclinaison) ; carte de couverture par corps,
  sauvegardée.
- Fenêtre Colonie : carte révélée au fur et à mesure, gisements remarquables (« Glace :
  cratère à 86° S, 22° E, 31 % ») listés et marqués ; un clic pose une cible de site
  d'atterrissage (repère au HUD et sur la carte).
- Plan : sonde de prospection (bus, spectromètre, panneaux, antenne).

## Phases 4 et 5 — Tuyaux et lignes (faites le 2026-11-14)

Fait : ColonyLink / ColonyNetwork (Core), économie et courant par groupe (ColonyEconomy.Step
et Electric.Settle sur un groupe ; module sans batterie ni production suffisante = à l'arrêt).
Game.Links : pose depuis F3 (« Raccordements » : modules posés à 60 m, Tuyau / Ligne, coût en
matériaux en carrière seulement), démontage, arrachage si un module décolle ou s'éloigne,
sauvegarde. Dessin : tuyau sur supports avec brides au ras du sol, poteaux et câble qui pend
(PartModel.Links.cs). Test : Separate_Drill_Needs_A_Pipe_And_A_Power_Line.
Mise au point : APOAPSIS_PARTIE=sauvegarde.json au démarrage.
Multijoueur : chaque joueur renvoie ses liaisons chaque seconde (message « links »), dessinées
chez les autres (Game.RemoteLinks). Pose à la souris : F3 « Tuyau / Ligne à la souris », clic
sur le module à relier. Débit : 3 t/h par tuyau raccordé à un module (une machine se sert
d'abord chez elle, puis dans le réseau dans cette limite ; « tuyau saturé »).
Tests : Colony_Links_Reach_The_Other_Players, tuyau saturé dans Separate_Drill_….


- Raccords de tuyau sur les modules ; en vol posé, mode « Raccorder » : choisir un module,
  puis un autre (portée 60 m), tuyau posé sur le terrain, coût en matériaux.
- Économie par réseau : foreuses → conteneurs → convertisseurs → stocks, à travers les
  tuyaux, débit limité par tuyau.
- Démonter un tuyau ; un module qui décolle arrache ses tuyaux.

- Même principe : poteaux et câble entre modules ; production (panneaux, RTG) et
  batteries mises en commun sur le réseau électrique.
- Module isolé sans courant : foreuses et usines à l'arrêt, signalé dans la fenêtre Colonie.

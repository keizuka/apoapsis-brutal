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

## Phase 6 — Trains (faite le 2026-11-14)

Fait : Rail.cs (Track, TrainModule, RailNetwork.Path), Game.Trains.cs (voies, trains sur la
voie sans physique, conduite, navette, échange par rôle de gare, sauvegarde), PartModel.Trains.cs
(gare, locomotive, wagons à essieux qui tournent, tronçons de voie de 100 m), F3 « Gare » et
« Train », voies en multijoueur. Plans : gare_seule, avant_poste_minier, train_minerai,
train_mixte ; gare ajoutée à la base Séléné. Le chantier construit les plans du hangar à plat.
Tests : TrainTests (navette 1,5 km : 10 t de minerai livrées ; conduite à la main).
Aiguillages et signaux (Game.Rail.cs) : F3 « Embranchement » coupe une voie proche par un
aiguillage et la relie à la gare ; position réglable à la main (« Basculer »), les navettes
suivent leur itinéraire. Chaque voie est un canton (un train à la fois) : signal rouge à
l'entrée tant qu'il est occupé, arrêt avant l'aiguillage ou attente en gare ; freinage
automatique en conduite ; distance gardée derrière un train sur la même voie. Signaux et
moteurs d'aiguille dessinés. Tests : Two_Shuttles_…, Driver_Sets_The_Switch_….
Pose à la souris : F3 « Voie à la souris » depuis une gare, puis clic sur une autre gare (voie)
ou sur une voie (aiguillage et embranchement au point visé ; Game.PickTrack).
Voies d'évitement (Game.AddPassingLoop) : deux aiguillages et une voie parallèle décalée de
4,5 m (Track.Offset, raccords en S de 30 m) ; les navettes prennent la voie libre des deux
(FreeParallel) ; F3 « Évitement à la souris » (longueur 120 m à 2 km). Les trains avancent
par pas communs (un pas pour tous, puis le suivant) : en accéléré, deux trains face à face ne
se traversent plus entre deux signaux. Test : Trains_Cross_On_A_Passing_Loop.


- Gare G-1 (module `rail_station`) : sur un module de colonie ou seule ; elle sert le réseau
  de tuyaux de son vaisseau (charger, décharger).
- Voies de gare à gare (F3 « Poser une voie »), de quelques centaines de mètres dans une
  colonie à 50 km entre colonies : arc de grand cercle posé sur le relief, coût en matériaux
  au mètre (carrière). Une voie dont une gare a bougé ou disparu est démontée.
- Locomotive L-1 (module `train` : vitesse, accélération) et wagons : minerai (brut),
  plat (matériaux), citerne (ergols), voiture de passagers. Plans de train au hangar.
- Un train posé près d'une gare se met sur la voie ; il suit les rails sans physique
  (position et attitude données par la voie), en accéléré aussi.
- Conduite : Z / S accélèrent et reculent, B freine ; en gare, F3 propose les voies qui en partent.
- Automatique : liste de gares parcourue en boucle (chemin par les voies) ; à chaque arrêt
  le train décharge ce que la gare consomme (entrée d'une usine) ou ne produit pas (dépôt),
  puis charge ce qu'elle produit (foreuse en marche, sortie d'usine) sans le consommer.
- Sauvegarde, multijoueur (voies), dessin des voies (ballast, traverses, rails) près de la caméra.

## Phase 7 — Gares où l'on veut (faite le 2026-11-14)

Fait : StationDesign (Core) : gare dessinée = pièce perso perso_gare_… (quai, abri aucun / auvent /
halle, bâtiment aucun / guichet / voyageurs, stockage brut / matériaux / ergols et capacité,
couleur), options du modèle dans Part.Options ; modèle unique PartModel.Station d'après ces
options ; gares du jeu : G-1 (quai), GV-30 (voyageurs, halle), GM-24 (marchandises, 40 t de brut).
Fenêtre « Construire une gare » (F3 « Construire une gare… ») : choix, nom, orientation, éditeur,
pose à la souris (fantôme sous le curseur, Game.PickGround, Game.BuildStation à 10 km au plus
du vaisseau actif, payée en matériaux en carrière). Renommer une gare dans F3 ; noms des gares
affichés au-dessus d'elles en vol (3 km). Tests : StationTests. Mise au point : APOAPSIS_GARES=1.

## Phase 8 — Les 20 améliorations (faite le 2026-11-14)

1. Essais de bout en bout des poses à la souris : APOAPSIS_CLICS="t:x,y;…" (clics simulés, fraction
   d'écran) et APOAPSIS_POSE=gare[:id]|voie|evitement|tuyau|ligne ; gare, voie à jalon, tuyau,
   ligne et pose à pied vérifiés dans le vrai jeu (Program.Colonies.cs).
2. Évitement trop court : ignoré par un train plus long (FreeParallel), avertissement à la pose.
3. Interblocage : deux trains arrêtés depuis 2 min devant la voie de l'autre, signalé au journal.
4. Masse : effort de traction et de freinage des locomotives (TrainAccel / TrainBraking) ; charge
   de la grue ajoutée à la masse du rover (Vessel.CarriedMass).
5. Nuit : la lumière de la scène va au foyer le plus proche (pas de tir, gare, colonie, locomotive).
6. Voies à jalons : clics sur le sol (Game.LayTrackVia), « Retirer le dernier ».
7. Aperçu sous le curseur des voies, tuyaux et lignes (Game.LinkPreview), fantôme des gares.
8. Carte du réseau ferré (RailMapUi).
9. Horaires : attendre le plein (90 %, 2 h), départ toutes les N minutes.
10. Signaux par sens de marche : un train en suit un autre à 300 m (Game.Blocked).
11. Chargement choisi par arrêt (StopRule) ; rôle de gare (StationRoles).
12. Réacteur à fusion RF-1 (hélium-3, 2 MW), usine électronique UE-1, atelier de pièces AP-1 ;
    usure des machines (500 h, 20 kg de pièces, sinon demi-régime).
13. Réserve de vie RV-1, colons ravitaillés par leur réseau ; passagers (montée / descente par
    arrêt) ; stocks de départ des plans (« stock ») enfin chargés.
14. Statistiques (StatsUi, ColonyStats) : débits, relevés horaires sur 7 jours, bilan des trains.
15. Construction à pied (F3 de l'astronaute), payée par la colonie la plus proche.
16. Rovers automatiques (Game.Rovers.cs) : aller, forer, rentrer, décharger, recommencer.
17. Catapulte électromagnétique CE-1 vers la colonie orbitale.
18. Contrats de carrière des colonies (prospection, glace, rail, réseau, gare centrale, orbite).
19. Program.cs : colonies sorties dans Program.Colonies.cs (souris, repères).
20. Captures de référence : colonie_base, colonie_station, colonie_gare, colonie_train, colonie_rover.

## Phase 9 — Les 22 améliorations (faite le 2026-11-14, non publiée)

1. Performances : index des trains par voie, VesselById en dictionnaire, gabarits en cache,
   ombre du Soleil par case de 2 km, réseaux de tuyaux calculés une fois (RailPerformanceTests).
2. Sauvegarde complète : statistiques, recherche, marché, contrats, colons, rovers, aiguillages,
   trains (horaires, règles, passagers), voies décalées.
3. Retour de l'orbite : lanceur de capsules de rentrée CR-1 sur la station Éole (500 kg/h vers la
   colonie posée la plus proche ; MassDriverModule.Down, « toward »: "sol").
4. Nuit : jusqu'à 10 projecteurs de colonie (SceneView.Lights, emplacements 253-254 du tampon des
   corps) éclairent le sol (terrain.frag) et les modules (mesh.frag), en plus du pas de tir.
5. Panneaux de gare : le nom en lettres lumineuses 5 × 7 au bord du quai (PartModel.StationSign).
6. Conduite manuelle : la protection (signal, train devant, aiguille déviée) passe avant la manette.
7. Interblocage résolu : un train recule sur une voie refuge (TryBackOff) au lieu d'attendre.
8. Attelage / dételage des rames (Game.Consist.cs).
9. Quais multiples (1 à 4) : gorge d'entrée et voies parallèles (LayTrackVia, StationDesign.Platforms).
10. Recherche (points de science) : industrie, rail, énergie, électronique, automatisation, fusion,
    catapulte, ascenseur (ResearchUi).
11. Énergie stockée : accumulateur AC-1, pile à combustible PC-1 à la demande, réserve des locomotives.
12. Pannes (0,2 à 1,2 %/h selon l'usure), réparation à pied avec 10 kg de pièces (Game.Breakdowns.cs).
13. Commerce avec la Terre (prix qui baissent quand on vend) et contrats d'approvisionnement entre
    colonies (Game.Trade.cs, TradeUi).
14-16. Colons : moral (place, réserves, loisirs, courant), métiers (mineurs, ingénieurs), rendement,
    arrivées tous les 7 jours si le moral tient (Game.Colonists.cs).
17. Mars : processeur atmosphérique PA-1 (CO₂ + glace → ergols et oxygène, seulement sur Mars ou
    Vénus : ConverterModule.Air), tempêtes de poussière (Game.DustStorm : 30-45 % du Soleil pendant
    ~8 sols, une saison sur deux ou trois), plan « Base Jezero ».
18. Dôme d'habitat DH-1 (12 colons, loisirs) et couloirs pressurisés (LinkKind.Corridor) : on y
    marche casque ouvert, le scaphandre s'y recharge (Game.Pressurized, InPressurized).
19. Ascenseur orbital AO-1 : 5 t/h vers la colonie orbitale ou, « Descendre » coché, vers le sol ;
    10° de l'équateur au plus ; câble et cabine dessinés (MassDriverModule.Elevator, Climber).
20-22. Essais : vues pose_gare et pose_a_pied de verif_captures (message attendu au journal),
    tests de bout en bout (ColonyTests, TrainTests, StationTests), 0 avertissement.

## Phase 10 — Les 22 améliorations suivantes (faite le 2026-11-15, non publiée)

Centre spatial : collègues assis aux trois quarts des postes de la salle du MCC (et les joueurs
assis en multijoueur), plan de vol au mur du fond, porte vitrée coulissante, ascenseur du noyau
(Game.LiftStops : H monte d'un étage, fenêtre « Ascenseur »), ambiance sonore (SoundLoop.ControlRoom).
À pied : balancement de tête en vue subjective (SuitAnimation.HeadBob), réception de saut,
glissade en courant dans les pentes de plus de 30°, souffle (Game.Stamina : 25 s de course, 15 s
en scaphandre, oxygène doublé), montée dans la cabine d'une locomotive ou d'un rover (portée des
pièces en boîte ; locomotive sans équipage au départ).
Fluidité : voies, liaisons et pièces des vaisseaux posés en maillages statiques GPU, tampon des
corps à 1 024 emplacements, parcours du terrain avec enfants gardés par nœud (5 → 2,7 ms),
réglage Qualité (basse/moyenne/haute : carte d'ombre 1024/2048, détail du relief), sol et abords
du centre sans ombre, peau des personnages déformée sur le GPU (APOAPSIS_PEAU_CPU=1 pour comparer).
Trains : rame composée au dépôt (Game.ComposeTrain), pannes en ligne et dépanneuse du dépôt le
plus proche (Game.BreakDown, 15 m/s + 20 min), « Rentrer au dépôt » et retour seul d'un train
sans mission, navette d'une seule gare (y aller et y rester), tableau des départs sous le nom des gares.
Colonies : câble de l'ascenseur orbital visible depuis l'orbite, montée et descente en cabine,
ville de dômes reliés par couloirs (places en commun, arrivées tous les 3,5 jours), brume ocre
des tempêtes martiennes (APOAPSIS_TEMPETE=1), éruptions solaires (Game.Events.cs : dose dehors,
abri à bord / sous dôme / dans un couloir ; APOAPSIS_ERUPTION=1) et micrométéorites.
Outils : FluidityTests (image médiane, pire image, à-coups), vues pose_depot, centre_salle,
centre_pupitre, colonie_dome, mars_tempete, eruption ; APOAPSIS_UT=secondes (date de départ).

## Phase 11 — Deux types de partie et 20 améliorations (faite le 2026-11-15, non publiée)

Parties : « Nouvelle partie bac à sable » (tout débloqué, lancements gratuits) et « Nouvelle
carrière » (crédits, contrats, recherche) dans Jouer ; mode affiché dans la barre du haut. En bac à
sable, triche « colonies sans coût » (Game.FreeColonies, enregistrée) : gares, voies, liaisons,
trains, chantiers et réparations gratuits ; décochée, on paie comme en carrière (Game.PaysColonies).
Fluidité : rendu de la scène à 100/75/50 % (Renderer.Scale.cs : image réduite agrandie, interface
nette ; APOAPSIS_ECHELLE), maillages statiques hors champ écartés (passe d'ombre gardée), modèles
simplifiés au loin (grille, en tâche de fond), carte d'ombre réutilisée une image sur deux.
Salle du MCC : collègues qui bougent et se lèvent, joueurs debout reportés, télémétrie lisible de près.
À pied : montée d'escalier, lampe frontale la nuit, caisse de pièces portée (réparation hors réseau).
Trains : trois voies de garage au dépôt, quais réservés à l'approche, chargement visible des wagons.
Colonies : vrai ciel de tempête martienne (voile ocre, Soleil voilé : SceneBody.Dust), abri
anti-radiations AR-1, impacts de micrométéorites visibles, trajet en cabine d'ascenseur animé (30 s).
Outils : verif_captures cherche la fenêtre par son adresse (plein écran même sans le focus),
AgcGuidanceTests seuls (plus d'intermittence), vues course (APOAPSIS_FOULEE), rendu_reduit, colonie_abri.

## Phase 12 — Les 20 améliorations suivantes (faite le 2026-11-15, non publiée)

Fluidité : réglage automatique selon la carte graphique (intégrée : qualité moyenne, rendu à 75 %),
puis rendu baissé d'un cran si l'image reste sous 35 images/s en vol (DisplaySettings.Auto, figé dès
qu'on choisit dans les options) ; tronçons de relief hors du champ non dessinés ; personnages à plus
de 60 m dessinés au repos en maillage statique, collègues de la salle du MCC en maillages statiques.
Mesure réelle : temps GPU par horodatages Vulkan (Renderer.Timing.cs) et à-coups de caméra
(CameraTrack, pas de temps compris) dans APOAPSIS_PROFIL ; tools/verif_captures.sh --fluidite.
Parties : triches du bac à sable (réserves pleines, ni pannes ni micrométéorites, ni éruptions ni
tempêtes, accéléré partout) ; carrière : difficulté (facile, normale, difficile : crédits, prix,
récompenses, pannes), salaires des colons, entretien des gares et dépôts, prêts à 5 % par 30 jours,
but « colonie autonome » (20 colons, moral 70 %, serre, courant) ; site de départ au menu Jouer.
À pied : caisses de ressources prises, posées au sol, ramassées et déposées (G), échantillons
déposés à bord ; échelles à crinoline sur les modules de 3 m et plus ; adhérence μ·g (on glisse sur
la Lune) et course par bonds en faible pesanteur.
Salle de contrôle : FLIGHT et le poste en alarme se lèvent, les autres se tournent vers FLIGHT ;
annonces vocales (espeak-ng enregistré d'avance par tools/annonces.sh, bips Quindar, bande radio).
Trains : sémaphores et lames d'aiguille animés, 30 km/h en gare et limite dans les raccords en S
(freinage anticipé), roulement et crissement des freins ; horaire du tour (prévu, estimé, retard),
retard au tableau des départs, attente des correspondances (3 min, 5 au plus), révision de 2 min.
Colonies : chantiers (échafaudage, montée de bas en haut, machines arrêtées), fenêtres éclairées la
nuit (rouge de secours sans courant), poussière de Mars sur les panneaux (nettoyage à pied) et
rovers ralentis par les tempêtes. Sauvegarde automatique avant lancement, sortie et cabine.
Essais : ModesEndToEndTests (une partie de chaque mode), FieldworkTests.
Voies courbes (demande du 2026-11-15) : Track.TanA/TanB (sens de marche aux deux bouts) et
TrackCurve (courbe d'Hermite échantillonnée, longueur, rayon de courbure) ; une voie part et arrive
dans l'axe du quai de chaque gare (Game.StationAxis), passe en douceur par les jalons, se raccorde
tangente à la voie existante sur un aiguillage ; gorge d'entrée des gares à plusieurs quais dans
l'axe ; coupures, évitements et jalons déplacés gardent les courbes ; vitesse limitée par le rayon
(v² / R ≤ 1,2 m/s²) ; aperçu de pose en courbes jusqu'au curseur (Game.PlanRoute, RailPreview).
Les anciennes voies (sans tangentes) restent en ligne droite.

## Phase 13 — Quais, gares déplaçables, tracé automatique, gestion des trains (2026-11-15)

- Voies au bord des quais : une voie aboutit au bout du quai opposé à la ligne, côté voie de la
  dalle, à 2,7 m du bord (là où le modèle de la gare et la rotonde du dépôt l'attendent), dans
  l'axe du quai (Game.StationFrame, PlatformEnd). Gare à plusieurs quais : chaque voie à quai
  a son propre bout (Track.Platform, enregistré « quai »), la gorge d'entrée dans l'axe du faisceau.
- Gares et dépôts déplaçables (Game.MoveStation, bouton « Déplacer » ; fantôme et cap du quai à la
  souris) : leurs voies, la gorge d'entrée et les trains à quai suivent ; en carrière, les mètres de
  voie en plus se paient. Pas les bases entières.
- Liaison automatique (Game.LinkStations) : n'importe quelle gare de l'astre, jusqu'à 300 km, même
  hors de vue. Sortie dans l'axe des quais (300 m au-delà de la gorge), puis A* sur une grille du
  relief (16 directions, coût doublé à 4 % de pente, prohibitif au-delà de 10 %), simplifié en
  jalons (Douglas-Peucker), tronçons de 40 km au plus. Deux gares sont « reliées » si une ligne va
  de l'une à l'autre par des jalons et des aiguillages seulement (Game.Linked).
- Fenêtre « Gares et trains » (TrainsUi) : toutes les locomotives de l'astre (état, vitesse, où,
  usure ; commandes via Game.SwitchTo, navette, dépôt, voie, renommer, démanteler : Game.ScrapTrain,
  moitié des matériaux rendue au dépôt) et toutes les gares (déplacer, renommer, relier).
- Tests : RailRouteTests (bord du quai, quais multiples, déplacement, liaison à 23 km, gestion).

## Phase 14 — Les 12 améliorations proposées après la phase 13 (2026-11-17)

- Arrêt au milieu du quai (Game.StopDistance) quand le train y tient, sinon la tête à 8 m du bout ;
  gare de passage : en repartant par une voie qui longe le même quai, le train garde sa place
  (TakeTrack) et son quai (voies parallèles de même Track.Platform).
- Gorge d'entrée aux DEUX bouts d'une ligne directe entre deux gares à plusieurs quais (avant, seule
  la gare d'arrivée en avait une) : un dépôt DF-1 relié à une gare a donc ses 3 voies sous la rotonde.
- Quai choisi par arrêt (TrainState.Platform, « quais » ; bouton « quai : au choix / 1 / 2… »).
- Entretien automatique (TrainState.AutoService, Service) : usé à 85 % des heures de service, le
  train passe au dépôt le plus proche entre deux arrêts puis reprend sa navette.
- Bilan par train : passagers transportés, distance, heures de marche, valeur livrée (cours de
  référence), en plus des arrêts et du tonnage.
- Lignes (Game.Fleet.cs) : trains qui font la même navette ; « Ajouter un train à la ligne »
  (CopyMission), « Espacer » (SpaceLine : départs de la 1re gare à tour de rôle).
- Noms de ligne à travers les jalons (Game.LineEnd) : « Voie vers Gare B (25,7 km, 15 jalons) »,
  « entre Gare A et Gare B ».
- Aperçu du tracé automatique (Game.PlanLink / BuildLink, PlannedLink) : longueur, jalons, pente
  maxi, coût ; dessiné dans la scène et sur la carte avant de construire.
- Carte du réseau cliquable (RailMapUi) : gare puis autre gare → aperçu de liaison ; train →
  commandes, navette, dépôt ; molette = zoom, glisser = déplacement ; gares non reliées affichées.
- Voies nivelées (Track.Graded, « nivele » ; Game.RailGrade.cs) : toute voie de ligne posée est
  nivelée : profil en long = milieu des enveloppes remblai/déblai de pente ≤ 4 %, ramené aux
  hauteurs des bouts ; jalons du tracé auto relevés sur le profil de toute la ligne. Remblai
  jusqu'à 1,5 m, pont au-delà (tablier, garde-corps, piles tous les 20 m) ; sous le sol, tube de
  8 m creusé dans le terrain (TerrainField.Bore, index par cases de 64 m) : tranchée ouverte,
  tunnel au-delà de ~15 m. Les tubes ne sont pas sauvegardés : refaits d'après les voies
  (SyncCuttings). Une voie démontée laisse sa tranchée.
- Électrification (Track.Electrified, « elec » ; Game.Catenary.cs) : caténaire posée sur une ligne
  (fenêtre Lignes ou section Gare, 6 kg/m en carrière) ; un train dessous est relié au réseau
  électrique de la gare qui l'alimente (liaisons virtuelles dans UpdatePower) : traction et
  recharge par la colonie. La gare doit elle-même être reliée au réseau (ligne de 60 m au plus).
- Pente affichée dans l'état du train en navette (« montée 3 % ») ; l'effet de la pente sur la
  vitesse et la consommation existait déjà.
- Tests : RailFleetTests (milieu du quai et passage, quai choisi, entretien auto + bilan, lignes,
  noms de ligne, voie nivelée et creusement, caténaire). APOAPSIS_EXPORT_VOIES=f.json
  (+ APOAPSIS_SCENE_TRANCHEE=1, APOAPSIS_UT=1650000 pour le jour) : scène de pont ou de tranchée.

## Phase 15 — Modèle 3D du train et cabine de conduite (2026-11-18)

- Locomotive L-1 agrandie (2,8 × 7 × 3,9 m, on tient debout dans la cabine) : cabine avancée creuse
  et vitrée (pare-brise incliné en deux vitres, essuie-glaces, vitres de portes et custodes), pupitre,
  écrans et sièges visibles de dehors, nez jaune, phares et feux, chasse-pierres, marchepieds, mains
  courantes, grilles et portes de visite, toit à ventilateurs, pantographe à isolateurs, avertisseurs.
- Bogies détaillés (longerons, boîtes d'essieux à ressorts, sabots, cylindres de frein), traverses de
  tête à chevrons, tampons à plateau, réservoirs sous caisse (PartModel.RailCar, commun à tous).
- Voiture de voyageurs creuse (3,7 m de haut) : baies vitrées, portes coulissantes, intercirculation
  vitrée ; dedans, carrés de quatre sièges, tablettes, porte-bagages, plafonniers (PartModel.Coach).
- Vue intérieure de la locomotive (module cockpit style « train », CockpitInterior.BuildTrainCab) :
  cabine calée sur la caisse, pupitre en travers, écrans (la toile) devant le conducteur, cadrans et
  voyants côté aide, interrupteurs, manipulateur de traction, robinet de frein, deux sièges,
  pare-soleil, porte du compartiment machines, extincteur, radio, plafonnier. Pas de « Lecture du DSKY ».
- Trains des anciennes parties : voitures recalées sur le bas de la locomotive au chargement
  (Game.AlignRailCars). Plans train_minerai / train_mixte recalés.

## Phase 16 — Partie continue, vaisseaux, ouvrages et tableaux (2026-11-18)

- Lancer depuis l'atelier garde le monde (vaisseau piloté, colonies, voies, trains) ; seul ce qui
  encombre le départ est retiré (Game.WorldStarted, ResetWorld à la nouvelle partie). Menu : « Aller à
  l'atelier (la partie continue) » ; les retours en arrière s'appellent « Annuler le vol : … ».
- Fenêtre « Vaisseaux » (VesselsUi, bouton de la barre, APOAPSIS_LISTE=1) : état, altitude, distance,
  commandes, cible, récupération. Récupération de tout vaisseau posé sur Terre (Game.Recover(Vessel),
  80 % × facteur de distance au site terrestre le plus proche). Pas de tir occupé : avertissement dans
  l'atelier et aire de lancement de secours à 300 m (Game.AlternatePad, Launch(craft, alternatePad)).
- Ouvrages : arches sous le tablier au-delà de 12 m de vide, piles évasées avec semelle et chapiteau ;
  portails de tunnel (sol à 2 × BoreRadius au-dessus du ballast), lampes tous les 25 m avec vraie
  lumière (Game.TunnelLamps dans ColonyLights). Signaux lumineux (PartModel.LightSignal) sur les lignes
  électrifiées. Tableau des départs (Game.Board) : heure, destination, quai, retard, état ; 4 lignes en
  gare, table dans l'onglet Gares.

## Phase 17 — Maglev, lignes à grande vitesse, construction depuis la carte (faite le 2026-11-21)

Demande : un style plus futuriste (monorail / maglev), placer gares, dépôts et voies depuis une
carte (relier des points lointains à la souris dans la scène est trop long), des trains à grande
et à basse vitesse.

- Style maglev (type Transrapid) : la voie devient une poutre de guidage en béton blanc sur piles
  (bandes lumineuses le long des flancs, plus de ballast, traverses, rails ni caténaire) ; les
  rames enveloppent la poutre (jupes à aimants, pas de roues ni de bogies, nez profilés, bandeaux
  lumineux) ; gares à quais couverts de verrières courbes ; dépôt en hangar moderne ; aiguillages
  à poutre flexible. Géométrie inchangée (mêmes points de voie, même hauteur de roulement) : les
  parties et les voies existantes gardent leur tracé.
- Deux classes de ligne (Track.HighSpeed) : ligne normale limitée à 120 km/h ; ligne à grande
  vitesse sans plafond hors courbes (dévers : 2 m/s² latéraux), tracée avec des jalons espacés
  (courbes de grand rayon). La limite de vitesse se lit aussi sur les voies suivantes de
  l'itinéraire (un train lancé freine à temps pour la courbe ou la gare d'après).
- Matériel : motrice régionale (restylée, 120 km/h, fret et omnibus) ; motrice et voiture à
  grande vitesse (500 km/h).
- Carte du réseau : fond en relief ; outils « Gare », « Dépôt » (type de gare, cap au glisser),
  « Relier » (normale ou grande vitesse, aperçu du tracé puis construction) ; construction
  sans limite de portée autour du vaisseau, à moins de 300 km d'une gare ou colonie posée.

Fait : goulotte en U (choix : style Chuo Shinkansen, au ras du sol, pour garder la hauteur de
roulement, les quais et les tunnels) ; PartModel.RailCar maglev (toutes les voitures), MaglevMotrice
(nez par sections, Loft) pour la MGV et la L-1 ; gares, dépôt, aiguillages, signaux restylés ;
Track.HighSpeed, AheadLimit sur l'itinéraire, AutoRoute(highSpeed) ; maglev_mgv, voiture_mgv,
train_grande_vitesse, recherche « grande_vitesse » ; RailMapUi (outils, relief, Réseau dans la
barre), Game.OutOfMapReach, BuildStation/MoveStation(fromMap). Tests HighSpeedRailTests (MGV à
500 km/h sur 43 km en 11 min, ligne normale à 120 km/h, pose depuis la carte).

## Phase 18 — Éditeur de surface à onglets, bac à sable de construction (faite le 2026-11-21)

Demande : à la pose de gares, voies et autres, un éditeur avec la description des objets ; déplacer,
tourner, supprimer une gare, une voie ou une partie de voie ; tout ce qui touche aux colonies, aux
trains et aux structures au sol dans une seule page à onglets ; construire les bases en bac à sable
(accès aux pièces, les poser, les raccorder).

- Fenêtre « Surface » (F3, bouton de la barre) à onglets : Construire, Objets, Voies, Carte,
  Trains, Colonie, Statistiques, Recherche (les anciennes fenêtres deviennent des onglets).
- Construire : catalogue des pièces qui se posent au sol (modules de colonie, énergie, support de
  vie, gares, dépôt) avec leur description, masse et coût ; pose à la souris (fantôme, cap réglable)
  ou sur la carte ; raccorder (tuyau, ligne électrique, couloir, voie, évitement). En bac à sable
  (colonies sans coût), tout est gratuit et débloqué.
- Objets : structures posées sur l'astre (gares, dépôts, modules, bases) avec description ;
  déplacer (souris ou carte), tourner de 15°, démolir (voies, tuyaux et lignes qui y arrivent compris).
- Voies : lignes (de gare à gare à travers les jalons) et leurs tronçons ; supprimer une ligne, un
  tronçon, ou une partie d'un tronçon (entre deux abscisses) ; passer une ligne en grande vitesse ;
  retoucher le tracé à la souris (jalons).

Fait : SurfaceUi (onglets ; les fenêtres Carte, Trains, Colonie, Statistiques, Recherche ont un
Draw réutilisé), Game.Surface.cs (Groundable, GroundParts, PlaceStructure, Structures, Kind,
MoveStructure, RotateStructure, Demolish, TrackLines, RemoveLine, SetHighSpeed, RemoveTrackPart),
StationUi généralisée (ArmPart, StartMoveExternal), outil « Pièce » de la carte. Ajouté en cours :
fenêtres qui s'adaptent à leur taille (Flow.Next, Flow.Width, texte replié). Tests SurfaceEditorTests,
essai pose_module dans verif_captures.sh.

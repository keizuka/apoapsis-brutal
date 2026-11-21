# Éditeurs du joueur : pièces, postes de pilotage, moteurs

But : le joueur crée ses propres pièces (capsules, cockpits d'avion, moteurs), les assemble au
VAB / au hangar comme les autres, et aménage l'intérieur de ses capsules et cockpits avec
l'éditeur de poste. Les pièces d'origine (Mercury, Gemini, Apollo, orbiteur et toutes les
autres de `Apoapsis.Core/Data/parts`) restent intouchables.

Accès : menu principal → Construire → « Éditeur de pièces » / « Éditeur de moteurs ».

## Règles communes

- Les pièces du joueur sont des fichiers JSON du même format que les pièces du jeu, rangés dans
  `~/.local/share/apoapsis-brutal/pieces/` (Windows : `%APPDATA%`), avec `"custom": true`.
  Identifiant préfixé `perso_` : jamais de collision avec une pièce du jeu.
- Le catalogue les charge après les pièces du jeu ; catégorie « Mes pièces » au VAB et au hangar.
- Forme dessinée par le jeu (tour, `Lathe`) : pas de modèle GLB à fournir.
- Masse, résistance, températures calculées à partir de la forme et du rôle (valeurs
  plausibles, affichées et modifiables dans des limites).
- Un vaisseau qui utilise une pièce perso l'emporte dans sa sauvegarde (pièce copiée dans le
  `.craft` / la sauvegarde) ; en multijoueur, la définition est envoyée avec le vaisseau.

## Phase 1 — Éditeur de pièces : forme (faite le 2026-11-14)

Fait : écran de démarrage « Jeu / Éditeur », menu Éditeur, PartDesign (Core), catalogue
`WithCustom` / `Put` (refuse tout id hors perso_), dessin `PartModel.CustomShape`, vue
`ViewMode.PartEditor` (PartEditor.cs), « Essayer au VAB », tests PartDesignTests (9).
Captures : `APOAPSIS_VUE=editeur_pieces APOAPSIS_PIECE_ROLE=cockpit`.


- Fenêtre plein écran avec la pièce en 3D (tourne au clic droit, zoom à la molette).
- Rôle : capsule, cockpit d'avion, réservoir, structure (adaptateur, cône).
- Profil de révolution : diamètre bas, diamètre haut, hauteur, et profils prêts à l'emploi
  (cylindre, cône, capsule à bouclier, ogive, nez d'avion) ; points du profil déplaçables.
- Cockpit d'avion : section aplatie (largeur / hauteur), verrière (longueur, hauteur).
- Couleur, finition (peinture, métal), nom, description.
- Enregistrer / dupliquer / supprimer ; liste « Mes pièces ».
- Tests : une pièce enregistrée se recharge à l'identique, apparaît au catalogue et vole
  (une capsule perso en orbite, un avion avec cockpit perso décolle).

## Phase 2 — Éditeur de pièces : rôle et contenu (faite le 2026-11-14)

Fait : vivres, batterie, bouclier (épaisseur → ablatif), parachute intégré (surface calculée,
armé au clic droit), blocs RCS + monergol ; réservoir LOX/kérosène, LOX/hydrogène,
hypergoliques, monergol (module rcs sans poussée = réserve RCS) ; attaches affichées ;
bouclier, RCS et couvercle de parachute dessinés (PartModel.CustomFittings). Tests : 5 de plus.


- Capsule / cockpit : places (1 à 7), vivres, énergie, bouclier thermique (oui / non, épaisseur),
  parachutes, RCS.
- Réservoir : ergols (LOX/RP-1, LOX/LH2, hypergoliques, monergol) remplissant le volume.
- Points d'attache haut / bas (diamètres) calculés, attaches latérales possibles.

## Phase 3 — Éditeur de poste dans le jeu (faite le 2026-11-14)

Fait : « Aménager le poste » (éditeur de pièces) → la pièce seule sur le pas de tir, vue
intérieure, CockpitEditorUi en mode joueur (OpenForPlayer : seule la planche perso/<id> de
`pieces/postes/` s'enregistre ; copie d'une planche du jeu à contrôles = Apollo ; Terminer
ramène à l'éditeur). Les postes Mercury, Gemini, LM, orbiteur sont des intérieurs modélisés,
pas des planches : choix « Intérieur de : … » (lecture seule) dans l'éditeur de pièces.
CockpitDeck.FindSourceFile : perso/… seulement dans le dossier du joueur, jamais pour une
planche du jeu. La cabine générique et le cockpit d'avion posent la planche perso en 3D.
Captures : APOAPSIS_POSTE_PERSO=1 (+ APOAPSIS_POSTE_COPIE, APOAPSIS_PIECE_INTERIEUR, APOAPSIS_COCKPIT=1).


- L'éditeur de planche existant (CockpitEditorUi) devient accessible depuis l'éditeur de pièces
  (« Aménager le poste ») pour une capsule ou un cockpit perso.
- Il ne peut ouvrir et enregistrer que les postes des pièces perso (fichiers dans
  `pieces/postes/`) ; les postes Mercury, Gemini, Apollo, LM et orbiteur sont en lecture seule
  (on peut les copier comme point de départ, jamais les modifier).
- Point de départ : poste vide aux dimensions de la cabine, ou copie d'un poste du jeu.
- Aperçu 3D du poste dans la cabine, puis essai en vol (vue cockpit).

## Phase 4 — Éditeur de moteurs (faite le 2026-11-14)

Fait : rôle « moteur » de PartDesign (plaque, nombre, disposition centre / anneau /
anneau + centre / grappe, poussée par chambre, tuyère sol ou vide → diamètre de sortie,
ergols kérosène / hydrogène / méthane / hypergoliques, cycle → Isp et poussée / poids,
cardan + toutes les chambres ou celle du centre → débattement effectif). Refus des tuyères
hors plaque ou qui se chevauchent. Dessin PartModel.CustomEngine, flammes par tuyère
(`nozzles`). Menu Éditeur → « Éditeur de moteurs » (PartEditor.Engines). Tests : 4.
Captures : APOAPSIS_VUE=editeur_moteurs APOAPSIS_MOTEUR=grappe,9,845,0.


- On part d'une plaque moteur : on en fixe le diamètre (et l'épaisseur).
- Nombre de moteurs et disposition : un seul au centre, en anneau, anneau + centre, grappe.
- Moteur : taille de tuyère, ergols, cycle (ce qui donne poussée et Isp sol / vide plausibles),
  ou poussée / Isp choisies dans des limites.
- Gimbal : oui / non, débattement (°) ; moteurs du centre seuls ou tous orientables.
- Résultat : une pièce moteur (poussée totale = somme, masse calculée), plaque et tuyères
  dessinées, flammes par tuyère.
- Tests : poussée et Isp de la pièce, gimbal pris en compte par le SAS, une fusée qui décolle
  avec un moteur perso.

## Phase 5 — Finitions (faite le 2026-11-14)

Fait : JSON d'origine des pièces perso (Part.SourceJson) embarqué dans les plans
(`custom_parts` du .craft), les instantanés de vaisseau (sauvegardes, multijoueur, relectures) ;
PartCatalog.Embed l'ajoute au catalogue quand on ne l'a pas (sa propre version reste sinon).
Export / import (~/apoapsis-pieces, poste compris, renommage si collision). Carrière : +25 %,
au plus tôt après « saut ». Tutoriel « Ta première capsule » (étapes vérifiées aussi en pause).
Vues editeur_pieces, editeur_moteurs, menu_jouer ajoutées à verif_captures.sh.
Poste aménagé embarqué (2026-11-21) : `PartCatalog.Embedded` joint le poste (`"poste"`) à la
définition d'une pièce perso dans les plans, sauvegardes et messages réseau ; chez qui n'a pas la
pièce, `CockpitDeck.Receive` le garde en mémoire (jamais écrit dans son dossier) et le relaie.

Ergols typés (2026-11-14) : `"fuel"` des modules tank / engine (kerolox, hydrolox, methalox,
hypergolique). Un moteur perso ne tire que des réservoirs à ses ergols ou non typés ; les pièces
du jeu restent non typées (universelles). Bilan d'étages par ergols, avertissement au VAB
(StageStats.FuelProblems) : moteur sans réservoir à ses ergols, ergols qu'aucun moteur ne brûle.


- Partage : exporter / importer une pièce (fichier), envoi en multijoueur.
- Pièces perso dans la carrière (coût, recherche).
- Captures de vérification, tutoriel « Ta première capsule ».

# Attributions des modèles externes

> Passage sous GPL v3 (2026-11-04) : les modèles sous CC BY-NC-SA 4.0
> (Bluedog Design Bureau) et ceux sans licence vérifiable (FASA) ont été retirés
> de `data/models` et mis en quarantaine. Voir le manifeste de quarantaine.
> Les pièces concernées utilisent des modèles générés par le projet, sous GPL v3
> (voir « Modèles générés » ci-dessous).

## F-1 Rocketdyne Engine

- Auteur : Rowen Halpern
- Source : https://sketchfab.com/3d-models/f1-rocketdyne-engine-9d84d45055094a06bf75a232b36713ba
- Licence : Creative Commons Attribution 4.0 International (CC BY 4.0)
  https://creativecommons.org/licenses/by/4.0/
- Fichier : `f1_rocketdyne_engine.glb`

Le fichier est une source non optimisée de 2,6 millions de triangles. Il doit être
simplifié avant d'être chargé comme pièce jouable.

## Modèles générés (GPL v3)

Les 182 pièces Apollo, Mercury, Gemini, Atlas, Titan et FASA dont le modèle KSP a
été retiré utilisent des maillages générés par `tools/parts/generer.py` :
`data/models/proc/<id>.glb`. Ils sont produits par le code du projet (numpy +
`tools/navette/glb.py`), sans ressource externe, et sont distribués sous GNU GPL
v3 ou ultérieure, comme le reste du jeu. Aucune attribution tierce ne s'y applique.

## Rust Space Suit (astronaute)

- Auteur : hl_models (https://sketchfab.com/hl_models)
- Source : https://sketchfab.com/3d-models/rust-space-suit-c9b05b4878d64c68945ba8858c523a68
- Licence : Creative Commons Attribution 4.0 International (CC BY 4.0)
  https://creativecommons.org/licenses/by/4.0/
- Fichier : `astronaut_rust.glb` (conversion statique : squelette appliqué en pose de
  repos, centrage, 1,90 m). Textures d'origine remontées par IA (mention de l'auteur).

## Landing Gear

- Auteur : Victor Garrido
- Source : https://sketchfab.com/3d-models/landing-gear-c46a2d86dc6e41c98db7b004337247a6
- Licence : Creative Commons Attribution 4.0 International (CC BY 4.0)
  https://creativecommons.org/licenses/by/4.0/
- Fichier : `landing_gear.glb`

## Space Shuttle Discovery (OV-103)

- Auteur : Smithsonian National Air and Space Museum (numérisation 3D, soutien de
  Meredith Siegfried Madden et Dr. Peter Madden)
- Source : https://3d.si.edu/object/3d/orbiter-space-shuttle-ov-103-discovery:d8c636ce-4ebc-11ea-b77f-2e728ce88125
- Licence : domaine public (CC0)
- Fichier : `navette/discovery.glb`, converti par tools/navette/discovery.py (redressé,
  trains d'atterrissage retirés, texture découpée en tuiles)

## Space Shuttle Atlantis (OV-104) — coque

- Auteur : andersan_unknown (Sketchfab)
- Source : https://sketchfab.com/3d-models/space-shuttle-atlantis-d737e7f897ac4327ab606265a7820151
- Licence : Creative Commons Attribution 4.0 International (CC BY 4.0)
  https://creativecommons.org/licenses/by/4.0/
- Fichiers : `navette/atlantis_clean.glb` (coque éclaircie) et
  `navette/atlantis_worn.glb` (texture d'origine), mis au repère du jeu par
  `tools/navette/preparer_coque.py` (Blender, projet `~/Projects/shuttle_cockpit`).

## Navette : cabine (panneaux du Shuttle Crew Operations Manual)

- Source : NASA, *Space Shuttle Crew Operations Manual* OI-28 (SFOC-FL0884
  Rev. B, 2000), annexe A « Panel Diagrams » (ibiblio).
- Cabine modélisée par le projet `~/Projects/shuttle_cockpit` (panneaux
  paramétriques relevés sur les schémas), posée dans l'intérieur du modèle
  Atlantis ci-dessus ; exportée par `export_brutal.py`.
- Fichiers : `navette/poste.glb` et `navette/poste.json`.

## Apollo 11 Command Module (Columbia)

- Auteur : Smithsonian National Air and Space Museum, Smithsonian Digitization
  Program Office (numérisation 3D avec Autodesk ; préparation Blender par Max Anderson)
- Source : https://3d.si.edu/object/3d/command-module-apollo-11:d8c63e8a-4ebc-11ea-b77f-2e728ce88125
- Licence : domaine public (CC0)
- Fichier : `apollo/poste.glb`, converti par tools/apollo/convertir.py (Blender : import,
  décimation et extraction ; textures découpées en atlas 1024²).
- Coque extérieure : `apollo/cm_bloc2_propre.glb` et `apollo/cm_bloc2_rentree.glb`,
  reconstruits par le projet (dépôt `apollo_cm_mdc`, export LOD2) à partir de la même
  numérisation CC0 : géométrie du scan nettoyée, RCS, hublots et trappe d'origine.
  La coque propre est redépliée et peinte par le projet (`tools/apollo/deplier_coque.py`
  puis `texturer_coque.py` : joints de tôle, bouclier ablatif, bandes métalliques) ;
  la variante après rentrée garde sa texture carbonisée d'origine. La console
  intérieure et les textures de panneaux sont générées par le projet. Distribués sous
  GNU GPL v3 ou ultérieure, comme le reste du jeu.

## Moteurs F-1, J-2, J-2S et J-2X (FBX texturés)

- Source : archives f1.zip, j-2.zip, j-2s.zip, j-2x.zip (téléchargement Sketchfab
  probable ; préfixe « TD_ » pour les J-2) — **auteur et licence à vérifier avant
  toute publication**.
- Fichiers : `moteurs/f1.glb`, `j2.glb`, `j2s.glb`, `j2x.glb`, convertis par
  tools/apollo/moteurs.py (repère du jeu, couleur ramenée à 1024² avec le relief des
  cartes de normales cuit dedans).
- Utilisation : moteurs des étages S-IC, S-II et S-IVB (à la place des moteurs du
  modèle devPilot) et pièces saturn_f1, saturn_j2, saturn_j2s, saturn_j2x.

## Apollo Saturn V Launch Vehicle (devPilot / Sketchfab)

- Auteur : devPilot (https://sketchfab.com/devPilot0615)
- Source : https://sketchfab.com/3d-models/apollo-saturn-v-launch-vehicle-7c61146069134981a84dc7ed951609a0
- Licence : Creative Commons Attribution 4.0 International (CC BY 4.0)
  https://creativecommons.org/licenses/by/4.0/
- Fichier : `apollo_new/saturn_v.glb`, préparé par tools/apollo/preparer.py : l'Interstage,
  le S-II_Top et l'Instrument_Unit, présentés détachés à 20 m sur le côté dans l'archive
  Sketchfab, sont remis dans l'axe du lanceur, et les jeux de 1 m de la vue éclatée
  (entre chaque pièce) sont refermés.
- Ajustements : échelle uniforme 1,0 ; découpe par nœuds (`nodes` : S-IC, Interstage,
  S-II + S-II_Top, S-IVB + Instrument_Unit) et offset par étage. L'adaptateur du LM (SLA)
  est généré par le projet (tools/apollo/sla.py).

## Apollo Lunar Module (NINATOR / Sketchfab)

- Auteur : NINATOR
- Source : https://sketchfab.com/3d-models/apollo-11-lunar-module-1969-88cac6203b1c4860a269b674f6657105
- Licence : Creative Commons Attribution 4.0 International (CC BY 4.0)
  https://creativecommons.org/licenses/by/4.0/
- Fichier : `apollo_new/apollo_lm.glb`, préparé par tools/apollo/preparer.py, puis
  tools/apollo/texturer_lm.py : Blender range le maillage en trois groupes (remontée,
  descente, pieds) et les déplie (smart UV project) ; le script cuit une planche par
  groupe (feuille d'or froissée de l'étage de descente, panneaux clairs de la remontée,
  feuilles noire et argentée, marquage « UNITED STATES ») dans le repère du jeu.

## Feuilles isolantes du LM (ambientCG)

- Matériaux Foil002 (feuille dorée froissée) et Foil003 (feuille argentée) d'ambientCG :
  https://ambientcg.com/view?id=Foil002, https://ambientcg.com/view?id=Foil003
- Licence : CC0 1.0 (domaine public, aucun crédit exigé ; cité par courtoisie)
- Fichiers : cartes de normales réduites dans tools/apollo/feuilles/, dont
  tools/apollo/texturer_lm.py tire l'ombrage des plis cuit dans les planches du LM.

## Poste de pilotage du LM

- Panneaux 1 à 4, cloison, hublots, ACA et TTCA : générés par le projet (projet
  lm_cockpit, Blender), d'après le *LM-10 through LM-14 Vehicle Familiarization Manual*
  (LMA790-2, Grumman/NASA, 1969, domaine public) et l'AOH LM. Le poste de NASSP (Project
  Apollo pour Orbiter, GPL) et des photos (Grumman 1968, Smithsonian) ont servi de
  référence de mesure seulement ; aucune image n'en est reprise.
- Fichier : `apollo/lm_poste.glb` (+ `lm_poste.json`, ancres).
- Ajustements : deux tranches (`clip`), étage de descente ≈ [0,848 ; 0,620 ; 0,848],
  étage de remontée ≈ [0,840 ; 0,941 ; 0,840], offset Y par étage.

## Garde d'interrupteur Apollo (ImAThingsGuy / Thingiverse)

- Auteur : ImAThingsGuy
- Source : https://www.thingiverse.com/thing:3414585
- Licence : Creative Commons Attribution (CC BY)
  https://creativecommons.org/licenses/by/4.0/
- Fichier : `apollo/switch_guard.glb`, converti depuis `Apollo_Switch_Guard.stl`
  (échelle mm → m, décimation à 2 634 triangles, matériau gris) et posé sur les
  interrupteurs d'action de la planche 3D du module de commande.

## Panneau DSKY / FDAI Apollo (Tackelberry / Thingiverse)

- Auteur : Tackelberry
- Source : https://www.thingiverse.com/thing:3832094
- Licence : Creative Commons Attribution (CC BY)
  https://creativecommons.org/licenses/by/4.0/
- Modèles STL et planches d'étiquettes fournis pour impression 3D ; repris pour
  les cadrans, le cadre du DSKY et les étiquettes du poste (voir `data/models/apollo`).

## Module de service Apollo (Block II)

- Généré par le projet `~/Projects/apollo_cm_mdc` (`build_sm.py`, Blender), sans ressource
  externe, d'après l'Apollo Operations Handbook SM2A-03-BLOCK II-(1) (NASA, 1969, domaine
  public) et une photo NASA du CSM d'Apollo 15 pour le marquage. Distribué sous GPL v3.
- Fichier : `apollo/sm_bloc2.glb` (pièce `apollo_sm`).

## Capsule Mercury Friendship 7 (MA-6)

- Coque : « Mercury Redstone mr-1a Capsule », auteur TomasLA (https://sketchfab.com/TomasLA)
- Source : https://sketchfab.com/3d-models/mercury-redstone-mr-1a-capsule-2cfd6fe9f30646d9897a53b86dfc1c54
- Licence : Creative Commons Attribution 4.0 International (CC BY 4.0)
  https://creativecommons.org/licenses/by/4.0/
- Modifications (projet `~/Projects/mercury_cockpit`) : mise à l'échelle réelle et recalage
  sur les cotes NASA (SEDR 104), hublot de MA-6 percé, carénage d'antennes, logo
  « Friendship 7 », découpe en pièces du jeu.
- Fichiers : `mercury/friendship7_capsule.glb`, `_compartiment.glb`, `_nez.glb`.
- Poste intérieur `capsules/friendship7.glb` : généré par le projet d'après le manuel
  McDonnell SEDR 104 et le rapport NASA du vol MA-6 (domaine public) ; texture du globe :
  NASA Blue Marble (domaine public). Distribué sous GPL v3.

## Gemini 12, Titan II GLV et cible Agena

- Modèles générés par le projet `gemini_cockpit` (Blender + Python, sans ressource
  externe), distribués sous GNU GPL v3 ou ultérieure comme le reste du jeu :
  `gemini/*.glb`, `titan/*.glb`, `agena/*.glb`, `capsules/gemini12.glb`.
- Références (domaine public, documents du gouvernement américain) : *Project Gemini
  Familiarization Manual*, SEDR 300 vol. I et II (McDonnell, 1965-1966, copies ibiblio /
  NTRS) — cotes, panneaux (fig. 3-5), amarrage ; *Gemini Program Mission Report XII*
  (NASA, 1967) ; articles Martin sur le lanceur (NTRS 19660020347, 19720063749) ;
  *Gemini Operations Handbook* § 2.5.2 et 2.5.7 (NASA MSC, S/C 7, 1965 ; extraits ibiblio,
  « Gemini Digital Computer Manual ») — adresses et formats de l'MDIU, logique des modes de
  l'ordinateur de bord, IVI et directeurs de vol (Apoapsis.Game/GeminiObc.cs).
- Textures (bardeaux, adaptateur, bouclier, échelles des cadrans) dessinées par le projet.
  Polices des libellés : Gorton (projet apollo_dsky, OFL) et Noto Sans (OFL).

## Centre spatial (Cap Canaveral)

- `data/models/centres/centre_principal/` (bâtiments, pas de tir, piste, couloirs, abords, surfaces
  de marche, `center.json`) : généré par le projet `space_center` (Blender + Python, sans ressource
  externe), distribué sous GNU GPL v3 ou ultérieure comme le reste du jeu. Format décrit dans
  `space_center/docs/FORMAT.md` (« apoapsis-centre »).

## Musique

`data/music/*.ogg` (main_music, earth_to_space, space_to_moon, deep_space, mission_control) :
musiques générées par IA via Mammouth AI pour le projet, converties en Ogg Vorbis.
Décodées par NVorbis (licence MIT).

## Visiteur du centre spatial

`data/models/pieton.glb` : personnage « Ch33 » de Mixamo (Adobe, https://www.mixamo.com),
utilisable dans un jeu selon les conditions de Mixamo. Converti par `tools/convertir_pieton.py` :
sans animation (marche procédurale), textures de couleur seules, cils ôtés, cheveux en découpe
alpha.

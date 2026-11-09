#!/usr/bin/env python3
"""Procédures de tous les programmes de l'AGC pour la planchette du jeu.

    python3 tools/apollo/programmes.py

Écrit Apoapsis.Core/Data/checklists/apollo_programs_cm.json (Comanche055, CSM) et
apollo_programs_lm.json (Luminary099, LM), et met à jour la liste « programs » de
agc_comanche055.json / agc_luminary099.json. Déroulés simplifiés d'après les
GSOP et les checklists d'Apollo (documentation de Virtual AGC) : les écrans
(V06N33, V99…) sont ceux des logiciels ; les commandes du poste ne figurent que si
elles existent dans le jeu (Data/switches/apollo_mdc.json).

Étapes : K(touches, prog, texte) séquence DSKY (et PROG attendu) ; M(texte) action
manuelle ; S(levier, état, texte) ; C(cache, texte) ; B(bouton, texte) ; W(prog, texte)
attend que PROG affiche ce programme (enchaînement automatique).
"""
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
DATA = ROOT / "Apoapsis.Core" / "Data" / "checklists"


def K(keys, prog=None, text=None):
    d = {"text": text or f"DSKY : {keys}", "dsky": keys}
    if prog:
        d["prog"] = prog
    return d


def M(text):
    return {"text": text, "manual": True}


def S(sw, state, text):
    return {"text": text, "switch": sw, "state": state}


def C(sw, text):
    return {"text": text, "cover": sw, "state": 1}


def B(sw, text):
    return {"text": text, "button": sw}


def W(prog, text):
    return {"text": text, "prog": prog}


def start(p, name):
    return K(f"V37E{p}E", p, f"Lancer P{p} ({name}) : VERB 37 ENTR {p} ENTR.")


def idle():
    return K("V37E00E", "00", "Retour au repos : P00.")


TIG = M("V06N33 clignote : heure d'allumage. Vérifier, ou charger (V25E, heures ENTR, minutes ENTR, secondes ENTR), puis PRO.")
BURN_ATT = M("V50N18 clignote : PRO, l'ordinateur oriente le vaisseau (V06N18 pendant la manœuvre). "
             "À la fin, V50N18 revient : ENTR pour accepter l'attitude (PRO la refait).")


CM = [
    ("00", "Repos (CMC idle)", "Programme d'attente : aucune tâche de guidage, l'ordinateur répond aux verbes.",
     [start("00", "repos")]),
    ("01", "Pré-lancement : initialisation", "Au sol, avant le décollage : initialise la plateforme inertielle (passe seul à P02).",
     [start("01", "initialisation"), M("Charger l'azimut de lancement si demandé (V06N29), PRO."), W("02", "P02 s'enchaîne : gyrocompas.")]),
    ("02", "Pré-lancement : gyrocompas", "Maintient la plateforme alignée sur la verticale locale et l'azimut jusqu'au décollage.",
     [start("02", "gyrocompas"), M("Surveiller ; au décollage, P11 démarre seul (signal du lanceur).")]),
    ("03", "Pré-lancement : vérification optique", "Contrôle l'alignement du gyrocompas par des visées sur des cibles au sol.",
     [start("03", "vérification optique"), M("Viser les cibles avec le sextant, MARK, PRO ; retour en P02.")]),
    ("06", "Veille de l'ordinateur", "Met le CMC en veille pour économiser l'énergie (l'horloge continue).",
     [start("06", "veille"), M("V50N25 R1 00062 clignote : PRO, le voyant STBY s'allume."),
      M("Réveil : PRO (STBY s'éteint), puis réinitialiser l'état vecteur si le sol le demande."), idle()]),
    ("11", "Surveillance de l'insertion en orbite", "Démarre au décollage : affiche vitesse inertielle, vitesse verticale et altitude pendant l'ascension.",
     [start("11", "surveillance de l'ascension"), M("Surveiller V16N62 : vitesse inertielle, vitesse verticale, altitude."),
      M("Après l'insertion : V82E pour vérifier l'orbite."), idle()]),
    ("15", "Injection translunaire (TLI)", "Surveille l'allumage du troisième étage (S-IVB) qui envoie le vaisseau vers la Lune.",
     [start("15", "injection translunaire"), M("Le sol a chargé l'heure d'allumage ; surveiller le compte à rebours et la vitesse."),
      C("P2.LV_GUIDANCE", "Ouvrir le cache LV GUIDANCE."), S("P2.LV_GUIDANCE", 1, "LV GUIDANCE sur IU (guidage du lanceur)."), M("Fin de poussée du S-IVB : vérifier la vitesse (~10 800 m/s)."), idle()]),
    ("20", "Navigation de rendez-vous", "Suit l'autre vaisseau au sextant ou au VHF et met à jour son état vecteur.",
     [start("20", "rendez-vous"), M("V50N18 : PRO pour s'orienter vers la cible (ou ENTR, à la main)."),
      M("V16N54 : distance, vitesse de rapprochement, angle ; MARK au sextant pour chaque visée."), M("V06N49 après une visée : PRO pour accepter la correction.")]),
    ("21", "Trace au sol", "Calcule la latitude, la longitude et l'altitude du vaisseau à une heure donnée.",
     [start("21", "trace au sol"), M("V06N34 : charger l'heure voulue (V25E), PRO."),
      M("V06N43 : latitude, longitude, altitude à cette heure ; PRO pour finir."), idle()]),
    ("22", "Navigation orbitale (repères)", "Visées de repères au sol au sextant pour corriger la position du vaisseau.",
     [start("22", "navigation orbitale"), M("V05N70 : code du repère, PRO."), M("Viser le repère au sextant, MARK (5 visées)."),
      M("V06N49 : correction de position et de vitesse, PRO pour l'accepter."), idle()]),
    ("23", "Navigation cislunaire", "Visées étoile-horizon au sextant entre la Terre et la Lune pour corriger la trajectoire.",
     [start("23", "navigation cislunaire"), M("V05N70 : code de l'étoile et de l'horizon, PRO."), M("Aligner l'étoile sur l'horizon au sextant, MARK."),
      M("V06N49 : correction, PRO pour l'accepter."), idle()]),
    ("27", "Mise à jour par le sol", "Le sol envoie état vecteur, REFSMMAT ou heure dans l'ordinateur (voyant UPLINK ACTY).",
     [S("P2.UP_TLM_CM", 1, "UP TLM CM sur ACCEPT (CM) : l'ordinateur accepte les données du sol."),
      M("Le sol envoie la mise à jour (UPLINK ACTY s'allume) ; P27 s'exécute seul."),
      M("Vérifier, puis UP TLM CM sur BLOCK."), S("P2.UP_TLM_CM", -1, "UP TLM CM sur BLOCK.")]),
    ("30", "Δv externe", "Charge une manœuvre calculée par le sol (PAD) : heure d'allumage et Δv en repère local.",
     [start("30", "Δv externe"), TIG, M("V06N81 : ΔV X, Y, Z (pieds/s, repère local) ; vérifier ou charger (V25E), PRO."),
      M("V06N42 : apoapse, périapse après la manœuvre, ΔV total ; PRO."), M("La manœuvre est prête pour P40 (SPS) ou P41 (RCS).")]),
    ("31", "Ajustement de hauteur", "Prépare une manœuvre qui fixe l'altitude atteinte à un point donné de l'orbite.",
     [start("31", "ajustement de hauteur"), TIG, M("Charger l'altitude visée, PRO ; V06N81 : ΔV, PRO."), idle()]),
    ("32", "CSI (début de rendez-vous)", "Calcule la manœuvre qui rend les orbites coelliptiques avant le rendez-vous.",
     [start("32", "CSI"), M("V06N11 : heure de CSI, vérifier, PRO."), M("V06N55 : nombre d'apsides et angle d'élévation, PRO."),
      M("V06N75 : ΔH, temps CDH-CSI, PRO ; V06N81 : ΔV, PRO."), M("Exécuter avec P41 (RCS) ou P40.")]),
    ("33", "CDH (différence de hauteur constante)", "Calcule la manœuvre qui maintient un écart d'altitude constant avec la cible.",
     [start("33", "CDH"), M("V06N13 : heure de CDH, PRO."), M("V06N75 : ΔH, PRO ; V06N81 : ΔV, PRO."), M("Exécuter avec P41 ou P40.")]),
    ("34", "TPI (début de la phase terminale)", "Calcule la poussée qui met le vaisseau sur une trajectoire d'interception de la cible.",
     [start("34", "TPI"), M("V06N37 : heure de TPI, PRO."), M("V06N55 : angle d'élévation (27,5° nominal), PRO."),
      M("V06N58 et V06N81 : ΔV, PRO."), M("Exécuter avec P41 (RCS) ; les corrections suivent en P35.")]),
    ("35", "TPM (correction terminale)", "Corrige la trajectoire d'interception en cours d'approche.",
     [start("35", "TPM"), M("V16N45 : visées au sextant (MARK), PRO quand demandé."), M("V06N81 : ΔV de correction, PRO, exécuter au RCS."), idle()]),
    ("37", "Retour vers la Terre", "Calcule une manœuvre de retour direct vers la Terre (abandon de mission).",
     [start("37", "retour vers la Terre"), TIG, M("V06N60 : ΔV voulu et angle de rentrée, charger, PRO."), M("V06N81 : ΔV calculé, PRO ; exécuter en P40."), idle()]),
    ("40", "Poussée SPS", "Poussée guidée du moteur principal du module de service sur la manœuvre préparée en P30.",
     [S("P1.SC_CONT", 1, "SC CONT sur CMC."), S("P1.CMC_MODE", 1, "CMC MODE sur AUTO : l'ordinateur pilote."),
      start("40", "poussée SPS"), BURN_ATT,
      M("V50N25 R1 00204 : test des moteurs de cardan du SPS, PRO."),
      S("P1.SPS_GIMBAL_MOTORS_PITCH_1", 1, "Moteur de cardan tangage 1."), S("P1.SPS_GIMBAL_MOTORS_YAW_1", 1, "Moteur de cardan lacet 1."),
      C("P1.DV_THRUST_A", "Ouvrir le cache ΔV THRUST A."), S("P1.DV_THRUST_A", 1, "ΔV THRUST A sur NORMAL : le SPS peut obéir à l'ordinateur."),
      M("V06N40 : temps avant allumage, VG, ΔV mesuré."), K("P", None, "À TIG-5 s, V99N40 clignote : PRO pour autoriser l'allumage."),
      M("Pendant la poussée : V16N40 ; coupure automatique au ΔV voulu."), S("P1.DV_THRUST_A", -1, "ΔV THRUST A sur OFF."),
      M("V16N85 : résidus ; les annuler au RCS, puis PRO."), idle()]),
    ("41", "Poussée RCS", "Petite manœuvre faite avec les propulseurs d'attitude, guidée par l'affichage.",
     [start("41", "poussée RCS"), BURN_ATT, M("V16N85 : VG en repère du vaisseau ; pousser à la manette de translation jusqu'à zéro."),
      M("PRO quand les composantes sont nulles."), idle()]),
    ("47", "Moniteur de poussée", "Mesure le ΔV d'une poussée manuelle (RCS ou SPS hors guidage).",
     [start("47", "moniteur de poussée"), M("V16N83 : ΔV accumulé (repère du vaisseau) pendant la poussée."), K("V34E", None, "Fin : V34E."), idle()]),
    ("51", "Orientation de l'IMU", "Détermine l'orientation de la plateforme après une perte d'alignement (deux étoiles).",
     [start("51", "orientation de l'IMU"), M("V50N25 : déplacer le vaisseau pour voir des étoiles, PRO."),
      M("V01N70 : code de la première étoile, PRO ; MARK au sextant."), M("Même chose pour la seconde étoile."),
      M("V06N05 : écart angulaire entre les étoiles (< 0,01°), PRO."), M("Enchaîner P52 pour réaligner.")]),
    ("52", "Réalignement de l'IMU", "Réaligne la plateforme inertielle sur une orientation choisie par des visées d'étoiles.",
     [start("52", "réalignement"), M("V04N06 : R1 00001, R2 orientation (1 préférée, 2 nominale, 3 REFSMMAT) ; PRO."),
      M("V50N18 : PRO pour s'orienter (ou ENTR)."), M("V01N70 : étoile proposée ; viser au sextant, MARK ; même chose pour la seconde."),
      M("V06N05 : écart angulaire entre les étoiles, PRO."), M("V06N93 : angles de correction des gyros, PRO pour réaligner."), idle()]),
    ("53", "Orientation de l'IMU (secours)", "Comme P51, avec le télescope de secours (COAS) au lieu du sextant.",
     [start("53", "orientation de secours"), M("Viser deux étoiles au COAS, MARK pour chacune ; V06N05, PRO."), idle()]),
    ("54", "Réalignement de l'IMU (secours)", "Comme P52, avec le COAS.",
     [start("54", "réalignement de secours"), M("V04N06 : option, PRO ; visées COAS, MARK."), M("V06N93 : angles de correction, PRO."), idle()]),
    ("61", "Préparation de la rentrée", "Prépare la rentrée : point d'impact, facteur de charge maximal, vitesse à l'interface.",
     [start("61", "préparation de la rentrée"), M("V05N09 R1 01426 (plateforme à contrôler) : PRO."),
      M("V06N61 : latitude et longitude du point d'amerrissage (chargées par le sol), PRO."),
      M("V06N60 : g maximal, vitesse et angle à l'interface, PRO."), M("V06N63 : distance, vitesse, heure de 0,05 g, PRO."),
      S("P1.EMS_MODE", 1, "EMS MODE sur NORMAL."), W("62", "P62 s'enchaîne.")]),
    ("62", "Séparation CM/SM et attitude de rentrée", "Demande la séparation du module de service puis oriente le CM pour la rentrée.",
     [M("V05N09 R1 01426 : PRO."), M("V50N25 R1 00041 : séparer le module de service."), C("P8.SECS_PYRO_ARM_A", "Ouvrir le cache SECS PYRO ARM A."),
      S("P8.SECS_PYRO_ARM_A", 1, "Pyrotechnie armée."), C("P2.CM_SM_SEP_1", "Ouvrir le cache CM/SM SEP 1."),
      S("P2.CM_SM_SEP_1", 1, "CM/SM SEP : séparation."), K("P", None, "PRO : séparation faite."),
      S("P2.RCS_TRNFR", 1, "RCS TRNFR sur CM : les propulseurs du CM prennent le relais."),
      M("V06N61 : point d'amerrissage, PRO."), M("V06N22 : attitude de rentrée, l'ordinateur oriente le CM."),
      W("63", "P63 s'enchaîne.")]),
    ("63", "Initialisation de la rentrée", "Attend 0,05 g (début du freinage atmosphérique) en tenant l'attitude.",
     [W("63", "P63 en cours (après P62)."), M("V06N64 : g, vitesse, distance restante (milles nautiques)."), S("P1.EMS_05G_SW", 1, "EMS 0,05 G sur ON."),
      W("64", "À 0,05 g, P64 s'enchaîne.")]),
    ("64", "Après 0,05 g", "Pilote l'angle de gîte pour viser le point d'amerrissage pendant le freinage.",
     [W("64", "P64 en cours."), M("V06N74 : angle de gîte commandé, vitesse, g."), M("Rentrée courte : P67 s'enchaîne directement ; longue : P65 (remontée).")]),
    ("65", "Remontée (up-control)", "Rentrées longues : le CM remonte un peu pour allonger la portée.",
     [W("65", "P65 en cours."), M("V16N69 : gîte, ΔH, vitesse ; surveiller."), W("66", "P66 (balistique) s'enchaîne hors de l'atmosphère dense.")]),
    ("66", "Balistique", "Phase balistique d'une rentrée longue, avant de replonger.",
     [W("66", "P66 en cours."), M("V16N22 : attitude tenue ; surveiller."), W("67", "P67 s'enchaîne au retour dans l'atmosphère.")]),
    ("67", "Phase finale", "Guidage final de la rentrée jusqu'aux parachutes.",
     [W("67", "P67 en cours."), M("V06N66 : gîte commandée, écarts latéral et en portée."),
      C("P1.ELS_LOGIC", "Ouvrir le cache ELS LOGIC."), S("P1.ELS_LOGIC", 1, "ELS LOGIC armé."), S("P1.ELS_AUTO", 1, "ELS sur AUTO : parachutes automatiques."),
      M("Sous 7 km : stabilisateurs, puis principaux.")]),
    ("76", "Δv de l'autre véhicule", "Enregistre une manœuvre faite par le LM pour tenir son état vecteur à jour.",
     [start("76", "Δv de l'autre véhicule"), M("V06N84 : ΔV du LM (repère local), charger, PRO."), TIG, idle()]),
    ("79", "Rendez-vous du LM (secours)", "Calcule depuis le CSM les manœuvres que le LM doit faire pour rejoindre le CSM.",
     [start("79", "rendez-vous du LM"), M("Suivre les écrans de ciblage (N11, N55, N81), PRO à chacun."), M("Transmettre les ΔV au LM par radio."), idle()]),
]

LM = [
    ("00", "Repos (LGC idle)", "Programme d'attente du LGC.", [start("00", "repos")]),
    ("06", "Veille du LGC", "Met l'ordinateur du LM en veille.",
     [start("06", "veille"), M("V50N25 R1 00062 : PRO, STBY s'allume."), M("Réveil : PRO, puis P00."), idle()]),
    ("12", "Remontée motorisée", "Décollage de la Lune avec le moteur de remontée (APS) jusqu'à l'orbite.",
     [start("12", "remontée"), TIG, M("V06N76 : vitesse horizontale, vitesse verticale, écart latéral visés ; PRO."),
      K("P", None, "À TIG-5 s, V99 clignote : PRO pour allumer l'APS."), M("V16N77 : temps restant, vitesse ; insertion vers 1 680 m/s."),
      M("Coupure : V16N85, annuler les résidus au RCS, PRO."), idle()]),
    ("20", "Navigation de rendez-vous", "Le radar de rendez-vous suit le CSM et met à jour son état vecteur.",
     [start("20", "rendez-vous"), M("V50N18 : PRO pour orienter le LM vers le CSM."), M("V16N54 : distance, vitesse radiale, angle ; le radar suit seul.")]),
    ("21", "Trace au sol", "Latitude, longitude et altitude à une heure donnée.",
     [start("21", "trace au sol"), M("V06N34 : heure, PRO ; V06N43 : position, PRO."), idle()]),
    ("22", "Navigation à la surface", "Posé sur la Lune, suit le CSM au radar pour mettre à jour son orbite.",
     [start("22", "navigation de surface"), M("V06N89 : site d'atterrissage, PRO ; le radar suit le CSM au passage."), idle()]),
    ("25", "Attitude de poursuite préférée", "Garde le LM orienté pour que le radar suive le CSM.",
     [start("25", "poursuite"), M("V50N18 : PRO ; l'ordinateur tient l'attitude."), idle()]),
    ("27", "Mise à jour par le sol", "Le sol envoie état vecteur ou REFSMMAT au LGC.",
     [M("UP DATA LINK sur DATA, le sol envoie la mise à jour (UPLINK ACTY)."), M("Vérifier, puis UP DATA LINK sur OFF.")]),
    ("30", "Δv externe", "Charge une manœuvre calculée par le sol : heure d'allumage et Δv.",
     [start("30", "Δv externe"), TIG, M("V06N81 : ΔV (repère local), charger, PRO."), M("V06N42 : apoapse, périapse, ΔV ; PRO.")]),
    ("32", "CSI", "Début de la séquence de rendez-vous coelliptique.",
     [start("32", "CSI"), M("V06N11 : heure, PRO ; V06N55, PRO ; V06N75 et V06N81 : ΔV, PRO."), M("Exécuter en P41.")]),
    ("33", "CDH", "Manœuvre de hauteur constante.",
     [start("33", "CDH"), M("V06N13 : heure, PRO ; V06N75 et V06N81, PRO."), M("Exécuter en P41.")]),
    ("34", "TPI", "Mise en trajectoire d'interception du CSM.",
     [start("34", "TPI"), M("V06N37 : heure, PRO ; V06N55 : angle d'élévation, PRO ; V06N81, PRO."), M("Exécuter en P41.")]),
    ("35", "TPM", "Corrections pendant l'approche finale.",
     [start("35", "TPM"), M("V06N81 : correction, PRO, exécuter au RCS."), idle()]),
    ("38", "Rendez-vous en orbite stable", "Prépare l'approche d'une cible sur une orbite voisine.",
     [start("38", "orbite stable"), TIG, M("V06N81 : ΔV, PRO ; exécuter en P41."), idle()]),
    ("39", "Interception (orbite stable)", "Manœuvre d'interception après P38.",
     [start("39", "interception"), M("V06N81 : ΔV, PRO ; exécuter en P41."), idle()]),
    ("40", "Poussée du DPS", "Poussée guidée du moteur de descente (gaz réglables).",
     [start("40", "poussée DPS"), BURN_ATT, M("V06N40 : temps avant allumage, VG, ΔV."), K("P", None, "À TIG-5 s, V99 : PRO pour allumer."),
      M("10 % de poussée 26 s, puis plein gaz ; V16N40 pendant la poussée."), M("V16N85 : résidus au RCS, PRO."), idle()]),
    ("41", "Poussée RCS", "Petite manœuvre aux propulseurs d'attitude.",
     [start("41", "poussée RCS"), BURN_ATT, M("V16N85 : annuler VG à la manette de translation, PRO."), idle()]),
    ("42", "Poussée de l'APS", "Poussée guidée du moteur de remontée (poussée fixe).",
     [start("42", "poussée APS"), BURN_ATT, K("P", None, "À TIG-5 s, V99 : PRO pour allumer."), M("V16N85 : résidus, PRO."), idle()]),
    ("47", "Moniteur de poussée", "Mesure le ΔV d'une poussée manuelle.",
     [start("47", "moniteur"), M("V16N83 : ΔV accumulé."), K("V34E", None, "Fin : V34E."), idle()]),
    ("51", "Orientation de l'IMU", "Détermine l'orientation de la plateforme avec deux étoiles au télescope AOT.",
     [start("51", "orientation"), M("V01N70 : étoiles, MARK X et Y à l'AOT pour chacune ; V06N05, PRO."), M("Enchaîner P52.")]),
    ("52", "Réalignement de l'IMU", "Réaligne la plateforme par visées d'étoiles à l'AOT.",
     [start("52", "réalignement"), M("V04N06 : option d'orientation, PRO ; V50N18 : PRO."), M("V01N71 : détente AOT, étoiles, MARK X et Y."),
      M("V06N05 : écart, PRO ; V06N93 : angles de correction, PRO."), idle()]),
    ("57", "Alignement à la surface", "Posé sur la Lune : aligne la plateforme avec la gravité et des étoiles.",
     [start("57", "alignement de surface"), M("V04N06 : technique (gravité + une étoile, ou deux étoiles), PRO."),
      M("Visées AOT, MARK ; V06N93 : corrections, PRO."), idle()]),
    ("63", "Freinage (descente motorisée)", "Allumage du DPS au périlune et freinage jusqu'à la « high gate ».",
     [start("63", "freinage"), M("V06N61 : temps avant allumage, écart latéral ; PRO."), M("V50N18 : PRO pour l'attitude d'allumage."),
      K("P", None, "À TIG-5 s, V99 : PRO pour allumer le DPS."), M("V16N68 : distance, temps restant, vitesse ; radar d'atterrissage."),
      K("V57E", None, "Autoriser les mesures radar : V57E (V16N68 ΔH)."),
      M("Alarmes 1201/1202 : V05N09E pour le code, le sol (GUIDO) dit GO ou NO GO."), W("64", "Vers 2 km, P64 s'enchaîne.")]),
    ("64", "Approche", "Le LM bascule pour montrer le site ; le commandant redésigne le point d'atterrissage.",
     [W("64", "P64 en cours."), M("V06N64 : temps restant pour redésigner et angle du point d'atterrissage (LPD) dans le hublot."),
      M("Redésigner à la manette si besoin ; vers 150 m, passer en P66.")]),
    ("66", "Vitesse de descente (ROD)", "Pilotage manuel de la fin de descente, l'ordinateur tient la vitesse verticale.",
     [M("Commutateur ROD : chaque clic change la vitesse verticale de 0,3 m/s."), W("66", "P66 actif."),
      M("V16N60 : vitesse horizontale, vitesse verticale, altitude."), M("CONTACT LIGHT : couper le moteur (ENGINE STOP)."), W("68", "P68 s'enchaîne.")]),
    ("68", "Confirmation d'alunissage", "Confirme le contact et enregistre la position sur la Lune.",
     [W("68", "P68 en cours."), M("V06N43 : latitude, longitude, altitude du site ; PRO."), idle()]),
    ("70", "Abandon au DPS", "Abandon de la descente avec le moteur de descente, retour en orbite.",
     [M("Bouton ABORT (ou V37E70E)."), W("70", "P70 actif : le DPS pousse à fond vers l'orbite."), M("V16N76 et V16N77 : surveiller l'insertion."), idle()]),
    ("71", "Abandon à l'APS", "Abandon avec séparation de l'étage de descente et moteur de remontée.",
     [M("Bouton ABORT STAGE (ou V37E71E) : l'étage de descente est largué."), W("71", "P71 actif : l'APS pousse vers l'orbite."), idle()]),
    ("72", "Ciblage du CSM : CSI", "Calcule les manœuvres de secours que le CSM ferait pour rejoindre le LM.",
     [start("72", "CSI du CSM"), M("Écrans N11, N55, N81 : PRO à chacun ; transmettre au CSM."), idle()]),
    ("76", "Δv de l'autre véhicule", "Enregistre une manœuvre faite par le CSM.",
     [start("76", "Δv du CSM"), M("V06N84 : ΔV du CSM, PRO ; V06N33 : heure, PRO."), idle()]),
]


def write(programs, vehicle, out, ref):
    checklists = []
    for code, name, desc, steps in programs:
        checklists.append({"id": f"{vehicle.lower()}_P{code}", "title": f"P{code} - {name}", "phase": "Programme",
                           "vehicle": vehicle, "program": f"P{code}", "desc": desc, "steps": steps})
    doc = {"_source": "Généré par tools/apollo/programmes.py (déroulés simplifiés d'après les GSOP et checklists d'Apollo).",
           "checklists": checklists}
    (DATA / out).write_text(json.dumps(doc, ensure_ascii=False, indent="\t") + "\n", encoding="utf-8")
    r = json.loads((DATA / ref).read_text(encoding="utf-8"))
    r["programs"] = [[f"P{c}", n] for c, n, _, _ in programs]
    (DATA / ref).write_text(json.dumps(r, ensure_ascii=False, indent="\t") + "\n", encoding="utf-8")
    print(out, len(checklists))


write(CM, "CSM", "apollo_programs_cm.json", "agc_comanche055.json")
write(LM, "LM", "apollo_programs_lm.json", "agc_luminary099.json")

#!/usr/bin/env bash
# Vérification visuelle automatique : lance le jeu sur quelques vues fixes, capture
# chacune et la compare à sa référence.
#
#   tools/verif_captures.sh              captures dans build/captures/, comparées aux références
#   tools/verif_captures.sh --reference  les captures du jour deviennent les références
#   tools/verif_captures.sh --fluidite   seulement les mesures de fluidité (temps GPU, à-coups)
#
# Une vue échoue si le jeu plante (exception dans le journal), si l'image est vide
# (noire ou unie) ou si elle s'écarte de sa référence de plus de SEUIL % (moyenne des
# écarts de gris, image réduite : l'heure et les FPS ne comptent presque pas).
# Les références (build/captures/reference/) ne sont pas versionnées : elles valent
# pour cette machine et cette taille de fenêtre.
set -uo pipefail

racine="$(cd "$(dirname "$0")/.." && pwd)"
export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"
export DISPLAY="${DISPLAY:-:0}"  # GLFW a besoin d un ecran, meme pour une capture
export PATH="$DOTNET_ROOT:$PATH"
dossier="$racine/build/captures"
reference="$dossier/reference"
seuil="${SEUIL:-1}"
mkdir -p "$dossier" "$reference"

echo "→ Compilation…"
dotnet build "$racine/apoapsis.sln" -v q -nologo > "$dossier/build.log" 2>&1 || { tail -20 "$dossier/build.log"; exit 1; }
jeu="$racine/Apoapsis.Editor/bin/Debug/net10.0/Apoapsis.Editor"

# Dossiers utilisateur vides : réglages de touches et sauvegardes par défaut, d'une machine à l'autre.
vide="$dossier/vide"
rm -rf "$vide" && mkdir -p "$vide/config" "$vide/donnees"
isole="XDG_CONFIG_HOME=$vide/config XDG_DATA_HOME=$vide/donnees"

# nom|délai (s)|variables[|message attendu dans le journal (essai de bout en bout)[|seuil (%) propre à la vue]]
# (seuil large pour les vues à pied : la caméra de poursuite se cale un peu différemment selon
# l'instant de la sortie ; c'est le journal qu'elles vérifient)
vues=(
    "menu|6|APOAPSIS_VUE=menu $isole"
    "options|6|APOAPSIS_VUE=options $isole"
    "sauvegardes|6|APOAPSIS_VUE=sauvegardes $isole"
    "transfert|8|APOAPSIS_VUE=carte APOAPSIS_TRANSFERT=mars $isole"
    "impact|10|APOAPSIS_VUE=carte APOAPSIS_DEPART=lune:3000 APOAPSIS_CARTE_DISTANCE=6000 $isole"
    "vab|8|APOAPSIS_VUE=atelier APOAPSIS_CAMERA=70,40,10 $isole"
    "vab_gizmo|8|APOAPSIS_VUE=atelier APOAPSIS_CAMERA=70,40,10 APOAPSIS_GIZMO=3 $isole"
    "hangar|8|APOAPSIS_VUE=hangar APOAPSIS_CAMERA=40,40,15"
    "carte|10|APOAPSIS_VUE=carte APOAPSIS_DEPART=terre:33000000 APOAPSIS_CARTE_DISTANCE=150000"
    "tutoriel|10|APOAPSIS_TUTORIEL=orbite"
    "tutoriel_colonie|14|APOAPSIS_TUTORIEL=colonie|Tutoriel : Fonder une colonie"
    "journal|6|APOAPSIS_VUE=journal $isole"
    "menu_jouer|6|APOAPSIS_VUE=jouer $isole"
    "editeur_pieces|8|APOAPSIS_VUE=editeur_pieces $isole"
    "editeur_moteurs|8|APOAPSIS_VUE=editeur_moteurs APOAPSIS_MOTEUR=grappe,9,845,0 $isole"
    "cockpit_navette|12|APOAPSIS_VAISSEAU=navette APOAPSIS_COCKPIT=1 $isole"
    "cockpit_apollo|12|APOAPSIS_VAISSEAU=csm_essai APOAPSIS_COCKPIT=1 $isole"
    "colonie_base|8|APOAPSIS_VUE=atelier APOAPSIS_VAISSEAU=base_selene APOAPSIS_CAMERA=35,215,25 $isole"
    "colonie_station|8|APOAPSIS_VUE=atelier APOAPSIS_VAISSEAU=colonie_orbitale APOAPSIS_CAMERA=32,215,20 $isole"
    "colonie_gare|8|APOAPSIS_VUE=atelier APOAPSIS_VAISSEAU=gare_centrale APOAPSIS_CAMERA=40,210,25 $isole"
    "colonie_train|8|APOAPSIS_VUE=hangar APOAPSIS_VAISSEAU=train_minerai APOAPSIS_CAMERA=25,140,20 $isole"
    "colonie_rover|8|APOAPSIS_VUE=hangar APOAPSIS_VAISSEAU=rover_grue APOAPSIS_CAMERA=12,120,20 $isole"
    # Poses à la souris de bout en bout : clic simulé (APOAPSIS_CLICS), résultat lu dans le journal.
    "pose_gare|12|APOAPSIS_SITE=tranquillite APOAPSIS_VAISSEAU=base_selene APOAPSIS_CAMERA=60,150,25 APOAPSIS_POSE=gare:gare_voyageurs APOAPSIS_CLICS=9:0.5,0.8 $isole|Gare construite"
    # Éditeur de surface : un module de colonie posé à la souris (fenêtre Surface ouverte sur Objets).
    "pose_module|12|APOAPSIS_SITE=tranquillite APOAPSIS_VAISSEAU=base_selene APOAPSIS_CAMERA=60,150,25 APOAPSIS_POSE=gare:usine_u1 APOAPSIS_CLICS=9:0.5,0.8 APOAPSIS_SURFACE=objets $isole|Posé : Usine de matériaux"
    "pose_a_pied|13|APOAPSIS_SITE=tranquillite APOAPSIS_VAISSEAU=base_selene APOAPSIS_EVA=1 APOAPSIS_CAMERA=30,150,25 APOAPSIS_POSE=gare:gare_g1 APOAPSIS_CLICS=10:0.5,0.85 $isole|Gare construite|20"
    "pose_depot|13|APOAPSIS_SITE=tranquillite APOAPSIS_VAISSEAU=base_selene APOAPSIS_CAMERA=90,200,30 APOAPSIS_POSE=gare:depot_ferroviaire_df1 APOAPSIS_CLICS=9:0.5,0.8 $isole|Gare construite"
    # Centre de mission dans la salle vitrée du centre de contrôle : debout derrière FLIGHT, puis assis.
    "centre_salle|12|APOAPSIS_VUE=centre_spatial APOAPSIS_ANCRE=-1.3,14.8,-13.4,0 $isole"
    "centre_pupitre|12|APOAPSIS_VUE=centre_spatial APOAPSIS_ANCRE=-1.3,14.8,-13.4,0 APOAPSIS_PUPITRE=FLIGHT $isole"
    # Bouton « Centre », touche U, menu : assis d'emblée au poste FLIGHT (Game.EnterMissionControl).
    "centre_mission|12|APOAPSIS_VUE=centre $isole|Centre de mission : assis au poste FLIGHT"
    "colonie_vitrine|16|APOAPSIS_SITE=tranquillite APOAPSIS_VAISSEAU=rover_mule APOAPSIS_UT=604800 APOAPSIS_VITRINE=1 APOAPSIS_CAMERA=60,0,25 $isole|reservoir_oxygene : est"
    "colonie_dome|8|APOAPSIS_VUE=atelier APOAPSIS_VAISSEAU=dome_habitat APOAPSIS_CAMERA=40,210,30 $isole"
    "mars_tempete|10|APOAPSIS_SITE=jezero APOAPSIS_VAISSEAU=base_jezero APOAPSIS_UT=6400000 APOAPSIS_TEMPETE=1 APOAPSIS_CAMERA=60,150,10 $isole"
    "course|10|APOAPSIS_VUE=centre_spatial APOAPSIS_ANCRE=0,0.2,60,180 APOAPSIS_FOULEE=0.25 $isole"
    "rendu_reduit|10|APOAPSIS_VUE=centre_spatial APOAPSIS_ANCRE=-1.3,14.8,-13.4,0 APOAPSIS_ECHELLE=50 $isole||4"
    "colonie_abri|8|APOAPSIS_VUE=atelier APOAPSIS_VAISSEAU=abri_radiations APOAPSIS_CAMERA=25,210,25 $isole"
    "eruption|10|APOAPSIS_SITE=tranquillite APOAPSIS_VAISSEAU=base_selene APOAPSIS_ERUPTION=1 APOAPSIS_EVA=1 APOAPSIS_CAMERA=30,150,25 $isole|Éruption solaire|20"
)

# Met la fenêtre du jeu en plein écran si Hyprland est là : la taille devient
# prévisible (1280x800 en 1920x1200 à l'échelle 1,5), indépendante du reste de
# l'écran. Sans Hyprland, on ne fait rien.
plein_ecran() {
    local sig essai adresse
    sig="$(ls "/run/user/$(id -u)/hypr" 2>/dev/null | head -1)"
    [[ -n "$sig" ]] || return 0
    # La fenêtre n'apparaît qu'après l'init de Vulkan : on l'attend un peu. Selon la version de
    # GLFW, elle a la classe « Apoapsis » ou seulement ce titre. On la cherche parmi toutes les
    # fenêtres (pas seulement l'active : l'utilisateur peut travailler ailleurs), on lui donne le
    # focus, puis plein écran.
    for essai in $(seq 1 30); do
        adresse="$(HYPRLAND_INSTANCE_SIGNATURE="$sig" hyprctl clients -j 2>/dev/null | python3 -I -c '
import json, sys
for c in json.load(sys.stdin):
    if c.get("class") == "Apoapsis" or c.get("title") == "Apoapsis":
        print(c["address"]); break' 2>/dev/null)"
        if [[ -n "$adresse" ]]; then
            HYPRLAND_INSTANCE_SIGNATURE="$sig" hyprctl dispatch focuswindow "address:$adresse" >/dev/null 2>&1 || true
            sleep 0.2
            HYPRLAND_INSTANCE_SIGNATURE="$sig" hyprctl dispatch 'hl.dsp.window.fullscreen(0)' >/dev/null 2>&1 \
                || HYPRLAND_INSTANCE_SIGNATURE="$sig" hyprctl dispatch fullscreen 0 >/dev/null 2>&1 || true
            return 0
        fi
        sleep 0.5
    done
}

echecs=0
for vue in "${vues[@]}"; do
    [[ "${1:-}" == "--fluidite" ]] && break # seulement les mesures de fluidité
    IFS='|' read -r nom delai variables attendu seuil_vue <<< "$vue"
    image="$dossier/$nom.png"
    rm -f "$image"
    # shellcheck disable=SC2086
    env $variables APOAPSIS_SON=0 APOAPSIS_CAPTURE="$image" APOAPSIS_CAPTURE_DELAY="$delai" \
        timeout 120 "$jeu" > "$dossier/$nom.log" 2>&1 &
    enfant=$!
    # Plein écran (Hyprland) : en mosaïque, la taille de la fenêtre dépend de ce
    # qu'il y a d'autre à l'écran ; les références ne vaudraient plus d'un jour à
    # l'autre. Ailleurs, on capture la taille demandée par le jeu.
    sleep 1.5
    plein_ecran
    wait "$enfant"
    if grep -q "Unhandled exception\|Exception:" "$dossier/$nom.log"; then
        echo "✗ $nom : exception (voir $dossier/$nom.log)"
        echecs=$((echecs + 1))
        continue
    fi
    if [[ -n "${attendu:-}" ]] && ! grep -q "$attendu" "$dossier/$nom.log"; then
        echo "✗ $nom : « $attendu » absent du journal (voir $dossier/$nom.log)"
        echecs=$((echecs + 1))
        continue
    fi
    if [[ ! -f "$image" ]]; then
        echo "✗ $nom : pas de capture (voir $dossier/$nom.log)"
        echecs=$((echecs + 1))
        continue
    fi
    if [[ "${1:-}" == "--reference" ]]; then
        cp "$image" "$reference/$nom.png"
        echo "• $nom : référence enregistrée"
        continue
    fi
    verdict="$(python3 -I - "$image" "$reference/$nom.png" "${seuil_vue:-$seuil}" <<'EOF'
import os, sys
from PIL import Image, ImageChops, ImageStat
image, ref, seuil = sys.argv[1], sys.argv[2], float(sys.argv[3])
im = Image.open(image).convert("L")
if ImageStat.Stat(im).stddev[0] < 3.0:
    print("VIDE image unie ou noire"); sys.exit()
if not os.path.exists(ref):
    print("NEUF pas de référence (tools/verif_captures.sh --reference)"); sys.exit()
r = Image.open(ref).convert("L")
if r.size != im.size:
    print(f"TAILLE {im.size} au lieu de {r.size}"); sys.exit()
petit = (max(im.size[0] // 8, 1), max(im.size[1] // 8, 1))
ecart = ImageStat.Stat(ImageChops.difference(im.resize(petit), r.resize(petit))).mean[0] / 255.0 * 100.0
print(f"{'CHANGE' if ecart > seuil else 'OK'} écart {ecart:.1f} %")
EOF
)"
    case "$verdict" in
        OK*|NEUF*) echo "✓ $nom : ${verdict#* }" ;;
        *) echo "✗ $nom : $verdict ($image)"; echecs=$((echecs + 1)) ;;
    esac
done

# Fluidité réelle (APOAPSIS_PROFIL=1) : temps GPU mesuré par horodatages et à-coups de la caméra
# (saut de plus de 5 mm d'une image à l'autre) ; la première mesure (mise en route) ne compte pas.
# nom|délai (s)|variables|à-coups permis
fluidite=(
    "fluidite_arret|12|APOAPSIS_VUE=centre_spatial APOAPSIS_ANCRE=0,0.2,60,180 $isole|0"
    "fluidite_marche|12|APOAPSIS_VUE=centre_spatial APOAPSIS_ANCRE=0,0.2,60,180 APOAPSIS_MARCHE=1 $isole|0"
)
for mesure in "${fluidite[@]}"; do
    IFS='|' read -r nom delai variables permis <<< "$mesure"
    # shellcheck disable=SC2086
    env $variables APOAPSIS_SON=0 APOAPSIS_PROFIL=1 APOAPSIS_CAPTURE="$dossier/$nom.png" APOAPSIS_CAPTURE_DELAY="$delai" \
        timeout 120 "$jeu" > "$dossier/$nom.log" 2>&1 &
    enfant=$!
    sleep 1.5
    plein_ecran
    wait "$enfant"
    verdict="$(python3 -I - "$dossier/$nom.log" "$permis" <<'EOF'
import re, sys
lignes = [l for l in open(sys.argv[1], encoding="utf-8", errors="replace") if l.startswith("[fluidite]")][1:]
if not lignes:
    print("RIEN aucune mesure [fluidite] dans le journal"); sys.exit()
gpu = [float(m.group(1)) for l in lignes if (m := re.search(r"gpu ([0-9.]+) ms", l))]
acoups = sum(int(re.search(r"(\d+) à-coup", l).group(1)) for l in lignes)
pire = max(float(re.search(r"plus grand ([0-9.]+) mm", l).group(1)) for l in lignes)
moyenne = f"gpu {sum(gpu) / len(gpu):.1f} ms" if gpu else "gpu non mesuré"
print(f"{'OK' if acoups <= int(sys.argv[2]) else 'ACOUPS'} {moyenne}, {acoups} à-coup(s) de caméra (plus grand {pire:.1f} mm)")
EOF
)"
    case "$verdict" in
        OK*) echo "✓ $nom : ${verdict#* }" ;;
        *) echo "✗ $nom : ${verdict#* } (voir $dossier/$nom.log)"; echecs=$((echecs + 1)) ;;
    esac
done

echo
if [[ "$echecs" -gt 0 ]]; then
    echo "$echecs vue(s) à regarder dans $dossier"
    exit 1
fi
echo "Toutes les vues sont conformes."

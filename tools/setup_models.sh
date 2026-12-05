#!/usr/bin/env bash
# Télécharge les modèles 3D de la NASA (NASA 3D Resources, domaine public :
# https://github.com/nasa/NASA-3D-Resources) et les décompresse (Draco → maillages
# simples) avec gltf-transform, pour data/models/*.glb.
#
#   tools/setup_models.sh        # ne refait pas ce qui est déjà là
#
# Il faut Node.js (npx) pour la décompression Draco. Sans ces fichiers, le jeu garde
# ses modèles procéduraux.
set -euo pipefail

root="$(cd "$(dirname "$0")/.." && pwd)"
out="$root/data/models"
raw="https://raw.githubusercontent.com/nasa/NASA-3D-Resources/master/3D%20Models"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
mkdir -p "$out"

fetch() { # chemin-dans-le-dépôt nom-local
    local src="$1" name="$2"
    if [[ -s "$out/$name" ]]; then
        echo "[modèles] déjà là : $name"
        return
    fi
    local url
    url="$raw/$(python3 -c 'import sys, urllib.parse; print(urllib.parse.quote(sys.argv[1]))' "$src")"
    echo "[modèles] $src"
    curl -fsSL -o "$tmp/download.glb" "$url"
    # Images en fichiers externes (absentes du dépôt NASA) retirées, puis
    # décompression Draco (copie telle quelle si le fichier n'en a pas).
    python3 -I "$root/tools/glb_sans_images_externes.py" "$tmp/download.glb" "$tmp/source.glb"
    (cd "$tmp" && npx -y @gltf-transform/cli@4 copy "$tmp/source.glb" "$tmp/plain.glb" >/dev/null 2>&1)
    mv "$tmp/plain.glb" "$out/$name"
}

# Navette spatiale : orbiteur texturé, moteurs, réservoir externe, propulseurs d'appoint.
fetch "Space Shuttle (D)/Space Shuttle (D).glb" orbiter.glb
fetch "Space Shuttle (D)/Space Shuttle (D) eng.glb" orbiter_engines.glb
fetch "Space Shuttle (D)/Space Shuttle (D) door-prt.glb" orbiter_door_port.glb
fetch "Space Shuttle (D)/Space Shuttle (D) door-stb.glb" orbiter_door_starboard.glb
fetch "Space Shuttle Parts/External tank.glb" external_tank.glb
fetch "Space Shuttle Parts/Solid Rocket Booster.glb" srb.glb

# Centre spatial : bâtiment d'assemblage, table de lancement mobile, transporteur.
fetch "Vehicle Assembly Building (VAB)/Vehicle Assembly Building (VAB).glb" vab.glb
fetch "Mobile Launcher/Mobile Launcher (assembled).glb" mobile_launcher.glb
fetch "Crawler/Crawler.glb" crawler.glb

# Autres vaisseaux.
fetch "Hubble Space Telescope (A)/Hubble Space Telescope (A).glb" hubble.glb
fetch "Mars 2020 Perseverance Rover/Mars 2020 Perseverance Rover.glb" perseverance.glb

# Astronaute (sortie extravéhiculaire).
fetch "Astronaut/Astronaut.glb" astronaut.glb

# ISS modulaire : le modèle IGOAL (96 Mo) découpé en modules par tools/node/iss_modules.mjs.
if [[ ! -s "$out/iss_zarya.glb" ]]; then
    echo "[modèles] ISS (IGOAL) : téléchargement et découpage en modules"
    url="$raw/$(python3 -c 'import sys, urllib.parse; print(urllib.parse.quote(sys.argv[1]))' "International Space Station (ISS) (D) (IGOAL)/International Space Station (ISS).glb")"
    curl -fsSL -o "$tmp/iss_full.glb" "$url"
    (cd "$root/tools/node" && npm install --silent >/dev/null 2>&1 && node iss_modules.mjs "$tmp/iss_full.glb" "$out" | grep -E '^[a-z]+: ')
else
    echo "[modèles] déjà là : modules de l'ISS"
fi

# Navette : orbiteur, moteurs et poste de pilotage générés (tools/navette, numpy + Pillow).
if [[ ! -s "$out/navette/orbiteur.glb" || ! -s "$out/navette/poste.glb" ]]; then
    echo "[modèles] navette : génération (orbiteur, SSME, OMS, poste de pilotage)"
    python3 "$root/tools/navette/orbiteur.py" "$out/navette" | grep -v '^navette_'
    python3 "$root/tools/navette/poste.py" "$out/navette" | grep -v 'cockpit de navette_nez'
else
    echo "[modèles] déjà là : navette générée"
fi

# Orbiteur Discovery numérisé par le Smithsonian (CC0) : archive à télécharger à la main
# (le site refuse les téléchargements automatiques), voir tools/navette/discovery.py.
discovery_zip="${DISCOVERY_ZIP:-$HOME/Downloads/orbiter-space-shuttle-ov-103-discovery.zip}"
if [[ ! -s "$out/navette/discovery.glb" && -f "$discovery_zip" ]]; then
    echo "[modèles] navette : conversion de Discovery (Smithsonian)"
    python3 "$root/tools/navette/discovery.py" "$discovery_zip" "$out/navette"
elif [[ ! -s "$out/navette/discovery.glb" ]]; then
    echo "[modèles] Discovery absent : télécharger l'archive du Smithsonian (tools/navette/discovery.py)"
fi

# Apollon : modèles Sketchfab (Saturn V de devPilot, module lunaire de NINATOR),
# sous CC BY 4.0. Téléchargements manuels depuis Sketchfab, à placer dans
# ~/Downloads (ou APOLLO_NOUVEAUX). tools/apollo/preparer.py remet les trois pièces
# détachées de la Saturn V dans l'axe et teinte le LM. Les coques Apollo (CM, SM,
# tour de sauvetage) ne viennent plus de KSP : elles sont générées ci-dessous.
apollo_new="$out/apollo_new"
mkdir -p "$apollo_new"
apollo_src="${APOLLO_NOUVEAUX:-$HOME/Downloads}"
apollo_sources=(
    apollo__saturn_v_launch_vehicle.glb
    apollo_11_lunar_module_-_1969.glb
)
if [[ ! -s "$apollo_new/saturn_v.glb" || ! -s "$apollo_new/apollo_lm.glb" ]]; then
    manquants=()
    for fichier in "${apollo_sources[@]}"; do
        [[ -f "$apollo_src/$fichier" ]] || manquants+=("$fichier")
    done
    if [[ ${#manquants[@]} -eq 0 ]]; then
        echo "[modèles] Apollo : préparation des modèles Sketchfab"
        python3 "$root/tools/apollo/preparer.py" saturn \
            "$apollo_src/apollo__saturn_v_launch_vehicle.glb" "$apollo_new/saturn_v.glb"
        python3 "$root/tools/apollo/preparer.py" lm \
            "$apollo_src/apollo_11_lunar_module_-_1969.glb" "$apollo_new/apollo_lm.glb"
    else
        echo "[modèles] Apollo absent : télécharger depuis Sketchfab (voir data/models/ATTRIBUTION.md) :"
        printf '   - %s\n' "${manquants[@]}"
    fi
fi

# Textures du module lunaire : dépliage Blender puis cuisson d'une planche peinte
# (feuille d'or de l'étage de descente, panneaux clairs, marquage). Sans Blender,
# le LM garde son gris d'origine.
if [[ -s "$apollo_new/apollo_lm.glb" ]]     && ! python3 "$root/tools/apollo/texturer_lm.py" --check "$apollo_new/apollo_lm.glb"; then
    if [[ -n "${BLENDER:-}" || -n "$(command -v blender || true)" ]]; then
        echo "[modèles] LM Apollo : peinture des textures"
        python3 "$root/tools/apollo/texturer_lm.py" "$apollo_new/apollo_lm.glb"             || echo "[modèles] LM Apollo : textures non générées"
    else
        echo "[modèles] LM Apollo : Blender absent, textures laissées de côté"
    fi
fi

# Moteurs texturés F-1, J-2, J-2S et J-2X (archives FBX, licence non vérifiée) : posés sur les
# étages de la Saturn V à la place des moteurs devPilot, et pièces du VAB. Archives f1.zip,
# j-2.zip, j-2s.zip, j-2x.zip dans ~/Work/Saturn5 (ou MOTEURS_SATURN). Sans elles, les
# étages gardent les moteurs du modèle devPilot. Il faut Blender.
moteurs_src="${MOTEURS_SATURN:-$HOME/Work/Saturn5}"
if [[ ! -s "$out/moteurs/f1.glb" || ! -s "$out/moteurs/j2x.glb" ]]; then
    if [[ -f "$moteurs_src/f1.zip" ]] && [[ -n "${BLENDER:-}" || -n "$(command -v blender || true)" ]]; then
        echo "[modèles] moteurs F-1 / J-2 : conversion (Blender)"
        python3 "$root/tools/apollo/moteurs.py" "$moteurs_src" "$out/moteurs"
    else
        echo "[modèles] moteurs F-1 / J-2 absents : archives dans $moteurs_src et Blender requis"
    fi
else
    echo "[modèles] déjà là : moteurs F-1 / J-2"
fi

# Module de commande Apollo numérisé par le Smithsonian (CC0) : archive à télécharger à
# la main (le site refuse les téléchargements automatiques), voir tools/apollo/convertir.py.
# Seul l'intérieur (poste.glb) sert désormais : la coque extérieure est générée par
# tools/parts/generer.py.
# Blender 5.x doit être dans le PATH (ou BLENDER=/chemin/blender).
apollo_zip="${APOLLO_ZIP:-$HOME/Downloads/cm_combined-full-resolution.zip}"
if [[ ! -s "$out/apollo/poste.glb" ]]; then
    if [[ -f "$apollo_zip" ]]; then
        echo "[modèles] Apollo : conversion de la numérisation Smithsonian (Blender)"
        python3 "$root/tools/apollo/convertir.py" --zip "$apollo_zip" --sortie "$out/apollo"
    else
        echo "[modèles] Apollo absent : télécharger l'archive du Smithsonian (tools/apollo/convertir.py)"
    fi
fi

# Intérieurs de capsules générés (tools/capsules).
if [[ ! -s "$out/capsules/mercury_poste.glb" || ! -s "$out/capsules/gemini_panneaux.glb" ]]; then
    echo "[modèles] capsules : génération des intérieurs (Mercury, panneaux de Gemini)"
    python3 "$root/tools/capsules/mercury_poste.py" "$out/capsules" | grep -v 'cockpit :'
    python3 "$root/tools/capsules/gemini_panneaux.py" "$out/capsules"
else
    echo "[modèles] déjà là : intérieurs des capsules"
fi
# Pièces dont le modèle KSP a été retiré (Apollo, Mercury, Gemini, Atlas, Titan, FASA) :
# modèles procéduraux générés aux cotes des JSON, sans ressource externe.
if [[ ! -s "$out/proc/apollo_cm.glb" ]]; then
    echo "[modèles] pièces : génération des modèles procéduraux (tools/parts)"
    python3 "$root/tools/parts/generer.py" | tail -1
else
    echo "[modèles] déjà là : modèles procéduraux des pièces"
fi
# Adaptateur du LM de la Saturn V (SLA) : panneaux articulés, un nœud par panneau.
if [[ ! -s "$out/proc/apollo_sla.glb" ]]; then
    python3 "$root/tools/apollo/sla.py" "$out/proc/apollo_sla.glb" | tail -1
fi

echo "[modèles] prêt (data/models)."

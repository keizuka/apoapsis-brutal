#!/usr/bin/env bash
# Convertit les pièces Bluedog Design Bureau (mod KSP, CC BY-NC-SA 4.0) utilisées par le
# jeu en modèles glTF : data/models/bluedog/<famille>/*.glb, une famille par recette
# tools/bluedog/<famille>.json (Mercury, Redstone…).
#
#   tools/setup_bluedog.sh ~/Downloads/Bluedog_Design_Bureau-v1.14.0.zip [famille…]
#
# Il faut Blender (sans fenêtre) et son extension io_object_mu (lecture des .mu de KSP).
# L'archive n'est pas redistribuée : seuls les modèles convertis vont dans le paquet de
# données, avec l'attribution (data/models/ATTRIBUTION.md).
set -euo pipefail

# DÉPRÉCIÉ depuis le passage du jeu en GPL v3 (2026-11-04) : Bluedog Design
# Bureau est en CC BY-NC-SA 4.0, incompatible avec une distribution GPL.
# Le script est conservé pour référence et refuse de s'exécuter par défaut.
if [[ "${APOAPSIS_ALLOW_NC:-0}" != "1" ]]; then
    echo "setup_bluedog.sh désactivé : assets CC BY-NC-SA, incompatibles GPL." >&2
    echo "Définir APOAPSIS_ALLOW_NC=1 pour passer outre (usage local seulement)." >&2
    exit 1
fi

racine="$(cd "$(dirname "$0")/.." && pwd)"
archive="${1:?archive Bluedog_Design_Bureau-*.zip attendue}"
shift
familles=("$@")
if [[ ${#familles[@]} -eq 0 ]]; then
    for r in "$racine"/tools/bluedog/*.json; do familles+=("$(basename "$r" .json)"); done
fi

tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
for famille in "${familles[@]}"; do
    recette="$racine/tools/bluedog/$famille.json"
    [[ -f "$recette" ]] || { echo "recette absente : $recette" >&2; exit 1; }
    # Dossiers des .mu de la recette (avec leurs .cfg et textures).
    mapfile -t dossiers < <(grep -o '"mu": *"[^"]*"' "$recette" | sed 's/.*"\([^"]*\)"$/\1/' | xargs -n1 dirname | sort -u)
    for d in "${dossiers[@]}"; do
        unzip -oq "$archive" "Gamedata/$d/*" -d "$tmp"
    done
    echo "[bluedog] $famille"
    blender -b --python "$racine/tools/bluedog/convertir.py" -- "$recette" "$tmp/Gamedata" "$racine/data/models/bluedog/$famille" 2>&1 \
        | grep -E '^\[bluedog\]' || true
done
echo "[bluedog] prêt (data/models/bluedog)."

#!/usr/bin/env bash
# Éditeur de planche de poste (Apollo), indépendant du jeu.
#
#   tools/poste.sh              aperçu 3D du poste (csm_essai) + éditeur à gauche
#   tools/poste.sh --plan       plan 2D seul, sans scène
#
# Enregistre dans Apoapsis.Core/Data/cockpit/apollo.json ; « Appliquer au poste 3D »
# reconstruit la planche sans relancer.
set -euo pipefail
racine="$(cd "$(dirname "$0")/.." && pwd)"
cd "$racine"
export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"
export PATH="$DOTNET_ROOT:$PATH"
export APOAPSIS_VUE=poste APOAPSIS_SON=0
export APOAPSIS_PLANCHE=1
# Le poste 3D lit le fichier (et non la copie compilée) : « Appliquer au poste 3D »
# reconstruit donc la planche sans relancer.
export APOAPSIS_POSTE="$racine/Apoapsis.Core/Data/cockpit/apollo.json"
if [[ "${1:-}" == "--plan" ]]; then
    shift
    unset APOAPSIS_VAISSEAU
else
    export APOAPSIS_VAISSEAU="${APOAPSIS_VAISSEAU:-csm_essai}"
    export APOAPSIS_COCKPIT=1
    export APOAPSIS_TETE="${APOAPSIS_TETE:-0,-14}"
fi
exec dotnet run --project Apoapsis.Editor -c Debug "$@"

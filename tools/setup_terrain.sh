#!/usr/bin/env bash
# Relie le relief réel (ETOPO5 / LOLA / MOLA) préparé par le projet Godot.
#
# Le format attendu est celui de ~/Projects/apoapsis/data/<corps>/ :
#   elevation.f32  float32 petit-boutiste, mètres, +90° → -90°, -180° → +180°
#   elevation.json { "width": …, "height": … }
#
# Les données ne sont pas versionnées (37 Mo pour la Terre) : ce script crée des
# liens symboliques dans data/, où le jeu les cherche.
#
#   tools/setup_terrain.sh            # depuis ~/Projects/apoapsis/data
#   APOAPSIS_TERRAIN_SRC=/autre/chemin tools/setup_terrain.sh
set -euo pipefail

root="$(cd "$(dirname "$0")/.." && pwd)"
src="${APOAPSIS_TERRAIN_SRC:-$HOME/Projects/apoapsis/data}"

if [[ ! -d "$src" ]]; then
    echo "source introuvable : $src" >&2
    echo "définis APOAPSIS_TERRAIN_SRC vers le dossier data du projet Godot." >&2
    exit 1
fi

found=0
for body in earth moon mars; do
    f32="$src/$body/elevation.f32"
    json="$src/$body/elevation.json"
    if [[ ! -f "$f32" ]]; then
        echo "[terrain] $body : pas de relief, repli procédural"
        continue
    fi

    mkdir -p "$root/data/$body"
    ln -sfn "$f32" "$root/data/$body/elevation.f32"
    if [[ -f "$json" ]]; then
        ln -sfn "$json" "$root/data/$body/elevation.json"
    else
        echo "[terrain] $body : elevation.json manquant (taille déduite du fichier)"
    fi

    size=$(( $(stat -c%s "$f32") / 4 ))
    echo "[terrain] $body : $size échantillons reliés à $root/data/$body"
    found=1
done

if [[ "$found" == 0 ]]; then
    echo "[terrain] aucun relief relié ; le jeu utilisera du bruit procédural." >&2
    exit 1
fi

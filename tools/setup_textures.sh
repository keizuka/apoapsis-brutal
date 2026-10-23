#!/usr/bin/env bash
# Télécharge les textures d'albédo des corps (équirectangulaires, -180° → +180°).
#
#   data/<corps>/albedo.jpg   vue globale (sphère du raytracer) et terrain
#   data/venus/surface.jpg    sol de Vénus sous les nuages (terrain seulement)
#   data/earth/clouds.jpg     nuages (niveaux de gris), data/earth/night.jpg  lumières des villes
#
# Sources :
#   Terre   NASA Blue Marble (domaine public), reprise du projet Godot
#   Lune    NASA SVS CGI Moon Kit, mosaïque LROC WAC 8k (domaine public)
#   autres  Solar System Scope, d'après NASA/USGS (CC BY 4.0, à créditer)
#
#   tools/setup_textures.sh           # ne retélécharge pas ce qui est déjà là
set -euo pipefail

root="$(cd "$(dirname "$0")/.." && pwd)"
godot="${APOAPSIS_TERRAIN_SRC:-$HOME/Projects/apoapsis/data}"
sss="https://www.solarsystemscope.com/textures/download"
ua="Mozilla/5.0 (apoapsis-brutal setup)"

fetch() { # url destination
    local url="$1" dest="$2"
    if [[ -s "$dest" ]]; then
        echo "[textures] déjà là : ${dest#$root/}"
        return
    fi
    mkdir -p "$(dirname "$dest")"
    echo "[textures] $url"
    curl -fsSL -A "$ua" -o "$dest.part" "$url"
    mv "$dest.part" "$dest"
}

# Terre : Blue Marble 5400×2700 du projet Godot, sinon la version 2k.
mkdir -p "$root/data/earth"
if [[ -f "$godot/earth/albedo.jpg" ]]; then
    ln -sfn "$godot/earth/albedo.jpg" "$root/data/earth/albedo.jpg"
    echo "[textures] earth : lien vers $godot/earth/albedo.jpg"
else
    fetch "$sss/2k_earth_daymap.jpg" "$root/data/earth/albedo.jpg"
fi

# Lune : TIFF 8k de la NASA, converti en JPEG (stb ne lit pas le TIFF).
if [[ ! -s "$root/data/moon/albedo.jpg" ]]; then
    fetch "https://svs.gsfc.nasa.gov/vis/a000000/a004700/a004720/lroc_color_poles_8k.tif" "$root/data/moon/lroc.tif"
    magick "$root/data/moon/lroc.tif" -quality 92 "$root/data/moon/albedo.jpg"
    rm -f "$root/data/moon/lroc.tif"
fi

# Terre : couche nuageuse et lumières des villes la nuit.
fetch "$sss/2k_earth_clouds.jpg" "$root/data/earth/clouds.jpg"
fetch "$sss/2k_earth_nightmap.jpg" "$root/data/earth/night.jpg"

fetch "$sss/8k_mars.jpg" "$root/data/mars/albedo.jpg"
fetch "$sss/2k_sun.jpg" "$root/data/sun/albedo.jpg"
fetch "$sss/2k_mercury.jpg" "$root/data/mercury/albedo.jpg"
fetch "$sss/2k_venus_atmosphere.jpg" "$root/data/venus/albedo.jpg"
fetch "$sss/2k_venus_surface.jpg" "$root/data/venus/surface.jpg"
fetch "$sss/2k_jupiter.jpg" "$root/data/jupiter/albedo.jpg"
fetch "$sss/2k_saturn.jpg" "$root/data/saturn/albedo.jpg"
fetch "$sss/2k_uranus.jpg" "$root/data/uranus/albedo.jpg"
fetch "$sss/2k_neptune.jpg" "$root/data/neptune/albedo.jpg"

echo "[textures] prêt."

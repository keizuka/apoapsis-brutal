#!/usr/bin/env bash
# Fabrique l'archive Linux publiée pour le launcher (voir ~/Projects/launcher).
#
#   tools/publier.sh [version] [--sans-donnees]
#
# Produit build/apoapsis-brutal-<version>-linux.zip, avec :
#   apoapsis.x86_64        l'exécutable (runtime .NET inclus, autonome)
#   shaders/               GLSL compilés au lancement
#   libcspice.so, libyaagc.so
#   data/spice, data/agc   éphémérides et cordes Apollo (si présents)
#   data/<corps>           relief réel ETOPO5/LOLA/MOLA et textures (si présents)
#   licences/              licences des composants redistribués
#
# Le launcher extrait le zip dans <données du launcher>/jeux/<id>/<version>/ et
# lance l'exécutable indiqué par catalogue.json (apoapsis.x86_64).
set -euo pipefail

racine="$(cd "$(dirname "$0")/.." && pwd)"
version="1.0.0"
donnees=1
for arg in "$@"; do
    case "$arg" in
        --sans-donnees) donnees=0 ;;
        -*) echo "Option inconnue : $arg" >&2; exit 1 ;;
        *) version="$arg" ;;
    esac
done

export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"
export PATH="$DOTNET_ROOT:$PATH"

sortie="$racine/build/publish"
archive="$racine/build/apoapsis-brutal-$version-linux.zip"

echo "→ Publication .NET (linux-x64, autonome)…"
rm -rf "$sortie" "$archive"
dotnet publish "$racine/Apoapsis.Editor/Apoapsis.Editor.csproj" \
    -c Release -r linux-x64 --self-contained true -o "$sortie" -v q

# L'apphost porte le nom de l'assemblage ; le catalogue attend « apoapsis.x86_64 ».
mv "$sortie/Apoapsis.Editor" "$sortie/apoapsis.x86_64"
rm -f "$sortie"/*.pdb

if [[ "$donnees" == 1 ]]; then
    echo "→ Données (éphémérides, cordes, relief, textures)…"
    mkdir -p "$sortie/data"
    for dossier in spice agc; do
        if [[ -d "$racine/data/$dossier" ]]; then
            cp -rL "$racine/data/$dossier" "$sortie/data/$dossier"
        else
            echo "   data/$dossier absent (fonctionnalité désactivée au lancement)"
        fi
    done
    for corps in earth moon mars; do
        src="$racine/data/$corps"
        [[ -f "$src/elevation.f32" ]] || { echo "   relief $corps absent (repli procédural)"; continue; }
        mkdir -p "$sortie/data/$corps"
        cp -L "$src/elevation.f32" "$sortie/data/$corps/"
        [[ -f "$src/elevation.json" ]] && cp -L "$src/elevation.json" "$sortie/data/$corps/"
        # Relief fin autour des sites (tools/relief_local.py).
        if compgen -G "$src/local/*.f32" > /dev/null; then
            mkdir -p "$sortie/data/$corps/local"
            cp -L "$src"/local/*.f32 "$src"/local/*.json "$sortie/data/$corps/local/"
        fi
    done
    # Textures des corps (tools/setup_textures.sh).
    for src in "$racine"/data/*/albedo.jpg "$racine"/data/*/surface.jpg "$racine"/data/*/clouds.jpg "$racine"/data/*/night.jpg; do
        [[ -f "$src" ]] || continue
        corps="$(basename "$(dirname "$src")")"
        mkdir -p "$sortie/data/$corps"
        cp -L "$src" "$sortie/data/$corps/"
    done
    # Modèles 3D de la NASA (tools/setup_models.sh) et mods (data/models/<mod>/).
    if compgen -G "$racine/data/models/*.glb" > /dev/null; then
        mkdir -p "$sortie/data/models"
        cp -rL "$racine"/data/models/. "$sortie/data/models/"
    else
        echo "   data/models absent (modèles procéduraux)"
    fi
fi

echo "→ Licences…"
mkdir -p "$sortie/licences"
if [[ -f /usr/share/common-licenses/GPL-2 ]]; then
    cp /usr/share/common-licenses/GPL-2 "$sortie/licences/yaAGC-GPL-2.0.txt"
fi
cat > "$sortie/licences/LISEZMOI.txt" <<'EOF'
Composants redistribués avec Apoapsis (portage BRUTAL)

- CSPICE (NASA/NAIF) : libre de droits, https://naif.jpl.nasa.gov/naif/
- yaAGC / Virtual AGC (agc_engine) : GPL v2, https://github.com/virtualagc/virtualagc
  Le texte de la licence est dans yaAGC-GPL-2.0.txt. Source disponible auprès de
  l'auteur de ce paquet sur demande, et en ligne dans le dépôt ci-dessus.
- Cordes Luminary099 (LM Apollo 11) et Comanche055 (CM) : domaine public (NASA).
- ETOPO5 (Terre), LOLA (Lune), MOLA (Mars) : données publiques (NOAA / NASA).
- Textures : Terre NASA Blue Marble, Lune NASA SVS CGI Moon Kit (LROC), domaine
  public ; Mars, Mercure, Vénus, Soleil et planètes géantes : Solar System Scope
  (https://www.solarsystemscope.com/textures/), CC BY 4.0, d'après NASA/USGS.
- Modèles 3D (navette, réservoir externe, propulseurs, VAB, table de lancement mobile,
  transporteur, Saturn V, module lunaire) : NASA 3D Resources, sans droits d'auteur
  (https://github.com/nasa/NASA-3D-Resources), décompressés avec gltf-transform.
- .NET, BRUTAL, GLFW, shaderc : licences respectives (MIT / Apache / zlib).
EOF

echo "→ Archive…"
(cd "$sortie" && zip -qr9 "$archive" .)
echo "Prêt : $archive ($(du -h "$archive" | cut -f1))"
echo "Taille décompressée : $(du -sh "$sortie" | cut -f1)"
echo
echo "Publication (à faire depuis le dépôt du launcher) :"
echo "  gh release create apoapsis-brutal-v$version '$archive' \\"
echo "      --repo keizuka/launcher --title 'Apoapsis (BRUTAL) $version' --notes '…'"

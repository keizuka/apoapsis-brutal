#!/usr/bin/env bash
# Fabrique l'archive Linux publiée pour le launcher (voir ~/Projects/launcher).
#
#   tools/publier.sh [version] [--complet] [--donnees] [--windows] [--sans-verif]
#
# Avant de publier : les tests (dotnet test) et la vérification visuelle
# (tools/verif_captures.sh) doivent passer. Une vue qui a changé exprès se valide avec
# tools/verif_captures.sh --reference ; --sans-verif saute ces contrôles.
#
# Produit build/apoapsis-brutal-<version>-linux.zip, avec :
#   apoapsis.x86_64        l'exécutable (runtime .NET inclus, autonome)
#   shaders/               GLSL compilés au lancement
#   libcspice.so, libyaagc.so
#   licences/              licences des composants redistribués
# --windows : build/apoapsis-brutal-<version>-windows.zip (apoapsis.exe, cspice.dll,
# yaagc.dll ; natifs croisés par tools/setup_windows.sh), dans build/publish-windows.
#
# Les données (≈ 365 Mo compressées : éphémérides, cordes Apollo, relief, textures, modèles 3D)
# vont dans un paquet à part, build/apoapsis-brutal-donnees-<N>.zip (N = DataPack.Version),
# publié une seule fois : le jeu le télécharge au premier lancement dans
# ~/.local/share/apoapsis-brutal/data, partagé par toutes les versions. Il n'est refait
# que s'il manque (ou avec --donnees) ; on incrémente DataPack.Version quand les données
# changent. --complet met en plus les données dans l'archive du jeu (jeu hors ligne).
#
# Le launcher extrait le zip dans <données du launcher>/jeux/<id>/<version>/ et
# lance l'exécutable indiqué par catalogue.json (apoapsis.x86_64).
set -euo pipefail

racine="$(cd "$(dirname "$0")/.." && pwd)"
version="1.0.0"
complet=0
refaire_donnees=0
windows=0
verifier=1
for arg in "$@"; do
    case "$arg" in
        --complet) complet=1 ;;
        --donnees) refaire_donnees=1 ;;
        --windows) windows=1 ;;
        --sans-verif) verifier=0 ;;
        --sans-donnees) ;; # ancien réglage : c'est maintenant le comportement par défaut
        -*) echo "Option inconnue : $arg" >&2; exit 1 ;;
        *) version="$arg" ;;
    esac
done

export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"
export PATH="$DOTNET_ROOT:$PATH"

if [[ "$verifier" == 1 ]]; then
    echo "→ Tests…"
    if ! dotnet test "$racine/Apoapsis.Tests" -v q -nologo > "$racine/build/tests.log" 2>&1; then
        grep -E "Failed |Error Message" -A2 "$racine/build/tests.log" | head -30
        echo "Tests en échec (build/tests.log) : publication annulée." >&2
        exit 1
    fi
    tail -1 "$racine/build/tests.log"
    echo "→ Vérification des captures…"
    if ! "$racine/tools/verif_captures.sh"; then
        echo "Des vues ont changé : regarder build/captures/, puis tools/verif_captures.sh --reference" >&2
        echo "si c'est voulu (ou --sans-verif). Publication annulée." >&2
        exit 1
    fi
fi

if [[ "$windows" == 1 ]]; then
    rid=win-x64
    sortie="$racine/build/publish-windows"
    archive="$racine/build/apoapsis-brutal-$version-windows.zip"
    for dll in cspice yaagc; do
        [[ -f "$racine/native/win-x64/$dll.dll" ]] || { echo "native/win-x64/$dll.dll absent : tools/setup_windows.sh" >&2; exit 1; }
    done
else
    rid=linux-x64
    sortie="$racine/build/publish"
    archive="$racine/build/apoapsis-brutal-$version-linux.zip"
fi

echo "→ Publication .NET ($rid, autonome)…"
rm -rf "$sortie" "$archive"
dotnet publish "$racine/Apoapsis.Editor/Apoapsis.Editor.csproj" \
    -c Release -r "$rid" --self-contained true -o "$sortie" -v q

# L'apphost porte le nom de l'assemblage ; le catalogue attend « apoapsis.x86_64 » (Linux)
# et « apoapsis.exe » (Windows).
if [[ "$windows" == 1 ]]; then
    mv "$sortie/Apoapsis.Editor.exe" "$sortie/apoapsis.exe"
    rm -f "$sortie"/*.so # copiés par les projets Spice et Agc (natifs Linux)
else
    mv "$sortie/Apoapsis.Editor" "$sortie/apoapsis.x86_64"
fi
rm -f "$sortie"/*.pdb

# Copie les données du dépôt dans le dossier $1 (qui joue le rôle de data/).
copier_donnees() {
    local dest="$1"
    mkdir -p "$dest"
    for dossier in spice agc music; do
        if [[ -d "$racine/data/$dossier" ]]; then
            cp -rL "$racine/data/$dossier" "$dest/$dossier"
        else
            echo "   data/$dossier absent (fonctionnalité désactivée au lancement)"
        fi
    done
    for corps in earth moon mars; do
        src="$racine/data/$corps"
        [[ -f "$src/elevation.f32" ]] || { echo "   relief $corps absent (repli procédural)"; continue; }
        mkdir -p "$dest/$corps"
        cp -L "$src/elevation.f32" "$dest/$corps/"
        [[ -f "$src/elevation.json" ]] && cp -L "$src/elevation.json" "$dest/$corps/"
        # Relief fin autour des sites (tools/relief_local.py).
        if compgen -G "$src/local/*.f32" > /dev/null; then
            mkdir -p "$dest/$corps/local"
            cp -L "$src"/local/*.f32 "$src"/local/*.json "$dest/$corps/local/"
        fi
    done
    # Textures des corps (tools/setup_textures.sh).
    for src in "$racine"/data/*/albedo.jpg "$racine"/data/*/surface.jpg "$racine"/data/*/clouds.jpg "$racine"/data/*/night.jpg; do
        [[ -f "$src" ]] || continue
        corps="$(basename "$(dirname "$src")")"
        mkdir -p "$dest/$corps"
        cp -L "$src" "$dest/$corps/"
    done
    # Modèles 3D de la NASA (tools/setup_models.sh) et mods (data/models/<mod>/).
    if compgen -G "$racine/data/models/*.glb" > /dev/null; then
        mkdir -p "$dest/models"
        cp -rL "$racine"/data/models/. "$dest/models/"
    else
        echo "   data/models absent (modèles procéduraux)"
    fi
}

# Paquet de données partagé (seulement s'il manque pour cette version des données).
version_donnees="$(sed -n 's/.*public const int Version = \([0-9]*\);.*/\1/p' "$racine/Apoapsis.Game/DataPack.cs")"
paquet="$racine/build/apoapsis-brutal-donnees-$version_donnees.zip"
if [[ "$refaire_donnees" == 1 || ! -f "$paquet" ]]; then
    echo "→ Paquet de données $version_donnees (éphémérides, cordes, relief, textures, modèles)…"
    temp_donnees="$racine/build/donnees-$version_donnees"
    rm -rf "$temp_donnees" "$paquet"
    copier_donnees "$temp_donnees"
    (cd "$temp_donnees" && zip -qr9 "$paquet" .)
    rm -rf "$temp_donnees"
    nouveau_paquet=1
else
    nouveau_paquet=0
fi

if [[ "$complet" == 1 ]]; then
    echo "→ Données incluses dans l'archive du jeu (--complet)…"
    copier_donnees "$sortie/data"
fi

echo "→ Licences…"
mkdir -p "$sortie/licences"
cp "$racine/LICENSE" "$sortie/licences/LICENSE.txt"
if [[ -f "$racine/ATTRIBUTION.md" ]]; then
    cp "$racine/ATTRIBUTION.md" "$sortie/licences/ATTRIBUTION.md"
else
    echo "   ATTRIBUTION.md absent : archive sans attributions de modèles." >&2
fi
cat > "$sortie/licences/LISEZMOI.txt" <<'EOF'
Apoapsis (portage BRUTAL) — licences

- Code du jeu : GNU GPL v3 ou ultérieure. Texte complet dans LICENSE.txt.
  Source : ce dépôt. La GPL s'applique à l'ensemble lié, yaAGC compris.

- CSPICE (NASA/NAIF) : libre de droits, https://naif.jpl.nasa.gov/naif/
- yaAGC / Virtual AGC (agc_engine) : GPL v2 ou ultérieure,
  https://github.com/virtualagc/virtualagc — compilé dans libyaagc.so.
- Cordes Luminary099 (LM Apollo 11) et Comanche055 (CM) : domaine public (NASA).
- ETOPO5 (Terre), LOLA (Lune), MOLA (Mars) : données publiques (NOAA / NASA).
- Textures : Terre NASA Blue Marble, Lune NASA SVS CGI Moon Kit (LROC), domaine
  public ; Mars, Mercure, Vénus, Soleil et planètes géantes : Solar System Scope
  (https://www.solarsystemscope.com/textures/), CC BY 4.0, d'après NASA/USGS.
- Modèles 3D (navette, réservoir externe, propulseurs, VAB, table de lancement mobile,
  transporteur) : NASA 3D Resources, sans droits d'auteur
  (https://github.com/nasa/NASA-3D-Resources), décompressés avec gltf-transform.
- Orbiteur de la navette : Space Shuttle Discovery (OV-103), numérisation 3D du
  Smithsonian National Air and Space Museum, domaine public (CC0),
  https://3d.si.edu/object/3d/orbiter-space-shuttle-ov-103-discovery:d8c636ce-4ebc-11ea-b77f-2e728ce88125
- Poste intérieur du module de commande Apollo (Columbia, Apollo 11) : numérisation
  3D du Smithsonian National Air and Space Museum, domaine public (CC0),
  https://3d.si.edu/object/3d/command-module-apollo-11:d8c63e8a-4ebc-11ea-b77f-2e728ce88125
- Capsule Mercury Friendship 7 : coque « Mercury Redstone mr-1a Capsule » de TomasLA
  (Sketchfab), CC BY 4.0, modifiée ; poste intérieur généré par le projet.
- Saturn V : devPilot (Sketchfab), CC BY 4.0 ; module lunaire Apollo : NINATOR
  (Sketchfab), CC BY 4.0 ; scaphandre d'astronaute : hl_models (Sketchfab),
  CC BY 4.0 — modèles convertis et mis à l'échelle (voir ATTRIBUTION.md).
- Visiteur du centre spatial (personnage Ch33) : Mixamo (Adobe), utilisable dans un jeu
  selon les conditions de Mixamo ; converti sans animation (tools/convertir_pieton.py).
- Poste de pilotage de la navette, intérieurs des capsules, poste du module lunaire :
  générés par le projet (aucune donnée externe ; poste du LM d'après les manuels Grumman
  du domaine public).
- Feuilles isolantes du LM : ambientCG (Foil002, Foil003), CC0.
- .NET, BRUTAL, GLFW, shaderc : licences respectives (MIT / Apache / zlib).

Assets retirés le 2026-11-04 (incompatibles GPL) : Bluedog Design Bureau
(CC BY-NC-SA 4.0) et FASA (sans licence vérifiable). Les pièces concernées
utilisent leur modèle procédural.
EOF

echo "→ Archive…"
(cd "$sortie" && zip -qr9 "$archive" .)
echo "Prêt : $archive ($(du -h "$archive" | cut -f1))"
echo "Taille décompressée : $(du -sh "$sortie" | cut -f1)"
echo "Paquet de données : $paquet ($(du -h "$paquet" | cut -f1))"
echo
echo "Publication (à faire depuis le dépôt du launcher) :"
if [[ "$nouveau_paquet" == 1 ]] && ! gh release view "apoapsis-brutal-donnees-v$version_donnees" --repo keizuka/launcher > /dev/null 2>&1; then
    echo "  gh release create apoapsis-brutal-donnees-v$version_donnees '$paquet' \\"
    echo "      --repo keizuka/launcher --title 'Apoapsis (BRUTAL) : données $version_donnees' --latest=false --notes '…'"
fi
echo "  gh release create apoapsis-brutal-v$version '$archive' [archive -windows.zip] \\"
echo "      --repo keizuka/launcher --title 'Apoapsis (BRUTAL) $version' --notes '…'"

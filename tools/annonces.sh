#!/bin/sh
# Enregistre les annonces de la salle de contrôle (Apoapsis.Game/Callouts.cs) avec espeak-ng :
# une voix française par annonce, en WAV mono 22 kHz, dans Apoapsis.Editor/Annonces (ressources
# embarquées : Windows les a aussi). À relancer quand on ajoute ou change une annonce.
set -e
cd "$(dirname "$0")/.."
out=Apoapsis.Editor/Annonces
mkdir -p "$out"
grep -o '("[a-z_]*", "[^"]*")' Apoapsis.Game/Callouts.cs | while IFS= read -r line; do
    id=$(printf '%s' "$line" | sed 's/^("\([a-z_]*\)".*/\1/')
    text=$(printf '%s' "$line" | sed 's/^("[a-z_]*", "\(.*\)")$/\1/')
    espeak-ng -v fr+m3 -s 165 -p 38 -a 160 -w "$out/$id.wav" "$text"
    echo "$id : $text"
done

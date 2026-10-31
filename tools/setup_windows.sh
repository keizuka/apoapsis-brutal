#!/usr/bin/env bash
# Bibliothèques natives pour Windows, par compilation croisée (zig cc, installé via mise) :
#   native/win-x64/cspice.dll   CSPICE depuis les sources Windows de la NAIF (SpiceInt 32 bits)
#   native/win-x64/yaagc.dll    émulateur yaAGC + native/agc/agc_bridge.c
# Les sources de yaAGC viennent de tools/setup_agc.sh (à lancer d'abord).
# Rien de tout ça n'est versionné. Ensuite : tools/publier.sh <version> --windows.
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
build="$root/native/build/win"
vagc="$root/native/build/virtualagc"
mkdir -p "$build" "$root/native/win-x64"

zig="$(mise which zig --tool zig@0.15.2 2>/dev/null || true)"
if [[ -z "$zig" ]]; then
	mise install -q zig@0.15.2
	zig="$(mise which zig --tool zig@0.15.2)"
fi
cc=("$zig" cc -target x86_64-windows-gnu)

# CSPICE : paquet Windows de la NAIF (mêmes sources, en-têtes réglés pour Windows 64 bits).
if [[ ! -d "$build/cspice" ]]; then
	(cd "$build" && curl -sSLO https://naif.jpl.nasa.gov/pub/naif/toolkit//C/PC_Windows_VisualC_64bit/packages/cspice.zip \
		&& unzip -q cspice.zip && rm cspice.zip)
fi
obj="$build/cspice/obj"
mkdir -p "$obj"
flags=(-c -O2 -w -std=gnu89 -Wno-implicit-int -Wno-implicit-function-declaration -Wno-int-conversion
	-D_COMPLEX_DEFINED -DMSDOS -DOMIT_BLANK_CC -DNON_ANSI_STDIO -I"$build/cspice/include")
echo "→ CSPICE ($(ls "$build"/cspice/src/cspice/*.c | wc -l) fichiers)…"
ls "$build"/cspice/src/cspice/*.c | xargs -P "$(nproc)" -I{} sh -c '
	o="'"$obj"'/$(basename "{}").o"
	[ -f "$o" ] || "$0" "$@" "{}" -o "$o"' "${cc[@]}" "${flags[@]}"
ls "$obj"/*.o > "$build/objs.txt"
"${cc[@]}" -shared -o "$root/native/win-x64/cspice.dll" @"$build/objs.txt" -Wl,--export-all-symbols

echo "→ yaAGC…"
[[ -d "$vagc" ]] || { echo "Sources yaAGC absentes : lancer tools/setup_agc.sh d'abord" >&2; exit 1; }
"${cc[@]}" -shared -O2 -w -DNVER='"apoapsis"' -I"$vagc/yaAGC" -o "$root/native/win-x64/yaagc.dll" \
	"$root/native/agc/agc_bridge.c" "$vagc/yaAGC/agc_engine.c" "$vagc/yaAGC/agc_engine_init.c" \
	"$vagc/yaAGC/agc_utilities.c" -lws2_32 -Wl,--export-all-symbols
rm -f "$root"/native/win-x64/*.lib "$root"/native/win-x64/*.pdb
echo "Windows prêt : $root/native/win-x64/"

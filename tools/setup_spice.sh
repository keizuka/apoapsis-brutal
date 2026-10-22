#!/usr/bin/env bash
# Compile CSPICE (NASA/NAIF) en bibliothèque partagée et récupère les noyaux.
#   native/linux-x64/libcspice.so   (chargée par Apoapsis.Spice via [LibraryImport])
#   data/spice/*.bsp|tpc|tls        (noyaux génériques NAIF)
# Rien de tout ça n'est versionné.
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
build="$root/native/build"
mkdir -p "$build" "$root/native/linux-x64" "$root/data/spice"

if [ ! -f "$build/cspice/lib/cspice.a" ]; then
	cd "$build"
	curl -sSLO https://naif.jpl.nasa.gov/pub/naif/toolkit//C/PC_Linux_GCC_64bit/packages/cspice.tar.Z
	gzip -dc cspice.tar.Z | tar xf - && rm cspice.tar.Z
fi
# L'archive NAIF est compilée en -fPIC : on la ré-emballe telle quelle en .so.
gcc -shared -o "$root/native/linux-x64/libcspice.so" \
	-Wl,--whole-archive "$build/cspice/lib/cspice.a" -Wl,--no-whole-archive -lm

cd "$root/data/spice"
for f in lsk/naif0012.tls pck/pck00011.tpc pck/gm_de440.tpc spk/planets/de440s.bsp; do
	[ -f "$(basename "$f")" ] || curl -sSLO "https://naif.jpl.nasa.gov/pub/naif/generic_kernels/$f"
done
echo "CSPICE prêt : $root/native/linux-x64/libcspice.so"

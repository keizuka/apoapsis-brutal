#!/usr/bin/env bash
# Virtual AGC (ordinateur de guidage Apollo) :
#   native/linux-x64/libyaagc.so   émulateur yaAGC + native/agc/agc_bridge.c
#   data/agc/Luminary099.bin       logiciel du LM d'Apollo 11
#   data/agc/Comanche055.bin       logiciel du CM d'Apollo 11
# Sources : https://github.com/virtualagc/virtualagc (clone partiel).
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
build="$root/native/build"
vagc="$build/virtualagc"
mkdir -p "$build" "$root/native/linux-x64" "$root/data/agc"

if [ ! -d "$vagc" ]; then
	git clone -q --depth 1 --filter=blob:none --sparse https://github.com/virtualagc/virtualagc.git "$vagc"
	git -C "$vagc" sparse-checkout set yaAGC yaYUL Luminary099 Comanche055
fi

# Émulateur : le cœur seul (pas de sockets, de débogueur ni de CLI).
gcc -shared -fPIC -O2 -w -fvisibility=hidden -DNVER='"apoapsis"' -I"$vagc/yaAGC" \
	-o "$root/native/linux-x64/libyaagc.so" \
	"$root/native/agc/agc_bridge.c" "$vagc/yaAGC/agc_engine.c" \
	"$vagc/yaAGC/agc_engine_init.c" "$vagc/yaAGC/agc_utilities.c" -lm

# Assembleur yaYUL, puis les cordes.
gcc -O2 -w -DNVER='"apoapsis"' -o "$build/yaYUL" "$vagc"/yaYUL/*.c -lm
for rope in Luminary099 Comanche055; do
	(cd "$vagc/$rope" && "$build/yaYUL" --force MAIN.agc > "$build/$rope.lst" 2>&1) || true
	grep -q "Fatal errors:  0" "$build/$rope.lst" || { echo "Échec d'assemblage : $build/$rope.lst"; exit 1; }
	cp "$vagc/$rope/MAIN.agc.bin" "$root/data/agc/$rope.bin"
done
echo "AGC prêt : $root/native/linux-x64/libyaagc.so, $root/data/agc/"

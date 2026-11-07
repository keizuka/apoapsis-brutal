#!/usr/bin/env python3
"""Table des commandes du poste Apollo MDC pour le jeu, d'après les panneaux du projet
apollo_cm_mdc (data/panels/P*.json) : nombre de positions, libellés haut/bas, cache.

    python3 tools/apollo/interrupteurs.py [~/Projects/apollo_cm_mdc]

Écrit Apoapsis.Core/Data/switches/apollo_mdc.json : { "P1.SC_CONT": {"pos": 2, "up": "CMC",
"down": "SCS"}, …, "P1.THRUST_ON": {"kind": "button"} }. Les nœuds du modèle s'appellent
<nom>.Lever, <nom>.Cover (cache) et <nom>.Button.
"""
import glob
import json
import os
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
src = Path(sys.argv[1] if len(sys.argv) > 1 else os.path.expanduser("~/Projects/apollo_cm_mdc"))
table = {}
for f in sorted(glob.glob(str(src / "data" / "panels" / "P*.json"))):
    panel = Path(f).stem
    for it in json.load(open(f)).get("items", []):
        name = "%s.%s" % (panel, it["id"])
        if it.get("type") == "toggle":
            e = {"pos": it.get("pos", 2)}
            if it.get("label"):
                e["up"] = it["label"]
            if it.get("down"):
                e["down"] = it["down"]
            if it.get("guard") == "cover":
                e["guard"] = True
            table[name] = e
        elif it.get("type") == "pushbutton":
            table[name] = {"kind": "button"}
out = ROOT / "Apoapsis.Core" / "Data" / "switches" / "apollo_mdc.json"
out.write_text(json.dumps(table, ensure_ascii=False, indent=1, sort_keys=True) + "\n", encoding="utf-8")
print(out, len(table))

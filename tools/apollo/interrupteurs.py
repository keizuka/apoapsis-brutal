#!/usr/bin/env python3
"""Table des commandes du poste Apollo MDC pour le jeu, d'après les panneaux du projet
apollo_cm_mdc (data/panels/P*.json) : nombre de positions, libellés haut/bas, cache.

    python3 tools/apollo/interrupteurs.py [projet] [table] [motif]
    python3 tools/apollo/interrupteurs.py                       # apollo_cm_mdc -> apollo_mdc
    python3 tools/apollo/interrupteurs.py ~/Projects/mercury_cockpit mercury_ma6 "*.json"
    python3 tools/apollo/interrupteurs.py ~/Projects/lm_cockpit apollo_lm

Écrit Apoapsis.Core/Data/switches/<table>.json : { "P1.SC_CONT": {"pos": 2, "up": "CMC",
"down": "SCS"}, …, "P1.THRUST_ON": {"kind": "button"}, "LEFT.DECOMPRESS": {"kind": "handle"},
"LEFT.LANDING_BAG_MODE": {"kind": "slide", "pos": 3} }. Les nœuds du modèle s'appellent
<nom>.Lever, <nom>.Cover (cache), <nom>.Button, <nom>.Handle (poignée en T), <nom>.Slider et
<nom>.Knob (sélecteur rotatif, « kind »: « rotary », crans nommés « labels », « angles »
optionnels en degrés, sinon 40° par cran autour du haut).
"""
import glob
import json
import os
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
src = Path(sys.argv[1] if len(sys.argv) > 1 else os.path.expanduser("~/Projects/apollo_cm_mdc"))
table_name = sys.argv[2] if len(sys.argv) > 2 else "apollo_mdc"
pattern = sys.argv[3] if len(sys.argv) > 3 else "P*.json"
table = {}
for f in sorted(glob.glob(str(src / "data" / "panels" / pattern))):
    panel = Path(f).stem
    data = json.load(open(f))
    k_in = data.get("px", {}).get("k", 1.0)            # pouces par unité du relevé
    for it in data.get("items", []):
        name = "%s.%s" % (panel, it["id"])
        if it.get("type") == "toggle":
            e = {"pos": it.get("pos", 2)}
            if it.get("label") or it.get("up"):
                e["up"] = it.get("label") or it["up"]
            if it.get("down"):
                e["down"] = it["down"]
            if it.get("guard") == "cover":
                e["guard"] = True
            table[name] = e
        elif it.get("type") in ("pushbutton", "pushbutton_round"):
            table[name] = {"kind": "button"}
        elif it.get("type") in ("t_handle", "abort_handle"):
            table[name] = {"kind": "handle"}
        elif it.get("type") == "thumb_lever":              # Gemini : leviers de l'IVI, au milieu au départ
            e = {"pos": it.get("pos", 3), "center": True}
            if it.get("up"):
                e["up"] = it["up"]
            if it.get("down"):
                e["down"] = it["down"]
            table[name] = e
        elif it.get("type") == "rotary" and it.get("positions"):    # sélecteur à crans nommés (<nom>.Knob)
            table[name] = {"kind": "rotary", "pos": len(it["positions"]), "state": it.get("state", 0),
                           "labels": it["positions"]}
            if it.get("angles"):                               # crans irréguliers (degrés, horaire)
                table[name]["angles"] = it["angles"]
        elif it.get("type") == "slide":
            w, h = it["size"]
            pos = it.get("pos", 2)
            table[name] = {"kind": "slide", "pos": pos, "state": it.get("state", 0),
                           "travel": round((w - h) * k_in * 0.0254 / max(pos - 1, 1), 5)}   # m par cran
out = ROOT / "Apoapsis.Core" / "Data" / "switches" / (table_name + ".json")
out.write_text(json.dumps(table, ensure_ascii=False, indent=1, sort_keys=True) + "\n", encoding="utf-8")
print(out, len(table))

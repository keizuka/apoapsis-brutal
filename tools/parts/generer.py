#!/usr/bin/env python3
"""Génère les modèles 3D des pièces dont le fichier d'origine a été retiré.

Les 182 pièces qui pointaient vers les modèles Bluedog (CC BY-NC-SA) ou FASA
(sans licence) reçoivent un modèle procédural aux cotes exactes du JSON, écrit
dans data/models/proc/<id>.glb, et le bloc "model" de la pièce est réécrit.
Aucun asset externe : tout est produit par ce script, sous GPL v3.

    tools/parts/generer.py            génère (écrase) les modèles et met à jour les JSON
    tools/parts/generer.py --list     affiche seulement le classement des pièces
    tools/parts/generer.py --force    régénère aussi les pièces déjà remplacées
"""
import argparse
import json
import re
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

import archetypes as A  # noqa: E402
import textures_apollo as TX  # noqa: E402
from glb import Material  # noqa: E402
from kit import (BLACK, DARK, GOLD, GREY, MLI, SILVER, STEEL, TITANE, WHITE,
                 Kit, matte, metal, paint)  # noqa: E402

# Pièces dont la coque reçoit une planche peinte (dépliage cylindrique de kit.py).
ATLAS = {"apollo_cm": TX.capsule_atlas, "apollo_sm": TX.service_atlas}

ROOT = Path(__file__).resolve().parents[2]
PARTS = ROOT / "Apoapsis.Core" / "Data" / "parts"
MODELS = ROOT / "data" / "models"
OUT = MODELS / "proc"


def mods(p):
    return [m.get("type", "") for m in p.get("modules", [])]


def is_missing(p):
    m = p.get("model") or {}
    files = [f.strip() for f in str(m.get("file", "")).split(";") if f.strip()]
    if not files:
        return False
    return any(("bluedog" in f or "fasa" in f or f.startswith("apollo_new/ksp_"))
               and not (MODELS / f).exists() for f in files)


# Pièces dont l'identifiant ne suffit pas : archétype imposé.
OVERRIDES = {
    "apollo_sm": ("service", {}),
    "atlas_conique": ("tank", {}),
    "mercury_nez": ("nosecanister", {}),
    "fasa_fasaagena_engine_fp": ("equipment", {}),
    "fasa_fasaagenaprobe": ("tank", {}),
    "fasa_fasaapollodecsv5m": ("decoupler", {}),
    "fasa_fasageminibiggwhite": ("capsule", {"family": "gemini", "docking": False, "lander": False}),
    "fasa_fasageminibiggdock": ("capsule", {"family": "gemini", "docking": True, "lander": False}),
    "fasa_fasageminipod2rcs": ("rcs", {}),
    "fasa_fasageminipodlight": ("rcs", {}),
    "fasa_fasageminilfecentartwin": ("engine", {}),
    "fasa_fasageminimolsci": ("science", {}),
    "fasa_fasageminisasrcs": ("rcs", {}),
    "fasa_fasageminiutilitypack": ("equipment", {}),
    "fasa_fasageminiutilitysasrcs": ("rcs", {}),
    "fasa_fasamercuryredstonefin": ("fin", {}),
    "fasa_fasamercuryatlasvernierengine": ("engine", {}),
    "fasa_fasamercruycap2": ("capsule", {"family": "mercury", "docking": False, "lander": False}),
    "fasa_fasapioneerprobe": ("probe_bus", {}),
    "fasa_fasastrs1bwing": ("fin", {}),
    "fasa_fasaumbilicaltower": ("umbilical", {}),
    "fasa_mercury_eng": ("engine", {}),
    "fasa_mercury_lfeng": ("engine", {}),
    "fasa_mercury_rcs_short": ("rcs", {}),
    "fasa_winggemini": ("fin", {}),
    "fasa_winggeminicontsurf": ("fin", {}),
    "fasa_winggeminifp": ("equipment", {}),
    "fasa_winggeminifpcontsurf": ("fin", {}),
    "gemini_bouclier": ("heatshield", {}),
    "mercury_bouclier": ("heatshield", {}),
    "gemini_equipement": ("equipment", {}),
    "gemini_retro": ("equipment", {}),
    "mercury_retro": ("equipment", {}),
    "mercury_tour": ("les", {}),
    "fasa_fasagemininosecone2cap": ("plate", {}),
}


def classify(p):
    """(archétype, options) d'après l'identifiant et les modules de la pièce."""
    i = p["id"]
    ms = mods(p)
    opt = {}
    if i in OVERRIDES:
        return OVERRIDES[i]

    if "launchtower" in i:
        return "launch_tower", opt
    if "launchclamp" in i:
        return "launch_clamp", opt
    if "float" in i:
        return "float_ring", opt
    if "plate" in i:
        return "plate", opt
    if "fairing" in i or "coiffe" in i:
        return "fairing", opt
    if "nosecone" in i or i.endswith("_nez"):
        return "nosecone", opt
    if i.endswith("les") or "_les" in i:
        return "les", opt
    if "apolloiu" in i or i.endswith("_iu"):
        return "iu", opt
    if "solar" in i:
        return "solar", opt
    if "antenna" in i or i.endswith("ant") or "antenne" in i:
        return "antenna", opt
    if "docking" in i or i.endswith("dock") or "dockext" in i:
        return "docking", opt
    if "lander_leg" in i or "landerleg" in i or "leg_part" in i:
        return "leg", opt
    if "lander_pod" in i or "landerpod" in i:
        return "capsule", {"lander": True}
    if "parachute" in i or "chute" in i:
        return "canister", opt

    if "srb" in i or ("engine" in ms and "tank" in ms and "decoupler" not in ms
                      and "command" not in ms):
        return "booster", opt
    if "engine" in ms:
        return "engine", opt
    if "decoupler" in ms:
        return "decoupler", opt
    if "cockpit" in ms:
        family = "mercury" if "mercury" in i else "gemini" if "gemini" in i else "apollo"
        return "capsule", {"family": family, "docking": "dock" in i,
                           "lander": "lander" in i}
    if "docking_port" in ms:
        return "docking", opt
    if "solar" in ms:
        return "solar", opt
    if "antenna" in ms:
        return "antenna", opt
    if "science" in ms and "command" not in ms:
        return "science", opt
    if "rcs" in ms and "tank" not in ms and "command" not in ms:
        return "rcs", opt
    if "explorerlft" in i:
        return "tank", opt
    if "explorerprobe" in i or "pioneerprobe" in i or "subsat" in i:
        return "probe_bus", opt
    if "molequip" in i and "cap" in i:
        return "decoupler", opt
    if "molequip" in i:
        return "tank", opt
    if "molsci" in i:
        return "science", opt
    if "tank" in ms:
        return "tank", opt
    return "tank", opt


def style_of(p):
    i = p["id"]
    white_variant = "white" in i
    if "mercury" in i:
        body = WHITE if "redstone" in i else SILVER
        accent = BLACK
        met = STEEL
    elif "redstone" in i:
        body, accent, met = WHITE, BLACK, STEEL
    elif "atlas" in i:
        body, accent, met = SILVER, BLACK, STEEL
    elif "titan" in i:
        body, accent, met = metal((0.56, 0.57, 0.60)), BLACK, TITANE
    elif "gemini" in i or "agena" in i:
        body, accent, met = (WHITE if white_variant else paint((0.75, 0.76, 0.78))), BLACK, TITANE
    elif "apollo" in i or "saturn" in i or "fasaapall" in i:
        body, accent, met = WHITE, BLACK, STEEL
    elif "explorer" in i or "pioneer" in i or "subsat" in i:
        body, accent, met = MLI, SILVER, SILVER
    else:
        c = p.get("color") or [0.82, 0.82, 0.8]
        body = paint(tuple(c))
        accent = matte(tuple(x * 0.30 for x in c))
        met = STEEL if sum(c) > 2.0 else metal((0.45, 0.46, 0.48))
    return {"body": body, "accent": accent, "metal": met,
            "trim": metal((0.70, 0.71, 0.73), roughness=0.5),
            "line": matte((0.42, 0.42, 0.44))}


BUILDERS = {
    "tank": A.tank,
    "plate": A.plate,
    "iu": A.instrument_unit,
    "engine": A.engine,
    "booster": A.booster,
    "capsule": A.capsule,
    "decoupler": A.decoupler,
    "fairing": A.fairing,
    "nosecone": A.nosecone,
    "towerbase": A.towerbase,
    "nosecanister": A.nosecanister,
    "solar": A.solar,
    "antenna": A.antenna,
    "rcs": A.rcs,
    "docking": A.docking,
    "science": A.science,
    "canister": A.canister,
    "float_ring": A.float_ring,
    "les": A.les,
    "launch_clamp": A.launch_clamp,
    "launch_tower": A.launch_tower,
    "leg": A.landing_leg,
    "probe_bus": A.probe_bus,
    "service": A.service_module,
    "heatshield": A.heatshield,
    "equipment": A.equipment,
    "fin": A.fin,
    "umbilical": A.umbilical,
}


def new_model_block(part_id, indent):
    obj = {"file": f"proc/{part_id}.glb", "scale": 1.0,
           "axes": ["X", "Y", "Z"], "offset": [0.0, 0.0, 0.0]}
    text = json.dumps(obj, ensure_ascii=False)
    # Même style d'indentation que le fichier d'origine.
    if indent == "\t":
        return text.replace('", "', '",\n\t\t"').replace('{"', '{\n\t\t"').replace('}}', '\n\t}')
    return text


def clean_description(text):
    """Retire les crédits de modèles KSP et les références à Kerbin."""
    text = text.replace(" (FASA)", "")
    parts = re.split(r"(?<=\.)\s+", text)
    parts = [p for p in parts if not re.search(r"Bluedog|FASA", p, re.I)]
    text = " ".join(parts)
    text = text.replace("non-Kerbin origin", "unknown origin")
    text = text.replace("Kerbin", "Earth").replace("kerbin", "Earth")
    text = text.replace("Kerbals", "astronauts").replace("Kerbal", "astronaut")
    text = text.replace("kerbals", "astronauts").replace("kerbal", "astronaut")
    return re.sub(r"\s{2,}", " ", text).strip()


def rewrite_json(path, part, kind):
    """Réécrit le bloc « model » et nettoie la description, sans toucher au reste."""
    raw = path.read_text(encoding="utf-8")
    data = json.loads(raw)
    data["model"] = {"file": f"proc/{part['id']}.glb", "scale": 1.0,
                     "axes": ["X", "Y", "Z"], "offset": [0.0, 0.0, 0.0]}
    data["description"] = clean_description(data.get("description", ""))

    indent = "\t" if "\n\t\"" in raw else 1
    text = json.dumps(data, ensure_ascii=False, indent=indent)
    path.write_text(text + "\n", encoding="utf-8")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--list", action="store_true")
    ap.add_argument("--force", action="store_true")
    ap.add_argument("--only", default="")
    args = ap.parse_args()

    parts = []
    for path in sorted(PARTS.glob("*.json")):
        p = json.loads(path.read_text(encoding="utf-8"))
        if args.only and args.only not in p["id"]:
            continue
        # --force ne concerne que les pièces déjà remplacées (fichier proc/…) :
        # les pièces qui ont encore un vrai modèle externe ne sont jamais touchées.
        replaced = str((p.get("model") or {}).get("file", "")).startswith("proc/")
        if is_missing(p) or (args.force and replaced):
            parts.append((path, p))

    if args.list:
        for path, p in parts:
            kind, opt = classify(p)
            r = p.get("radius", 0)
            h = p.get("height", 0)
            print(f"{kind:14s} {p['id']:38s} r={r:6.3f} h={h:7.3f} {opt or ''}")
        print(f"\n{len(parts)} pièces")
        return

    OUT.mkdir(parents=True, exist_ok=True)
    total = 0
    for path, p in parts:
        kind, opt = classify(p)
        k = Kit()
        st = style_of(p)
        BUILDERS[kind](k, p, st, **opt) if kind == "capsule" else BUILDERS[kind](k, p, st)
        if p["id"] in ATLAS:
            ymin, ymax = k.bounds()
            image = ATLAS[p["id"]](ymin, ymax, float(p.get("radius", 1.0)),
                                   float(p.get("height", 2.0)))
            for entry in k.batches.values():
                b = entry[0]
                if b.name == st["body"].name:
                    entry[0] = Material(b.name, (1.0, 1.0, 1.0), image=image, metallic=b.metallic,
                                        roughness=b.roughness, finish=b.finish)
        tris = k.write(OUT / f"{p['id']}.glb", name=p["id"])
        rewrite_json(path, p, kind)
        total += tris
        print(f"[parts] {p['id']:38s} {kind:14s} {tris:6d} tris")
    print(f"[parts] {len(parts)} modèles, {total} triangles → {OUT.relative_to(ROOT)}")


if __name__ == "__main__":
    main()

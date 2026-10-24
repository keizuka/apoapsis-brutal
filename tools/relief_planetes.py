#!/usr/bin/env python3
"""Relief fin des sites de la Lune et de Mars, lu par plages d'octets (rien de gros n'est
téléchargé en entier) :

  * Lune, Mer de la Tranquillité : DEM LOLA à 512 px/° (~60 m), PDS Geosciences
    (LDEM_512_00N_45N_000_090.IMG, int16 × 0,5 m au-dessus de 1 737,4 km) ;
  * Mars, cratère Jezero : mosaïque HRSC/MOLA à 200 m (USGS Astrogeology, BigTIFF
    int16 non compressé, une ligne par bande).

Même format que tools/relief_local.py : data/<corps>/local/<site>.f32 + .json.
Python pur.
"""
import json, os, struct, urllib.request

HALF = 0.25
SITES = {
    # site : (corps, lat, lon est)
    "tranquillite": ("moon", 0.674, 23.473),
    "jezero": ("mars", 18.38, 77.58),
}
LOLA = "https://pds-geosciences.wustl.edu/lro/lro-l-lola-3-rdr-v1/lrolol_1xxx/data/lola_gdr/cylindrical/img/ldem_512_00n_45n_000_090.img"
BLEND = "https://asc-pds-services.s3.us-west-2.amazonaws.com/mosaic/Mars/HRSC_MOLA_Blend/Mars_HRSC_MOLA_BlendDEM_Global_200mp_v2.tif"


def get_range(url, start, length):
    req = urllib.request.Request(url, headers={"Range": f"bytes={start}-{start + length - 1}"})
    with urllib.request.urlopen(req, timeout=120) as r:
        data = r.read()
    assert len(data) == length, (len(data), length)
    return data


def window(read_rows, rows_per_deg_lat, top_lat, cols_per_deg, left_lon, lat, lon):
    """Grille (lignes nord→sud) sur ±HALF° ; read_rows(r0, r1, c0, c1) → liste de lignes d'altitudes."""
    r0 = int((top_lat - (lat + HALF)) * rows_per_deg_lat)
    r1 = int((top_lat - (lat - HALF)) * rows_per_deg_lat)
    c0 = int((lon - HALF - left_lon) * cols_per_deg)
    c1 = int((lon + HALF - left_lon) * cols_per_deg)
    rows = read_rows(r0, r1, c0, c1)
    lat1 = top_lat - r0 / rows_per_deg_lat
    lat0 = top_lat - r1 / rows_per_deg_lat
    lon0 = left_lon + c0 / cols_per_deg
    lon1 = left_lon + c1 / cols_per_deg
    return rows, (lat0, lat1, lon0, lon1)


def lola(lat, lon):
    record = 46080 * 2

    def read(r0, r1, c0, c1):
        data = get_range(LOLA, r0 * record, (r1 - r0) * record)
        out = []
        for r in range(r1 - r0):
            vals = struct.unpack_from(f"<{c1 - c0}h", data, r * record + c0 * 2)
            out.append([v * 0.5 for v in vals])
        return out

    return window(read, 512, 45.0, 512, 0.0, lat, lon)


def blend(lat, lon):
    head = get_range(BLEND, 0, 65536)
    assert head[:2] == b"II" and struct.unpack_from("<H", head, 2)[0] == 43, "BigTIFF attendu"
    off = struct.unpack_from("<Q", head, 8)[0]
    tags = {}
    for i in range(struct.unpack_from("<Q", head, off)[0]):
        tag, typ, cnt = struct.unpack_from("<HHQ", head, off + 8 + i * 20)
        tags[tag] = (typ, cnt, head[off + 8 + i * 20 + 12:off + 8 + i * 20 + 20])
    width = struct.unpack_from("<I", tags[256][2])[0]
    height = struct.unpack_from("<H", tags[257][2])[0] if tags[257][0] == 3 else struct.unpack_from("<I", tags[257][2])[0]
    assert struct.unpack_from("<H", tags[259][2])[0] == 1, "TIFF compressé"
    strips = struct.unpack_from("<Q", tags[273][2])[0]
    scale = struct.unpack("<3d", get_range(BLEND, struct.unpack_from("<Q", tags[33550][2])[0], 24))
    tie = struct.unpack("<6d", get_range(BLEND, struct.unpack_from("<Q", tags[33922][2])[0], 48))
    # Repère géographique (degrés) : origine au coin nord-ouest, pas en °/px.
    left_lon, top_lat = tie[3], tie[4]
    per_deg = 1.0 / scale[0]
    print(f"[relief] Mars : {width}x{height}, {scale[0] * 59274.6:.0f} m/px, origine {top_lat:.2f}°N {left_lon:.2f}°E")

    def read(r0, r1, c0, c1):
        offsets = struct.unpack(f"<{r1 - r0}Q", get_range(BLEND, strips + r0 * 8, (r1 - r0) * 8))
        row = width * 2
        if all(o - offsets[0] == i * row for i, o in enumerate(offsets)):
            # Bandes contiguës : une seule requête.
            data = get_range(BLEND, offsets[0], (r1 - r0) * row)
            return [[float(v) for v in struct.unpack_from(f"<{c1 - c0}h", data, i * row + c0 * 2)] for i in range(r1 - r0)]
        return [[float(v) for v in struct.unpack(f"<{c1 - c0}h", get_range(BLEND, o + c0 * 2, (c1 - c0) * 2))] for o in offsets]

    return window(read, per_deg, top_lat, per_deg, left_lon, lat, lon)


def main():
    root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    for name, (body, lat, lon) in SITES.items():
        rows, (lat0, lat1, lon0, lon1) = (lola if body == "moon" else blend)(lat, lon)
        h, w = len(rows), len(rows[0])
        out = os.path.join(root, "data", body, "local")
        os.makedirs(out, exist_ok=True)
        flat = [v for row in rows for v in row]
        with open(os.path.join(out, f"{name}.f32"), "wb") as f:
            f.write(struct.pack(f"<{len(flat)}f", *flat))
        json.dump({"lat0": lat0, "lat1": lat1, "lon0": lon0, "lon1": lon1, "width": w, "height": h},
                  open(os.path.join(out, f"{name}.json"), "w"))
        print(f"[relief] {name} ({body}) : {w}x{h}, {min(flat):.0f} à {max(flat):.0f} m")


if __name__ == "__main__":
    main()

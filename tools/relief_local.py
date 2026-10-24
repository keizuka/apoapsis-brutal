#!/usr/bin/env python3
"""Relief fin autour des sites de lancement terrestres.

Télécharge les tuiles d'altitude « Terrarium » (AWS Open Data, Mapzen/Tilezen :
SRTM, GMTED, NED, ETOPO1… ; https://registry.opendata.aws/terrain-tiles/) au niveau
de zoom 12 (~35 m) sur ±0,25° autour de chaque site, et écrit pour chacun une grille
latitude/longitude régulière en float32 (lignes du nord au sud) :

    data/earth/local/<site>.f32  +  <site>.json  {lat0, lat1, lon0, lon1, width, height}

Le jeu la fond dans le relief mondial (ETOPO5, ~9 km) près des sites.
Python pur (zlib) : aucune dépendance.

    tools/relief_local.py            # tous les sites
    tools/relief_local.py canaveral  # un seul
"""
import json, math, os, struct, sys, urllib.request, zlib

SITES = {
    "kourou": (5.236, -52.775), "canaveral": (28.6082, -80.6041), "baikonour": (45.965, 63.305),
    "vandenberg": (34.6321, -120.6106), "starbase": (25.9972, -97.1566), "wenchang": (19.6145, 110.951),
    "tanegashima": (30.4009, 130.9749), "sriharikota": (13.7199, 80.2304),
}
ZOOM = 12
HALF = 0.25   # degrés
SIZE = 640    # échantillons par côté (~45 m)
URL = "https://s3.amazonaws.com/elevation-tiles-prod/terrarium/{z}/{x}/{y}.png"


def decode_png(data):
    """PNG 8 bits RGB/RGBA non entrelacé → (largeur, hauteur, canaux, octets)."""
    assert data[:8] == b"\x89PNG\r\n\x1a\n"
    pos, idat, w = 8, b"", 0
    while pos < len(data):
        n, kind = struct.unpack(">I4s", data[pos:pos + 8])
        body = data[pos + 8:pos + 8 + n]
        if kind == b"IHDR":
            w, h, depth, color, _, _, interlace = struct.unpack(">IIBBBBB", body)
            assert depth == 8 and interlace == 0 and color in (2, 6), (depth, color, interlace)
            ch = 3 if color == 2 else 4
        elif kind == b"IDAT":
            idat += body
        pos += 12 + n
    raw = zlib.decompress(idat)
    stride = w * ch
    out = bytearray(stride * h)
    prev = bytearray(stride)
    i = 0
    for y in range(h):
        f = raw[i]; i += 1
        line = bytearray(raw[i:i + stride]); i += stride
        if f == 1:
            for x in range(ch, stride): line[x] = (line[x] + line[x - ch]) & 255
        elif f == 2:
            for x in range(stride): line[x] = (line[x] + prev[x]) & 255
        elif f == 3:
            for x in range(stride): line[x] = (line[x] + ((line[x - ch] if x >= ch else 0) + prev[x]) // 2) & 255
        elif f == 4:
            for x in range(stride):
                a = line[x - ch] if x >= ch else 0
                b = prev[x]; c = prev[x - ch] if x >= ch else 0
                p = a + b - c; pa, pb, pc = abs(p - a), abs(p - b), abs(p - c)
                line[x] = (line[x] + (a if pa <= pb and pa <= pc else b if pb <= pc else c)) & 255
        out[y * stride:(y + 1) * stride] = line
        prev = line
    return w, h, ch, out


def tile_xy(lat, lon):
    n = 2 ** ZOOM
    x = (lon + 180.0) / 360.0 * n
    y = (1.0 - math.asinh(math.tan(math.radians(lat))) / math.pi) / 2.0 * n
    return x, y


def build(name, lat, lon, out_dir, cache):
    lat0, lat1, lon0, lon1 = lat - HALF, lat + HALF, lon - HALF, lon + HALF
    tiles = {}

    def tile(tx, ty):
        if (tx, ty) not in tiles:
            path = os.path.join(cache, f"{ZOOM}_{tx}_{ty}.png")
            if not os.path.exists(path):
                with urllib.request.urlopen(URL.format(z=ZOOM, x=tx, y=ty), timeout=60) as r:
                    open(path, "wb").write(r.read())
            tiles[(tx, ty)] = decode_png(open(path, "rb").read())
        return tiles[(tx, ty)]

    def height(fx, fy):
        tx, ty = int(fx), int(fy)
        w, h, ch, px = tile(tx, ty)
        x = min(int((fx - tx) * w), w - 1); y = min(int((fy - ty) * h), h - 1)
        i = (y * w + x) * ch
        return px[i] * 256.0 + px[i + 1] + px[i + 2] / 256.0 - 32768.0

    grid = []
    for row in range(SIZE):
        la = lat1 - (row + 0.5) / SIZE * (lat1 - lat0)
        for col in range(SIZE):
            lo = lon0 + (col + 0.5) / SIZE * (lon1 - lon0)
            grid.append(height(*tile_xy(la, lo)))
    # Pixels aberrants des tuiles (trous à -10 000 m) : remplacés par la médiane voisine.
    fixed = 0
    for i in range(len(grid)):
        r, c = divmod(i, SIZE)
        around = sorted(grid[rr * SIZE + cc] for rr in range(max(r - 1, 0), min(r + 2, SIZE))
                        for cc in range(max(c - 1, 0), min(c + 2, SIZE)) if (rr, cc) != (r, c))
        median = around[len(around) // 2]
        if abs(grid[i] - median) > 300.0:
            grid[i] = median
            fixed += 1
    if fixed:
        print(f"[relief] {name} : {fixed} pixels aberrants corrigés")
    with open(os.path.join(out_dir, f"{name}.f32"), "wb") as f:
        f.write(struct.pack(f"<{len(grid)}f", *grid))
    json.dump({"lat0": lat0, "lat1": lat1, "lon0": lon0, "lon1": lon1, "width": SIZE, "height": SIZE},
              open(os.path.join(out_dir, f"{name}.json"), "w"))
    print(f"[relief] {name} : {SIZE}x{SIZE}, {min(grid):.0f} à {max(grid):.0f} m ({len(tiles)} tuiles)")


def main():
    root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    out_dir = os.path.join(root, "data", "earth", "local")
    cache = os.path.join(root, "data", "earth", "local", "tuiles")
    os.makedirs(cache, exist_ok=True)
    for name in sys.argv[1:] or SITES:
        build(name, *SITES[name], out_dir, cache)


if __name__ == "__main__":
    main()

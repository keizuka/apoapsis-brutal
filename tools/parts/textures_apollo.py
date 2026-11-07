'''Peintures d'atlas pour les coques Apollo (module de commande, module de service).

La coque est dépliée en cylindre par kit.py : u = azimut (0..1), v = hauteur de la
pièce (0 en bas). Chaque texel est peint d'après sa position réelle en mètres, comme
tools/navette/textures.py : joints de tôle, teinte par panneau, coulures, et les
marquages du vrai vaisseau (drapeau, « USA », écoutille, hublots, blocs RCS).
'''
import math

import numpy as np
from PIL import Image, ImageDraw, ImageFont

FONT_BOLD = "/usr/share/fonts/liberation/LiberationSans-Bold.ttf"
TAU = 2.0 * math.pi


def _hash(i, j, seed=0):
    h = (i.astype(np.int64) * 73856093) ^ (j.astype(np.int64) * 19349663) ^ (seed * 83492791)
    h = (h ^ (h >> 13)) * 1274126177
    h = h ^ (h >> 16)
    return (h & 0xFFFF) / 65535.0


def _noise(a, b, scale, seed=0):
    x, y = a / scale, b / scale
    xi, yi = np.floor(x), np.floor(y)
    fx, fy = x - xi, y - yi
    fx, fy = fx * fx * (3 - 2 * fx), fy * fy * (3 - 2 * fy)
    xi, yi = xi.astype(np.int64), yi.astype(np.int64)
    v00, v10 = _hash(xi, yi, seed), _hash(xi + 1, yi, seed)
    v01, v11 = _hash(xi, yi + 1, seed), _hash(xi + 1, yi + 1, seed)
    return (v00 * (1 - fx) + v10 * fx) * (1 - fy) + (v01 * (1 - fx) + v11 * fx) * fy


def _fbm(a, b, scale, octaves=4, seed=0):
    total, amp, norm = 0.0, 1.0, 0.0
    for o in range(octaves):
        total = total + amp * _noise(a, b, scale / (2 ** o), seed + o)
        norm += amp
        amp *= 0.5
    return total / norm


def _grid_line(dist, half_px, soft_px):
    '''Couverture 0..1 d'un joint de demi-largeur half_px, adouci sur soft_px.'''
    return 1.0 - np.clip((dist - half_px) / max(soft_px, 1e-4), 0.0, 1.0)


def _unwrap(u, center):
    '''Ramène u autour de center (gestion de la couture).'''
    d = u - center
    return center + (d - np.round(d))


def capsule_atlas(ymin, ymax, radius, height, size=1024):
    '''Planche cylindrique du module de commande : blanc cassé, joints, marquages.'''
    span = (ymax - ymin) or 1.0
    cols = np.arange(size, dtype=np.float64)
    rows = np.arange(size, dtype=np.float64)
    u = (cols + 0.5) / size
    v = 1.0 - (rows + 0.5) / size           # ligne 0 = haut de l'image = haut de la pièce
    U, V = np.meshgrid(u, v)
    y = ymin + V * span
    meters_u = U * TAU * radius             # abscisse curviligne (m)
    px_u = TAU * radius / size              # m par pixel
    px_v = span / size

    base = np.zeros((size, size, 3), np.float64)
    base[:] = (0.868, 0.864, 0.838)

    # Peau d'orange et micro-teinte.
    peel = _fbm(meters_u, y, 0.35, 3, 1) - 0.5
    base *= (1.0 + 0.028 * peel)[..., None]

    # Joints : cerclages tous les 0.45 m, génératrices tous les 0.55 m d'arc.
    ring = np.abs((y / 0.50) - np.round(y / 0.50)) * 0.50
    seam = np.abs((meters_u / 1.10) - np.round(meters_u / 1.10)) * 1.10
    d = np.minimum(ring, seam)
    half = 0.5 * min(px_u, px_v) * 1.1
    line = _grid_line(d, half, max(px_u, px_v) * 1.4)
    base *= (1.0 - 0.16 * line)[..., None]
    base *= (1.0 - 0.05 * np.exp(-(d / (2.5 * half)) ** 2))[..., None]

    # Teinte par panneau (léger écart de blanc d'un panneau neuf à l'autre).
    pi = np.floor(y / 0.50).astype(np.int64)
    pj = np.floor(meters_u / 1.10).astype(np.int64)
    tint = _hash(pi, pj, 3)
    base *= (0.975 + 0.05 * tint)[..., None]

    # Encrassement : bas de coque plus sombre, coulures verticales.
    grime = _fbm(meters_u * 0.6, y * 0.5, 0.6, 4, 7)
    low = np.clip((0.35 - V) / 0.35, 0.0, 1.0) ** 1.6
    base *= (1.0 - 0.22 * low * (0.4 + 0.6 * grime))[..., None]
    streak = _fbm(meters_u * 3.2, y * 0.18, 0.8, 3, 11)
    base *= (1.0 - 0.06 * np.clip(streak - 0.45, 0, 1) * 2.0)[..., None]

    img = Image.fromarray(np.clip(base * 255.0, 0, 255).astype(np.uint8), "RGB")
    draw = ImageDraw.Draw(img, "RGBA")
    y0 = -height / 2.0

    def row_of(yy):
        return (1.0 - (yy - ymin) / span) * size

    def m2px_u(m):
        return m / px_u

    def m2px_v(m):
        return m / px_v

    def wrap_draw(fn):
        '''Dessine deux fois (couture u = 0).'''
        for shift in (0.0, -size, size):
            fn(shift)

    # Écoutille (face arrière, u = 0) : cadre, panneau, poignée.
    def hatch(shift):
        w, h = m2px_u(0.85) / 2, m2px_v(0.62) / 2
        cx, cy = 0 + shift, row_of(y0 + 0.40 * height)
        draw.rounded_rectangle([cx - w, cy - h, cx + w, cy + h], radius=w * 0.18,
                               fill=(196, 195, 189, 255), outline=(120, 120, 118, 255), width=3)
        draw.rounded_rectangle([cx - w * 0.86, cy - h * 0.84, cx + w * 0.86, cy + h * 0.84],
                               radius=w * 0.14, outline=(146, 146, 143, 255), width=2)
        draw.rectangle([cx - w * 0.10, cy - h * 0.55, cx + w * 0.10, cy - h * 0.10],
                       fill=(96, 96, 96, 255))
    wrap_draw(hatch)

    # Hublots (deux, de part et d'autre de l'axe avant) : cerclage métal + verre.
    for uu in (0.5 - 0.30 / TAU, 0.5 + 0.30 / TAU):
        cx, cy = uu * size, row_of(y0 + 0.58 * height)
        rw, rh = m2px_u(0.26) / 2, m2px_v(0.22) / 2
        draw.rounded_rectangle([cx - rw, cy - rh, cx + rw, cy + rh], radius=rw * 0.35,
                               fill=(70, 74, 80, 255), outline=(140, 141, 142, 255), width=3)
        draw.rounded_rectangle([cx - rw * 0.78, cy - rh * 0.72, cx + rw * 0.78, cy + rh * 0.72],
                               radius=rw * 0.3, fill=(18, 24, 32, 255))

    # Blocs RCS (quatre, à 45° des axes) : plaque sombre et trous de tuyères.
    for q in range(4):
        uu = q / 4.0 + 0.125
        cx, cy = uu * size, row_of(y0 + 0.80 * height)
        w, h = m2px_u(0.34) / 2, m2px_v(0.30) / 2
        draw.rounded_rectangle([cx - w, cy - h, cx + w, cy + h], radius=w * 0.12,
                               fill=(52, 53, 56, 255), outline=(110, 111, 113, 255), width=2)
        for dx, dy in ((-0.4, -0.4), (0.4, -0.4), (-0.4, 0.4), (0.4, 0.4)):
            rr = w * 0.16
            draw.ellipse([cx + dx * w - rr, cy + dy * h - rr, cx + dx * w + rr, cy + dy * h + rr],
                         fill=(12, 12, 13, 255))

    # Drapeau et « USA » sur le flanc avant droit (comme Columbia).
    flag_cx, flag_cy = 0.245 * size, row_of(y0 + 0.66 * height)
    fw, fh = m2px_u(0.30), m2px_v(0.20)
    draw.rectangle([flag_cx, flag_cy, flag_cx + fw, flag_cy + fh], fill=(238, 238, 234, 255))
    for i in range(0, 13, 2):
        band = fh * i / 13.0
        draw.rectangle([flag_cx, flag_cy + band, flag_cx + fw, flag_cy + band + fh / 13.0],
                       fill=(178, 34, 52, 255))
    draw.rectangle([flag_cx, flag_cy, flag_cx + fw * 0.42, flag_cy + fh * 0.54],
                   fill=(37, 51, 96, 255))
    draw.rectangle([flag_cx - 1, flag_cy - 1, flag_cx + fw + 1, flag_cy + fh + 1],
                   outline=(150, 150, 148, 255), width=1)

    try:
        font = ImageFont.truetype(FONT_BOLD, max(9, int(m2px_v(0.13))))
        draw.text((flag_cx + fw * 0.15, flag_cy + fh * 1.55), "USA", font=font,
                  fill=(40, 40, 42, 255))
    except OSError:
        pass

    # Liseré du bouclier : bande sombre au ras du bas.
    draw.rectangle([0, size - m2px_v(0.05), size, size], fill=(64, 58, 52, 255))

    return img


def service_atlas(ymin, ymax, radius, height, size=1024):
    '''Planche du module de service : blanc, joints, panneaux-radiateurs, UNITED STATES.'''
    span = (ymax - ymin) or 1.0
    cols = np.arange(size, dtype=np.float64)
    rows = np.arange(size, dtype=np.float64)
    U, V = np.meshgrid((cols + 0.5) / size, 1.0 - (rows + 0.5) / size)
    y = ymin + V * span
    meters_u = U * TAU * radius
    px_u = TAU * radius / size
    px_v = span / size

    base = np.zeros((size, size, 3), np.float64)
    base[:] = (0.905, 0.902, 0.878)
    peel = _fbm(meters_u, y, 0.4, 3, 5) - 0.5
    base *= (1.0 + 0.022 * peel)[..., None]

    ring = np.abs((y / 1.05) - np.round(y / 1.05)) * 1.05
    seam = np.abs((meters_u / 1.20) - np.round(meters_u / 1.20)) * 1.20
    d = np.minimum(ring, seam)
    half = 0.5 * min(px_u, px_v) * 1.1
    base *= (1.0 - 0.14 * _grid_line(d, half, max(px_u, px_v) * 1.4))[..., None]

    grind = _fbm(meters_u * 0.8, y * 0.5, 0.8, 3, 13)
    base *= (1.0 - 0.07 * np.clip(grind - 0.5, 0, 1))[..., None]

    img = Image.fromarray(np.clip(base * 255.0, 0, 255).astype(np.uint8), "RGB")
    draw = ImageDraw.Draw(img, "RGBA")
    y0 = -height / 2.0

    def row_of(yy):
        return (1.0 - (yy - ymin) / span) * size

    # Panneaux-radiateurs (quatre, décalés de 0.2 rad comme la géométrie).
    for q in range(4):
        a = TAU * q / 4 + 0.2
        # kit.py déplie u = 0.5 - azimut/TAU (et non l'inverse) : même convention ici,
        # sinon les rectangles peints tombent entre les radiateurs en 3D.
        uu = 0.5 - (a / TAU)
        for shift in (0.0, -size, size):
            cx = uu * size + shift
            w = (radius * 0.55) / px_u
            cy = row_of(0.0)
            hh = (height * 0.55) / px_v / 2
            draw.rectangle([cx - w / 2, cy - hh, cx + w / 2, cy + hh],
                           fill=(196, 197, 199, 255), outline=(150, 151, 152, 255), width=2)

    # UNITED STATES : lettres sombres, à mi-hauteur, sur le flanc avant.
    try:
        font = ImageFont.truetype(FONT_BOLD, max(10, int(0.22 / px_v)))
        text = "UNITED STATES"
        wpx = draw.textlength(text, font=font)
        x0 = 0.30 * size
        ytxt = row_of(y0 + height * 0.62)
        draw.text((x0 - 1, ytxt + 1), text, font=font, fill=(70, 70, 72, 255))
        draw.text((x0, ytxt), text, font=font, fill=(32, 32, 34, 255))
    except OSError:
        pass

    # Blocs RCS peints près du haut, et liseré sombre au bas (SPS).
    for q in range(4):
        uu = 0.5 - (TAU * q / 4 + math.pi / 4) / TAU
        cx, cy = uu * size, row_of(y0 + height * 0.88)
        w, h = (0.34 / px_u) / 2, (0.30 / px_v) / 2
        draw.rounded_rectangle([cx - w, cy - h, cx + w, cy + h], radius=w * 0.12,
                               fill=(52, 53, 56, 255), outline=(110, 111, 113, 255), width=2)
    draw.rectangle([0, size - (0.16 / px_v), size, size], fill=(58, 56, 54, 255))
    return img

"""Motifs de protection thermique de l'orbiteur, peints pixel par pixel à partir de la
position réelle (mètres) de chaque texel : tuiles HRSI noires de 15 cm, tuiles LRSI
blanches de 20 cm, couvertures AFRSI matelassées, carbone-carbone (RCC), salissures.
Décalques (drapeau, logo, inscriptions) dessinés avec PIL puis plaqués en coordonnées
monde.
"""
import math

import numpy as np
from PIL import Image, ImageDraw, ImageFont

FONT = "/usr/share/fonts/liberation/LiberationSans-Bold.ttf"
FONT_REGULAR = "/usr/share/fonts/liberation/LiberationSans-Regular.ttf"

HRSI = np.array([0.055, 0.055, 0.06])
HRSI_GAP = np.array([0.30, 0.29, 0.27])
LRSI = np.array([0.88, 0.88, 0.85])
LRSI_GAP = np.array([0.72, 0.72, 0.70])
AFRSI = np.array([0.90, 0.89, 0.84])
RCC = np.array([0.42, 0.42, 0.43])


def rng_hash(i, j, seed=0):
    """Pseudo-aléatoire stable par cellule entière (0..1)."""
    h = (i.astype(np.int64) * 73856093) ^ (j.astype(np.int64) * 19349663) ^ (seed * 83492791)
    h = (h ^ (h >> 13)) * 1274126177
    h = h ^ (h >> 16)
    return (h & 0xFFFF) / 65535.0


def value_noise(a, b, scale, seed=0):
    """Bruit de valeur lissé (bilinéaire, interpolation douce) aux coordonnées monde a, b."""
    x, y = a / scale, b / scale
    xi, yi = np.floor(x), np.floor(y)
    fx, fy = x - xi, y - yi
    fx, fy = fx * fx * (3 - 2 * fx), fy * fy * (3 - 2 * fy)
    xi, yi = xi.astype(np.int64), yi.astype(np.int64)
    v00, v10 = rng_hash(xi, yi, seed), rng_hash(xi + 1, yi, seed)
    v01, v11 = rng_hash(xi, yi + 1, seed), rng_hash(xi + 1, yi + 1, seed)
    return (v00 * (1 - fx) + v10 * fx) * (1 - fy) + (v01 * (1 - fx) + v11 * fx) * fy


def fbm(a, b, scale, octaves=4, seed=0):
    total, amp, norm = 0.0, 1.0, 0.0
    for o in range(octaves):
        total = total + amp * value_noise(a, b, scale / (2 ** o), seed + o)
        norm += amp
        amp *= 0.5
    return total / norm


def grid_lines(a, b, size_a, size_b, gap, px, offset_rows=0.0):
    """Couverture (0..1) des joints d'une grille de cellules size_a × size_b, joints de
    largeur gap (m), anticrénelée sur la taille de pixel px (m). Rang décalé de
    offset_rows × size_a une rangée sur deux. Renvoie (joint, indice a, indice b)."""
    jb = np.floor(b / size_b)
    a2 = a + offset_rows * size_a * (jb % 2)
    ja = np.floor(a2 / size_a)
    da = np.minimum(a2 - ja * size_a, (ja + 1) * size_a - a2)
    db = np.minimum(b - jb * size_b, (jb + 1) * size_b - b)
    d = np.minimum(da, db)
    line = np.clip(1.0 - (d - gap * 0.5) / np.maximum(px, 1e-4), 0.0, 1.0)
    # Sous le pixel, le joint ne fait plus qu'assombrir légèrement.
    line *= np.clip(gap / np.maximum(px, 1e-4), 0.25, 1.0)
    return line, ja, jb


def hrsi(a, b, px, seed=1):
    """Tuiles noires 15 × 15 cm : teinte propre à chaque tuile, quelques tuiles
    remplacées plus claires, joints gris, traînées et voile blanchâtre de rentrée."""
    line, ia, ib = grid_lines(a, b, 0.152, 0.152, 0.005, px)
    tint = rng_hash(ia, ib, seed)
    tone = 0.75 + 0.5 * tint
    fresh = rng_hash(ia, ib, seed + 7) > 0.985  # tuiles neuves, plus noires et brillantes
    tone = np.where(fresh, 0.55, tone)
    weathered = rng_hash(ia, ib, seed + 3) > 0.97
    col = HRSI[None, None, :] * tone[..., None]
    col = np.where(weathered[..., None], col * 2.4, col)
    haze = fbm(a, b * 0.35, 2.5, 4, seed + 11)
    col = col * (0.85 + 0.45 * haze[..., None])
    col = col * (1 - line[..., None]) + HRSI_GAP[None, None, :] * line[..., None]
    return col


def lrsi(a, b, px, seed=2):
    line, ia, ib = grid_lines(a, b, 0.203, 0.203, 0.006, px)
    tint = rng_hash(ia, ib, seed)
    col = LRSI[None, None, :] * (0.95 + 0.07 * tint[..., None])
    dirt = fbm(a, b, 1.8, 4, seed + 5)
    col = col * (0.93 + 0.1 * dirt[..., None])
    col = col * (1 - line[..., None]) + LRSI_GAP[None, None, :] * line[..., None]
    return col


def afrsi(a, b, px, seed=3):
    """Couvertures matelassées : panneaux de 76 cm, coutures piquées tous les 2,5 cm
    (ressenties comme un léger grain), bord des panneaux plus sombre, coussins."""
    line, ia, ib = grid_lines(a, b, 0.762, 0.762, 0.012, px, offset_rows=0.5)
    fa = (a + 0.381 * (ib % 2)) / 0.762
    fa = fa - np.floor(fa)
    fb = b / 0.762 - np.floor(b / 0.762)
    pillow = 1.0 - 0.05 * (np.maximum(np.abs(fa - 0.5), np.abs(fb - 0.5)) * 2) ** 3
    stitch_a = np.abs(((a / 0.0254) % 1.0) - 0.5) * 2
    stitch_b = np.abs(((b / 0.0254) % 1.0) - 0.5) * 2
    stitch = np.clip((np.maximum(stitch_a, stitch_b) - 0.85) * 4, 0, 1) * np.clip(0.0254 / np.maximum(px, 1e-4), 0, 1)
    tint = rng_hash(ia, ib, seed)
    col = AFRSI[None, None, :] * (pillow * (0.95 + 0.06 * tint) * (1 - 0.06 * stitch))[..., None]
    dirt = fbm(a, b, 3.0, 4, seed + 9)
    col = col * (0.93 + 0.09 * dirt[..., None])
    col = col * (1 - 0.12 * line[..., None])
    return col


def rcc(a, b, px, seed=4):
    col = RCC[None, None, :] * (0.85 + 0.25 * fbm(a, b, 0.6, 4, seed)[..., None])
    line, _, _ = grid_lines(a, b, 0.9, 50.0, 0.01, px)
    return col * (1 - 0.4 * line[..., None])


def smoothstep(e0, e1, x):
    t = np.clip((x - e0) / (e1 - e0), 0.0, 1.0)
    return t * t * (3 - 2 * t)


def blend(base, top, mask):
    return base * (1 - mask[..., None]) + top * mask[..., None]


# ---------------------------------------------------------------------------- décalques

def flag_image(width=1900, height=1000):
    """Drapeau des États-Unis (13 bandes, canton bleu à 50 étoiles)."""
    img = Image.new("RGBA", (width, height), (255, 255, 255, 255))
    d = ImageDraw.Draw(img)
    red, blue = (178, 34, 52, 255), (60, 59, 110, 255)
    stripe = height / 13
    for k in range(0, 13, 2):
        d.rectangle([0, round(k * stripe), width, round((k + 1) * stripe)], fill=red)
    cw, ch = width * 0.4, stripe * 7
    d.rectangle([0, 0, cw, ch], fill=blue)
    r = ch * 0.035
    for row in range(9):
        cols = 6 if row % 2 == 0 else 5
        for c in range(cols):
            x = cw / 12 * (2 * c + 1 + (row % 2))
            y = ch / 10 * (row + 1)
            star(d, x, y, r * 1.6, (255, 255, 255, 255))
    return img


def star(d, x, y, r, fill):
    pts = []
    for k in range(10):
        a = -math.pi / 2 + k * math.pi / 5
        rr = r if k % 2 == 0 else r * 0.4
        pts.append((x + rr * math.cos(a), y + rr * math.sin(a)))
    d.polygon(pts, fill=fill)


def meatball_image(size=1024):
    """Logo circulaire de la NASA (simplifié) : disque bleu, étoiles, orbite blanche,
    vecteur rouge, lettres blanches."""
    img = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    c = size / 2
    d.ellipse([4, 4, size - 4, size - 4], fill=(11, 61, 145, 255))
    rnd = np.random.default_rng(7)
    for _ in range(26):
        a, rr = rnd.uniform(0, 2 * math.pi), rnd.uniform(0.1, 0.85) * c
        x, y = c + rr * math.cos(a), c + rr * math.sin(a)
        s = rnd.uniform(3, 9)
        d.ellipse([x - s, y - s, x + s, y + s], fill=(255, 255, 255, 255))
    # Orbite (ellipse inclinée).
    orbit = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    od = ImageDraw.Draw(orbit)
    od.ellipse([size * 0.12, size * 0.38, size * 0.88, size * 0.62], outline=(255, 255, 255, 255), width=max(4, size // 90))
    orbit = orbit.rotate(28, resample=Image.BICUBIC, center=(c, c))
    img.alpha_composite(orbit)
    # Vecteur rouge (chevron).
    d = ImageDraw.Draw(img)
    d.polygon([(size * 0.10, size * 0.74), (size * 0.62, size * 0.36), (size * 0.88, size * 0.16),
               (size * 0.70, size * 0.42), (size * 0.92, size * 0.40), (size * 0.18, size * 0.82)],
              fill=(252, 61, 33, 255))
    font = ImageFont.truetype(FONT, int(size * 0.28))
    tw = d.textlength("NASA", font=font)
    d.text((c - tw / 2, c - size * 0.17), "NASA", font=font, fill=(255, 255, 255, 255))
    # Bord net du disque.
    mask = Image.new("L", (size, size), 0)
    ImageDraw.Draw(mask).ellipse([4, 4, size - 4, size - 4], fill=255)
    out = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    out.paste(img, (0, 0), mask)
    return out


def text_image(text, height=300, color=(20, 20, 22, 255), font=FONT):
    f = ImageFont.truetype(font, height)
    probe = ImageDraw.Draw(Image.new("RGBA", (1, 1)))
    left, top, right, bottom = probe.textbbox((0, 0), text, font=f)
    img = Image.new("RGBA", (right - left + 8, bottom - top + 8), (0, 0, 0, 0))
    ImageDraw.Draw(img).text((4 - left, 4 - top), text, font=f, fill=color)
    return img


def apply_decal(col, a, b, mask, image, center, size, flip_a=False, flip_b=False):
    """Plaque l'image (RGBA) sur les texels dont les coordonnées monde (a, b) tombent
    dans le rectangle center ± size/2 (a vers la droite de l'image, b vers le haut),
    là où mask est vrai."""
    arr = np.asarray(image.convert("RGBA"), np.float64) / 255.0
    h, w = arr.shape[:2]
    ua = (a - (center[0] - size[0] / 2)) / size[0]
    vb = (b - (center[1] - size[1] / 2)) / size[1]
    if flip_a:
        ua = 1 - ua
    if flip_b:
        vb = 1 - vb
    inside = mask & (ua >= 0) & (ua < 1) & (vb >= 0) & (vb < 1)
    if not inside.any():
        return col
    xs = np.clip((ua[inside] * w).astype(np.int64), 0, w - 1)
    ys = np.clip(((1 - vb[inside]) * h).astype(np.int64), 0, h - 1)
    px = arr[ys, xs]
    alpha = px[:, 3:4]
    out = col.copy()
    out[inside] = out[inside] * (1 - alpha) + px[:, :3] * alpha
    return out


def to_image(col):
    arr = np.clip(col, 0, 1)
    return Image.fromarray((arr * 255 + 0.5).astype(np.uint8), "RGB")

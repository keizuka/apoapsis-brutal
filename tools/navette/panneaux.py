"""Dessin des panneaux du poste de pilotage de l'orbiteur (texture + éléments 3D).

Un panneau se dessine en mètres (origine en haut à gauche, x vers la droite, y vers le
bas) sur une image aux proportions du panneau ; chaque interrupteur, sélecteur ou
disjoncteur dessiné est aussi noté dans `elements` pour que poste.py lui donne du
relief (levier, bouton). Couleurs et vocabulaire d'après les panneaux de la navette :
gris-bleu, inscriptions blanches en capitales, groupes encadrés, repère du panneau
(« O14 ») dans un coin.
"""
import math
import random

from PIL import Image, ImageDraw, ImageFont

FONT = "/usr/share/fonts/liberation/LiberationSans-Bold.ttf"
FONT_REG = "/usr/share/fonts/liberation/LiberationSans-Regular.ttf"
MONO = "/usr/share/fonts/liberation/LiberationMono-Bold.ttf"

BG = (138, 152, 168)
BG_DARK = (112, 125, 141)
LINE = (232, 236, 240)
TEXT = (246, 247, 249)
BLACK = (22, 23, 26)

WORDS = ["RCS", "OMS", "APU", "HYD", "MPS", "GPC", "FC", "ECLSS", "CRYO", "H2", "O2", "PWR", "MAIN A", "MAIN B",
         "MAIN C", "ESS", "BUS", "TACAN", "MLS", "RDR ALT", "AIR DATA", "ANNUN", "FLOOD", "INSTR", "FWD", "AFT",
         "HEATER", "CNTLR", "DDU", "MDM", "FF", "FA", "PL", "TEST", "RESET", "SEL", "MODE", "XFEED", "ISOL", "TK",
         "VLV", "PUMP", "CIRC", "LOOP", "FAN", "CABIN", "AV BAY", "IMU", "STAR TRKR", "S BAND", "KU BAND", "UHF",
         "AUDIO", "CAMERA", "PAYLOAD", "PRSD", "WATER", "SUPPLY", "WASTE", "DUMP", "NOZ", "HTR", "DISPLAY", "CRT",
         "EVENT", "TIMER", "MET", "GMT", "LDG GEAR", "BRAKES", "NWS", "ATVC", "MEC", "EIU", "ADTA", "RGA", "AA",
         "DPS", "SSME", "LH2", "LO2", "ET SEP", "VENT DOOR", "BOILER", "FREON", "H2O", "N2", "PRESS", "REG", "CONT"]
STATES = [("ON", "OFF"), ("OPEN", "CLOSE"), ("ARM", "SAFE"), ("AUTO", "MAN"), ("1", "2"), ("ENA", "INH"),
          ("GPC", "OFF"), ("NORM", "BYP"), ("A", "B"), ("UP", "DN")]


class Art:
    def __init__(self, width, height, ident, seed=0, longest=1024, bg=BG, line=LINE, text=TEXT):
        self.w, self.h = width, height
        self.LINE, self.TEXT = line, text
        self.square_switches = False
        self.schematic = False
        self.velcro = False
        if width >= height:
            self.W, self.H = longest, max(16, round(longest * height / width))
        else:
            self.W, self.H = max(16, round(longest * width / height)), longest
        self.s = self.W / width  # px par mètre (même échelle en x et y)
        self.img = Image.new("RGB", (self.W, self.H), bg)
        self.d = ImageDraw.Draw(self.img)
        self.rng = random.Random(seed)
        self.elements = []  # (type, x, y, taille) en mètres
        self.screens = []   # (x, y, w, h) en mètres : écrans émissifs
        self.ident = ident
        self._fonts = {}
        self._grain()

    # ------------------------------------------------------------------ outils
    def font(self, size_m, path=FONT):
        px = max(7, int(size_m * self.s))
        key = (px, path)
        if key not in self._fonts:
            self._fonts[key] = ImageFont.truetype(path, px)
        return self._fonts[key]

    def P(self, x, y):
        return x * self.s, y * self.s

    def R(self, x, y, w, h):
        return [x * self.s, y * self.s, (x + w) * self.s, (y + h) * self.s]

    def text(self, x, y, txt, size=0.0085, fill=None, anchor="mm", path=FONT):
        fill = self.TEXT if fill is None else fill
        self.d.text(self.P(x, y), txt, font=self.font(size, path), fill=fill, anchor=anchor)

    def _grain(self):
        px = self.img.load()
        rng = random.Random(self.ident)
        for _ in range(self.W * self.H // 6):
            i, j = rng.randrange(self.W), rng.randrange(self.H)
            r, g, b = px[i, j]
            k = rng.randint(-6, 6)
            px[i, j] = (max(0, min(255, r + k)), max(0, min(255, g + k)), max(0, min(255, b + k)))

    def screw(self, x, y, r=0.0028):
        self.d.ellipse(self.R(x - r, y - r, 2 * r, 2 * r), fill=(170, 176, 184), outline=(70, 76, 84))
        self.d.line([self.P(x - r * 0.7, y), self.P(x + r * 0.7, y)], fill=(60, 64, 70), width=1)

    def frame(self):
        """Bord du panneau, vis, repère du panneau (et carrés de velcro bleus)."""
        if self.velcro:
            for _ in range(self.rng.randint(1, 3)):
                vx = self.rng.uniform(0.01, max(self.w - 0.04, 0.02))
                vy = self.rng.choice((0.008, self.h - 0.034))
                self.d.rectangle(self.R(vx, vy, 0.026, 0.026), fill=(60, 120, 200))
        m = 0.006
        self.d.rectangle(self.R(0, 0, self.w, self.h), outline=(64, 72, 82), width=max(2, int(0.004 * self.s)))
        for x in (m * 1.6, self.w - m * 1.6):
            for y in (m * 1.6, self.h - m * 1.6):
                self.screw(x, y)
        if self.w > 0.25:
            for k in range(1, int(self.w / 0.18)):
                self.screw(k * self.w / int(self.w / 0.18), m * 1.6)
                self.screw(k * self.w / int(self.w / 0.18), self.h - m * 1.6)
        tw = 0.012 + 0.0065 * len(self.ident)
        self.d.rectangle(self.R(self.w - tw - 0.012, self.h - 0.026, tw, 0.016), fill=BLACK)
        self.text(self.w - 0.012 - tw / 2, self.h - 0.018, self.ident, size=0.011, fill=(235, 235, 235))

    def group(self, x, y, w, h, title=None):
        lw = max(1, int(0.0012 * self.s))
        if title:
            f = self.font(0.0075)
            tw = self.d.textlength(title, font=f) / self.s + 0.008
            mid = x + w / 2
            self.d.line([self.P(x, y), self.P(mid - tw / 2, y)], fill=self.LINE, width=lw)
            self.d.line([self.P(mid + tw / 2, y), self.P(x + w, y)], fill=self.LINE, width=lw)
            self.text(mid, y, title, size=0.0075)
        else:
            self.d.line([self.P(x, y), self.P(x + w, y)], fill=self.LINE, width=lw)
        self.d.line([self.P(x, y), self.P(x, y + h)], fill=self.LINE, width=lw)
        self.d.line([self.P(x + w, y), self.P(x + w, y + h)], fill=self.LINE, width=lw)
        self.d.line([self.P(x, y + h), self.P(x + w, y + h)], fill=self.LINE, width=lw)

    # --------------------------------------------------------------- éléments
    def toggle(self, x, y, label=None, states=None, guarded=False):
        r = 0.0062
        if guarded:
            self.d.rectangle(self.R(x - 0.011, y - 0.016, 0.022, 0.032), fill=(150, 40, 38) if self.rng.random() < 0.3 else (96, 104, 114),
                             outline=(50, 54, 60))
        if self.square_switches:
            # Embase carrée sombre à vis, levier « bat-handle » (navette).
            self.d.rounded_rectangle(self.R(x - 0.009, y - 0.011, 0.018, 0.022), radius=0.002 * self.s,
                                     fill=(34, 36, 40), outline=(16, 16, 18))
            self.d.rectangle(self.R(x - 0.0035, y - 0.006, 0.007, 0.012), fill=(78, 80, 86))
        else:
            self.d.ellipse(self.R(x - r, y - r, 2 * r, 2 * r), fill=(40, 42, 46))
            r2 = r * 0.62
            self.d.ellipse(self.R(x - r2, y - r2, 2 * r2, 2 * r2), fill=(196, 200, 206), outline=(90, 94, 100))
        if label:
            self.text(x, y - 0.019, label, size=0.0062)
        if states:
            self.text(x + 0.0105, y - 0.0065, states[0], size=0.0048, anchor="lm")
            self.text(x + 0.0105, y + 0.0075, states[1], size=0.0048, anchor="lm")
        self.elements.append(("guarded" if guarded else "toggle", x, y, r))

    def knob(self, x, y, r=0.014, label=None, ticks=5):
        for k in range(ticks):
            a = math.radians(-135 + 270 * k / max(ticks - 1, 1))
            p0 = (x + math.sin(a) * r * 1.25, y - math.cos(a) * r * 1.25)
            p1 = (x + math.sin(a) * r * 1.55, y - math.cos(a) * r * 1.55)
            self.d.line([self.P(*p0), self.P(*p1)], fill=self.TEXT, width=max(1, int(0.0012 * self.s)))
        self.d.ellipse(self.R(x - r * 1.1, y - r * 1.1, 2.2 * r, 2.2 * r), fill=(60, 64, 70))
        self.d.ellipse(self.R(x - r, y - r, 2 * r, 2 * r), fill=(34, 36, 40))
        if label:
            self.text(x, y + r * 2.2, label, size=0.0062)
        self.elements.append(("knob", x, y, r))

    def talkback(self, x, y):
        s = 0.0075
        self.d.rectangle(self.R(x - s, y - s, 2 * s, 2 * s), fill=BLACK)
        if self.rng.random() < 0.5:
            for k in range(4):
                self.d.line([self.P(x - s + k * s / 2, y + s), self.P(x - s + k * s / 2 + s, y - s)], fill=(200, 200, 200), width=1)
        else:
            self.d.rectangle(self.R(x - s * 0.7, y - s * 0.35, s * 1.4, s * 0.7), fill=(150, 150, 150))

    def push(self, x, y, w=0.018, h=0.014, txt=None, color=(205, 208, 210)):
        self.d.rectangle(self.R(x - w / 2 - 0.0015, y - h / 2 - 0.0015, w + 0.003, h + 0.003), fill=(40, 42, 46))
        self.d.rectangle(self.R(x - w / 2, y - h / 2, w, h), fill=color)
        if txt:
            self.text(x, y, txt, size=min(0.005, h * 0.4), fill=(20, 20, 20))
        self.elements.append(("push", x, y, w / 2))

    def breaker(self, x, y):
        r = 0.0045
        self.d.ellipse(self.R(x - r * 1.35, y - r * 1.35, 2.7 * r, 2.7 * r), fill=(205, 208, 212))
        self.d.ellipse(self.R(x - r, y - r, 2 * r, 2 * r), fill=(18, 18, 20))
        self.elements.append(("breaker", x, y, r))

    def digits(self, x, y, w, h, txt="8888"):
        self.d.rectangle(self.R(x, y, w, h), fill=(16, 12, 10), outline=(60, 60, 60))
        self.text(x + w / 2, y + h / 2, txt, size=h * 0.75, fill=(255, 150, 40), path=MONO)

    def meter(self, x, y, w, h, label=None):
        self.d.rectangle(self.R(x, y, w, h), fill=(20, 22, 24), outline=(70, 74, 80))
        n = 10
        for k in range(n + 1):
            yy = y + h * 0.08 + (h * 0.84) * k / n
            self.d.line([self.P(x + w * 0.15, yy), self.P(x + w * (0.45 if k % 5 else 0.6), yy)], fill=self.TEXT, width=1)
        level = y + h * (0.2 + 0.6 * self.rng.random())
        self.d.polygon([self.P(x + w * 0.65, level), self.P(x + w * 0.9, level - h * 0.03), self.P(x + w * 0.9, level + h * 0.03)], fill=(255, 140, 40))
        if label:
            self.text(x + w / 2, y + h + 0.008, label, size=0.0055)

    def keypad(self, x, y, cols, rows, pitch=0.022, legends=None):
        legends = legends or [str(k % 10) for k in range(cols * rows)]
        for r in range(rows):
            for c in range(cols):
                kx, ky = x + c * pitch, y + r * pitch
                self.d.rounded_rectangle(self.R(kx, ky, pitch * 0.82, pitch * 0.82), radius=0.002 * self.s,
                                         fill=(214, 216, 214), outline=(60, 62, 66))
                self.text(kx + pitch * 0.41, ky + pitch * 0.41, legends[(r * cols + c) % len(legends)], size=pitch * 0.32, fill=(25, 25, 25))
                self.elements.append(("key", kx + pitch * 0.41, ky + pitch * 0.41, pitch * 0.41))

    def screen(self, x, y, w, h, lines=8, kind="crt"):
        """Écran (tracé dans la texture et noté comme émissif) : « crt » vert, « pfd » ou
        « sys » (écrans MEDS bleus de la navette)."""
        self.d.rectangle(self.R(x - 0.012, y - 0.012, w + 0.024, h + 0.024), fill=(46, 48, 52))
        for k in range(4):  # boutons de lunette sous l'écran
            bx = x + (k + 0.5) * w / 4
            self.d.rectangle(self.R(bx - 0.006, y + h + 0.003, 0.012, 0.006), fill=(150, 150, 150))
        self.d.rectangle(self.R(x, y, w, h), fill=(18, 40, 26) if kind == "crt" else (12, 22, 70))
        self.screens.append((x, y, w, h, kind))

    def adi(self, cx, cy, r):
        """Indicateur d'attitude : boule mi-blanche mi-noire, graduations, maquette."""
        self.d.rectangle(self.R(cx - r * 1.25, cy - r * 1.25, r * 2.5, r * 2.5), fill=(40, 44, 50))
        self.d.ellipse(self.R(cx - r, cy - r, 2 * r, 2 * r), fill=(230, 230, 228))
        self.d.chord(self.R(cx - r, cy - r, 2 * r, 2 * r), 0, 180, fill=(30, 30, 32))
        for k in range(-3, 4):
            yy = cy - k * r * 0.25
            half = r * (0.5 if k % 2 == 0 else 0.25)
            col = (240, 240, 240) if k < 0 else (25, 25, 25)
            self.d.line([self.P(cx - half, yy), self.P(cx + half, yy)], fill=col, width=max(1, int(0.0015 * self.s)))
        self.d.line([self.P(cx - r * 0.6, cy), self.P(cx - r * 0.15, cy)], fill=(255, 170, 30), width=max(2, int(0.003 * self.s)))
        self.d.line([self.P(cx + r * 0.15, cy), self.P(cx + r * 0.6, cy)], fill=(255, 170, 30), width=max(2, int(0.003 * self.s)))
        for k in range(36):
            a = math.radians(k * 10)
            l = 0.12 if k % 3 == 0 else 0.06
            self.d.line([self.P(cx + math.cos(a) * r * 1.02, cy + math.sin(a) * r * 1.02),
                         self.P(cx + math.cos(a) * r * (1.02 + l), cy + math.sin(a) * r * (1.02 + l))], fill=self.TEXT, width=1)
        self.text(cx, cy - r * 1.15, "ADI", size=0.006)

    def hsi(self, cx, cy, r):
        self.d.rectangle(self.R(cx - r * 1.2, cy - r * 1.2, r * 2.4, r * 2.4), fill=(40, 44, 50))
        self.d.ellipse(self.R(cx - r, cy - r, 2 * r, 2 * r), fill=(18, 18, 20))
        f = self.font(r * 0.16)
        for k in range(72):
            a = math.radians(k * 5)
            l = 0.14 if k % 6 == 0 else 0.07
            self.d.line([self.P(cx + math.sin(a) * r * (0.96 - l), cy - math.cos(a) * r * (0.96 - l)),
                         self.P(cx + math.sin(a) * r * 0.96, cy - math.cos(a) * r * 0.96)], fill=self.TEXT, width=1)
            if k % 6 == 0:
                lab = {0: "N", 18: "E", 36: "S", 54: "W"}.get(k, str(k // 2))
                self.d.text(self.P(cx + math.sin(a) * r * 0.68, cy - math.cos(a) * r * 0.68), lab, font=f, fill=self.TEXT, anchor="mm")
        self.d.polygon([self.P(cx, cy - r * 0.5), self.P(cx - r * 0.08, cy + r * 0.3), self.P(cx + r * 0.08, cy + r * 0.3)], fill=(255, 200, 40))
        self.text(cx, cy - r * 1.12, "HSI", size=0.006)

    def tape(self, x, y, w, h, label):
        self.d.rectangle(self.R(x - 0.006, y - 0.006, w + 0.012, h + 0.012), fill=(40, 44, 50))
        self.d.rectangle(self.R(x, y, w, h), fill=(232, 232, 228))
        f = self.font(w * 0.28, path=MONO)
        n = int(h / 0.012)
        for k in range(n):
            yy = y + h * (k + 0.5) / n
            self.d.line([self.P(x + w * 0.65, yy), self.P(x + w, yy)], fill=(30, 30, 30), width=1)
            if k % 2 == 0:
                self.d.text(self.P(x + w * 0.32, yy), str((n - k) * 5), font=f, fill=(30, 30, 30), anchor="mm")
        self.d.rectangle(self.R(x - 0.004, y + h / 2 - 0.006, w + 0.008, 0.012), outline=(255, 160, 30), width=2)
        self.text(x + w / 2, y + h + 0.011, label, size=0.0058)

    def vmeters(self, x, y, w, h, title=None):
        """Jauges verticales à ruban (cadrans encastrés, ruban blanc gradué, barres vertes)."""
        self.group(x, y, w, h, title or self.word())
        n = max(1, int((w - 0.01) / 0.045))
        mw = (w - 0.012) / n
        for k in range(n):
            mx = x + 0.006 + k * mw
            top, bot = y + 0.016, y + h - 0.02
            self.d.rounded_rectangle(self.R(mx + 0.002, top, mw - 0.004, bot - top), radius=0.002 * self.s, fill=(26, 28, 32))
            for j in range(2):
                tx = mx + 0.006 + j * (mw - 0.012) / 2
                tw = (mw - 0.016) / 2
                self.d.rectangle(self.R(tx, top + 0.006, tw, bot - top - 0.012), fill=(232, 232, 228))
                n_ticks = 10
                for t in range(n_ticks + 1):
                    ty = top + 0.006 + (bot - top - 0.012) * t / n_ticks
                    self.d.line([self.P(tx, ty), self.P(tx + tw * (0.5 if t % 5 else 0.8), ty)], fill=(30, 30, 30), width=1)
                level = top + 0.006 + (bot - top - 0.012) * self.rng.uniform(0.2, 0.8)
                self.d.rectangle(self.R(tx + tw * 0.6, level - 0.004, tw * 0.4, 0.008), fill=(70, 200, 90))
                self.d.polygon([self.P(tx + tw, level), self.P(tx + tw + 0.004, level - 0.003), self.P(tx + tw + 0.004, level + 0.003)],
                               fill=(220, 40, 30))
            self.text(mx + mw / 2, bot + 0.008, self.word()[:5], size=0.0042)

    def lights(self, x, y, cols, rows, w=0.02, h=0.011):
        """Matrice d'alarmes (cases colorées éteintes, une ou deux allumées)."""
        for r in range(rows):
            for c in range(cols):
                lit = self.rng.random() < 0.06
                col = (255, 190, 60) if lit else (88, 70, 50) if self.rng.random() < 0.5 else (90, 40, 38)
                self.d.rectangle(self.R(x + c * w, y + r * h, w * 0.9, h * 0.85), fill=col, outline=(30, 30, 30))

    # ------------------------------------------------------------ remplissage
    def word(self):
        return self.rng.choice(WORDS)

    def fill_switches(self, x, y, w, h, title=None, guarded=0.12):
        """Groupe encadré rempli de rangées d'interrupteurs (avec indicateurs à volet)."""
        self.group(x, y, w, h, title or self.word())
        pitch_x = 0.034
        cols = max(1, int((w - 0.012) / pitch_x))
        rows = max(1, int((h - 0.012) / 0.05))
        x0 = x + (w - (cols - 1) * pitch_x) / 2
        for r in range(rows):
            yy = y + 0.032 + r * (h - 0.02) / rows
            talk = self.rng.random() < 0.35
            if self.schematic and cols > 1 and self.rng.random() < 0.6:
                # Trait de schéma (circuit) reliant la rangée, descendu vers le bord du groupe.
                lw = max(1, int(0.0012 * self.s))
                ly = yy + (0.006 if talk else 0.0) + 0.016
                self.d.line([self.P(x0, ly), self.P(x0 + (cols - 1) * pitch_x, ly)], fill=self.LINE, width=lw)
                for c in range(cols):
                    self.d.line([self.P(x0 + c * pitch_x, ly), self.P(x0 + c * pitch_x, ly - 0.005)], fill=self.LINE, width=lw)
                self.d.line([self.P(x0, ly), self.P(x0, min(ly + 0.012, y + h - 0.002))], fill=self.LINE, width=lw)
            for c in range(cols):
                xx = x0 + c * pitch_x
                if talk:
                    self.talkback(xx, yy - 0.012)
                self.toggle(xx, yy + (0.006 if talk else 0.0), label=None if talk else self.word()[:6],
                            states=self.rng.choice(STATES) if self.rng.random() < 0.6 else None,
                            guarded=self.rng.random() < guarded)

    def fill_knobs(self, x, y, w, h, title=None):
        self.group(x, y, w, h, title or self.word())
        n = max(1, int(w / 0.05))
        for k in range(n):
            self.knob(x + (k + 0.5) * w / n, y + h * 0.45, r=min(0.013, h * 0.22), label=self.word()[:7])

    def fill_breakers(self, x, y, w, h, title=None):
        self.group(x, y, w, h, title)
        cols = max(1, int((w - 0.01) / 0.017))
        rows = max(1, int((h - 0.012) / 0.03))
        for r in range(rows):
            yy = y + 0.02 + r * (h - 0.014) / rows
            self.text(x + w / 2, yy - 0.010, self.word() + " " + self.word(), size=0.0045)
            for c in range(cols):
                self.breaker(x + 0.012 + c * (w - 0.024) / max(cols - 1, 1), yy + 0.004)

    def auto(self, x, y, w, h, kinds=("sw", "sw", "sw", "kn", "tb"), cell=(0.20, 0.13)):
        """Pavage d'une zone en groupes variés."""
        cw, ch = cell
        cols = max(1, round(w / cw))
        rows = max(1, round(h / ch))
        gw, gh = w / cols, h / rows
        for r in range(rows):
            for c in range(cols):
                gx, gy = x + c * gw + 0.006, y + r * gh + 0.012
                kind = self.rng.choice(kinds)
                if kind == "sw":
                    self.fill_switches(gx, gy, gw - 0.012, gh - 0.018)
                elif kind == "kn":
                    self.fill_knobs(gx, gy, gw - 0.012, gh - 0.018)
                elif kind == "vm":
                    self.vmeters(gx, gy, gw - 0.012, gh - 0.018)
                elif kind == "cb":
                    self.fill_breakers(gx, gy, gw - 0.012, gh - 0.018, self.word())
                elif kind == "tb":
                    self.group(gx, gy, gw - 0.012, gh - 0.018, self.word())
                    n = max(1, int((gw - 0.02) / 0.03))
                    for k in range(n):
                        xx = gx + 0.016 + k * (gw - 0.044) / max(n - 1, 1)
                        self.talkback(xx, gy + 0.02)
                        self.push(xx, gy + gh * 0.55, txt=self.word()[:4])

    def image(self):
        return self.img.resize((1024, 1024), Image.LANCZOS)


def screen_image(seed=0, title="GNC SYS SUMM 1"):
    """Écran CRT vert (pour les écrans non interactifs du poste arrière)."""
    rng = random.Random(seed)
    img = Image.new("RGB", (1024, 1024), (8, 26, 14))
    d = ImageDraw.Draw(img)
    f = ImageFont.truetype(MONO, 34)
    green = (90, 255, 140)
    d.text((40, 30), f"2011/    /{rng.randint(10, 99)}   {title}", font=f, fill=green)
    for k in range(20):
        y = 100 + k * 44
        txt = " ".join(f"{rng.choice(WORDS)[:5]:5s} {rng.randint(0, 999):3d}" for _ in range(3))
        d.text((40, y), txt, font=f, fill=green)
    for y in range(0, 1024, 4):
        d.line([(0, y), (1024, y)], fill=(4, 18, 9))
    return img


def meds_image(kind="pfd", seed=0):
    """Écran MEDS (couleurs de la navette) : « pfd » (boule d'attitude, rubans, cap) ou
    « sys » (synoptique, barres, lignes de données)."""
    rng = random.Random(seed)
    img = Image.new("RGB", (512, 512), (10, 18, 62))
    d = ImageDraw.Draw(img)
    f = ImageFont.truetype(MONO, 20)
    cyan, white, mag, green, yel = (90, 220, 255), (235, 235, 240), (255, 110, 220), (90, 255, 140), (255, 230, 80)
    if kind == "pfd":
        # PFD de la navette : rubans M/Vi et alpha à gauche, H et Hdot à droite (cadres
        # magenta), boule d'attitude au centre, HSI en bas, menu en pied.
        f2 = ImageFont.truetype(MONO, 15)
        d.text((14, 8), "DAP: Auto", font=f2, fill=white)
        d.text((14, 24), "Throt: Auto", font=f2, fill=white)
        d.text((400, 8), "MM: 103", font=f2, fill=white)
        d.text((400, 24), "ATT: LVLH", font=f2, fill=white)
        for x0, labels in ((14, ("M/Vi", "a")), (400, ("H", "H"))):
            for j, lab in enumerate(labels):
                tx = x0 + j * 50
                d.rectangle([tx, 60, tx + 42, 300], outline=white, width=2, fill=(40, 70, 170))
                for t in range(8):
                    d.text((tx + 4, 66 + t * 29), f"{rng.randint(0, 9)}.{rng.randint(0, 9)}", font=f2, fill=(160, 190, 255))
                d.rectangle([tx - 3, 168, tx + 45, 192], outline=mag, width=3, fill=(10, 18, 62))
                d.text((tx + 2, 172), f"{rng.randint(1, 9)}.{rng.randint(0, 99):02d}", font=f2, fill=white)
                d.text((tx + 8, 42), lab, font=f2, fill=white)
        cx, cy, r = 256, 170, 105
        d.ellipse([cx - r, cy - r, cx + r, cy + r], fill=(235, 235, 240), outline=white, width=3)
        d.chord([cx - r, cy - r, cx + r, cy + r], 0, 180, fill=(70, 72, 84))
        for k in range(-4, 5):
            y = cy - k * 20
            half = 40 if k % 2 == 0 else 20
            d.line([(cx - half, y), (cx + half, y)], fill=(30, 30, 30) if k > 0 else (250, 250, 250), width=2)
        for k in range(36):
            a2 = math.radians(k * 10)
            l = 14 if k % 3 == 0 else 7
            d.line([(cx + math.cos(a2) * (r + 3), cy + math.sin(a2) * (r + 3)),
                    (cx + math.cos(a2) * (r + 3 + l), cy + math.sin(a2) * (r + 3 + l))], fill=white, width=2)
        d.line([(cx - 60, cy), (cx - 15, cy)], fill=yel, width=4)
        d.line([(cx + 15, cy), (cx + 60, cy)], fill=yel, width=4)
        d.line([(cx, cy - r - 4), (cx, cy - r + 12)], fill=green, width=4)
        # HSI
        hx, hy, hr = 256, 410, 80
        d.ellipse([hx - hr, hy - hr, hx + hr, hy + hr], outline=white, width=2)
        for k in range(36):
            a2 = math.radians(k * 10 - 90)
            l = 12 if k % 3 == 0 else 6
            d.line([(hx + math.cos(a2) * hr, hy + math.sin(a2) * hr), (hx + math.cos(a2) * (hr - l), hy + math.sin(a2) * (hr - l))], fill=white, width=2)
        d.polygon([(hx, hy - 50), (hx - 9, hy + 20), (hx + 9, hy + 20)], fill=yel)
        d.polygon([(hx, hy - hr + 4), (hx - 8, hy - hr - 10), (hx + 8, hy - hr - 10)], fill=mag)
        d.text((14, 330), "75  KEAS", font=f2, fill=white)
        d.text((400, 330), f"X-Trk {rng.randint(0, 99)}.0", font=f2, fill=white)
        d.line([(0, 488), (512, 488)], fill=white, width=1)
        for k, lab in enumerate(("UP", "A/E PFD", "ORBIT", "DATA BUS", "MEDS RST", "MSG ACK")):
            d.rectangle([4 + k * 85, 492, 84 + k * 85, 510], outline=white, width=1)
            d.text((10 + k * 85, 494), lab, font=ImageFont.truetype(MONO, 12), fill=white)
    else:
        d.text((16, 12), f"{rng.choice(WORDS)} SYS SUMM {rng.randint(1, 3)}", font=f, fill=cyan)
        for k in range(6):
            x = 30 + k * 78
            h = rng.randint(60, 220)
            d.rectangle([x, 380 - h, x + 40, 380], outline=green, width=2)
            d.rectangle([x + 4, 380 - h * rng.uniform(0.3, 0.95), x + 36, 376], fill=green)
            d.text((x, 390), rng.choice(WORDS)[:4], font=f, fill=white)
        for k in range(6):
            d.text((20, 60 + k * 26), f"{rng.choice(WORDS)[:6]:6s} {rng.randint(0, 999):4d} {rng.choice(WORDS)[:5]:5s} {rng.randint(0, 99):3d}",
                   font=f, fill=white if k % 2 else cyan)
        d.line([(20, 440), (490, 440)], fill=mag, width=2)
        d.text((20, 455), f"MET 000/{rng.randint(0, 23):02d}:{rng.randint(0, 59):02d}:{rng.randint(0, 59):02d}", font=f, fill=yel)
    return img

"""
Monster Forge - prototype.

Turns hand-drawn masks + line art into a finished monster whose look comes from the FLOOR it is on:
  - colours are derived from the tile's palette (no hand-picked hex values)
  - shading comes from map lights (sun = direction, torch = point light with colour + falloff)
  - smoke parts are filled with the floor's own cloud texture, tinted and blown by the floor's wind

What the artist provides (per part, all full-canvas PNGs, colour ignored - only the shape matters):
  <part>_fill.png    the part's shape (body, beak, leg_left...)
  <part>_shade.png   line art / interior strokes for that part
  smoke.png          (optional) where the part dissolves into the floor's clouds
  highlight.png      (optional) where shine is allowed to appear
The bird has no smoke/highlight masks yet, so this script draws stand-ins for them.

Run from the repository root:
  python3 tools/monster_forge_prototype.py <out_dir> [<floor1_screenshot.png>]
The floor 1 screenshot comes from the game:
  dotnet run --project src/Chasm.Tools -- --mode world --arg f1_0_0 --smoke-test 240 --screenshot <file>
"""
import colorsys
import json
import math
import os
import sys

import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont

ART = "content/art"
BIRD = f"{ART}/monsters/bird/idle/01"
N = 384                       # working canvas (art is imported at ~3x game size)
GAME = 150                    # on-screen size in px

# ------------------------------------------------------------------ the house style (one preset for every monster)
STYLE = dict(
    bands=(0.22, 0.62),       # toon light bands (0 = shadow, 1 = fully lit)
    band_soft=0.07,
    shadow_mix=0.38,          # how far shadows lean toward the floor's shadow colour
    bump=34.0,                # how round parts look
    outline_px=7,             # at the 3x canvas (~2.5 px in game)
    line_alpha=0.55,
    ao=0.38,
    rim=0.55,
    grain=0.06,
)

# part name -> colour role
ROLES = {"body": "body", "beak": "accent", "eye": "eye", "leg_left": "leg", "leg_right": "leg"}
ORDER = ["leg_left", "leg_right", "body", "beak", "eye"]           # back to front


# ------------------------------------------------------------------ small helpers
def load(p):
    return np.asarray(Image.open(p).convert("RGBA"), np.float32) / 255.0

def blur(a, r):
    im = Image.fromarray(np.clip(a * 255, 0, 255).astype(np.uint8))
    return np.asarray(im.filter(ImageFilter.GaussianBlur(r)), np.float32) / 255.0

def dilate(a, px):
    im = Image.fromarray(np.clip(a * 255, 0, 255).astype(np.uint8))
    return np.asarray(im.filter(ImageFilter.MaxFilter(px | 1)), np.float32) / 255.0

def smooth(e0, e1, x):
    t = np.clip((x - e0) / (e1 - e0), 0, 1)
    return t * t * (3 - 2 * t)

def hexc(h):
    return np.array([int(h[i:i + 2], 16) for i in (1, 3, 5)], np.float32) / 255.0

def hls(rgb):
    return colorsys.rgb_to_hls(*[float(x) for x in rgb])

def from_hls(h, l, s):
    return np.array(colorsys.hls_to_rgb(h % 1.0, min(max(l, 0), 1), min(max(s, 0), 1)), np.float32)

def hue_dist(a, b):
    d = abs(a - b) % 1.0
    return min(d, 1 - d)

def tohex(c):
    return "#%02x%02x%02x" % tuple(int(round(x * 255)) for x in np.clip(c, 0, 1))


# ------------------------------------------------------------------ 1. read the floor
class Floor:
    """Everything a monster's look is derived from: the tile's colours + the floor's clouds and wind."""

    def __init__(self, name, tile_img, crop, stand, floor_json):
        self.name = name
        full = Image.open(tile_img).convert("RGB")
        self.tile = np.asarray(full.crop(crop), np.float32) / 255.0
        self.stand = (stand[0] - crop[0], stand[1] - crop[1])          # where the monster's feet go
        d = json.load(open(floor_json))
        clouds = [c for c in d["Clouds"] if c.get("Enabled", True)]

        # wind = speed-weighted sum of the floor's cloud layers (0 deg = right, 90 = down, like the editor)
        wx = sum(c["Speed"] * math.cos(math.radians(c["Direction"])) for c in clouds)
        wy = sum(c["Speed"] * math.sin(math.radians(c["Direction"])) for c in clouds)
        sp = math.hypot(wx, wy) or 1.0
        self.wind = (wx / sp, wy / sp)
        self.wind_speed = sp / max(1, len(clouds))
        fastest = max(clouds, key=lambda c: c["Speed"])
        tex_path = os.path.join(ART, fastest["Texture"])
        tex = Image.open(tex_path).convert("RGBA")
        g = np.asarray(tex.convert("L"), np.float32) / 255.0
        if tex.getextrema()[3][0] < 255:                                 # transparent cloud art: use alpha
            g = np.asarray(tex.getchannel("A"), np.float32) / 255.0
        self.cloud = (g - g.min()) / (g.max() - g.min() + 1e-6)           # 0..1 density
        self.cloud_tint = hexc(fastest["Tint"])
        self.cloud_file = fastest["Texture"]
        self.palette = self._palette()

    def _palette(self):
        img = Image.fromarray((self.tile * 255).astype(np.uint8))
        q = img.resize((img.width // 4, img.height // 4)).quantize(8)
        pal = q.getpalette()
        cols = [(n, np.array(pal[i * 3:i * 3 + 3], np.float32) / 255) for n, i in sorted(q.getcolors(), reverse=True)]
        x, y = self.stand
        patch = self.tile[max(0, y - 40):y + 10, max(0, x - 60):x + 60].reshape(-1, 3)
        ground = np.median(patch, axis=0)
        gh, gl, gs = hls(ground)
        scene_sat = float(np.mean([hls(c)[2] for _, c in cols]))
        darkest = min((c for _, c in cols), key=lambda c: hls(c)[1])
        brightest = max((c for _, c in cols), key=lambda c: hls(c)[1])

        # body hue: far from the ground's hue, preferring hues that already exist in the scene
        cands = [((gh + 0.5) % 1, 0.0)]                                  # complement of the ground
        for n, c in cols:
            h, l, s = hls(c)
            if s > 0.18:
                cands.append((h, 0.08))                                  # small bonus: "belongs" to the scene
        bh = max(cands, key=lambda hb: min(hue_dist(hb[0], gh), 0.35) + hb[1])[0]
        if hue_dist(bh, gh) < 0.2:
            bh = (gh + 0.5) % 1
        # value: clearly darker than bright ground, clearly lighter than dark ground
        bl = gl - 0.24 if gl > 0.5 else min(0.62, gl + 0.3)
        bs = float(np.clip(scene_sat * 0.9 + 0.1, 0.3, 0.6))
        body = from_hls(bh, bl, bs)
        # accent: a neighbour of the body hue, as far from the ground as possible, warm preferred
        def warm(h): return 0.15 if hue_dist(h, 0.09) < 0.08 else 0.0
        ah = max([bh + o for o in (-0.2, -0.15, 0.15, 0.2)], key=lambda h: hue_dist(h % 1, gh) + warm(h % 1)) % 1
        accent = from_hls(ah, 0.6, 0.8)
        leg = from_hls(ah, 0.42, 0.55)
        eye = from_hls(ah, 0.9, 0.75)
        # shadows lean cool (toward blue-violet) from the scene's darkest colour, so they never go muddy
        dh, dl, ds = hls(darkest)
        d = ((0.66 - dh + 0.5) % 1) - 0.5
        shadow = from_hls(dh + d * 0.6, 0.24, 0.4)
        outline = from_hls(bh, 0.1, 0.4)
        sky = brightest * 0.6 + self.cloud_tint * 0.4
        return dict(body=body, accent=accent, leg=leg, eye=eye, shadow=shadow, outline=outline,
                    rim=sky, ground=ground, tile=[c for _, c in cols])


# ------------------------------------------------------------------ 2. lights placed on the map
class Sun:
    def __init__(self, direction, colour, intensity=1.0, ambient="#9fb4d0", ambient_amt=0.35):
        d = np.array(direction, np.float32); self.d = d / np.linalg.norm(d)
        self.colour = hexc(colour); self.i = intensity
        self.ambient = hexc(ambient); self.ambient_amt = ambient_amt

    def at(self, wx, wy, wz):
        ones = np.ones_like(wx)
        return [self.d[0] * ones, self.d[1] * ones, self.d[2] * ones], self.i * ones


class Torch:
    def __init__(self, pos, colour, radius=260, intensity=1.6, height=70):
        self.pos = pos; self.colour = hexc(colour); self.radius = radius; self.i = intensity; self.h = height

    def at(self, wx, wy, wz):
        lx, ly, lz = self.pos[0] - wx, self.pos[1] - wy, self.h - wz
        dist = np.sqrt(lx * lx + ly * ly + lz * lz) + 1e-3
        att = self.i / (1 + (dist / self.radius) ** 2 * 4)
        return [lx / dist, ly / dist, lz / dist], att


# ------------------------------------------------------------------ 3. the artist's input
def load_parts():
    parts = {}
    for p in ORDER:
        fill = load(f"{BIRD}/{p}_fill.png") if os.path.exists(f"{BIRD}/{p}_fill.png") else load(f"{BIRD}/{p}.png")
        shade = f"{BIRD}/{p}_shade.png"
        lines = load(shade)[..., 3] if os.path.exists(shade) else np.zeros((N, N), np.float32)
        # The bird was painted with a crayon brush, so its layers are grainy. Real input would be a solid fill;
        # close the grain into a solid shape here (fill + its strokes, blurred, thresholded).
        solid = smooth(0.28, 0.42, blur(np.clip(fill[..., 3] + lines, 0, 1), 2.5))
        parts[p] = dict(mask=solid, lines=smooth(0.35, 0.7, lines) * solid)
    yy, xx = np.mgrid[0:N, 0:N].astype(np.float32)
    body = parts["body"]["mask"]
    # STAND-IN masks (the artist would draw these as two extra layers)
    smoke = body * smooth(205, 120, xx)                                 # the tail feathers turn to cloud
    highlight = body * smooth(250, 120, yy) * smooth(60, 160, xx)       # shine only on the back and neck
    return parts, smoke, highlight, (290, 345)                         # feet point on the canvas


# ------------------------------------------------------------------ 4. render one frame
def render(parts, smoke_m, hi_m, floor, lights, origin, t=0.0, style=STYLE, stage=99):
    pal = floor.palette
    yy, xx = np.mgrid[0:N, 0:N].astype(np.float32)
    scale = GAME / N
    wx, wy = origin[0] + xx * scale, origin[1] + yy * scale            # each pixel's position on the map
    rgb = np.zeros((N, N, 3), np.float32); A = np.zeros((N, N), np.float32)
    names = list(parts)
    main_dir = None

    for i, name in enumerate(names):
        a = parts[name]["mask"]
        if a.max() == 0:
            continue
        base = pal[ROLES[name]]
        col = np.broadcast_to(base, (N, N, 3)).copy()
        if stage >= 1:
            # height field from the shape alone -> normals
            h = 0.5 * blur(a, 5) + 0.5 * blur(a, 14)
            h = np.sqrt(np.clip(h / (h.max() + 1e-6), 0, 1)) * a
            gy, gx = np.gradient(h)
            nx, ny, nz = -gx * style["bump"], -gy * style["bump"], np.ones_like(h)
            ln = np.sqrt(nx * nx + ny * ny + nz * nz); nx, ny, nz = nx / ln, ny / ln, nz / ln
            wz = h * 25
            diffuse = np.zeros((N, N, 3), np.float32); amb = np.zeros(3, np.float32)
            for L in lights:
                (lx, ly, lz), att = L.at(wx, wy, wz)
                lam = np.clip(nx * lx + ny * ly + nz * lz, 0, 1) * att
                diffuse += lam[..., None] * L.colour
                if isinstance(L, Sun):
                    amb += L.ambient * L.ambient_amt
                if main_dir is None or isinstance(L, Torch):
                    main_dir = (float(np.mean(lx)), float(np.mean(ly)))
            lit = diffuse.mean(axis=2)
            tint = diffuse / (lit[..., None] + 1e-4)
            band = sum(smooth(b - style["band_soft"], b + style["band_soft"], lit) for b in style["bands"]) / len(style["bands"])
            shadow_col = base * 0.55 * (1 - style["shadow_mix"]) + pal["shadow"] * style["shadow_mix"] + base * amb * 0.35
            lit_col = base * (0.45 + 0.55 * tint) * 1.08
            col = shadow_col + (lit_col - shadow_col) * band[..., None]
            shine = smooth(0.8, 0.95, lit) * hi_m
            col += (np.clip(tint * 0.9 + 0.1, 0, 1) - col) * (shine * 0.45)[..., None]
        if stage >= 2:
            front = np.clip(sum(parts[n]["mask"] for n in names[i + 1:]) if i + 1 < len(names) else np.zeros_like(a), 0, 1)
            ao = blur(front, 7) * (1 - front)
            col *= (1 - style["ao"] * ao)[..., None]
            edge = np.clip(a - blur(a, 3), 0, 1) * 2
            if main_dir:
                rim = edge * np.clip(-(gx * main_dir[0] + gy * main_dir[1]) * 40, 0, 1)
                col += (pal["rim"] - col) * (rim * style["rim"])[..., None]
            la = parts[name]["lines"] * style["line_alpha"]
            col += (pal["outline"] - col) * la[..., None]
            grain = (np.random.default_rng(7).random((N, N)).astype(np.float32) - 0.5)
            col *= (1 + blur(grain + 0.5, 0.8)[..., None] * 0 + grain[..., None] * style["grain"])
        rgb = col * a[..., None] + rgb * (1 - a[..., None]); A = a + A * (1 - a)

    # smoke: the floor's own cloud texture, tinted, scrolling with the floor's wind
    trail_rgb = np.zeros_like(rgb); trail_a = np.zeros_like(A)
    if stage >= 3 and smoke_m.max() > 0:
        ch, cw = floor.cloud.shape
        off = np.array(floor.wind) * floor.wind_speed * t * 4
        sy = ((yy * 2 - off[1]).astype(int)) % ch; sx = ((xx * 2 - off[0]).astype(int)) % cw
        dens = smooth(0.25, 0.75, floor.cloud[sy, sx])
        smoke_col = floor.cloud_tint * 0.55 + pal["rim"] * 0.25 + pal["body"] * 0.2
        keep = 1 - smoke_m
        A_body = A * (keep + smoke_m * dens)
        rgb = rgb * keep[..., None] + (rgb * 0.4 + smoke_col * 0.6) * smoke_m[..., None]
        # wisps drifting downwind, drawn behind the monster
        src = smoke_m * dens
        for k in range(1, 7):
            dx, dy = (np.array(floor.wind) * k * 11 + [0, -k * 2]).astype(int)
            w = np.roll(np.roll(blur(src, 1 + k), dy, 0), dx, 1) * (0.6 ** k)
            trail_rgb = smoke_col * w[..., None] + trail_rgb * (1 - w[..., None]); trail_a = w + trail_a * (1 - w)
        A = A_body
    else:
        keep = np.ones_like(A)

    if stage >= 2:
        sil = np.clip(sum(p["mask"] for p in parts.values()), 0, 1) * keep
        ring = blur(dilate(sil, style["outline_px"]), 0.6) * (1 - A)
        rgb = rgb * A[..., None] + pal["outline"] * ring[..., None]; A = A + ring
        rgb = rgb / np.maximum(A, 1e-4)[..., None]
    # put the trail underneath
    out_a = A + trail_a * (1 - A)
    out_rgb = (rgb * A[..., None] + trail_rgb * (trail_a * (1 - A))[..., None]) / np.maximum(out_a, 1e-4)[..., None]
    img = np.dstack([np.clip(out_rgb, 0, 1), np.clip(out_a, 0, 1)])
    return Image.fromarray((img * 255).astype(np.uint8), "RGBA"), main_dir


# ------------------------------------------------------------------ 5. put it on the map
def place(floor, sprite, lights, main_dir, bob=0.0, night=None, torch_glow=None):
    tile = floor.tile.copy()
    H, W, _ = tile.shape
    if night is not None:
        tile = tile * hexc(night)
    if torch_glow is not None:
        yy, xx = np.mgrid[0:H, 0:W].astype(np.float32)
        for L in lights:
            if isinstance(L, Torch):
                d = np.hypot(xx - L.pos[0], yy - L.pos[1])
                g = np.clip(L.i / (1 + (d / L.radius) ** 2 * 4), 0, 1.2)
                tile = tile + floor.tile * L.colour * g[..., None] * 0.55
    bg = Image.fromarray((np.clip(tile, 0, 1) * 255).astype(np.uint8)).convert("RGBA")
    fx, fy = floor.stand
    feet = (290 * GAME / N, 345 * GAME / N)
    ox, oy = int(fx - feet[0]), int(fy - feet[1] + bob)
    # ground shadow, pushed away from the main light
    dx, dy = (main_dir or (0, -1))
    sw = int(GAME * 0.55); sh = Image.new("RGBA", (sw * 2, sw))
    ImageDraw.Draw(sh).ellipse((sw * 0.5, sw * 0.3, sw * 1.5, sw * 0.7), fill=tuple(int(c * 255) for c in floor.palette["shadow"] * 0.6) + (150,))
    sh = sh.filter(ImageFilter.GaussianBlur(5))
    bg.alpha_composite(sh, (int(fx - sw - dx * 14), int(fy - sw * 0.5 - dy * 6)))
    bg.alpha_composite(sprite.resize((GAME, GAME), Image.LANCZOS), (ox, oy))
    for L in lights:                                                   # draw the torch itself
        if isinstance(L, Torch):
            x, y = int(L.pos[0]), int(L.pos[1])
            glow = Image.new("RGBA", (80, 80)); gd = ImageDraw.Draw(glow)
            gd.ellipse((10, 10, 70, 70), fill=tuple(int(c * 255) for c in L.colour) + (120,))
            bg.alpha_composite(glow.filter(ImageFilter.GaussianBlur(10)), (x - 40, y - 40))
            d = ImageDraw.Draw(bg)
            d.rectangle((x - 2, y + 4, x + 2, y + 34), fill=(50, 36, 30, 255))
            d.ellipse((x - 6, y - 10, x + 6, y + 6), fill=(255, 190, 90, 255)); d.ellipse((x - 3, y - 5, x + 3, y + 3), fill=(255, 245, 200, 255))
    return bg


# ------------------------------------------------------------------ 6. demo
def label(img, text, size=22):
    d = ImageDraw.Draw(img)
    try:
        f = ImageFont.truetype("/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf", size)
    except OSError:
        f = ImageFont.load_default()
    d.rectangle((0, 0, img.width, size + 14), fill=(18, 20, 30))
    d.text((10, 6), text, font=f, fill=(235, 235, 240))
    return img

def swatches(floor, w=380):
    keys = ["body", "accent", "leg", "eye", "shadow", "outline", "rim"]
    im = Image.new("RGB", (w, 96), (24, 26, 36)); d = ImageDraw.Draw(im)
    f = ImageFont.truetype("/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf", 11)
    for i, c in enumerate(floor.palette["tile"][:8]):
        d.rectangle((6 + i * 22, 6, 26 + i * 22, 26), fill=tohex(c))
    d.text((186, 10), "tile palette (read)", font=f, fill=(200, 200, 210))
    cw = (w - 12) // len(keys)
    for i, k in enumerate(keys):
        d.rectangle((6 + i * cw, 36, 6 + i * cw + cw - 4, 66), fill=tohex(floor.palette[k]))
        d.text((6 + i * cw, 70), k, font=f, fill=(200, 200, 210)); d.text((6 + i * cw, 82), tohex(floor.palette[k]), font=f, fill=(150, 150, 160))
    return im

def checker(sprite):
    bg = Image.new("RGBA", sprite.size, (205, 208, 215, 255))
    d = ImageDraw.Draw(bg)
    for y in range(0, sprite.height, 24):
        for x in range(0, sprite.width, 24):
            if (x // 24 + y // 24) % 2:
                d.rectangle((x, y, x + 23, y + 23), fill=(185, 188, 196, 255))
    bg.alpha_composite(sprite); return bg

def main():
    out = sys.argv[1] if len(sys.argv) > 1 else "forge_out"
    shot = sys.argv[2] if len(sys.argv) > 2 else None
    os.makedirs(out, exist_ok=True)
    parts, smoke_m, hi_m, _ = load_parts()

    floors = []
    if shot:
        floors.append(Floor("Floor 1 (new) - sun", shot, (950, 280, 1750, 720), (1300, 545), "content/defs/floors/floor_1.json"))
    arch_tile = os.path.join(out, "_archive_tile.png")
    d = f"{ART}/Archive/Original Art/tiles/floor1/0_0_0/"
    bgi = Image.new("RGBA", (1920, 1080), "#1a1d2e")
    for f in ["LowerRocks_0_0_0.png", "0_0_0.png", "ForeDarkFog_0_0_0.png"]:
        bgi.alpha_composite(Image.open(d + f).convert("RGBA"))
    bgi.convert("RGB").save(arch_tile)
    floors.append(Floor("Archive floor 1 - moonlight", arch_tile, (800, 250, 1600, 690), (1200, 520), "content/defs/floors/archive_floor_1.json"))

    for f in floors:
        print(f"{f.name}: wind {f.wind[0]:+.2f},{f.wind[1]:+.2f} speed {f.wind_speed:.0f}, clouds {f.cloud_file}")
        print("  " + "  ".join(f"{k}={tohex(v)}" for k, v in f.palette.items() if k != "tile"))

    def origin(f, bob=0):
        return (f.stand[0] - 290 * GAME / N, f.stand[1] - 345 * GAME / N + bob)

    # --- lights for each scene (these would be objects placed in the map editor)
    sun = Sun((-0.5, -0.7, 0.6), "#fff1d6", 1.15, ambient="#bfe8f0", ambient_amt=0.5)
    moon = Sun((0.6, -0.5, 0.55), "#a9c4ff", 0.85, ambient="#30406a", ambient_amt=0.4)
    scenes = []
    if shot:
        scenes.append((floors[0], [sun], {}))
        scenes.append((floors[0], [Sun((0, -1, 1), "#4a5a8a", 0.25, ambient="#202a48", ambient_amt=0.3), None], dict(night="#4a5478", torch_glow=True)))
    scenes.append((floors[-1], [moon], {}))

    # --- breakdown sheet (first floor)
    f0 = floors[0]; L0 = scenes[0][1]
    cols = []
    ids = np.zeros((N, N, 4), np.uint8)
    idc = {"body": (90, 160, 230), "beak": (240, 120, 60), "eye": (250, 240, 90), "leg_left": (120, 220, 140), "leg_right": (60, 180, 100)}
    for n, p in parts.items():
        m = p["mask"] > 0.5; ids[m] = idc[n] + (255,)
    lines = np.zeros((N, N, 4), np.uint8)
    la = np.clip(sum(p["lines"] for p in parts.values()), 0, 1); lines[..., 3] = (la * 255).astype(np.uint8)
    masks = Image.fromarray(ids).copy(); mk = np.asarray(masks).copy()
    sm = (smoke_m > 0.05); hm = (hi_m > 0.05)
    mk[sm] = (mk[sm] * 0.3 + np.array([80, 230, 255, 255]) * 0.7).astype(np.uint8)
    mk[hm & ~sm] = (mk[hm & ~sm] * 0.4 + np.array([255, 240, 120, 255]) * 0.6).astype(np.uint8)
    inputs = [("A. part shapes", Image.fromarray(ids)), ("B. line art", Image.fromarray(lines)),
              ("C. smoke + shine masks", Image.fromarray(mk))]
    for t, im in inputs:
        cols.append(label(checker(im).convert("RGB").resize((380, 380)), t, 18))
    stages = [(0, "1. floor palette"), (1, "2. + lights & shading"), (2, "3. + AO, rim, lines, outline"), (3, "4. + floor smoke & wind")]
    row2 = []
    for st, t in stages:
        s, _ = render(parts, smoke_m, hi_m, f0, L0, origin(f0), t=0.3, stage=st)
        row2.append(label(checker(s).convert("RGB").resize((380, 380)), t, 18))
    sheet = Image.new("RGB", (4 * 390 + 10, 790 + 310 + 10), (10, 10, 14))
    for i, c in enumerate(cols):
        sheet.paste(c, (10 + i * 390, 10))
    sheet.paste(label(swatches(f0, 380).convert("RGB"), "derived from " + f0.name.split(' - ')[0], 12), (10 + 3 * 390, 10))
    for i, c in enumerate(row2):
        sheet.paste(c, (10 + i * 390, 400))
    # row 3: finals on each scene
    finals = []
    for k, (f, lights, kw) in enumerate(scenes):
        if lights[-1] is None:
            lights = [lights[0], Torch((f.stand[0] - 120, f.stand[1] - 70), "#ffa24a", radius=230, intensity=1.7, height=80)]
        s, md = render(parts, smoke_m, hi_m, f, lights, origin(f), t=0.3)
        x, y = f.stand
        img = place(f, s, lights, md, **kw).convert("RGB").crop((x - 255, y - 215, x + 255, y + 95))
        finals.append(label(img, ["Floor 1, sun", "Floor 1, night + torch", "Archive F1, moonlight"][k if shot else 2], 16))
    w3 = (4 * 390) // len(finals)
    for i, c in enumerate(finals):
        sheet.paste(c, (10 + i * (w3 + 5), 790))
    sheet.save(os.path.join(out, "forge_breakdown.png"))

    # --- animated: smoke drifting with the wind, torch circling the bird
    for k, (f, lights, kw) in enumerate(scenes):
        frames = []
        for fi in range(24):
            t = fi / 24
            bob = math.sin(t * 2 * math.pi) * 2
            ls = lights
            if lights[-1] is None:
                a = t * 2 * math.pi
                flick = 1.6 + 0.15 * math.sin(fi * 2.3) + 0.1 * math.sin(fi * 5.1)
                ls = [lights[0], Torch((f.stand[0] + math.cos(a) * 150, f.stand[1] - 40 + math.sin(a) * 70), "#ffa24a", 230, flick, 80)]
            s, md = render(parts, smoke_m, hi_m, f, ls, origin(f, bob), t=t * 6)
            x, y = f.stand
            frames.append(place(f, s, ls, md, bob=bob, **kw).convert("RGB").crop((x - 280, y - 230, x + 280, y + 110)))
        name = ["floor1_sun", "floor1_torch", "archive_moon"][k if shot else 2]
        frames[0].save(os.path.join(out, f"forge_{name}.gif"), save_all=True, append_images=frames[1:], duration=70, loop=0)
    print("wrote", out)


if __name__ == "__main__":
    main()

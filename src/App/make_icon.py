"""Draws the app's icon (app.ico next to this file): a twenty-sided die on the app's blue-to-violet tile."""
import math
import os
from PIL import Image, ImageDraw

N = 1024
here = os.path.dirname(os.path.abspath(__file__))

# the tile: the same diagonal blend as the logo mark in the page (#4a88f5 to #6b4de0)
a, b = (0x4A, 0x88, 0xF5), (0x6B, 0x4D, 0xE0)
tile = Image.new("RGB", (N, N))
px = tile.load()
for y in range(N):
    for x in range(N):
        t = (x + y) / (2 * (N - 1))
        px[x, y] = tuple(round(a[i] + (b[i] - a[i]) * t) for i in range(3))
mask = Image.new("L", (N, N), 0)
ImageDraw.Draw(mask).rounded_rectangle([40, 40, N - 40, N - 40], radius=220, fill=255)
icon = Image.new("RGBA", (N, N), (0, 0, 0, 0))
icon.paste(tile, (0, 0), mask)

# the die: a hexagon outline with the facets of an icosahedron seen corner-on
d = ImageDraw.Draw(icon)
cx, cy, r = N / 2, N / 2 + 6, 330
hexagon = [(cx + r * math.sin(math.radians(60 * i)), cy - r * math.cos(math.radians(60 * i))) for i in range(6)]
ri = r * 0.50
inner = [(cx + ri * math.sin(math.radians(120 * i)), cy - ri * math.cos(math.radians(120 * i)) + 20) for i in range(3)]
white, soft = (255, 255, 255, 255), (255, 255, 255, 60)
# see-through fills go on a layer of their own (drawing them straight on would replace the tile)
glass = Image.new("RGBA", (N, N), (0, 0, 0, 0))
g = ImageDraw.Draw(glass)
g.polygon(hexagon, fill=(255, 255, 255, 38))
g.polygon(inner, fill=soft)
icon = Image.alpha_composite(icon, glass)
d = ImageDraw.Draw(icon)
W = 34


def line(p, q):
    d.line([p, q], fill=white, width=W)
    for c in (p, q):
        d.ellipse([c[0] - W / 2, c[1] - W / 2, c[0] + W / 2, c[1] + W / 2], fill=white)


for i in range(6):
    line(hexagon[i], hexagon[(i + 1) % 6])
for i in range(3):
    line(inner[i], inner[(i + 1) % 3])
# each corner of the middle face reaches the nearest corners of the outline
line(inner[0], hexagon[0]); line(inner[0], hexagon[1]); line(inner[0], hexagon[5])
line(inner[1], hexagon[1]); line(inner[1], hexagon[2]); line(inner[1], hexagon[3])
line(inner[2], hexagon[3]); line(inner[2], hexagon[4]); line(inner[2], hexagon[5])

sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
icon.save(os.path.join(here, "app.ico"), sizes=[(s, s) for s in sizes])
icon.resize((256, 256), Image.LANCZOS).save(os.path.join(here, "app_preview.png"))
print("ok")

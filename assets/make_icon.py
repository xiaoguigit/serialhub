#!/usr/bin/env python3
"""
Generate the SerialHub icon (multi-size .ico + preview PNGs).

The mark: a DB9 serial connector on a rounded blue tile.  Everything is drawn
from primitives so the icon can be re-generated at any time, in any colourway.

    python3 assets/make_icon.py
"""
import os
from PIL import Image, ImageDraw

HERE = os.path.dirname(os.path.abspath(__file__))

TOP = (61, 139, 255)      # #3d8bff
BOTTOM = (16, 74, 196)    # #104ac4
INK = (255, 255, 255)

SIZES = [16, 20, 24, 32, 40, 48, 64, 128, 256]


def rounded_mask(size, radius_ratio=0.22):
    s = size * 4
    mask = Image.new("L", (s, s), 0)
    d = ImageDraw.Draw(mask)
    r = int(s * radius_ratio)
    d.rounded_rectangle([0, 0, s - 1, s - 1], radius=r, fill=255)
    return mask.resize((size, size), Image.LANCZOS)


def gradient(size):
    img = Image.new("RGB", (size, size))
    d = ImageDraw.Draw(img)
    for y in range(size):
        t = y / max(1, size - 1)
        c = tuple(int(TOP[i] + (BOTTOM[i] - TOP[i]) * t) for i in range(3))
        d.line([(0, y), (size, y)], fill=c)
    return img


def draw_glyph(d, size, simple):
    """DB9 connector: shell + pins."""
    w = size
    # shell
    sw = w * (0.66 if not simple else 0.72)
    sh = w * (0.46 if not simple else 0.40)
    x0 = (w - sw) / 2
    y0 = (w - sh) / 2
    r = w * 0.07
    d.rounded_rectangle([x0, y0, x0 + sw, y0 + sh], radius=r, fill=INK)
    # inner recess (cut-out)
    pad = w * (0.075 if not simple else 0.085)
    d.rounded_rectangle([x0 + pad, y0 + pad, x0 + sw - pad, y0 + sh - pad],
                        radius=r * 0.7, fill=(0, 0, 0, 0))
    # pins
    if simple:
        rows = [[0, 1, 2], [0, 1, 2]]
    else:
        rows = [[0, 1, 2, 3, 4], [0, 1, 2, 3]]
    dot_r = w * (0.030 if simple else 0.0235)
    inner_x0, inner_y0 = x0 + pad, y0 + pad
    inner_w, inner_h = sw - 2 * pad, sh - 2 * pad
    for ri, row in enumerate(rows):
        n = len(row)
        cy = inner_y0 + inner_h * (0.34 if ri == 0 else 0.68)
        for i in range(n):
            cx = inner_x0 + inner_w * (i + 1) / (n + 1)
            d.ellipse([cx - dot_r, cy - dot_r, cx + dot_r, cy + dot_r], fill=INK)


def render(size, simple):
    scale = 8 if size <= 64 else 2
    S = size * scale
    img = gradient(S).convert("RGBA")
    mask = rounded_mask(S)
    img.putalpha(mask)

    glyph = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    g = ImageDraw.Draw(glyph)
    draw_glyph(g, S, simple)
    img = Image.alpha_composite(img, glyph)
    return img.resize((size, size), Image.LANCZOS)


def main():
    simple_sizes = [16, 20, 24]
    images = []
    for s in SIZES:
        images.append(render(s, s in simple_sizes))

    ico = os.path.join(HERE, "serialhub.ico")
    big = images[-1]
    big.save(ico, format="ICO", sizes=[(s, s) for s in SIZES], bitmap_format="bmp")

    big.save(os.path.join(HERE, "serialhub-256.png"))

    # contact sheet for review: every size, on a light and a dark strip
    sheet_w, sheet_h = 900, 320
    sheet = Image.new("RGB", (sheet_w, sheet_h), (245, 246, 248))
    d = ImageDraw.Draw(sheet)
    d.rectangle([0, 160, sheet_w, sheet_h], fill=(24, 26, 30))
    x = 24
    for s, im in zip(SIZES, images):
        sheet.paste(im, (x, 80 - s // 2), im)
        sheet.paste(im, (x, 240 - s // 2), im)
        d.text((x, 300), str(s), fill=(120, 120, 120))
        x += s + 40
    sheet.save(os.path.join(HERE, "icon-preview.png"))
    print("wrote", ico)
    print("wrote", os.path.join(HERE, "icon-preview.png"))


if __name__ == "__main__":
    main()

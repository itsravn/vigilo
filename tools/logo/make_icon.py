"""Generates the Vigilo logo: src/Vigilo.App/Assets/vigilo.ico (16-256 px) and docs/logo.png (256 px).

Usage (from the repo root): python tools/logo/make_icon.py [A|B|C]
B: eye + pulse (default, the chosen logo), A: eye, C: shield + V. Requires Pillow.
Drawn at 1024 px, each size scaled separately (at 32 px and below lines get thicker and the pulse simplifies).
"""
import math
import os
import sys

from PIL import Image, ImageDraw

BG = (24, 27, 34, 255)
BLUE = (96, 165, 250, 255)
GREEN = (74, 222, 128, 255)
S = 1024


def eye_pts(cx, cy, w, h, n=240):
    top = [(cx - w / 2 + w * i / n, cy - h / 2 * math.sin(math.pi * i / n)) for i in range(n + 1)]
    bot = [(cx + w / 2 - w * i / n, cy + h / 2 * math.sin(math.pi * i / n)) for i in range(n + 1)]
    return top + bot


def rounded_line(d, pts, color, width):
    d.line(pts, fill=color, width=width, joint="curve")
    r = width / 2
    for x, y in (pts[0], pts[-1]):
        d.ellipse([x - r, y - r, x + r, y + r], fill=color)


def background(d):
    # Slight vertical gradient: more depth than a flat dark square, invisible at small sizes.
    top, bottom = (34, 39, 50), (17, 19, 25)
    mask = Image.new("L", (S, S), 0)
    ImageDraw.Draw(mask).rounded_rectangle([40, 40, S - 40, S - 40], radius=220, fill=255)
    grad = Image.new("RGBA", (S, S))
    gd = ImageDraw.Draw(grad)
    for y in range(S):
        u = y / (S - 1)
        gd.line([(0, y), (S, y)], fill=tuple(int(top[i] + (bottom[i] - top[i]) * u) for i in range(3)) + (255,))
    return grad, mask


def draw(variant, bold, small=False):
    im = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    if variant == "B":
        grad, mask = background(None)
        im.paste(grad, (0, 0), mask)
        d = ImageDraw.Draw(im)
        bg = (24, 27, 34, 255)
        # Eye: almond shape with slightly pointed ends (sin^0.85).
        w, h, t = 800, 540, (78 if small else 58) * bold
        d.polygon(eye_pts(512, 512, w, h), fill=BLUE)
        d.polygon(eye_pts(512, 512, w - 2.4 * t, h - 2 * t), fill=bg)
        # Pulse: flat - small bump - high peak - deep dip - flat. Simplifies at small sizes.
        if small:
            pulse = [(150, 512), (400, 512), (470, 380), (560, 650), (625, 512), (874, 512)]
        else:
            pulse = [(150, 512), (340, 512), (375, 470), (410, 512), (450, 512), (500, 360),
                     (565, 660), (615, 512), (670, 512), (705, 485), (740, 512), (874, 512)]
        rounded_line(d, pulse, GREEN, int((70 if small else 54) * bold))
        return im
    d = ImageDraw.Draw(im)
    d.rounded_rectangle([40, 40, S - 40, S - 40], radius=220, fill=BG)
    t = 62 * bold
    if variant == "A":
        w, h = 780, 480
        d.polygon(eye_pts(512, 512, w, h), fill=BLUE)
        d.polygon(eye_pts(512, 512, w - 2.6 * t, h - 2 * t), fill=BG)
        r = 130 * min(bold, 1.15)
        d.ellipse([512 - r, 512 - r, 512 + r, 512 + r], fill=BLUE)
        d.ellipse([512 - 45, 512 - 45, 512 + 45, 512 + 45], fill=BG)
    else:
        poly = [(512, 160), (830, 280), (830, 520)]
        for i in range(1, 61):
            u = i / 60
            poly.append((830 - 318 * u, 520 + 330 * math.sin(u * math.pi / 2)))
        for i in range(1, 61):
            u = i / 60
            poly.append((512 - 318 * u, 850 - 330 * (1 - math.cos(u * math.pi / 2))))
        poly.append((194, 280))
        d.polygon(poly, fill=BLUE)
        d.line([(370, 400), (512, 700), (654, 400)], fill=BG, width=int(80 * bold), joint="curve")
    return im


def main():
    variant = (sys.argv[1] if len(sys.argv) > 1 else "B").upper()
    root = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    frames = [draw(variant, 1.2 if s <= 24 else 1.1 if s <= 48 else 1.0, small=s <= 32).resize((s, s), Image.LANCZOS) for s in sizes]
    ico = os.path.join(root, "src", "Vigilo.App", "Assets", "vigilo.ico")
    frames[-1].save(ico, format="ICO", sizes=[(s, s) for s in sizes], append_images=frames[:-1])
    frames[-1].save(os.path.join(root, "docs", "logo.png"))
    print(ico)


if __name__ == "__main__":
    main()

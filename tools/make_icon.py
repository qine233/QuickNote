#!/usr/bin/env python3
"""Render QuickNote's application icon and package it as a Windows .ico.

The artwork is drawn, not traced from a screenshot: every colour comes from the
same tokens the WPF app uses (App.xaml), so the icon cannot drift away from the
UI. Geometry lives in a 1024 unit design space and is rendered at 4x, then
downsampled with Lanczos, which keeps the corners clean at 16 px.

    python3 tools/make_icon.py            # writes QuickNote/Assets/app.ico
    python3 tools/make_icon.py --preview  # + PNGs in assets/icon (all variants)

Re-run after changing any number below; the .ico is a build product.
"""

import argparse
import io
import struct
import sys
from pathlib import Path

from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parent.parent
OUT_ICO = ROOT / "QuickNote" / "Assets" / "app.ico"
OUT_PNG = ROOT / "QuickNote" / "Assets" / "app.png"
OUT_DIR = ROOT / "assets" / "icon"

SS = 4  # supersample factor
D = 1024  # design space

# Mirrors App.xaml.
BLUE = (0, 122, 255, 255)  # PrimaryColor #007AFF
ORANGE = (255, 149, 0, 255)  # AccentColor #FF9500
WHITE = (255, 255, 255, 255)
INK = (28, 28, 30, 255)  # TextPrimaryColor #1C1C1E
PAGE = (242, 242, 247, 255)  # BgMainColor #F2F2F7

# Layout, in design units.
TILE_R = 229  # iOS squircle for a 1024 tile
BUBBLE = (152, 150, 872, 560)
BUBBLE_R = 96
BAR1 = (232, 258, 760, 328)
BAR2 = (232, 362, 520, 432)
TAIL = [(272, 500), (400, 552), (256, 700)]  # base sits inside the bubble: no seam
CHIP = (556, 436, 884, 764)
CHIP_R = 92
GROOVE = (530, 410, 910, 790)  # blue gap that separates chip from bubble
GROOVE_R = 112


def s(v: float) -> int:
    """Design units -> canvas pixels."""
    return round(v * SS)


def rect(box) -> list:
    return [s(box[0]), s(box[1]), s(box[2]), s(box[3])]


def pts(points) -> list:
    return [(s(x), s(y)) for x, y in points]


def tile(draw) -> None:
    draw.rounded_rectangle([0, 0, s(D), s(D)], radius=s(TILE_R), fill=BLUE)


def bubble(draw) -> None:
    draw.rounded_rectangle(rect(BUBBLE), radius=s(BUBBLE_R), fill=WHITE)
    draw.polygon(pts(TAIL), fill=WHITE)


def bars(draw, color=BLUE) -> None:
    """Two script lines; the second stops short so the chip has room."""
    draw.rounded_rectangle(rect(BAR1), radius=s(35), fill=color)
    draw.rounded_rectangle(rect(BAR2), radius=s(35), fill=color)


def chip(canvas, draw, *, glyph: bool) -> None:
    """The image badge over the bubble's corner: QuickNote copies pictures too.

    The blue groove is drawn first. Without it the orange square and the white
    bubble fuse into one blob at tray sizes.
    """
    draw.rounded_rectangle(rect(GROOVE), radius=s(GROOVE_R), fill=BLUE)
    draw.rounded_rectangle(rect(CHIP), radius=s(CHIP_R), fill=ORANGE)
    if not glyph:
        return

    # The photo glyph needs its own layer to be clipped to the chip's corners.
    layer = Image.new("RGBA", canvas.size, (0, 0, 0, 0))
    g = ImageDraw.Draw(layer)
    g.ellipse([s(608), s(538), s(672), s(602)], fill=WHITE)  # sun
    g.polygon(pts([(588, 768), (692, 600), (796, 768)]), fill=WHITE)  # near peak
    g.polygon(pts([(752, 768), (836, 652), (900, 768)]), fill=WHITE)  # far peak
    clip = Image.new("L", canvas.size, 0)
    ImageDraw.Draw(clip).rounded_rectangle(rect(CHIP), radius=s(CHIP_R), fill=255)
    layer.putalpha(Image.composite(layer.getchannel("A"), Image.new("L", canvas.size, 0), clip))
    canvas.paste(layer, (0, 0), layer)


def render(variant: str, size: int) -> Image.Image:
    canvas = Image.new("RGBA", (size * SS, size * SS), (0, 0, 0, 0))
    draw = ImageDraw.Draw(canvas)

    if variant == "a":  # full: script lines + image chip
        tile(draw)
        bubble(draw)
        bars(draw)
        chip(canvas, draw, glyph=True)
    elif variant == "b":  # quiet: no chip, just the message
        tile(draw)
        bubble(draw)
        bars(draw)
    elif variant == "c":  # tiny-safe: bubble + dot, nothing to lose at 16 px
        tile(draw)
        bubble(draw)
        draw.rounded_rectangle(rect(GROOVE), radius=s(GROOVE_R), fill=BLUE)
        draw.rounded_rectangle(rect(CHIP), radius=s(CHIP_R), fill=ORANGE)
    else:
        raise SystemExit(f"unknown variant {variant}")

    return canvas.resize((size, size), Image.LANCZOS)


def png_bytes(img: Image.Image) -> bytes:
    buf = io.BytesIO()
    img.save(buf, "PNG", optimize=True)
    return buf.getvalue()


def bmp_entry(img: Image.Image) -> bytes:
    """32 bit BGRA DIB with an all-zero AND mask, rows bottom-up."""
    w, h = img.size
    rgba = img.convert("RGBA")
    pixels = bytearray()
    for y in range(h - 1, -1, -1):
        for x in range(w):
            r, g, b, a = rgba.getpixel((x, y))
            pixels += bytes((b, g, r, a))
    mask_row = b"\x00" * (((w + 31) // 32) * 4)
    header = struct.pack("<IiiHHIIiiII", 40, w, h * 2, 1, 32, 0, len(pixels), 0, 0, 0, 0)
    return header + bytes(pixels) + mask_row * h


def write_ico(path: Path, png256: Image.Image, bmp_sizes) -> None:
    """Small frames as BMP (readable everywhere), 256 as PNG (stays compact)."""
    images = [(img, "bmp") for img in bmp_sizes] + [(png256, "png")]
    entries, payloads = [], []
    offset = 6 + 16 * len(images)
    for img, kind in images:
        data = bmp_entry(img) if kind == "bmp" else png_bytes(img)
        w, h = img.size
        entries.append(struct.pack("<BBBBHHII", w % 256, h % 256, 0, 0, 1, 32, len(data), offset))
        payloads.append(data)
        offset += len(data)
    path.write_bytes(struct.pack("<HHH", 0, 1, len(images)) + b"".join(entries) + b"".join(payloads))


def preview(icon: Image.Image, out: Path) -> None:
    """The icon at the sizes Windows asks for, on light and on dark chrome."""
    sheet = Image.new("RGBA", (900, 320), PAGE)
    d = ImageDraw.Draw(sheet)
    d.rectangle([450, 0, 900, 320], fill=INK)
    d.rounded_rectangle([40, 30, 410, 250], radius=22, fill=WHITE)
    d.rounded_rectangle([490, 30, 860, 250], radius=22, fill=(60, 60, 62, 255))
    for origin in (70, 520):
        x = origin
        for size in (128, 64, 48, 32, 24, 16):
            frame = icon.resize((size, size), Image.LANCZOS)
            sheet.paste(frame, (x, 140 - size // 2), frame)
            x += size + 16
    sheet.save(out)


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--preview", action="store_true", help="also write PNG previews")
    args = ap.parse_args()

    OUT_ICO.parent.mkdir(parents=True, exist_ok=True)
    write_ico(
        OUT_ICO,
        png256=render("a", 256),
        bmp_sizes=[render("a", n) for n in (16, 24, 32, 48)],
    )
    print(f"wrote {OUT_ICO} ({OUT_ICO.stat().st_size} bytes)")

    # The title bar draws the mark at 22 logical px, which is 27-33 device px:
    # pointed at the .ico, WPF would hand back the 16 px tray frame and upscale
    # it. A plain PNG keeps the in-app mark crisp.
    render("a", 256).save(OUT_PNG, optimize=True)
    print(f"wrote {OUT_PNG} ({OUT_PNG.stat().st_size} bytes)")

    if args.preview:
        OUT_DIR.mkdir(parents=True, exist_ok=True)
        for v in ("a", "b", "c"):
            render(v, D).save(OUT_DIR / f"app-{v}-1024.png", optimize=True)
        preview(render("a", D), OUT_DIR / "preview.png")
        print(f"wrote previews to {OUT_DIR}")


if __name__ == "__main__":
    sys.exit(main())

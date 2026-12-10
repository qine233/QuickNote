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
    """Draw once in the 1024 design space, then resample to `size`.

    The canvas is always D*SS on purpose. It used to be size*SS while the
    coordinates stayed in design units, which meant every frame smaller than
    1024 only received the top-left corner of the artwork - and the 16/24/32
    frames, where the tile radius exceeded the canvas, came out completely
    transparent. That is a black tray icon and a one-corner Explorer icon.
    """
    canvas = Image.new("RGBA", (D * SS, D * SS), (0, 0, 0, 0))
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


def bmp_entry(img: Image.Image) -> bytes:
    """32 bit BGRA DIB with an AND mask, rows bottom-up.

    The mask is not decoration: a 32 bit icon carries transparency twice, in
    the alpha channel and in this 1-bit mask, and the renderers that predate
    alpha (or that are handed the icon by the shell) read the mask. An all-zero
    mask claims "every pixel is opaque", so a transparent corner becomes a black
    one. Bit set = transparent, rows padded to 32 bits, bottom row first.
    """
    w, h = img.size
    rgba = img.convert("RGBA")
    raw = rgba.tobytes()
    pixels = bytearray()
    mask = bytearray()
    stride = ((w + 31) // 32) * 4

    for y in range(h - 1, -1, -1):
        row = bytearray(raw[y * w * 4:(y + 1) * w * 4])
        row[0::4], row[2::4] = bytes(row[2::4]), bytes(row[0::4])  # RGBA -> BGRA
        pixels += row

        bits = bytearray(stride)
        for x in range(w):
            if raw[(y * w + x) * 4 + 3] < 128:
                bits[x >> 3] |= 0x80 >> (x & 7)
        mask += bits

    header = struct.pack("<IiiHHIIiiII", 40, w, h * 2, 1, 32, 0, len(pixels), 0, 0, 0, 0)
    return header + bytes(pixels) + bytes(mask)


def bmp_to_image(payload: bytes) -> Image.Image:
    """Read a frame back out of its DIB, for the sanity check below."""
    _, w, double_h, _, _, _, _, _, _, _, _ = struct.unpack_from("<IiiHHIIiiII", payload)
    h = double_h // 2
    body = payload[40:40 + w * h * 4]
    img = Image.new("RGBA", (w, h))
    px = img.load()
    stride = w * 4
    for y in range(h):
        row = body[(h - 1 - y) * stride:(h - y) * stride]
        for x in range(w):
            b, g, r, a = row[x * 4], row[x * 4 + 1], row[x * 4 + 2], row[x * 4 + 3]
            px[x, y] = (r, g, b, a)
    return img


def verify_frames(sizes) -> None:
    """Every frame must look like the master art, not like a corner of it.

    This is the guard for the bug that shipped in 1.8.0: the frames were
    cropped to the top-left of the design space, so the icon showed one corner
    and the tray was a black square. Frames are decoded back from their DIB and
    compared with the master resampled to the same size.
    """
    master = render("a", D)
    worst = 0.0
    for edge in sizes:
        expected = master.resize((edge, edge), Image.LANCZOS).convert("RGBA")
        actual = bmp_to_image(bmp_entry(render("a", edge)))
        a, b = actual.tobytes(), expected.tobytes()
        mean = sum(abs(x - y) for x, y in zip(a, b)) / len(a)
        worst = max(worst, mean)
        print(f"  {edge:3d}px vs master: mean channel diff {mean:.1f}")

    if worst > 12.0:
        raise SystemExit(
            f"frame check failed (mean diff {worst:.1f}): the artwork is cropped "
            "or misaligned - do not ship this .ico")


def write_ico(path: Path, sizes) -> None:
    """Every frame as a plain 32 bit BMP.

    PNG-compressed entries are smaller, but the toolchain does not agree on
    them: the compiler that copies the .ico into the exe, Explorer and GDI+
    each parse them differently, and the result on Windows was an icon showing
    only one corner. Uncompressed costs ~290 KB in the exe and is understood
    everywhere.
    """
    images = [bmp_entry(render("a", n)) for n in sizes]
    offset = 6 + 16 * len(images)
    entries = []
    for edge, data in zip(sizes, images):
        entries.append(struct.pack("<BBBBHHII", edge % 256, edge % 256, 0, 0, 1, 32, len(data), offset))
        offset += len(data)
    path.write_bytes(struct.pack("<HHH", 0, 1, len(images)) + b"".join(entries) + b"".join(images))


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
    sizes = (16, 24, 32, 48, 256)
    verify_frames(sizes)
    write_ico(OUT_ICO, sizes=sizes)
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

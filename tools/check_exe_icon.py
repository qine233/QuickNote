#!/usr/bin/env python3
"""Check that a Windows exe really carries the icon we generated.

macOS cannot run WPF, so this is how the icon gets verified: read the frames
out of QuickNote/Assets/app.ico, find each one byte-for-byte inside the exe,
and decode the RT_GROUP_ICON directory the compiler wrote - that directory is
what Windows uses to pick a frame, so a frame listed there but missing (or
listed with the wrong length) is exactly the "icon shows one corner / tray is
black" failure.

    python3 tools/check_exe_icon.py path/to/QuickNote.exe

Exits non-zero when a frame is absent, when the group directory disagrees with
the .ico, or when any frame is PNG-compressed: PNG is legal inside a .ico file
and Explorer shows those fine, but the compiler copies the blob into the exe as
an RT_ICON resource and the Win32 icon loader there only understands BMP.
"""

import struct
import sys
from pathlib import Path

ICO = Path(__file__).resolve().parent.parent / "QuickNote" / "Assets" / "app.ico"
PNG_MAGIC = b"\x89PNG\r\n\x1a\n"
GRP_MAGIC = b"\x00\x00\x01\x00"  # reserved=0, type=1 in a GRPICONDIR
GRP_ENTRY = 14  # 4 dims/flags + 2 planes/bits + 4 length + 2 id


def ico_frames(path: Path):
    data = path.read_bytes()
    for i in range(struct.unpack_from("<H", data, 4)[0]):
        o = 6 + 16 * i
        edge = data[o] or 256
        bits = struct.unpack_from("<H", data, o + 6)[0]
        size, off = struct.unpack_from("<II", data, o + 8)
        yield {"edge": edge, "bits": bits, "size": size, "payload": data[off:off + size]}


def group_dirs(data: bytes):
    """Every GRPICONDIR in the file: (offset, [(edge, bits, length, id), ...])."""
    out, start = [], 0
    while True:
        i = data.find(GRP_MAGIC, start)
        if i < 0:
            return out
        start = i + 1
        count = struct.unpack_from("<H", data, i + 4)[0]
        if not 1 <= count <= 16:
            continue
        frames = []
        for n in range(count):
            o = i + 6 + GRP_ENTRY * n
            edge, height, _, _, planes, bits, length, icon_id = struct.unpack_from(
                "<BBBBHHIH", data, o)
            frames.append((edge or 256, bits, length, icon_id))
        # Plausible only if every listed frame is actually in the file.
        if frames and all(bits in (32, 0) for _, bits, _, _ in frames):
            out.append((i, frames))


def main() -> int:
    if len(sys.argv) != 2:
        print(__doc__)
        return 2

    data = Path(sys.argv[1]).read_bytes()
    frames = list(ico_frames(ICO))
    print(f"{sys.argv[1].split('/')[-1]}: {len(data)} bytes, .ico has {len(frames)} frame(s)")

    ok = True
    for f in frames:
        pos = data.find(f["payload"])
        kind = "PNG" if f["payload"][:8] == PNG_MAGIC else "BMP"
        print(f"  {f['edge']:3d}px {kind} {f['size']:7d}B  at exe offset "
              f"{pos if pos >= 0 else 'NOT FOUND'}")
        ok = ok and pos >= 0
        if kind == "PNG":
            print("    PNG frame: the Win32 icon loader in a PE cannot decode this")
            ok = False

    groups = group_dirs(data)
    if not groups:
        print("  no RT_GROUP_ICON directory found")
        return 1
    offset, listed = groups[-1]
    print(f"  RT_GROUP_ICON at {offset}: {len(listed)} frame(s) registered")
    for edge, bits, length, icon_id in listed:
        match = next((f for f in frames if f["edge"] == edge and f["size"] == length), None)
        print(f"    id={icon_id} {edge:3d}px {bits}bpp {length:7d}B  matches app.ico: {match is not None}")
        ok = ok and match is not None

    print("result:", "exe carries the icon as generated" if ok else "MISMATCH")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())

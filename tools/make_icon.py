"""Generates src/SSHTunnel/Assets/app.ico (design: docs/design.md §6.2).

Usage: python tools/make_icon.py [--preview DIR]
Requires Pillow. The generated app.ico is committed, so building the app does not need Python.
"""
import argparse
import io
import struct
from pathlib import Path

from PIL import Image, ImageDraw

SIZES = [16, 20, 24, 32, 40, 48, 64, 256]
BACKGROUND = (0x1E, 0x3A, 0x5F, 255)  # dark navy
TUNNEL = (255, 255, 255, 255)          # white arch
ARROW = (0x4F, 0xC3, 0xF7, 255)        # light blue
SUPERSAMPLE = 8
ROOT = Path(__file__).resolve().parent.parent


def render(size: int) -> Image.Image:
    small = size <= 24
    s = size * SUPERSAMPLE
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)

    def px(v: float) -> int:
        return round(v * s)

    # Rounded-square background.
    margin = 0.03 if small else 0.04
    d.rounded_rectangle([px(margin), px(margin), px(1 - margin), px(1 - margin)], radius=px(0.22), fill=BACKGROUND)

    # Tunnel entrance: semicircle on top of two legs.
    # Wide and low so it reads as a tunnel mouth rather than the letter "A".
    stroke = 0.12 if small else 0.08
    left, right, bottom = (0.16, 0.84, 0.86) if small else (0.15, 0.85, 0.84)
    radius = (right - left) / 2
    cy = 0.53
    w = px(stroke)
    d.arc([px(left), px(cy - radius), px(right), px(cy + radius)], start=180, end=360, fill=TUNNEL, width=w)
    d.rectangle([px(left), px(cy), px(left) + w, px(bottom)], fill=TUNNEL)
    d.rectangle([px(right) - w, px(cy), px(right), px(bottom)], fill=TUNNEL)

    # Arrow passing through the tunnel, left to right.
    y = 0.64
    if small:
        # Head only: a bold triangle stays readable at 16 px.
        d.polygon([(px(0.36), px(y - 0.18)), (px(0.70), px(y)), (px(0.36), px(y + 0.18))], fill=ARROW)
    else:
        # Arrow stays inside the tunnel mouth.
        shaft = 0.09
        head_x = 0.58
        d.rectangle([px(0.30), px(y - shaft / 2), px(head_x), px(y + shaft / 2)], fill=ARROW)
        d.polygon([(px(head_x - 0.03), px(y - 0.15)), (px(0.74), px(y)), (px(head_x - 0.03), px(y + 0.15))], fill=ARROW)

    return img.resize((size, size), Image.Resampling.LANCZOS)


def write_ico(path: Path, images: list[Image.Image]) -> None:
    """ICO with PNG-compressed entries (supported since Windows Vista)."""
    blobs = []
    for im in images:
        buf = io.BytesIO()
        im.save(buf, format="PNG")
        blobs.append(buf.getvalue())

    header = struct.pack("<HHH", 0, 1, len(images))
    offset = 6 + 16 * len(images)
    entries = b""
    for im, blob in zip(images, blobs):
        dim = 0 if im.width >= 256 else im.width  # 0 means 256
        entries += struct.pack("<BBBBHHII", dim, dim, 0, 0, 1, 32, len(blob), offset)
        offset += len(blob)
    path.write_bytes(header + entries + b"".join(blobs))


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--preview", type=Path, help="also write per-size PNGs and an 8x zoomed contact sheet here")
    args = parser.parse_args()

    images = [render(size) for size in SIZES]
    out = ROOT / "src" / "SSHTunnel" / "Assets" / "app.ico"
    write_ico(out, images)
    print(f"wrote {out} ({', '.join(map(str, SIZES))} px)")

    if args.preview:
        args.preview.mkdir(parents=True, exist_ok=True)
        zoom = 4
        sheet_w = sum(min(s, 64) * zoom + 16 for s in SIZES) + 16
        for bg_name, bg in (("light", (243, 243, 243, 255)), ("dark", (32, 32, 32, 255))):
            sheet = Image.new("RGBA", (sheet_w, 64 * zoom + 32), bg)
            x = 16
            for im in images:
                shown = im if im.width <= 64 else im.resize((64, 64), Image.Resampling.LANCZOS)
                big = shown.resize((shown.width * zoom, shown.height * zoom), Image.Resampling.NEAREST)
                sheet.alpha_composite(big, (x, 16))
                x += big.width + 16
            sheet.save(args.preview / f"icon-sheet-{bg_name}.png")
        images[-1].save(args.preview / "icon-256.png")
        print(f"previews in {args.preview}")


if __name__ == "__main__":
    main()

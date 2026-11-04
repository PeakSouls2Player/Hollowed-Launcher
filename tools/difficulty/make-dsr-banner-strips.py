"""Renders the DSR area-popup tier lines ("DIFFICULTY LEVEL 7 ZONE") into data/difficulty/dsr-banner-strips.bin.

The launcher draws one of these under each area-name sprite (DsrMapNameBanner). Two 8-bit channels per pixel: the
text's coverage and a soft shadow's; the launcher colours the text per tier (TierStyle.Colour), so the colours live in
one place. Font: Liberation Serif (SIL OFL 1.1), letter-spaced capitals.

Format: "DSCSTRP1", then deflate (raw zlib stream) of: int32 count, per strip int32 tier, int32 width, int32 height,
width*height*2 bytes (text, shadow) row by row. Little endian.

Run: python3 tools/difficulty/make-dsr-banner-strips.py [font.ttf]
"""
import struct, sys, zlib
from pathlib import Path
from PIL import Image, ImageDraw, ImageFilter, ImageFont

FONT = sys.argv[1] if len(sys.argv) > 1 else "/usr/share/fonts/truetype/liberation/LiberationSerif-Regular.ttf"
SIZE, TRACK, HEIGHT, TOP = 40, 6, 38, 4
NUMERALS = [str(t) for t in range(1, 11)]  # numbers, not Roman numerals (Michael 2026-11-04)

font = ImageFont.truetype(FONT, SIZE)
out = bytearray(struct.pack("<i", len(NUMERALS)))
for tier, num in enumerate(NUMERALS, 1):
    text = f"DIFFICULTY LEVEL {num} ZONE"
    widths = [font.getlength(c) + TRACK for c in text]
    w = (int(sum(widths) - TRACK) + 24 + 3) // 4 * 4
    mask = Image.new("L", (w, HEIGHT), 0)
    d = ImageDraw.Draw(mask)
    x = 12.0
    ascent = font.getbbox("D")[1]
    for c, cw in zip(text, widths):
        d.text((x, TOP - ascent), c, font=font, fill=255)
        x += cw
    shadow = mask.filter(ImageFilter.MaxFilter(5)).filter(ImageFilter.GaussianBlur(3))
    shadow = shadow.point(lambda v: min(255, int(v * 0.8)))
    out += struct.pack("<iii", tier, w, HEIGHT)
    tb, sb = mask.tobytes(), shadow.tobytes()
    out += bytes(b for pair in zip(tb, sb) for b in pair)

dst = Path(__file__).resolve().parents[2] / "data" / "difficulty" / "dsr-banner-strips.bin"
dst.write_bytes(b"DSCSTRP1" + zlib.compress(bytes(out), 9))
print(dst, dst.stat().st_size)

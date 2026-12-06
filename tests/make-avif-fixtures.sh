#!/usr/bin/env bash
# Writes the AVIF fixtures of #1303 from own PNGs: the decoder tests' images (tests/ManagedWebEngine.Contracts.Tests/Images/
# Fixtures/avif-*) and the AVIF reference page's images (tests/reference-pages/avif/). The PNGs are drawn here (Python,
# standard library only); the AVIFs are encoded with avifenc of the official libavif release v1.4.2 (AOMedia, BSD-2-Clause),
# downloaded once into artifacts/tools, checked against its SHA-256 and never shipped. Run it from anywhere; the output is
# committed, so it only needs to run again when the fixtures change.
set -euo pipefail

root="$(cd "$(dirname "$0")/.." && pwd)"
fixtures="$root/tests/ManagedWebEngine.Contracts.Tests/Images/Fixtures"
page="$root/tests/reference-pages/avif"
tools="$root/artifacts/tools/libavif-1.4.2"
zip_url="https://github.com/AOMediaCodec/libavif/releases/download/v1.4.2/linux-artifacts.zip"
zip_sha256="faf58a670ffbfdc0e3559e6d37592cff277c447dd39453f1cd1d7d7f5a20b8ef"

mkdir -p "$tools" "$fixtures" "$page"
if [[ ! -x "$tools/avifenc" ]]; then
  curl -sSfL -o "$tools/linux-artifacts.zip" "$zip_url"
  echo "$zip_sha256  $tools/linux-artifacts.zip" | sha256sum -c --quiet -
  unzip -o -q "$tools/linux-artifacts.zip" avifenc -d "$tools"
  chmod +x "$tools/avifenc"
fi
avifenc="$tools/avifenc"

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

# The source PNGs: flat blocks, so every block keeps its colour through chroma subsampling.
python3 -I - "$fixtures" "$page" "$work" <<'EOF'
import struct, sys, zlib

def png(path, width, height, pixel):
    rows = b"".join(b"\0" + b"".join(bytes(pixel(x, y)) for x in range(width)) for y in range(height))
    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data) & 0xFFFFFFFF)
    header = struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0)
    with open(path, "wb") as f:
        f.write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header) + chunk(b"IDAT", zlib.compress(rows, 9)) + chunk(b"IEND", b""))

fixtures, page, work = sys.argv[1:4]
RED, GREEN, BLUE, YELLOW = (220, 40, 40, 255), (40, 180, 60, 255), (40, 60, 200, 255), (230, 200, 50, 255)

def quadrants(size):
    half = size // 2
    return lambda x, y: (RED if x < half else GREEN) if y < half else (BLUE if x < half else YELLOW)

# 16x16 quadrants: the source of the 4:2:0 8-bit, 4:4:4 10-bit and 4:2:2 12-bit images.
png(f"{fixtures}/avif-quadrants-16x16.png", 16, 16, quadrants(16))
# 128x128 quadrants: a 2x2 grid of 64x64 tiles (MIAF's smallest tile), one colour per tile.
png(f"{work}/grid.png", 128, 128, quadrants(128))
# 16x8: opaque blue left, red at half alpha right.
png(f"{fixtures}/avif-alpha-16x8.png", 16, 8, lambda x, y: (40, 60, 200, 255) if x < 8 else (220, 40, 40, 128))
# 16x8: red left, blue right; rotated and mirrored below.
png(f"{work}/red-blue.png", 16, 8, lambda x, y: RED if x < 8 else BLUE)
# The two frames of the sequence: green, then red.
png(f"{work}/frame1.png", 16, 8, lambda x, y: GREEN)
png(f"{work}/frame2.png", 16, 8, lambda x, y: RED)
# The reference page: a 64x64 picture, an 64x32 image with alpha for the background, and the PNG fallback of <picture>.
png(f"{work}/page-quadrants.png", 64, 64, quadrants(64))
png(f"{work}/page-alpha.png", 64, 32, lambda x, y: (40, 60, 200, 255) if (x // 8 + y // 8) % 2 == 0 else (0, 0, 0, 0))
png(f"{page}/fallback.png", 64, 64, lambda x, y: (255, 0, 255, 255))
EOF

enc() { "$avifenc" --jobs 1 --ignore-exif --ignore-xmp "$@" > /dev/null; }

enc -y 420 -d 8 -q 90 --cicp 1/13/6 -r full "$fixtures/avif-quadrants-16x16.png" "$fixtures/avif-420-8bit.avif"
enc -y 444 -d 10 -q 90 --cicp 9/13/9 -r full "$fixtures/avif-quadrants-16x16.png" "$fixtures/avif-444-10bit.avif"
enc -y 422 -d 12 -q 90 --cicp 1/13/1 -r limited "$fixtures/avif-quadrants-16x16.png" "$fixtures/avif-422-12bit-bt709-limited.avif"
enc -y 444 -d 8 -q 90 --qalpha 90 "$fixtures/avif-alpha-16x8.png" "$fixtures/avif-alpha.avif"
enc -y 420 -d 8 -q 90 --grid 2x2 "$work/grid.png" "$fixtures/avif-grid-2x2.avif"
enc -y 444 -d 8 -q 90 --irot 1 "$work/red-blue.png" "$fixtures/avif-irot-90.avif"
enc -y 444 -d 8 -q 90 --imir 1 "$work/red-blue.png" "$fixtures/avif-imir-left-right.avif"
enc -y 444 -d 8 -q 90 --fps 10 "$work/frame1.png" "$work/frame2.png" "$fixtures/avif-sequence-green-red.avif"

# Broken files: the 4:2:0 image cut after half its bytes, and the same image with an ftyp of an MP4 (brands mp42, isom).
python3 -I - "$fixtures" <<'EOF'
import sys
fixtures = sys.argv[1]
data = open(f"{fixtures}/avif-420-8bit.avif", "rb").read()
open(f"{fixtures}/avif-truncated.avif", "wb").write(data[: len(data) // 2])
size = int.from_bytes(data[0:4], "big")
ftyp = bytearray(data[:size])
for offset in range(8, size, 4):
    if offset != 12:
        ftyp[offset:offset + 4] = b"mp42" if offset == 8 else b"isom"
open(f"{fixtures}/avif-wrong-ftyp.avif", "wb").write(bytes(ftyp) + data[size:])
EOF

enc -y 420 -d 8 -q 90 "$work/page-quadrants.png" "$page/quadrants.avif"
enc -y 444 -d 8 -q 90 --qalpha 90 "$work/page-alpha.png" "$page/checks.avif"
ls -l "$fixtures"/avif-* "$page"

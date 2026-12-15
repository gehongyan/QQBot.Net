from __future__ import annotations

import colorsys
import struct
import zlib
from pathlib import Path


TARGET_SIZE = 9_500_000  # Decimal bytes: 9.5 MB.
WIDTH = 2400
HEIGHT = 1600
OUTPUT = Path(__file__).resolve().parents[2] / "artifacts" / "rainbow_blocks_9_5MB.png"

RAINBOW_HUES = (0.00, 0.08, 0.16, 0.33, 0.58, 0.78)
ROW_BRIGHTNESS = (0.96, 0.78, 0.88, 0.70)


def png_chunk(kind: bytes, data: bytes) -> bytes:
    checksum = zlib.crc32(kind + data) & 0xFFFFFFFF
    return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", checksum)


def make_pixels() -> bytes:
    pixels = bytearray()
    for y in range(HEIGHT):
        row_index = min(y * 4 // HEIGHT, 3)
        row = bytearray()
        for column, hue in enumerate(RAINBOW_HUES):
            x0 = column * WIDTH // len(RAINBOW_HUES)
            x1 = (column + 1) * WIDTH // len(RAINBOW_HUES)
            red, green, blue = colorsys.hsv_to_rgb(hue, 0.88, ROW_BRIGHTNESS[row_index])
            color = bytes((round(red * 255), round(green * 255), round(blue * 255)))
            row.extend(color * (x1 - x0))
        pixels.append(0)  # PNG filter: None.
        pixels.extend(row)
    return bytes(pixels)


def main() -> None:
    OUTPUT.parent.mkdir(parents=True, exist_ok=True)
    signature = b"\x89PNG\r\n\x1a\n"
    header = png_chunk(b"IHDR", struct.pack(">IIBBBBB", WIDTH, HEIGHT, 8, 2, 0, 0, 0))
    image_data = png_chunk(b"IDAT", zlib.compress(make_pixels(), level=9))
    end = png_chunk(b"IEND", b"")
    base_image = signature + header + image_data + end

    # A private ancillary PNG chunk pads the upload file without changing
    # the decoded pixels. PNG readers may safely ignore unknown ancillary chunks.
    padding_size = TARGET_SIZE - len(base_image) - 12
    if padding_size < 0:
        raise RuntimeError("Encoded image unexpectedly exceeds the target size.")
    padding = png_chunk(b"raNd", bytes(padding_size))
    image = signature + header + image_data + padding + end
    OUTPUT.write_bytes(image)

    if OUTPUT.stat().st_size != TARGET_SIZE:
        raise RuntimeError("Generated file size does not match the target.")
    print(f"Created {OUTPUT} ({OUTPUT.stat().st_size:,} bytes)")


if __name__ == "__main__":
    main()

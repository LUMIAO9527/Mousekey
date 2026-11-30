"""Render the panel PNG and multi-resolution Windows icon from the Mousekey SVG."""

import io
import struct
from pathlib import Path
from xml.etree import ElementTree

import pymupdf
from PIL import Image


def bitmap_frame(image):
    """A Windows 32-bit DIB with a bottom-up color bitmap and transparency mask."""
    size = image.width
    flipped = image.transpose(Image.Transpose.FLIP_TOP_BOTTOM)
    colors = flipped.tobytes("raw", "BGRA")
    stride = (size + 31) // 32 * 4
    mask = bytearray(stride * size)
    for index, alpha in enumerate(flipped.getchannel("A").tobytes()):
        if alpha == 0:
            y, x = divmod(index, size)
            mask[y * stride + x // 8] |= 0x80 >> (x % 8)
    header = struct.pack("<IiiHHIIiiII", 40, size, size * 2, 1, 32, 0, len(colors), 0, 0, 0, 0)
    return header + colors + mask


def png_frame(image):
    stream = io.BytesIO()
    image.save(stream, format="PNG", optimize=True)
    return stream.getvalue()


def main():
    assets = Path(__file__).resolve().parents[1] / "branding"
    svg = (assets / "mousekey.svg").read_bytes()
    root = ElementTree.fromstring(svg)
    tray = root.find("{http://www.w3.org/2000/svg}view[@id='tray']")
    with pymupdf.open(stream=svg, filetype="svg") as document:
        pixmap = document[0].get_pixmap(matrix=pymupdf.Matrix(4, 4), alpha=True)
        master = Image.open(io.BytesIO(pixmap.tobytes("png"))).convert("RGBA")

    x0, y0, width, height = map(float, root.attrib["viewBox"].split())
    x, y, w, h = map(float, tray.attrib["viewBox"].split())
    sx, sy = master.width / width, master.height / height
    tray_box = ((x - x0) * sx, (y - y0) * sy, (x + w - x0) * sx, (y + h - y0) * sy)
    sizes = (16, 20, 24, 28, 32, 36, 40, 48, 64, 128, 256)
    directory = bytearray(struct.pack("<HHH", 0, 1, len(sizes)))
    payload = bytearray()
    for size in sizes:
        frame = master.resize((size, size), Image.Resampling.LANCZOS, box=tray_box if size <= 64 else None)
        data = bitmap_frame(frame) if size < 64 else png_frame(frame)
        if size == 256:
            (assets / "mousekey.png").write_bytes(data)
        offset = 6 + 16 * len(sizes) + len(payload)
        dimension = size % 256
        directory.extend(struct.pack("<BBBBHHII", dimension, dimension, 0, 0, 1, 32, len(data), offset))
        payload.extend(data)
    (assets / "mousekey.ico").write_bytes(directory + payload)


if __name__ == "__main__":
    main()

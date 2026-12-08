"""Regenerates the mascot images in this folder from the originals in source/.

    python3 assets/mascot/build.py

Needs Pillow (pip install pillow). The outputs are committed, so this only runs
when an original changes. Nothing here is part of a build: no project references
these files (decision 65).
"""

from pathlib import Path

from PIL import Image

HERE = Path(__file__).resolve().parent
SOURCE = HERE / "source"

# The sheet's eight stickers, left to right, top row then bottom row.
EXPRESSIONS = [
    "happy", "cool", "thinking", "celebrating",
    "typing", "sleeping", "sad", "surprised",
]

MAIN_SIZE_PX = 1024
MAIN_SMALLER_PX = [512, 256, 128, 64]
EXPRESSION_SIZE_PX = 512
# Space between the artwork and the canvas edge, as a fraction of the canvas.
MARGIN = 0.04

# Below this the generator's alpha is stray specks, invisible on any background
# (3% opacity at most), which would otherwise widen the bounding boxes.
NOISE_ALPHA = 8
# The generator left the solid areas at alpha 250-254, so the artwork is faintly
# see-through. Scaling by 255/250 makes them opaque and keeps the edges' ramp.
OPAQUE_FROM_ALPHA = 250


def clean(image: Image.Image) -> Image.Image:
    """Opaque where the art is solid, and no colour left in transparent pixels."""
    r, g, b, a = image.convert("RGBA").split()
    a = a.point(lambda v: 0 if v < NOISE_ALPHA else min(255, round(v * 255 / OPAQUE_FROM_ALPHA)))
    # The originals keep a dark backdrop's colour under alpha 0. Zeroing it keeps
    # the files smaller and stops that colour bleeding in when a viewer resamples
    # without premultiplying.
    empty = Image.new("RGB", image.size, (0, 0, 0))
    rgb = Image.composite(Image.merge("RGB", (r, g, b)), empty, a.point(lambda v: 255 if v else 0))
    return Image.merge("RGBA", (*rgb.split(), a))


def centred(art: Image.Image, size_px: int) -> Image.Image:
    """The art trimmed to its pixels and centred on a transparent square, scaled down only if it must be."""
    art = art.crop(art.getchannel("A").getbbox())
    room = round(size_px * (1 - 2 * MARGIN))
    scale = min(1.0, room / art.width, room / art.height)
    if scale < 1.0:
        # Pillow premultiplies RGBA when resampling, so edges don't darken.
        art = art.resize((round(art.width * scale), round(art.height * scale)), Image.LANCZOS)
    canvas = Image.new("RGBA", (size_px, size_px), (0, 0, 0, 0))
    canvas.alpha_composite(art, ((size_px - art.width) // 2, (size_px - art.height) // 2))
    return canvas


def column_splits(band: Image.Image, parts: int) -> list[int]:
    """Where to cut a row of stickers: the middles of its widest empty column runs.

    The sheet isn't a regular grid (some stickers cross the quarter lines), so
    the cuts come from the art itself.
    """
    alpha = band.getchannel("A")
    used = [alpha.crop((x, 0, x + 1, band.height)).getbbox() is not None for x in range(band.width)]
    gaps = []
    x = 0
    while x < band.width:
        if used[x]:
            x += 1
            continue
        start = x
        while x < band.width and not used[x]:
            x += 1
        if start > 0 and x < band.width:  # runs touching the edges aren't between stickers
            gaps.append((x - start, (start + x) // 2))
    widest = sorted(gaps, reverse=True)[: parts - 1]
    if len(widest) != parts - 1:
        raise SystemExit(f"expected {parts - 1} gaps between stickers, found {len(gaps)}")
    return [0, *sorted(middle for _, middle in widest), band.width]


def save(image: Image.Image, path: Path) -> None:
    image.save(path, optimize=True)
    print(f"{path.relative_to(HERE)}  {image.width}x{image.height}  {path.stat().st_size // 1024} KB")


def main() -> None:
    main_art = clean(Image.open(SOURCE / "inu.png"))
    full = centred(main_art, MAIN_SIZE_PX)
    save(full, HERE / "inu.png")
    for size_px in MAIN_SMALLER_PX:
        save(full.resize((size_px, size_px), Image.LANCZOS), HERE / f"inu-{size_px}.png")

    sheet = clean(Image.open(SOURCE / "expressions-sheet.png"))
    rows = 2
    names = iter(EXPRESSIONS)
    for row in range(rows):
        top = row * sheet.height // rows
        band = sheet.crop((0, top, sheet.width, top + sheet.height // rows))
        cuts = column_splits(band, len(EXPRESSIONS) // rows)
        for left, right in zip(cuts, cuts[1:]):
            sticker = band.crop((left, 0, right, band.height))
            save(centred(sticker, EXPRESSION_SIZE_PX), HERE / "expressions" / f"{next(names)}.png")


if __name__ == "__main__":
    main()

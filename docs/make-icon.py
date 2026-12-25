"""Draws Lupa's icon: docs/icon.svg for the README and Lupa.ico for Windows.

Run `python docs/make-icon.py` after changing the shapes below. Needs Pillow.
"""

from pathlib import Path

from PIL import Image, ImageDraw

TILE, LENS, CURSOR = "#15171c", "#8fd3f4", "#ffffff"
# On a 256 x 256 grid.
CORNER = 58
CENTER, RADIUS, STROKE = 112, 58, 18
HANDLE_START, HANDLE_END, HANDLE_WIDTH = 164, 198, 24
ARROW = [(94, 82), (94, 138), (107, 126), (116, 145), (127, 140), (118, 121), (136, 120)]

ROOT = Path(__file__).resolve().parent.parent
SIZES = [16, 20, 24, 32, 40, 48, 64, 256]


def svg() -> str:
    arrow = " ".join(f"{x},{y}" for x, y in ARROW)
    return f"""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 256 256">
  <rect width="256" height="256" rx="{CORNER}" fill="{TILE}"/>
  <path d="M{HANDLE_START} {HANDLE_START} L{HANDLE_END} {HANDLE_END}" stroke="{LENS}" stroke-width="{HANDLE_WIDTH}" stroke-linecap="round"/>
  <circle cx="{CENTER}" cy="{CENTER}" r="{RADIUS}" fill="none" stroke="{LENS}" stroke-width="{STROKE}"/>
  <polygon points="{arrow}" fill="{CURSOR}" stroke="{CURSOR}" stroke-width="4" stroke-linejoin="round"/>
</svg>
"""


def render(size: int) -> Image.Image:
    small = size <= 24
    # Small sizes drop the cursor and use a bigger, bolder lens, or it all turns to mush.
    center, radius, stroke, start, end, handle = (
        (108, 66, 32, 166, 210, 36) if small else (CENTER, RADIUS, STROKE, HANDLE_START, HANDLE_END, HANDLE_WIDTH)
    )
    big = size * 8
    k = big / 256
    image = Image.new("RGBA", (big, big), (0, 0, 0, 0))
    draw = ImageDraw.Draw(image)

    def dot(x: float, y: float, r: float, **style) -> None:
        draw.ellipse([(x - r) * k, (y - r) * k, (x + r) * k, (y + r) * k], **style)

    draw.rounded_rectangle([0, 0, big - 1, big - 1], CORNER * k, fill=TILE)
    draw.line([start * k, start * k, end * k, end * k], fill=LENS, width=round(handle * k))
    dot(start, start, handle / 2, fill=LENS)
    dot(end, end, handle / 2, fill=LENS)
    dot(center, center, radius + stroke / 2, fill=LENS)
    dot(center, center, radius - stroke / 2, fill=TILE)
    if not small:
        points = [(x * k, y * k) for x, y in ARROW]
        draw.polygon(points, fill=CURSOR)
        draw.line([*points, points[0], points[1]], fill=CURSOR, width=round(4 * k), joint="curve")
    return image.resize((size, size), Image.Resampling.LANCZOS)


images = [render(size) for size in SIZES]
(ROOT / "docs" / "icon.svg").write_text(svg(), encoding="utf-8", newline="\n")
images[-1].save(ROOT / "Lupa.ico", sizes=[(s, s) for s in SIZES], append_images=images[:-1])

"""Regenerate Corion's Windows icon without the source PNG's empty margin.

Requires Pillow: ``python -m pip install Pillow``.
Run from any working directory: ``python tools/generate-corion-icon.py``.

The supplied 500x500 PNG has stray pixels with alpha=1 outside its artwork.
Discarding only those effectively invisible pixels gives alpha crop bounds
(135, 116, 361, 376), a 226x260 glyph. The source PNG is never modified.
"""

from pathlib import Path

from PIL import Image


FRAME_SIZES = (16, 24, 32, 48, 64, 128, 256)
ALPHA_NOISE_THRESHOLD = 1


def main() -> None:
    repository = Path(__file__).resolve().parents[1]
    source = repository / "assets" / "brand" / "corion-logo.png"
    destination = source.with_name("corion.ico")

    with Image.open(source) as original:
        artwork = original.convert("RGBA")

    alpha = artwork.getchannel("A")
    alpha = alpha.point(
        lambda value: 0 if value <= ALPHA_NOISE_THRESHOLD else value
    )
    artwork.putalpha(alpha)
    bounds = alpha.getbbox()
    if bounds is None:
        raise ValueError("The source image has no visible artwork.")
    artwork = artwork.crop(bounds)

    frames = []
    for size in FRAME_SIZES:
        scale = size / max(artwork.size)
        dimensions = tuple(
            max(1, int(dimension * scale + 0.5)) for dimension in artwork.size
        )
        glyph = artwork.resize(dimensions, Image.Resampling.LANCZOS)
        frame = Image.new("RGBA", (size, size), (0, 0, 0, 0))
        frame.alpha_composite(
            glyph, ((size - glyph.width) // 2, (size - glyph.height) // 2)
        )
        frames.append(frame)

    # Supply every size explicitly so each frame is sampled from the source
    # artwork instead of repeatedly reducing an already resized icon frame.
    frames[-1].save(
        destination,
        format="ICO",
        sizes=[(size, size) for size in FRAME_SIZES],
        append_images=frames[:-1],
    )
    print(f"Cropped alpha bounds: {bounds}; glyph size: {artwork.size}")
    print(f"Wrote {destination}")
    for frame in frames:
        print(f"{frame.width}x{frame.height}: alpha bounds {frame.getchannel('A').getbbox()}")


if __name__ == "__main__":
    main()

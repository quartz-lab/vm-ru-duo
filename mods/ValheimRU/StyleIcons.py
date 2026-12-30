"""Finish freshly rendered item thumbnails without changing their meshes.

python StyleIcons.py <directory of renders> art
"""

import argparse
import colorsys
from pathlib import Path
import random

from PIL import Image, ImageChops


SIZE = 64

# Give small worn objects readable silhouettes at inventory scale.
POSE = {
    "Hermes": -16, "JumpingRing": -16, "HermesStep": 12,
    "OdinTotem": -14, "LokiTalisman": 17, "CursedGlass": 15,
    "BerserkerBone": -18, "BloodThimble": -23, "BedrollKit": 10,
}


def noise_map(rng, size):
    source = Image.new("L", (size, size))
    source.putdata([rng.randrange(256) for _ in range(size * size)])
    return source.resize((SIZE, SIZE), Image.Resampling.BILINEAR)


def finish(source, name):
    # Keep the outline tied to the actual in-game object.
    source = source.crop(source.getbbox())
    angle = POSE.get(name, 0)
    if angle:
        source = source.rotate(angle, resample=Image.Resampling.BICUBIC, expand=True)
        source = source.crop(source.getbbox())
    source.thumbnail((55, 55), Image.Resampling.LANCZOS)
    icon = Image.new("RGBA", (SIZE, SIZE))
    icon.alpha_composite(source, ((SIZE - source.width) // 2, (SIZE - source.height) // 2))
    rng = random.Random(name)
    mottle = noise_map(rng, 14)
    grain = noise_map(rng, 43)
    pixels = icon.load()
    for y in range(SIZE):
        for x in range(SIZE):
            red, green, blue, alpha = pixels[x, y]
            if alpha == 0:
                continue
            hue, saturation, value = colorsys.rgb_to_hsv(red / 255, green / 255, blue / 255)
            warm_metal = .025 < hue < .17
            saturation *= .81 if warm_metal else .89
            mottled = (mottle.getpixel((x, y)) - 128) / 128
            fine = (grain.getpixel((x, y)) - 128) / 128
            scuff = .10 * mottled + .048 * fine
            if warm_metal:
                scuff += .06 * max(0, fine + mottled - .65)
            value = max(0, min(1, value * (.96 + scuff)))
            rgb = colorsys.hsv_to_rgb(hue, saturation, value)
            pixels[x, y] = (*(round(c * 255) for c in rgb), alpha)

    # A thin contact shadow keeps dark items readable against the wooden grid.
    alpha = icon.getchannel("A")
    offset = Image.new("L", icon.size)
    offset.paste(alpha, (1, 1))
    shadow = Image.new("RGBA", icon.size, (25, 16, 11))
    shadow.putalpha(ImageChops.subtract(offset, alpha).point(lambda a: a * 95 // 255))
    return Image.alpha_composite(shadow, icon)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("destination", type=Path)
    args = parser.parse_args()
    if args.source.resolve() == args.destination.resolve():
        parser.error("Use a separate directory for the raw renders.")
    args.destination.mkdir(parents=True, exist_ok=True)
    for path in sorted(args.source.glob("*.png")):
        with Image.open(path) as raw:
            finish(raw.convert("RGBA"), path.stem).save(args.destination / path.name)


if __name__ == "__main__":
    main()

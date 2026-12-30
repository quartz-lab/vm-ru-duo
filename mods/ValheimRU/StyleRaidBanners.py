"""Dye the shared Meshy banner and bake the approved stencil sheets into its UV atlas."""

import argparse
from pathlib import Path

from PIL import Image, ImageFilter, ImageOps


SOURCES = Path(__file__).parent / "art-source/raid-banners"
OCHRE = (185, 133, 60)
SETS = {
    "blackforest": {
        "Troll": (46, 60, 67),
        "Greydwarf": (37, 58, 38),
        "Greyling": (63, 54, 37),
        "Greydwarf_Shaman": (50, 67, 41),
        "Greydwarf_Elite": (65, 53, 38),
        "Boar": (71, 48, 37),
        "Neck": (50, 72, 49),
        "Skeleton_Hildir": (77, 42, 34),
    },
    "swamp": {
        "Draugr": (68, 71, 44),
        "Skeleton": (73, 70, 65),
        "Skeleton_Poison": (70, 73, 39),
        "Blob": (58, 79, 35),
        "BlobElite": (80, 63, 37),
        "Surtling": (80, 44, 33),
        "Ghost": (62, 53, 70),
        "Wraith": (44, 49, 64),
    },
    "mountains": {
        "Hatchling": (43, 69, 82),
        "Wolf": (67, 67, 69),
        "Bat": (51, 41, 46),
        "Fenring": (57, 48, 43),
        "Fenring_Cultist": (71, 43, 46),
        "Fenring_Cultist_Hildir": (60, 71, 85),
    },
}


def dye_cloth(atlas, dye):
    cloth = atlas.copy()
    pixels = cloth.load()
    for y in range(cloth.height):
        for x in range(cloth.width):
            r, g, b = pixels[x, y]
            if g >= r - 2 and b >= r - 8 and r < 100:
                light = (.25 * r + .55 * g + .2 * b) - 48
                pixels[x, y] = tuple(max(0, min(255, round(channel + light))) for channel in dye)
    return cloth


def replace_motif(atlas, emblem, dye):
    cloth = dye_cloth(atlas, dye)
    top, bottom = 450, 672
    for left, right, pole in ((409, 592, None), (33, 215, (101, 138))):
        width, height = right - left, bottom - top
        original = atlas.crop((left, top, right, bottom))
        old_stitch = Image.new("L", original.size)
        old_stitch.putdata([
            255 if r > g + 9 and g > b + 8 else 0
            for r, g, b in original.get_flattened_data()
        ])
        old_stitch = old_stitch.filter(ImageFilter.MaxFilter(9))
        # Fill the original embroidery from a clean section of the same cloth island.
        clean_top = cloth.crop((left, 322, right, 440))
        clean_bottom = cloth.crop((left, 680, right, 784))
        clean = Image.new("RGB", (width, height))
        clean.paste(ImageOps.flip(clean_top))
        clean.paste(ImageOps.flip(clean_bottom), (0, clean_top.height))
        if pole:
            old_stitch.paste(0, (pole[0] - left, 0, pole[1] - left, height))
        cloth.paste(clean, (left, top), old_stitch)

        mask = ImageOps.mirror(emblem) if pole else emblem.copy()
        mask.thumbnail(((width - 13) // 4, (height - 11) // 4), Image.Resampling.LANCZOS)
        mask = mask.point(lambda value: 255 if value >= 128 else 0)
        mask = mask.resize((mask.width * 4, mask.height * 4), Image.Resampling.NEAREST)
        x, y = (width - mask.width) // 2, (height - mask.height) // 2
        weave = cloth.crop((left + x, top + y, left + x + mask.width, top + y + mask.height)).convert("L")
        nominal = Image.new("RGB", (1, 1), dye).convert("L").getpixel((0, 0))
        ink = Image.new("RGB", mask.size)
        ink.putdata([tuple(channel + round((value - nominal) * .28) for channel in OCHRE)
                     for value in weave.get_flattened_data()])
        ink.putalpha(mask)
        patch = Image.new("RGBA", (width, height))
        patch.alpha_composite(ink, (x, y))
        if pole:
            patch.paste((0, 0, 0, 0), (pole[0] - left, 0, pole[1] - left, height))
        cloth.paste(patch, (left, top), patch)
    return cloth


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("atlas", type=Path)
    parser.add_argument("pngs", type=Path)
    parser.add_argument("art", type=Path, nargs="?")
    args = parser.parse_args()
    args.pngs.mkdir(parents=True, exist_ok=True)
    with Image.open(args.atlas) as base:
        atlas = base.convert("RGB")
    if atlas.size != (1024, 1024):
        parser.error("Expected the original Meshy banner atlas at 1024 × 1024.")

    for region, palettes in SETS.items():
        with Image.open(SOURCES / f"{region}.png") as source:
            sheet = source.convert("L")
        for index, (prefab, dye) in enumerate(palettes.items()):
            x, y = index % 4, index // 4
            bounds = (x * sheet.width // 4, y * sheet.height // 2,
                      (x + 1) * sheet.width // 4, (y + 1) * sheet.height // 2)
            cell = sheet.crop(bounds)
            mask = cell.crop(cell.getbbox())
            name = f"BannerRaid_{prefab}"
            texture = replace_motif(atlas, mask, dye)
            target = args.pngs / f"{name}.png"
            texture.save(target, optimize=True)
            if args.art:
                (args.art / f"{name}.albedo").write_bytes(target.read_bytes())


if __name__ == "__main__":
    main()

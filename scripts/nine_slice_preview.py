#!/usr/bin/env python3
"""Generate deterministic 9-slice stretch previews and margin guides."""

from __future__ import annotations

import argparse
from pathlib import Path

from PIL import Image, ImageDraw


def alpha_crop(image: Image.Image) -> Image.Image:
    image = image.convert("RGBA")
    bbox = image.getchannel("A").getbbox()
    return image.crop(bbox) if bbox else image


def parse_margins(values: list[str]) -> tuple[int, int, int, int]:
    if len(values) == 1:
        parts = values[0].replace(",", " ").split()
    else:
        parts = values
    if len(parts) != 4:
        raise ValueError("margins require four integers: left right top bottom")
    left, right, top, bottom = (int(value) for value in parts)
    if min(left, right, top, bottom) < 0:
        raise ValueError("margins must be non-negative")
    return left, right, top, bottom


def parse_size(value: str) -> tuple[int, int]:
    normalized = value.lower().replace("×", "x")
    if "x" not in normalized:
        raise ValueError(f"size must be WIDTHxHEIGHT: {value}")
    width, height = normalized.split("x", 1)
    return int(width), int(height)


def resize_nine_slice(image: Image.Image, target: tuple[int, int], margins: tuple[int, int, int, int]) -> Image.Image:
    source = alpha_crop(image)
    left, right, top, bottom = margins
    source_width, source_height = source.size
    target_width, target_height = target
    if left + right >= source_width or top + bottom >= source_height:
        raise ValueError("margins consume source image")
    if left + right >= target_width or top + bottom >= target_height:
        raise ValueError("margins consume target image")
    xs = [0, left, source_width - right, source_width]
    xd = [0, left, target_width - right, target_width]
    ys = [0, top, source_height - bottom, source_height]
    yd = [0, top, target_height - bottom, target_height]
    output = Image.new("RGBA", target, (0, 0, 0, 0))
    for row in range(3):
        for column in range(3):
            source_box = (xs[column], ys[row], xs[column + 1], ys[row + 1])
            destination_size = (xd[column + 1] - xd[column], yd[row + 1] - yd[row])
            if destination_size[0] <= 0 or destination_size[1] <= 0:
                continue
            piece = source.crop(source_box).resize(destination_size, Image.Resampling.LANCZOS)
            output.alpha_composite(piece, (xd[column], yd[row]))
    return output


def make_guide(image: Image.Image, margins: tuple[int, int, int, int]) -> Image.Image:
    guide = image.copy().convert("RGBA")
    draw = ImageDraw.Draw(guide)
    left, right, top, bottom = margins
    width, height = guide.size
    for x in (left, width - right):
        draw.line((x, 0, x, height), fill=(231, 199, 126, 235), width=2)
    for y in (top, height - bottom):
        draw.line((0, y, width, y), fill=(231, 199, 126, 235), width=2)
    return guide


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("image", type=Path)
    parser.add_argument("--margins", nargs="+", required=True, help="left right top bottom")
    parser.add_argument("--size", action="append", required=True, help="Target WIDTHxHEIGHT; repeatable")
    parser.add_argument("--output-dir", type=Path, required=True)
    parser.add_argument("--guides", action="store_true", help="Also write guide-line previews")
    parser.add_argument("--contact-sheet", type=Path)
    parser.add_argument("--force", action="store_true")
    return parser.parse_args()


def main() -> int:
    args = parse_args()
    try:
        margins = parse_margins(args.margins)
        source = Image.open(args.image).convert("RGBA")
        sizes = [parse_size(value) for value in args.size]
    except (OSError, ValueError) as error:
        print(f"ERROR: {error}")
        return 2
    args.output_dir.mkdir(parents=True, exist_ok=True)
    previews: list[tuple[str, Image.Image]] = []
    for size in sizes:
        output = resize_nine_slice(source, size, margins)
        path = args.output_dir / f"{args.image.stem}-{size[0]}x{size[1]}.png"
        if path.exists() and not args.force:
            print(f"ERROR: output exists: {path}; use --force")
            return 2
        output.save(path, "PNG", optimize=True)
        print(f"WROTE: {path}")
        if args.guides:
            guide_path = args.output_dir / f"{args.image.stem}-{size[0]}x{size[1]}-guides.png"
            make_guide(output, margins).save(guide_path, "PNG", optimize=True)
            print(f"WROTE: {guide_path}")
        previews.append((f"{size[0]}x{size[1]}", output))
    if args.contact_sheet and previews:
        thumb_w, thumb_h = 720, 220
        cell_w, cell_h = 760, 280
        sheet = Image.new("RGB", (cell_w, cell_h * len(previews)), (22, 29, 27))
        draw = ImageDraw.Draw(sheet)
        for index, (label, image) in enumerate(previews):
            preview = image.copy()
            preview.thumbnail((thumb_w, thumb_h), Image.Resampling.LANCZOS)
            tile = Image.new("RGBA", preview.size, (236, 233, 221, 255))
            tile.alpha_composite(preview)
            x = (cell_w - preview.width) // 2
            y = index * cell_h + 48
            sheet.paste(tile.convert("RGB"), (x, y))
            draw.text((16, index * cell_h + 16), label, fill=(235, 232, 220))
        args.contact_sheet.parent.mkdir(parents=True, exist_ok=True)
        sheet.save(args.contact_sheet, "PNG", optimize=True)
        print(f"WROTE: {args.contact_sheet}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

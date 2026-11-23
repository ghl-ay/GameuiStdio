#!/usr/bin/env python3
"""Compose runtime text over approved text-free page bases.

The spec is intentionally small and deterministic. It is meant to replace
ad-hoc Pillow snippets used during page iteration and to produce a contact
sheet for batch review.
"""

from __future__ import annotations

import argparse
from pathlib import Path
from typing import Any

import yaml
from PIL import Image, ImageDraw, ImageFont


FONT_CANDIDATES = {
    "regular": [
        "C:/Windows/Fonts/msyh.ttc",
        "C:/Windows/Fonts/msyh.ttf",
        "C:/Windows/Fonts/simhei.ttf",
        "C:/Windows/Fonts/simsun.ttc",
        "/System/Library/Fonts/PingFang.ttc",
        "/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc",
    ],
    "bold": [
        "C:/Windows/Fonts/msyhbd.ttc",
        "C:/Windows/Fonts/msyhbb.ttf",
        "C:/Windows/Fonts/simhei.ttf",
        "/System/Library/Fonts/PingFang.ttc",
        "/usr/share/fonts/opentype/noto/NotoSansCJK-Bold.ttc",
    ],
}


def load_yaml(path: Path) -> dict[str, Any]:
    value = yaml.safe_load(path.read_text(encoding="utf-8"))
    if not isinstance(value, dict):
        raise ValueError(f"YAML root must be a mapping: {path}")
    return value


def resolve_path(root: Path, value: str | None) -> Path | None:
    if not value:
        return None
    path = Path(value)
    return path if path.is_absolute() else root / path


def resolve_font(
    root: Path,
    defaults: dict[str, Any],
    item: dict[str, Any],
) -> ImageFont.FreeTypeFont:
    weight = str(item.get("weight") or defaults.get("weight") or "regular").lower()
    family = str(item.get("font_file") or defaults.get("font_file") or "")
    candidates: list[str] = []
    if family:
        candidates.append(family)
    candidates.extend(FONT_CANDIDATES.get("bold" if weight == "bold" else "regular", []))
    size = int(item.get("font_size") or defaults.get("font_size") or 28)
    for value in candidates:
        path = resolve_path(root, value)
        if path and path.is_file():
            return ImageFont.truetype(str(path), size=size)
    raise FileNotFoundError(
        "No usable TrueType font found. Set defaults.font_file in the page label spec."
    )


def text_size(draw: ImageDraw.ImageDraw, text: str, font: ImageFont.FreeTypeFont) -> tuple[int, int]:
    box = draw.textbbox((0, 0), text, font=font)
    return box[2] - box[0], box[3] - box[1]


def wrap_text(
    draw: ImageDraw.ImageDraw,
    text: str,
    font: ImageFont.FreeTypeFont,
    max_width: int,
) -> list[str]:
    if not text:
        return []
    lines: list[str] = []
    current = ""
    for character in text:
        if character == "\n":
            lines.append(current)
            current = ""
            continue
        candidate = current + character
        width, _ = text_size(draw, candidate, font)
        if current and width > max_width:
            lines.append(current)
            current = character
        else:
            current = candidate
    if current or not lines:
        lines.append(current)
    return lines


def draw_text_box(
    draw: ImageDraw.ImageDraw,
    text: str,
    box: list[int] | tuple[int, int, int, int],
    font: ImageFont.FreeTypeFont,
    defaults: dict[str, Any],
    item: dict[str, Any],
) -> None:
    if len(box) != 4:
        raise ValueError("text box must be [x, y, width, height]")
    x, y, width, height = (int(value) for value in box)
    if width <= 0 or height <= 0:
        raise ValueError(f"text box must have positive size: {box}")
    fill = str(item.get("color") or defaults.get("color") or "#F3EBDD")
    stroke_width = int(item.get("stroke_width", defaults.get("stroke_width", 0)))
    stroke_fill = str(item.get("stroke_color") or defaults.get("stroke_color") or "#111A19")
    line_spacing = float(item.get("line_spacing", defaults.get("line_spacing", 1.18)))
    align = str(item.get("align") or defaults.get("align") or "left").lower()
    valign = str(item.get("valign") or defaults.get("valign") or "top").lower()
    lines = wrap_text(draw, text, font, width)
    heights: list[int] = []
    widths: list[int] = []
    for line in lines:
        line_width, line_height = text_size(draw, line, font)
        widths.append(line_width)
        heights.append(line_height)
    gap = max(0, int(round(font.size * (line_spacing - 1))))
    total_height = sum(heights) + gap * max(0, len(lines) - 1)
    if valign == "middle":
        cursor_y = y + (height - total_height) // 2
    elif valign == "bottom":
        cursor_y = y + height - total_height
    else:
        cursor_y = y
    for line, line_width, line_height in zip(lines, widths, heights):
        if align == "center":
            cursor_x = x + (width - line_width) // 2
        elif align == "right":
            cursor_x = x + width - line_width
        else:
            cursor_x = x
        draw.text(
            (cursor_x, cursor_y),
            line,
            font=font,
            fill=fill,
            stroke_width=stroke_width,
            stroke_fill=stroke_fill,
        )
        cursor_y += line_height + gap


def make_preview(image: Image.Image, size: tuple[int, int]) -> Image.Image:
    preview = image.convert("RGBA")
    preview.thumbnail(size, Image.Resampling.LANCZOS)
    background_color = image.convert("RGB").getpixel((0, 0))
    canvas = Image.new("RGB", size, background_color)
    canvas.paste(preview.convert("RGB"), ((size[0] - preview.width) // 2, (size[1] - preview.height) // 2))
    return canvas


def build_contact_sheet(previews: list[tuple[str, Image.Image]], output: Path) -> None:
    if not previews:
        return
    columns = 2 if len(previews) > 1 else 1
    thumb_w, thumb_h = 560, 315
    cell_w, cell_h = 600, 380
    rows = (len(previews) + columns - 1) // columns
    sheet = Image.new("RGB", (columns * cell_w, rows * cell_h), (22, 29, 27))
    draw = ImageDraw.Draw(sheet)
    for index, (label, image) in enumerate(previews):
        image = image.copy()
        image.thumbnail((thumb_w, thumb_h), Image.Resampling.LANCZOS)
        x = (index % columns) * cell_w + (cell_w - image.width) // 2
        y = (index // columns) * cell_h + 48
        sheet.paste(image, (x, y))
        draw.text(((index % columns) * cell_w + 16, (index // columns) * cell_h + 16), label, fill=(235, 232, 220))
    output.parent.mkdir(parents=True, exist_ok=True)
    sheet.save(output, "PNG", optimize=True)


def compose(spec_path: Path, root: Path, force: bool) -> list[Path]:
    spec = load_yaml(spec_path)
    defaults = spec.get("defaults") or {}
    pages = spec.get("pages") or []
    if not isinstance(defaults, dict) or not isinstance(pages, list) or not pages:
        raise ValueError("page spec requires a defaults mapping and non-empty pages list")

    written: list[Path] = []
    previews: list[tuple[str, Image.Image]] = []
    for page in pages:
        if not isinstance(page, dict):
            raise ValueError("page entries must be mappings")
        page_id = str(page.get("id") or "page")
        base_path = resolve_path(root, page.get("base"))
        output_path = resolve_path(root, page.get("output"))
        if not base_path or not base_path.is_file():
            raise FileNotFoundError(f"{page_id}: base image not found: {base_path}")
        if not output_path:
            raise ValueError(f"{page_id}: output is required")
        if output_path.exists() and not force:
            raise FileExistsError(f"output already exists: {output_path}; use --force")

        image = Image.open(base_path).convert("RGBA")
        draw = ImageDraw.Draw(image)
        for text_item in page.get("texts", []):
            if not isinstance(text_item, dict):
                raise ValueError(f"{page_id}: text entries must be mappings")
            text = str(text_item.get("text") or "")
            if not text:
                continue
            merged = dict(defaults)
            merged.update({key: value for key, value in text_item.items() if value is not None})
            font = resolve_font(root, defaults, merged)
            draw_text_box(draw, text, text_item.get("box", [0, 0, image.width, image.height]), font, defaults, merged)

        output_path.parent.mkdir(parents=True, exist_ok=True)
        image.save(output_path, "PNG", optimize=True)
        written.append(output_path)

        preview_value = page.get("preview")
        if preview_value:
            preview_path = resolve_path(root, preview_value)
            preview_size = page.get("preview_size") or defaults.get("preview_size") or [1280, 720]
            if not isinstance(preview_size, list) or len(preview_size) != 2:
                raise ValueError(f"{page_id}: preview_size must be [width, height]")
            preview = make_preview(image, (int(preview_size[0]), int(preview_size[1])))
            preview_path.parent.mkdir(parents=True, exist_ok=True)
            preview.save(preview_path, "PNG", optimize=True)
            written.append(preview_path)
            previews.append((page_id, preview))

    contact_value = spec.get("contact_sheet")
    if contact_value:
        contact_path = resolve_path(root, contact_value)
        build_contact_sheet(previews, contact_path)
        written.append(contact_path)
    return written


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("spec", type=Path, help="Page label/composition YAML")
    parser.add_argument("--root", type=Path, default=Path.cwd(), help="Project root for relative paths")
    parser.add_argument("--force", action="store_true")
    return parser.parse_args()


def main() -> int:
    args = parse_args()
    try:
        written = compose(args.spec.resolve(), args.root.resolve(), args.force)
    except (OSError, ValueError, yaml.YAMLError) as error:
        print(f"ERROR: {error}")
        return 2
    for path in written:
        print(f"WROTE: {path}")
    print(f"Composed {len(written)} file(s).")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

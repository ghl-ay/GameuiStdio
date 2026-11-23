#!/usr/bin/env python3
"""Run deterministic technical checks on generated page/component assets.

This is intentionally not an aesthetic judge. It catches common quality
failures before human review: missing alpha, magenta residue, clipped alpha
bounds and invalid 9-slice margins.
"""

from __future__ import annotations

import argparse
import json
from pathlib import Path
from typing import Any

import yaml
from PIL import Image


def load_yaml(path: Path) -> dict[str, Any]:
    value = yaml.safe_load(path.read_text(encoding="utf-8"))
    if not isinstance(value, dict):
        raise ValueError(f"YAML root must be a mapping: {path}")
    return value


def near_magenta_ratio(image: Image.Image, step: int) -> float:
    rgba = image.convert("RGBA")
    pixels = rgba.load()
    checked = 0
    magenta = 0
    for y in range(0, rgba.height, step):
        for x in range(0, rgba.width, step):
            red, green, blue, alpha = pixels[x, y]
            checked += 1
            if alpha > 16 and red > 180 and blue > 180 and green < 80:
                magenta += 1
    return magenta / max(1, checked)


def slice_map(contract_path: Path) -> dict[str, dict[str, Any]]:
    if not contract_path.is_file():
        return {}
    contract = load_yaml(contract_path)
    result: dict[str, dict[str, Any]] = {}
    for component in contract.get("components", []):
        if isinstance(component, dict) and isinstance(component.get("id"), str):
            result[component["id"]] = component.get("slice", {})
    return result


def lint_asset(project: Path, asset: dict[str, Any], slice_value: dict[str, Any], sample_step: int) -> dict[str, Any]:
    asset_id = asset.get("id")
    path = project / str(asset.get("path", ""))
    result: dict[str, Any] = {"id": asset_id, "path": str(path), "errors": [], "warnings": []}
    if not path.is_file():
        result["errors"].append("file does not exist")
        return result
    try:
        image = Image.open(path).convert("RGBA")
    except Exception as error:
        result["errors"].append(f"cannot open image: {error}")
        return result

    alpha = image.getchannel("A")
    alpha_min, alpha_max = alpha.getextrema()
    bbox = alpha.getbbox()
    result["dimensions"] = [image.width, image.height]
    result["alpha_range"] = [alpha_min, alpha_max]
    result["alpha_bbox"] = list(bbox) if bbox else None
    if alpha_max == 0:
        result["errors"].append("fully transparent image")
        return result
    if bbox is None:
        result["errors"].append("alpha bbox is empty")
        return result

    touched_edges = []
    if bbox[0] <= 0:
        touched_edges.append("left")
    if bbox[1] <= 0:
        touched_edges.append("top")
    if bbox[2] >= image.width:
        touched_edges.append("right")
    if bbox[3] >= image.height:
        touched_edges.append("bottom")
    if touched_edges:
        result["warnings"].append("alpha touches canvas edge: " + ", ".join(touched_edges))

    ratio = near_magenta_ratio(image, max(1, sample_step))
    result["near_magenta_ratio"] = round(ratio, 6)
    if ratio > 0.0005:
        result["errors"].append(f"near-magenta residue ratio {ratio:.4%} exceeds 0.05%")

    if slice_value.get("type") == "9-slice":
        margins = slice_value.get("margins")
        if not isinstance(margins, list) or len(margins) != 4 or not all(isinstance(v, int) and v >= 0 for v in margins):
            result["errors"].append("invalid 9-slice margins")
        else:
            left, right, top, bottom = margins
            if left + right >= image.width or top + bottom >= image.height:
                result["errors"].append("9-slice margins consume the full image")
            else:
                center_width = image.width - left - right
                center_height = image.height - top - bottom
                result["slice_center"] = [center_width, center_height]
                if center_width < 16 or center_height < 16:
                    result["warnings"].append("9-slice center is smaller than 16px")
    return result


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("project", type=Path, help="Path to specs/<project-id>")
    parser.add_argument("--manifest", type=Path, help="Defaults to <project>/contracts/asset-manifest.yaml")
    parser.add_argument("--component-contract", type=Path, help="Defaults to <project>/contracts/component-contract.yaml")
    parser.add_argument("--output", type=Path, help="Defaults to <project>/logs/asset-lint-report.json")
    parser.add_argument("--sample-step", type=int, default=4)
    parser.add_argument("--strict", action="store_true", help="Exit non-zero when errors are found")
    return parser.parse_args()


def main() -> int:
    args = parse_args()
    project = args.project.resolve()
    manifest_path = args.manifest or project / "contracts" / "asset-manifest.yaml"
    contract_path = args.component_contract or project / "contracts" / "component-contract.yaml"
    output_path = args.output or project / "logs" / "asset-lint-report.json"
    try:
        manifest = load_yaml(manifest_path)
        slices = slice_map(contract_path)
    except (OSError, ValueError, yaml.YAMLError) as error:
        print(f"ERROR: {error}")
        return 2

    results = []
    for asset in manifest.get("assets", []):
        if not isinstance(asset, dict):
            continue
        if asset.get("kind") != "component":
            continue
        if asset.get("status") not in {"generated", "approved"}:
            continue
        if not asset.get("path"):
            continue
        results.append(lint_asset(project, asset, slices.get(asset.get("component_id"), {}), max(1, args.sample_step)))

    errors = sum(len(item["errors"]) for item in results)
    warnings = sum(len(item["warnings"]) for item in results)
    output_path.parent.mkdir(parents=True, exist_ok=True)
    output_path.write_text(json.dumps({"project": str(project), "checked": len(results), "errors": errors, "warnings": warnings, "items": results}, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"Checked {len(results)} component assets: {errors} error(s), {warnings} warning(s)")
    print(f"Report: {output_path}")
    return 2 if args.strict and errors else 0


if __name__ == "__main__":
    raise SystemExit(main())

#!/usr/bin/env python3
"""Download the MOSS-Image weights ComfyUI needs, with resume support.

The filenames match what the bundled ComfyUI workflow templates expect, so a
successful run is enough to make MOSS-Image usable from the adapter.
"""

from __future__ import annotations

import argparse
import os
import sys
import urllib.error
import urllib.request
from pathlib import Path

REPO = "https://huggingface.co/Comfy-Org/MOSS-Image/resolve/main"

# (repo path, ComfyUI models subdirectory)
DEFAULT_FILES = (
    ("diffusion_models/moss_image_sft_int8_convrot.safetensors", "diffusion_models"),
    ("text_encoders/qwen3.5_9b_w4a8_gptq.safetensors", "text_encoders"),
    ("vae/flux2-vae_small.safetensors", "vae"),
    ("loras/moss_image_edit_lora_rank_64_bf16.safetensors", "loras"),
)

CHUNK = 1024 * 1024


def _download(url: str, destination: Path) -> None:
    destination.parent.mkdir(parents=True, exist_ok=True)
    partial = destination.with_suffix(destination.suffix + ".part")
    offset = partial.stat().st_size if partial.exists() else 0

    request = urllib.request.Request(url, headers={"User-Agent": "game-ui-studio"})
    if offset:
        request.add_header("Range", "bytes=%d-" % offset)
    try:
        response = urllib.request.urlopen(request, timeout=60)
    except urllib.error.HTTPError as exc:
        if exc.code == 416:  # already complete
            partial.replace(destination)
            print("  already complete")
            return
        raise

    total = int(response.headers.get("content-length") or 0) + offset
    mode = "ab" if offset and response.status == 206 else "wb"
    if mode == "wb":
        offset = 0
    written = offset
    with partial.open(mode) as handle:
        while True:
            chunk = response.read(CHUNK)
            if not chunk:
                break
            handle.write(chunk)
            written += len(chunk)
            if total:
                percent = written * 100 / total
                sys.stdout.write("\r  %6.2f%%  %8.1f / %.1f MB" % (percent, written / 2**20, total / 2**20))
            else:
                sys.stdout.write("\r  %8.1f MB" % (written / 2**20))
            sys.stdout.flush()
    sys.stdout.write("\n")
    partial.replace(destination)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--models-dir",
        required=True,
        help="ComfyUI models directory, e.g. F:/Comfy-Desktop/ComfyUI-Installs/ComfyUI/ComfyUI/models",
    )
    parser.add_argument("--skip-existing", action="store_true", help="Leave already-downloaded files alone")
    parser.add_argument("--only", action="append", help="Substring filter on the repo file path; repeatable")
    args = parser.parse_args()

    models_dir = Path(args.models_dir).expanduser().resolve()
    if not models_dir.is_dir():
        print("models directory not found: %s" % models_dir, file=sys.stderr)
        return 1

    selected = [
        item for item in DEFAULT_FILES
        if not args.only or any(pattern in item[0] for pattern in args.only)
    ]
    if not selected:
        print("no files matched --only filters", file=sys.stderr)
        return 1

    for repo_path, subdir in selected:
        destination = models_dir / subdir / Path(repo_path).name
        print("%s -> %s" % (Path(repo_path).name, destination))
        if args.skip_existing and destination.is_file() and destination.stat().st_size > 0:
            print("  exists, skipped")
            continue
        try:
            _download("%s/%s" % (REPO, repo_path), destination)
        except Exception as exc:
            print("  failed: %s" % exc, file=sys.stderr)
            return 1
    print("done")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

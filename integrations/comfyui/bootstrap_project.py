#!/usr/bin/env python3
"""Copy the game UI runtime files into a target game project."""

from __future__ import annotations

import argparse
import json
import os
import shutil
from pathlib import Path


VERSION = 2


def copy_tree(source: Path, target: Path) -> None:
    if not source.is_dir():
        raise FileNotFoundError("runtime directory not found: %s" % source)
    target.mkdir(parents=True, exist_ok=True)
    shutil.copytree(source, target, dirs_exist_ok=True)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--target", required=True, help="Target game project directory")
    parser.add_argument("--host", default=None, help="ComfyUI base URL; defaults to COMFYUI_HOST or localhost")
    parser.add_argument("--force", action="store_true", help="Overwrite existing runtime files")
    args = parser.parse_args()
    host = (args.host or os.environ.get("COMFYUI_HOST") or "http://127.0.0.1:8188").rstrip("/")

    target = Path(args.target).expanduser().resolve()
    if not target.exists():
        target.mkdir(parents=True, exist_ok=True)
    if not target.is_dir():
        raise ValueError("target is not a directory: %s" % target)

    bundle_root = Path(__file__).resolve().parents[1]
    runtime = bundle_root / "runtime"
    if not runtime.is_dir():
        raise FileNotFoundError(
            "runtime bundle not found at %s; install the game-ui-comfyui bundle rather than this source file" % runtime
        )

    for name in ("scripts", "templates", "schemas", "config"):
        source = runtime / name
        if source.exists():
            destination = target / name
            if destination.exists() and not args.force:
                print("SKIP existing: %s" % destination)
                continue
            copy_tree(source, destination)
            print("COPIED: %s -> %s" % (source, destination))

    host_config = target / "comfyui-host.json"
    if host_config.exists() and not args.force:
        print("SKIP existing: %s" % host_config)
    else:
        host_config.write_text(
            json.dumps({"host": host}, ensure_ascii=False, indent=2) + "\n",
            encoding="utf-8",
        )
        print("WROTE: %s" % host_config)

    marker = target / ".game-ui-comfyui.json"
    payload = {
        "version": VERSION,
        "comfyui_host": host,
        "runtime_root": str(target),
        "note": "Use the installed game-ui-comfyui skill for generation; use local scripts for validation/atlas.",
    }
    marker.write_text(json.dumps(payload, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print("WROTE: %s" % marker)
    print("NEXT: python scripts/init_project.py <project-id>")
    print("NEXT: python <game-ui-comfyui>/scripts/comfyui_ui.py status")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

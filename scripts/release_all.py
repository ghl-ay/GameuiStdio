#!/usr/bin/env python3
"""Run the deterministic component-to-engine release pipeline.

This orchestrator only runs local scripts. It never calls ComfyUI and never
changes visual content. Use it after the component/9-slice gate is approved.
"""

from __future__ import annotations

import argparse
import subprocess
import sys
from pathlib import Path


def run(command: list[str], label: str) -> None:
    print(f"\n[{label}] {' '.join(command)}")
    completed = subprocess.run(command, text=True)
    if completed.returncode != 0:
        raise RuntimeError(f"{label} failed with exit code {completed.returncode}")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("project", type=Path, help="Path to specs/<project-id>")
    parser.add_argument("--force", action="store_true")
    parser.add_argument(
        "--skip",
        action="append",
        default=[],
        choices=["components", "sprites", "atlas", "engine", "handoff", "lint", "validate"],
        help="Skip one deterministic stage; repeatable",
    )
    args = parser.parse_args()

    project = args.project.resolve()
    repo_root = project.parent.parent
    script_dir = Path(__file__).resolve().parent
    project_scripts = repo_root / "scripts"
    skipped = set(args.skip)
    force = ["--force"] if args.force else []

    try:
        if "components" not in skipped:
            script = project_scripts / "export_components.py"
            if script.is_file():
                run([sys.executable, str(script), str(project), *force], "component export")
            else:
                print("SKIP component export: project script not found")

        if "sprites" not in skipped:
            script = project_scripts / "pack_component_sprites.py"
            if script.is_file():
                run([sys.executable, str(script), str(project), *force], "sprite pack")
            else:
                print("SKIP sprite pack: project script not found")

        if "atlas" not in skipped:
            run([sys.executable, str(script_dir / "build_sprite_atlas.py"), str(project), *force], "atlas")

        if "engine" not in skipped:
            run([sys.executable, str(script_dir / "export_engine_manifest.py"), str(project), *force], "engine JSON")

        if "handoff" not in skipped:
            script = project_scripts / "build_engine_handoff.py"
            if script.is_file():
                run([sys.executable, str(script), str(project), *force], "handoff ZIP")
            else:
                print("SKIP handoff ZIP: project script not found")

        if "lint" not in skipped:
            run([sys.executable, str(script_dir / "asset_lint.py"), str(project), "--strict"], "asset lint")

        if "validate" not in skipped:
            run([sys.executable, str(script_dir / "validate_project.py"), str(project), "--strict"], "project validation")
    except (OSError, RuntimeError) as error:
        print(f"ERROR: {error}")
        return 2
    print("\nRelease pipeline completed.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

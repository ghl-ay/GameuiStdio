#!/usr/bin/env python3
"""Build a self-contained Codex skill bundle for ComfyUI game UI generation."""

from __future__ import annotations

import argparse
import shutil
from pathlib import Path


REQUIRED_WORKFLOWS = (
    "FLUX3-Klein-UI-Full-Direct.json",
    "FLUX3-Klein-UI-Component-Direct.json",
    "FLUX3-Klein-UI9SlicePanel-Direct.json",
    "FLUX3-Klein-Reference-Direct.json",
    "FLUX3-Klein-Reference-Strong-Direct.json",
    "FLUX3-UI-Cutout-BiRefNet.json",
    "qwen21_t2i.json",
    "qwen21_image_edit.json",
)


def copy_file(source: Path, target: Path) -> None:
    if source.is_file():
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(source, target)


def copy_tree(source: Path, target: Path) -> None:
    if source.is_dir():
        shutil.copytree(
            source,
            target,
            dirs_exist_ok=True,
            ignore=shutil.ignore_patterns("__pycache__", "*.pyc"),
        )


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", required=True, help="Bundle output directory")
    parser.add_argument("--comfyui-workflows", help="Optional ComfyUI user workflow directory to copy")
    args = parser.parse_args()

    repo = Path(__file__).resolve().parents[2]
    output = Path(args.output).expanduser().resolve()
    output.mkdir(parents=True, exist_ok=True)

    copy_file(repo / "skills" / "game-ui-comfyui" / "SKILL.md", output / "SKILL.md")
    copy_tree(repo / "skills" / "game-ui-comfyui" / "references", output / "references")
    copy_file(
        repo / "skills" / "game-ui-comfyui" / "references" / "moss-image-prompting.md",
        output / "references" / "moss-image-prompting.md",
    )
    copy_file(repo / "integrations" / "comfyui" / "BUNDLE_README.md", output / "README.md")
    copy_file(repo / "LICENSE", output / "LICENSE")
    copy_file(repo / "requirements.txt", output / "requirements.txt")

    copy_file(repo / "integrations" / "comfyui" / "comfyui_ui.py", output / "scripts" / "comfyui_ui.py")
    copy_file(repo / "integrations" / "comfyui" / "bootstrap_project.py", output / "scripts" / "bootstrap_project.py")
    copy_file(
        repo / "integrations" / "comfyui" / "setup_windows_lan.ps1",
        output / "scripts" / "setup_windows_lan.ps1",
    )
    copy_file(
        repo / "integrations" / "comfyui" / "comfyui-host.example.json",
        output / "examples" / "comfyui-host.example.json",
    )
    copy_file(
        repo / "integrations" / "comfyui" / "examples" / "generation-plan.yaml",
        output / "examples" / "generation-plan.yaml",
    )
    copy_file(
        repo / "integrations" / "comfyui" / "examples" / "page-labels.example.yaml",
        output / "examples" / "page-labels.example.yaml",
    )
    copy_file(
        repo / "integrations" / "comfyui" / "examples" / "generation-plan-fastlane.yaml",
        output / "examples" / "generation-plan-fastlane.yaml",
    )

    for skill_dir in sorted((repo / "skills").iterdir()):
        if skill_dir.is_dir() and skill_dir.name != "game-ui-comfyui":
            copy_tree(skill_dir, output / "references" / "skills" / skill_dir.name)
    copy_tree(repo / "scripts", output / "runtime" / "scripts")
    copy_tree(repo / "templates", output / "runtime" / "templates")
    copy_tree(repo / "schemas", output / "runtime" / "schemas")
    copy_tree(repo / "config", output / "runtime" / "config")
    destination = output / "workflows"
    copy_tree(repo / "integrations" / "comfyui" / "workflows", destination)

    if args.comfyui_workflows:
        workflows = Path(args.comfyui_workflows).expanduser().resolve()
        if not workflows.is_dir():
            raise FileNotFoundError("ComfyUI workflow directory not found: %s" % workflows)
        missing = [name for name in REQUIRED_WORKFLOWS if not (workflows / name).is_file()]
        if missing:
            raise FileNotFoundError(
                "ComfyUI workflow directory is incomplete; missing: %s"
                % ", ".join(missing)
            )
        destination.mkdir(parents=True, exist_ok=True)
        for name in REQUIRED_WORKFLOWS:
            shutil.copy2(workflows / name, destination / name)
        print("Copied %s ComfyUI GUI workflows." % len(REQUIRED_WORKFLOWS))

    missing = [name for name in REQUIRED_WORKFLOWS if not (destination / name).is_file()]
    if missing:
        raise FileNotFoundError(
            "bundle is missing required ComfyUI workflows: %s" % ", ".join(missing)
        )
    print("Workflow set: %s/%s" % (len(REQUIRED_WORKFLOWS), len(REQUIRED_WORKFLOWS)))

    file_count = sum(1 for path in output.rglob("*") if path.is_file())
    print("Bundle: %s" % output)
    print("Files: %s" % file_count)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

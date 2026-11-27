#!/usr/bin/env python3
"""Build deterministic Game UI Studio client archives."""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import shutil
import stat
import subprocess
import sys
import tarfile
import tempfile
import urllib.request
import zipfile
from datetime import datetime, timezone
from pathlib import Path
from typing import Iterable

from prompts import render_install_prompt

REPO = Path(__file__).resolve().parents[2]
STUDIO = REPO / "studio"
DEPENDENCIES = json.loads((STUDIO / "dependencies.json").read_text(encoding="utf-8"))
PLATFORM_LABELS = {
    "macos-arm64": "macOS Apple Silicon",
    "macos-x64": "macOS Intel",
    "windows-x64": "Windows x64",
}
PLATFORM_ARCH = {
    "macos-arm64": "arm64",
    "macos-x64": "x64",
    "windows-x64": "x64",
}
MINIMUM_OS = {
    "macos-arm64": "13.0",
    "macos-x64": "12.0",
    "windows-x64": "10",
}
EXECUTABLE_SUFFIXES = {"", ".sh"}


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def copy_tree(source: Path, target: Path, ignore: Iterable[str] = ()) -> None:
    ignored = set(ignore)

    def ignore_callback(_directory: str, names: list[str]) -> set[str]:
        return {name for name in names if name in ignored}

    shutil.copytree(source, target, dirs_exist_ok=True, ignore=ignore_callback)


def download(url: str, target: Path) -> Path:
    target.parent.mkdir(parents=True, exist_ok=True)
    request = urllib.request.Request(url, headers={"User-Agent": "game-ui-studio-builder/0.1"})
    with urllib.request.urlopen(request, timeout=120) as response, target.open("wb") as stream:
        shutil.copyfileobj(response, stream)
    return target


def find_file(root: Path, name: str) -> Path:
    matches = sorted(path for path in root.rglob(name) if path.is_file())
    if not matches:
        raise FileNotFoundError(f"{name} not found under {root}")
    return matches[0]


def validate_runtime_binary(path: Path) -> None:
    magic = path.read_bytes()[:8]
    if path.name.lower().endswith(".exe"):
        valid = magic.startswith(b"MZ")
        expected = "Windows PE"
    else:
        macho_magics = {
            b"\xcf\xfa\xed\xfe",
            b"\xce\xfa\xed\xfe",
            b"\xfe\xed\xfa\xcf",
            b"\xfe\xed\xfa\xce",
            b"\xca\xfe\xba\xbe",
            b"\xbe\xba\xfe\xca",
        }
        valid = any(magic.startswith(prefix) for prefix in macho_magics)
        expected = "macOS Mach-O"
    if not valid:
        raise ValueError(f"runtime binary is not {expected}: {path} (magic={magic!r})")


def prepare_runtime_binary(source: Path, binary_name: str, destination: Path, work: Path) -> None:
    is_archive = source.name.endswith((".zip", ".tar.gz", ".tgz"))
    if source.is_file() and not is_archive:
        destination.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(source, destination)
        validate_runtime_binary(destination)
        return
    if source.is_dir():
        found = find_file(source, binary_name)
        destination.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(found, destination)
        validate_runtime_binary(destination)
        return
    extract_dir = work / f"runtime-{binary_name}-{source.name.replace('.', '-')}"
    extract_dir.mkdir(parents=True, exist_ok=True)
    if source.suffix.lower() == ".zip":
        with zipfile.ZipFile(source) as archive:
            archive.extractall(extract_dir)
    elif source.name.endswith((".tar.gz", ".tgz")):
        with tarfile.open(source, "r:gz") as archive:
            archive.extractall(extract_dir)
    else:
        raise ValueError(f"unsupported runtime source: {source}")
    found = find_file(extract_dir, binary_name)
    destination.parent.mkdir(parents=True, exist_ok=True)
    shutil.copy2(found, destination)
    validate_runtime_binary(destination)


def acquire_runtime(platform: str, kind: str, explicit: Path | None, work: Path) -> Path:
    binary_name = "bun.exe" if platform == "windows-x64" and kind == "bun" else "bun"
    if kind == "uv":
        binary_name = "uv.exe" if platform == "windows-x64" else "uv"
    if explicit is not None:
        return explicit
    url = DEPENDENCIES[kind]["downloads"][platform]
    suffix = ".zip" if url.endswith(".zip") else ".tar.gz"
    return download(url, work / f"{kind}-{platform}{suffix}")


def material_tools_source(explicit: Path | None, work: Path) -> tuple[Path, tempfile.TemporaryDirectory[str] | None]:
    if explicit is not None:
        source = explicit.expanduser().resolve()
        if not (source / "mcp" / "server.ts").is_file():
            raise FileNotFoundError(f"image-master source not found: {source}")
        return source, None
    temp = tempfile.TemporaryDirectory(prefix="game-ui-studio-image-master-")
    target = Path(temp.name) / "image-master"
    commit = DEPENDENCIES["image_master"]["commit"]
    repo = DEPENDENCIES["image_master"]["repository"]
    subprocess.run(["git", "clone", "--no-checkout", repo, str(target)], check=True)
    subprocess.run(["git", "-C", str(target), "checkout", commit], check=True)
    return target, temp


def prepare_skills(stage: Path) -> None:
    skills_target = stage / "skills"
    skills_target.mkdir(parents=True, exist_ok=True)
    for source in sorted((REPO / "skills").iterdir()):
        if not source.is_dir() or source.name == "game-ui-comfyui":
            continue
        copy_tree(source, skills_target / source.name, ignore={"__pycache__", ".git"})
    full_bundle = skills_target / "game-ui-comfyui"
    subprocess.run(
        [
            sys.executable,
            "-X",
            "utf8",
            str(REPO / "integrations" / "comfyui" / "build_bundle.py"),
            "--output",
            str(full_bundle),
        ],
        check=True,
    )
    required = [
        "game-ui-asset-pipeline",
        "game-ui-comfyui",
        "game-ui-component-breakdown",
        "game-ui-extension",
        "game-ui-page-generator",
        "game-ui-product-design",
        "game-ui-specification",
        "game-ui-sprite-sheet-splitter",
        "game-ui-studio-maintenance",
        "game-ui-workflow",
    ]
    missing = [name for name in required if not (skills_target / name / "SKILL.md").is_file()]
    if missing:
        raise FileNotFoundError(f"client bundle skills missing: {', '.join(missing)}")
    (skills_target / "game-ui-comfyui" / "CLIENT_RUNTIME.md").write_text(
        "# Game UI Studio Runtime\n\nGenerated during client installation.\n",
        encoding="utf-8",
    )


def normalize_shell_scripts(stage: Path) -> None:
    for path in stage.rglob("*.sh"):
        if not path.is_file():
            continue
        data = path.read_bytes().replace(b"\r\n", b"\n").replace(b"\r", b"\n")
        path.write_bytes(data)
        path.chmod(path.stat().st_mode | stat.S_IXUSR | stat.S_IXGRP | stat.S_IXOTH)

def prepare_installer_files(stage: Path) -> None:
    client = STUDIO / "client"
    copy_tree(client, stage, ignore={"tests", "__pycache__"})
    (stage / "install.sh").chmod(0o755)


def write_manifest(stage: Path, platform: str, product_version: str) -> dict:
    files: dict[str, str] = {}
    for path in sorted(stage.rglob("*")):
        if not path.is_file() or path.name == "manifest.json":
            continue
        files[path.relative_to(stage).as_posix()] = sha256_file(path)
    manifest = {
        "schema_version": 1,
        "product_version": product_version,
        "platform": platform,
        "arch": PLATFORM_ARCH[platform],
        "built_at": datetime.now(timezone.utc).isoformat(),
        "python": DEPENDENCIES["python"],
        "image_master": {
            "repository": DEPENDENCIES["image_master"]["repository"],
            "commit": DEPENDENCIES["image_master"]["commit"],
        },
        "bun": DEPENDENCIES["bun"]["version"],
        "uv": DEPENDENCIES["uv"]["version"],
        "files": files,
    }
    (stage / "manifest.json").write_text(
        json.dumps(manifest, ensure_ascii=False, indent=2) + "\n",
        encoding="utf-8",
    )
    return manifest


def zip_bundle(stage: Path, target: Path, platform: str) -> None:
    target.parent.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
        for path in sorted(stage.rglob("*")):
            if not path.is_file():
                continue
            relative = path.relative_to(stage).as_posix()
            info = zipfile.ZipInfo.from_file(path, relative)
            mode = path.stat().st_mode
            if platform.startswith("macos") and (
                path.name in {"bun", "uv", "install.sh", "game-ui-python", "image-master-start"}
                or relative.endswith(".sh")
            ):
                mode |= stat.S_IXUSR | stat.S_IXGRP | stat.S_IXOTH
            info.external_attr = (stat.S_IFREG | (mode & 0o777)) << 16
            with path.open("rb") as stream:
                archive.writestr(info, stream.read(), compress_type=zipfile.ZIP_DEFLATED)


def write_sync_assets(output: Path) -> Path:
    work = Path(tempfile.mkdtemp(prefix="game-ui-studio-sync-build-"))
    output.mkdir(parents=True, exist_ok=True)
    staging_root = Path(tempfile.mkdtemp(prefix=".game-ui-studio-sync-", dir=output))
    staging_sync = staging_root / "sync"
    previous_sync: Path | None = None
    try:
        stage = work / "stage"
        stage.mkdir(parents=True, exist_ok=True)
        prepare_skills(stage)
        skills_root = stage / "skills"
        skills_output = staging_sync / "skills"
        skills_output.mkdir(parents=True, exist_ok=True)
        skills: dict[str, dict[str, object]] = {}
        for skill_dir in sorted(path for path in skills_root.iterdir() if path.is_dir()):
            generated_runtime = skill_dir / "CLIENT_RUNTIME.md"
            if generated_runtime.exists():
                generated_runtime.unlink()
            archive_name = f"{skill_dir.name}.zip"
            archive_path = skills_output / archive_name
            with zipfile.ZipFile(archive_path, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
                for path in sorted(skill_dir.rglob("*")):
                    if not path.is_file():
                        continue
                    relative = path.relative_to(skills_root).as_posix()
                    info = zipfile.ZipInfo.from_file(path, relative)
                    info.date_time = (1980, 1, 1, 0, 0, 0)
                    info.external_attr = (stat.S_IFREG | (path.stat().st_mode & 0o777)) << 16
                    with path.open("rb") as stream:
                        archive.writestr(info, stream.read(), compress_type=zipfile.ZIP_DEFLATED)
            skills[skill_dir.name] = {
                "version": DEPENDENCIES["product_version"],
                "sha256": sha256_file(archive_path),
                "size": archive_path.stat().st_size,
                "archive": f"skills/{archive_name}",
            }
        manifest_path = staging_sync / "manifest.json"
        manifest_path.write_text(
            json.dumps(
                {
                    "schema_version": 1,
                    "product_version": DEPENDENCIES["product_version"],
                    "generated_at": datetime.now(timezone.utc).isoformat(),
                    "restart_required": True,
                    "skills": skills,
                },
                ensure_ascii=False,
                indent=2,
            )
            + "\n",
            encoding="utf-8",
        )
        final_sync = output / "sync"
        if final_sync.exists():
            previous_sync = output / f".sync-previous-{os.getpid()}"
            if previous_sync.exists():
                shutil.rmtree(previous_sync)
            final_sync.rename(previous_sync)
        staging_sync.rename(final_sync)
        if previous_sync is not None:
            shutil.rmtree(previous_sync, ignore_errors=True)
            previous_sync = None
        return final_sync / "manifest.json"
    finally:
        if previous_sync is not None and previous_sync.exists() and not (output / "sync").exists():
            previous_sync.rename(output / "sync")
        shutil.rmtree(work, ignore_errors=True)
        shutil.rmtree(staging_root, ignore_errors=True)


def build_platform(
    platform: str,
    output: Path,
    image_master_source: Path | None = None,
    bun_source: Path | None = None,
    uv_source: Path | None = None,
) -> dict:
    if platform not in PLATFORM_LABELS:
        raise ValueError(f"unsupported platform: {platform}")
    work = Path(tempfile.mkdtemp(prefix=f"game-ui-studio-build-{platform}-"))
    image_temp = None
    try:
        material, image_temp = material_tools_source(image_master_source, work)
        stage = work / f"game-ui-studio-client-{platform}"
        stage.mkdir(parents=True, exist_ok=True)
        prepare_installer_files(stage)
        prepare_skills(stage)
        if platform.startswith("macos"):
            normalize_shell_scripts(stage)
        copy_tree(
            material,
            stage / "image-master",
            ignore={".git", "node_modules", ".next", "output", "__pycache__"},
        )
        (stage / "LICENSES").mkdir(parents=True, exist_ok=True)
        shutil.copy2(material / "LICENSE", stage / "LICENSES" / "image-master-MIT.txt")
        shutil.copy2(REPO / "LICENSE", stage / "LICENSES" / "game-ui-agent-studio-MIT.txt")

        bun_archive = acquire_runtime(platform, "bun", bun_source, work)
        uv_archive = acquire_runtime(platform, "uv", uv_source, work)
        prepare_runtime_binary(
            bun_archive,
            "bun.exe" if platform == "windows-x64" else "bun",
            stage / "runtime" / "bun" / ("bun.exe" if platform == "windows-x64" else "bun"),
            work,
        )
        prepare_runtime_binary(
            uv_archive,
            "uv.exe" if platform == "windows-x64" else "uv",
            stage / "runtime" / "uv" / ("uv.exe" if platform == "windows-x64" else "uv"),
            work,
        )
        (stage / "LICENSES" / "THIRD_PARTY.md").write_text(
            "# Third Party Notices\n\n"
            "- image-master: MIT, https://gitee.com/ghl666/material-tools\n"
            f"- Bun {DEPENDENCIES['bun']['version']}: MIT\n"
            f"- uv {DEPENDENCIES['uv']['version']}: MIT/Apache-2.0\n",
            encoding="utf-8",
        )
        manifest = write_manifest(stage, platform, DEPENDENCIES["product_version"])
        archive_name = f"game-ui-studio-client-{platform}.zip"
        archive_path = output / archive_name
        zip_bundle(stage, archive_path, platform)
        return {
            "platform": platform,
            "label": PLATFORM_LABELS[platform],
            "arch": PLATFORM_ARCH[platform],
            "minimum_os": MINIMUM_OS[platform],
            "archive": archive_name,
            "sha256": sha256_file(archive_path),
            "size": archive_path.stat().st_size,
            "product_version": manifest["product_version"],
            "clients": ["codex", "cursor"],
        }
    finally:
        if image_temp is not None:
            image_temp.cleanup()
        shutil.rmtree(work, ignore_errors=True)


def write_catalog(output: Path, entries: list[dict]) -> Path:
    catalog_path = output / "catalog.json"
    existing = {}
    if catalog_path.is_file():
        try:
            existing = json.loads(catalog_path.read_text(encoding="utf-8")).get("entries", {})
        except (json.JSONDecodeError, OSError):
            existing = {}
    for entry in entries:
        existing[entry["platform"]] = entry
    payload = {
        "schema_version": 1,
        "product_version": DEPENDENCIES["product_version"],
        "generated_at": datetime.now(timezone.utc).isoformat(),
        "entries": existing,
    }
    catalog_path.write_text(json.dumps(payload, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    return catalog_path


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--platform", choices=sorted(PLATFORM_LABELS), action="append")
    parser.add_argument("--all", action="store_true")
    parser.add_argument("--sync-only", action="store_true", help="Refresh only the incremental skill sync directory")
    parser.add_argument("--output", type=Path, default=STUDIO / "dist" / "client")
    parser.add_argument("--image-master-source", type=Path)
    parser.add_argument("--bun-source", type=Path)
    parser.add_argument("--uv-source", type=Path)
    args = parser.parse_args()
    output = args.output.expanduser().resolve()
    output.mkdir(parents=True, exist_ok=True)
    if args.sync_only:
        sync_manifest = write_sync_assets(output)
        print(f"Skill sync manifest: {sync_manifest}")
        return 0
    platforms = args.platform or []
    if args.all:
        platforms = sorted(PLATFORM_LABELS)
    if not platforms:
        parser.error("choose --all, --sync-only, or at least one --platform")
    entries = []
    for platform in dict.fromkeys(platforms):
        entry = build_platform(
            platform,
            output,
            args.image_master_source,
            args.bun_source,
            args.uv_source,
        )
        entries.append(entry)
        print(json.dumps(entry, ensure_ascii=False))
    catalog = write_catalog(output, entries)
    print(f"Catalog: {catalog}")
    sync_manifest = write_sync_assets(output)
    print(f"Skill sync manifest: {sync_manifest}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

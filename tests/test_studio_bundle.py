from __future__ import annotations

import json
import sys
import tempfile
import unittest
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "studio" / "build"))

from build_client_bundles import build_platform, sha256_file  # noqa: E402
from prompts import render_install_prompt  # noqa: E402


class StudioBundleTests(unittest.TestCase):
    def test_builds_windows_client_archive_and_catalog_entry(self) -> None:
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            material = root / "image-master"
            (material / "mcp").mkdir(parents=True)
            (material / "mcp" / "server.ts").write_text("// mcp\n", encoding="utf-8")
            (material / "package.json").write_text('{"scripts":{"build":"true"}}', encoding="utf-8")
            (material / "bun.lock").write_text("", encoding="utf-8")
            (material / "LICENSE").write_text("MIT\n", encoding="utf-8")
            bun = root / "bun.exe"
            uv = root / "uv.exe"
            bun.write_bytes(b"MZFAKEBUN")
            uv.write_bytes(b"MZFAKEUV")
            output = root / "output"

            entry = build_platform(
                "windows-x64",
                output,
                image_master_source=material,
                bun_source=bun,
                uv_source=uv,
            )

            archive = output / entry["archive"]
            self.assertTrue(archive.is_file())
            self.assertEqual(entry["sha256"], sha256_file(archive))
            with zipfile.ZipFile(archive) as package:
                names = set(package.namelist())
                manifest = json.loads(package.read("manifest.json"))
            self.assertIn("install.ts", names)
            self.assertIn("install.ps1", names)
            self.assertIn("runtime/bun/bun.exe", names)
            self.assertIn("runtime/uv/uv.exe", names)
            self.assertIn("skills/game-ui-comfyui/SKILL.md", names)
            self.assertIn("skills/game-ui-workflow/SKILL.md", names)
            self.assertIn("skills/game-ui-workflow/FASTLANE.md", names)
            self.assertIn("skills/game-ui-comfyui/runtime/scripts/compose_pages.py", names)
            self.assertIn("skills/game-ui-comfyui/examples/page-labels.example.yaml", names)
            self.assertEqual(manifest["platform"], "windows-x64")

    def test_macos_runtime_archives_are_extracted_to_mach_o_binaries(self) -> None:
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            material = root / "image-master"
            (material / "mcp").mkdir(parents=True)
            (material / "mcp" / "server.ts").write_text("// mcp\n", encoding="utf-8")
            (material / "package.json").write_text('{"scripts":{"build":"true"}}', encoding="utf-8")
            (material / "bun.lock").write_text("", encoding="utf-8")
            (material / "LICENSE").write_text("MIT\n", encoding="utf-8")

            bun_zip = root / "bun-darwin-aarch64.zip"
            with zipfile.ZipFile(bun_zip, "w") as archive:
                archive.writestr("bun-darwin-aarch64/bun", b"\xcf\xfa\xed\xfeBUN-BINARY")
            uv_zip = root / "uv-aarch64-apple-darwin.zip"
            with zipfile.ZipFile(uv_zip, "w") as archive:
                archive.writestr("uv-aarch64-apple-darwin/uv", b"\xcf\xfa\xed\xfeUV-BINARY")

            entry = build_platform(
                "macos-arm64",
                root / "output",
                image_master_source=material,
                bun_source=bun_zip,
                uv_source=uv_zip,
            )

            with zipfile.ZipFile(root / "output" / entry["archive"]) as package:
                self.assertTrue(package.read("runtime/bun/bun").startswith(b"\xcf\xfa\xed\xfe"))
                self.assertTrue(package.read("runtime/uv/uv").startswith(b"\xcf\xfa\xed\xfe"))
                self.assertFalse(package.read("runtime/bun/bun").startswith(b"PK"))

    def test_prompt_contains_exact_install_context(self) -> None:
        prompt = render_install_prompt(
            platform="macos-arm64",
            client="codex",
            comfyui_url="http://192.168.100.43:8188",
            archive_url="http://192.168.100.43:8190/test/client.zip",
            archive_name="client.zip",
            sha256="a" * 64,
        )
        self.assertIn("macOS Apple Silicon", prompt)
        self.assertIn("bash install.sh --client codex", prompt)
        self.assertNotIn("--mcp-token", prompt)
        self.assertIn("http://192.168.100.43:8188", prompt)
        self.assertIn("a" * 64, prompt)
        self.assertIn("不要修改 ComfyUI 安装目录", prompt)

    def test_prompt_rejects_invalid_sha(self) -> None:
        with self.assertRaises(ValueError):
            render_install_prompt(
                platform="windows-x64",
                client="cursor",
                comfyui_url="http://127.0.0.1:8188",
                archive_url="http://127.0.0.1:8190/client.zip",
                archive_name="client.zip",
                sha256="bad",
            )


if __name__ == "__main__":
    unittest.main()

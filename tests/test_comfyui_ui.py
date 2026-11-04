from __future__ import annotations

import json
import os
import tempfile
import threading
import unittest
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from argparse import Namespace
from pathlib import Path
from unittest.mock import patch

from integrations.comfyui.comfyui_ui import (
    build_cutout_workflow,
    build_reference_workflow,
    build_t2i_workflow,
    dimensions_from_aspect,
    extract_prompt_from_markdown,
    build_qwen21_edit_workflow,
    build_qwen21_t2i_workflow,
    resolve_host,
    _run_status,
    _json_request,
)


class ComfyUIIntegrationTests(unittest.TestCase):
    def test_text_to_image_workflow_has_expected_nodes(self):
        workflow = build_t2i_workflow(
            prompt="A blank fantasy inventory screen",
            negative="",
            width=512,
            height=288,
            seed=42,
            steps=8,
            cfg=1.0,
            sampler="euler",
            scheduler="simple",
            denoise=1.0,
            prefix="test/page",
        )
        self.assertEqual(workflow["1"]["class_type"], "UNETLoader")
        self.assertEqual(workflow["2"]["inputs"]["type"], "flux3")
        self.assertEqual(workflow["7"]["inputs"]["width"], 512)
        self.assertEqual(workflow["8"]["inputs"]["seed"], 42)
        self.assertEqual(workflow["10"]["inputs"]["filename_prefix"], "test/page")
        self.assertEqual(workflow["4"]["inputs"]["text"], "A blank fantasy inventory screen")

    def test_reference_workflow_supports_layout_latent(self):
        workflow = build_reference_workflow(
            uploaded_image="ref.png",
            prompt="Refine the layout",
            negative="",
            width=1360,
            height=768,
            seed=7,
            steps=16,
            cfg=1.0,
            sampler="euler",
            scheduler="simple",
            denoise=0.55,
            prefix="test/layout",
            mode="layout",
        )
        self.assertEqual(workflow["1"]["class_type"], "LoadImage")
        self.assertEqual(workflow["8"]["class_type"], "ReferenceMultiLatent")
        self.assertEqual(workflow["8"]["inputs"]["resolution"], "resize")
        self.assertEqual(workflow["8"]["inputs"]["resolution.megapixels"], 1.0)
        self.assertEqual(workflow["10"]["class_type"], "VAEEncode")
        self.assertEqual(workflow["11"]["inputs"]["denoise"], 0.55)

    def test_cutout_workflow_uses_birefnet(self):
        workflow = build_cutout_workflow("button.png", "test/cutout")
        self.assertEqual(workflow["2"]["class_type"], "LoadRembgByBiRefNetModel")
        self.assertEqual(workflow["3"]["class_type"], "RembgByBiRefNet")
        self.assertEqual(workflow["4"]["inputs"]["filename_prefix"], "test/cutout")

    def test_dimensions_are_flux_friendly(self):
        width, height = dimensions_from_aspect("16:9", 1.0)
        self.assertEqual((width, height), (1360, 768))
        self.assertEqual(width % 16, 0)
        self.assertEqual(height % 16, 0)
        portrait_width, portrait_height = dimensions_from_aspect("9:16", 1.0)
        self.assertEqual((portrait_width, portrait_height), (768, 1360))
        self.assertEqual(portrait_width % 16, 0)
        self.assertEqual(portrait_height % 16, 0)

    def test_extracts_prompt_section_from_stage_markdown(self):
        with tempfile.TemporaryDirectory() as temp:
            path = Path(temp) / "prompt.md"
            path.write_text(
                "# Page\n\n## 视觉约束\n\nnavy\n\n## 图像生成提示词\n\nA clean UI\n\n## 反向限制\n\nno text\n",
                encoding="utf-8",
            )
            prompt = extract_prompt_from_markdown(path.read_text(encoding="utf-8"))
            self.assertEqual(prompt, "A clean UI")

    def test_qwen21_t2i_workflow_has_cache_and_encoder(self):
        workflow = build_qwen21_t2i_workflow(
            prompt="A clean fantasy shop UI",
            negative="",
            width=1024,
            height=576,
            seed=47,
            steps=25,
            cfg=1.0,
            sampler="euler",
            scheduler="simple",
            denoise=1.0,
            prefix="test/qwen21",
        )
        self.assertEqual(workflow["1"]["inputs"]["unet_name"], "qwen_image_2.1_int8_convrot.safetensors")
        self.assertEqual(workflow["2"]["inputs"]["type"], "qwen_image")
        self.assertEqual(workflow["4"]["class_type"], "TextEncodeQwenImage21")
        self.assertEqual(workflow["6"]["class_type"], "QwenImage21Cache")
        self.assertEqual(workflow["6"]["inputs"]["device"], "cpu")
        self.assertEqual(workflow["6"]["inputs"]["dtype"], "int8")

    def test_qwen21_edit_workflow_accepts_multiple_references(self):
        workflow = build_qwen21_edit_workflow(
            uploaded_images=["ref1.png", "ref2.png"],
            prompt="Restyle the layout",
            negative="",
            seed=48,
            steps=25,
            cfg=1.0,
            sampler="euler",
            scheduler="simple",
            denoise=1.0,
            prefix="test/qwen21-edit",
        )
        self.assertEqual(workflow["1"]["class_type"], "LoadImage")
        self.assertEqual(workflow["2"]["class_type"], "LoadImage")
        self.assertEqual(workflow["23"]["inputs"]["images.image_1"], ["1", 0])
        self.assertEqual(workflow["23"]["inputs"]["images.image_2"], ["2", 0])
        self.assertEqual(workflow["25"]["inputs"]["latent_image"], ["23", 2])

    def test_json_request_bypasses_system_proxy(self):
        class Handler(BaseHTTPRequestHandler):
            def do_GET(self):
                body = b'{"ok": true}'
                self.send_response(200)
                self.send_header("Content-Type", "application/json")
                self.send_header("Content-Length", str(len(body)))
                self.end_headers()
                self.wfile.write(body)

            def log_message(self, *_args):
                return

        server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        try:
            with patch.dict(os.environ, {"HTTP_PROXY": "http://127.0.0.1:9", "HTTPS_PROXY": "http://127.0.0.1:9"}):
                result = _json_request(f"http://127.0.0.1:{server.server_port}", "/probe")
            self.assertEqual(result, {"ok": True})
        finally:
            server.shutdown()
            server.server_close()
            thread.join(timeout=5)

    def test_status_auto_succeeds_with_qwen_backend(self):
        def request(host, path, timeout=15.0):
            if path == "/system_stats":
                return {"system": {"comfyui_version": "0.43.0"}, "devices": []}
            return {}

        def schema(host, name):
            options = {
                "UNETLoader": ["qwen_image_2.1_int8_convrot.safetensors"],
                "CLIPLoader": ["qwen3vl_8b_int8_convrot.safetensors"],
                "VAELoader": ["qwen_image_2.1_vae_bf16.safetensors"],
                "LoadRembgByBiRefNetModel": [],
            }
            if name in options:
                input_name = {
                    "UNETLoader": "unet_name",
                    "CLIPLoader": "clip_name",
                    "VAELoader": "vae_name",
                    "LoadRembgByBiRefNetModel": "model",
                }[name]
                return {"input": {"required": {input_name: [options[name]]}}}
            return {"input": {"required": {}}}

        with patch("integrations.comfyui.comfyui_ui._json_request", side_effect=request), patch(
            "integrations.comfyui.comfyui_ui._node_schema", side_effect=schema
        ):
            result = _run_status(Namespace(host="http://comfy:8188", backend="auto"))

        self.assertTrue(result["ok"])
        self.assertEqual(result["ready_backends"], ["qwen21"])
        self.assertFalse(result["flux3_ready"])
        self.assertFalse(result["birefnet_ready"])
        self.assertEqual(result["missing_nodes"], [])
        self.assertEqual(result["missing_models"], [])

    def test_status_explicit_flux_only_requires_flux_models(self):
        def request(host, path, timeout=15.0):
            if path == "/system_stats":
                return {"system": {"comfyui_version": "0.43.0"}, "devices": []}
            return {}

        def schema(host, name):
            options = {
                "UNETLoader": ["qwen_image_2.1_int8_convrot.safetensors"],
                "CLIPLoader": ["qwen3vl_8b_int8_convrot.safetensors"],
                "VAELoader": ["qwen_image_2.1_vae_bf16.safetensors"],
                "LoadRembgByBiRefNetModel": [],
            }
            if name in options:
                input_name = {
                    "UNETLoader": "unet_name",
                    "CLIPLoader": "clip_name",
                    "VAELoader": "vae_name",
                    "LoadRembgByBiRefNetModel": "model",
                }[name]
                return {"input": {"required": {input_name: [options[name]]}}}
            return {"input": {"required": {}}}

        with patch("integrations.comfyui.comfyui_ui._json_request", side_effect=request), patch(
            "integrations.comfyui.comfyui_ui._node_schema", side_effect=schema
        ):
            result = _run_status(Namespace(host="http://comfy:8188", backend="flux3"))

        self.assertFalse(result["ok"])
        self.assertEqual(
            result["missing_models"],
            [
                "flux3-image-klein-int8-convrot.safetensors",
                "qwen3vl_4b_int8_convrot.safetensors",
                "flux2-vae.safetensors",
            ],
        )

    def test_resolve_host_priority(self):
        with tempfile.TemporaryDirectory() as temp:
            base = Path(temp)
            (base / "comfyui-host.json").write_text(
                json.dumps({"host": "http://project:8188/"}),
                encoding="utf-8",
            )
            with patch.dict(os.environ, {}, clear=False):
                os.environ.pop("COMFYUI_HOST", None)
                self.assertEqual(resolve_host(None, base), "http://project:8188")
                self.assertEqual(resolve_host("http://cli:8188/", base), "http://cli:8188")
                with patch.dict(os.environ, {"COMFYUI_HOST": "http://env:8188/"}, clear=False):
                    self.assertEqual(resolve_host(None, base), "http://env:8188")


if __name__ == "__main__":
    unittest.main()

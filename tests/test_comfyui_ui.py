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
    MOSS_NEGATIVE,
    TEXT_FREE_COMPONENT,
    TEXT_FREE_LAYOUT,
    TEXT_FREE_PAGE,
    TEXT_FREE_PANEL,
    TEXT_FREE_REFERENCE,
    build_cutout_workflow,
    build_moss_edit_workflow,
    build_moss_layout_prompt,
    build_moss_t2i_workflow,
    dimensions_from_aspect,
    extract_prompt_from_markdown,
    build_qwen21_edit_workflow,
    build_qwen21_t2i_workflow,
    resolve_host,
    _append_suffix,
    _normalize_generation_config,
    _run_generation,
    _run_status,
    _run_batch,
    _json_request,
)


class ComfyUIIntegrationTests(unittest.TestCase):
    def test_text_free_suffixes_forbid_empty_placeholder_boxes(self):
        for suffix in (
            TEXT_FREE_PAGE,
            TEXT_FREE_COMPONENT,
            TEXT_FREE_PANEL,
            TEXT_FREE_REFERENCE,
            TEXT_FREE_LAYOUT,
        ):
            lowered = suffix.lower()
            self.assertNotIn("empty tooltip boxes", lowered)
            self.assertNotIn("blank label plates", lowered)
            self.assertNotIn("leave label areas blank", lowered)
        self.assertIn("Do NOT draw empty placeholder boxes", TEXT_FREE_PAGE)

    def test_page_component_panel_default_to_moss_and_allow_qwen_override(self):
        with tempfile.TemporaryDirectory() as temp:
            base = Path(temp)
            moss_page = _normalize_generation_config({"prompt": "A fantasy screen"}, "page", base)
            self.assertEqual(moss_page["exec_mode"], "moss")
            self.assertEqual(moss_page["steps"], 25)
            self.assertIn("Do NOT draw empty placeholder boxes", moss_page["prompt_final"])

            qwen_component = _normalize_generation_config(
                {"prompt": "A wooden shield icon", "backend": "qwen21", "intent": "component"},
                "component",
                base,
            )
            self.assertEqual(qwen_component["exec_mode"], "qwen21")
            self.assertIn("pure magenta background", qwen_component["prompt_final"])

    def test_raw_prompt_and_intent_work_across_all_backends(self):
        self.assertEqual(_append_suffix("Hero portrait", "qwen21", raw_prompt=True), "Hero portrait")
        self.assertEqual(_append_suffix("Hero portrait", "qwen21", intent="none"), "Hero portrait")
        self.assertEqual(_append_suffix("Hero portrait", "moss", raw_prompt=True), "Hero portrait")
        self.assertIn("nine-slice", _append_suffix("Wood panel", "qwen21", intent="panel"))
        self.assertEqual(_append_suffix("Edit text", "qwen21-edit", is_edit=True), "Edit text")

    def test_reference_and_layout_default_to_qwen21_edit(self):
        with tempfile.TemporaryDirectory() as temp:
            base = Path(temp)
            ref = base / "ref.png"
            ref.write_bytes(b"png")
            dry = _run_generation(
                {"prompt": "Refine the layout", "image": str(ref), "output": str(base / "out.png")},
                mode="layout",
                host="http://127.0.0.1:8188",
                base_dir=base,
                force=True,
                dry_run=True,
                timeout=10.0,
                poll_interval=0.5,
            )
            self.assertTrue(dry["ok"])
            self.assertEqual(dry["exec_mode"], "qwen21-edit")
            self.assertIn("structural layout only", dry["prompt_final"])
            self.assertEqual(dry["workflow"]["23"]["class_type"], "TextEncodeQwenImage21")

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
        self.assertNotIn("flux3_ready", result)
        self.assertFalse(result["moss_ready"])
        self.assertFalse(result["birefnet_ready"])
        self.assertEqual(result["missing_nodes"], [])
        self.assertEqual(result["missing_models"], [])

    def test_status_explicit_moss_only_requires_moss_models(self):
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
            result = _run_status(Namespace(host="http://comfy:8188", backend="moss"))

        self.assertFalse(result["ok"])
        self.assertEqual(
            result["missing_models"],
            [
                "moss_image_sft_int8_convrot.safetensors",
                "qwen3.5_9b_w4a8_gptq.safetensors",
                "flux2-vae_small.safetensors",
            ],
        )

    def test_batch_writes_run_ledger(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            manifest = root / "generation-plan.yaml"
            ledger = root / "run-ledger.jsonl"
            manifest.write_text(
                "version: 1\nassets:\n  - name: test-button\n    mode: component\n    prompt: test\n    output: out.png\n",
                encoding="utf-8",
            )
            args = Namespace(
                manifest=str(manifest),
                host="http://127.0.0.1:8188",
                force=False,
                dry_run=False,
                timeout=30.0,
                poll_interval=0.1,
                continue_on_error=False,
                run_ledger=str(ledger),
            )
            fake = {
                "ok": True,
                "mode": "component",
                "prompt_id": "prompt-1",
                "seed": 42,
                "steps": 16,
                "requested_dimensions": [512, 512],
                "images": [{"path": "out.png"}],
            }
            with patch("integrations.comfyui.comfyui_ui._run_generation", return_value=fake):
                result = _run_batch(args)
            self.assertTrue(result["ok"])
            record = json.loads(ledger.read_text(encoding="utf-8").strip())
            self.assertEqual(record["event"], "batch_asset_completed")
            self.assertEqual(record["name"], "test-button")
            self.assertEqual(record["seed"], 42)
            self.assertEqual(record["outputs"], ["out.png"])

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


class MossImageTests(unittest.TestCase):
    def test_moss_t2i_matches_official_template(self):
        workflow = build_moss_t2i_workflow(
            prompt="A blank fantasy inventory screen",
            negative=MOSS_NEGATIVE,
            width=1024,
            height=576,
            seed=42,
            steps=25,
            cfg=2.5,
            sampler="er_sde",
            scheduler="simple",
            denoise=1.0,
            prefix="test/moss",
        )
        self.assertEqual(workflow["1"]["inputs"]["unet_name"], "moss_image_sft_int8_convrot.safetensors")
        self.assertEqual(workflow["2"]["inputs"]["type"], "moss_image")
        self.assertEqual(workflow["3"]["inputs"]["vae_name"], "flux2-vae_small.safetensors")
        self.assertEqual(workflow["6"]["class_type"], "EmptyFlux2LatentImage")
        self.assertEqual(workflow["7"]["class_type"], "ModelSamplingAuraFlow")
        self.assertEqual(workflow["7"]["inputs"]["shift"], 5.0)
        self.assertEqual(workflow["8"]["class_type"], "SkipLayerGuidanceDiTSimple")
        self.assertEqual(workflow["8"]["inputs"]["single_layers"], "22")
        self.assertEqual(workflow["9"]["inputs"]["sampler_name"], "er_sde")
        self.assertEqual(workflow["9"]["inputs"]["cfg"], 2.5)
        self.assertEqual(workflow["11"]["inputs"]["filename_prefix"], "test/moss")

    def test_moss_edit_wires_lora_and_references(self):
        workflow = build_moss_edit_workflow(
            uploaded_images=["a.png", "b.png"],
            prompt="Make the coat black",
            negative=MOSS_NEGATIVE,
            seed=42,
            steps=30,
            cfg=4.0,
            sampler="euler",
            scheduler="normal",
            denoise=1.0,
            prefix="test/moss-edit",
        )
        self.assertEqual(workflow["20"]["inputs"]["type"], "moss_image")
        self.assertEqual(workflow["23"]["class_type"], "LoraLoaderModelOnly")
        self.assertEqual(
            workflow["23"]["inputs"]["lora_name"],
            "moss_image_edit_lora_rank_64_bf16.safetensors",
        )
        positive = workflow["28"]["inputs"]
        self.assertEqual(positive["edit_format"], "Moss-Image-Edit")
        self.assertEqual(positive["images.image_0"], ["11", 0])
        self.assertEqual(positive["images.image_1"], ["12", 0])
        # The latent follows the first scaled reference, not the aspect ratio.
        self.assertEqual(workflow["24"]["class_type"], "GetImageSize")
        self.assertEqual(workflow["25"]["inputs"]["width"], ["24", 0])
        self.assertEqual(workflow["30"]["inputs"]["positive"], ["28", 0])
        self.assertEqual(workflow["30"]["inputs"]["negative"], ["29", 0])
        self.assertEqual(workflow["30"]["inputs"]["cfg"], 4.0)

    def test_moss_edit_requires_reference(self):
        with self.assertRaises(ValueError):
            build_moss_edit_workflow([], "x", "y", 1, 30, 4.0, "euler", "normal", 1.0, "p")

    def test_layout_prompt_uses_centre_relative_pixels(self):
        prompt = build_moss_layout_prompt(
            "Dark fantasy inventory screen",
            [
                {"type": "text", "text": "INVENTORY", "desc": "title", "bbox": [0, 0, 100, 500]},
                {"desc": "item grid", "bbox": [500, 0, 1000, 1000]},
            ],
            width=1024,
            height=512,
        )
        payload = json.loads(prompt)
        self.assertEqual(payload["bbox_coord_space"], "abs_centralized")
        self.assertEqual(payload["bbox_format"], "yxyx")
        self.assertEqual(payload["summary"]["caption"], "Dark fantasy inventory screen")
        title, grid = payload["items"]
        self.assertEqual(title["label"], "text")
        self.assertEqual(title["text"], "INVENTORY")
        # 0-1000 normalised edges become centre-relative pixels:
        # y0=0 -> 0-256, y1=100 -> ceil(51.2)-256.
        self.assertEqual(title["bbox"], [-256, -512, -204, 0])
        self.assertEqual(grid["label"], "object")
        self.assertEqual(grid["bbox"], [0, -512, 256, 512])

    def test_layout_prompt_marks_characters_by_box_number(self):
        prompt = build_moss_layout_prompt(
            "Party screen",
            [
                {"desc": "hero portrait", "bbox": [0, 0, 500, 500]},
                {"desc": "frame", "bbox": [0, 0, 1000, 1000]},
            ],
            width=512,
            height=512,
            character_boxes="1",
        )
        items = json.loads(prompt)["items"]
        self.assertEqual(items[0]["label"], "character")
        self.assertEqual(items[1]["label"], "object")

    def test_layout_prompt_without_boxes_returns_plain_prompt(self):
        self.assertEqual(build_moss_layout_prompt("just text", [], 512, 512), "just text")

    def test_layout_prompt_rejects_bad_bbox(self):
        with self.assertRaises(ValueError):
            build_moss_layout_prompt("x", [{"desc": "bad", "bbox": [1, 2, 3]}], 512, 512)

    def test_status_reports_moss_readiness_and_edit_lora(self):
        def request(host, path, timeout=15.0):
            if path == "/system_stats":
                return {"system": {"comfyui_version": "0.43.0"}, "devices": []}
            return {}

        options = {
            "UNETLoader": [
                "moss_image_sft_int8_convrot.safetensors",
                "qwen_image_2.1_int8_convrot.safetensors",
            ],
            "CLIPLoader": [
                "qwen3.5_9b_w4a8_gptq.safetensors",
                "qwen3vl_8b_int8_convrot.safetensors",
            ],
            "VAELoader": [
                "flux2-vae_small.safetensors",
                "qwen_image_2.1_vae_bf16.safetensors",
            ],
            "LoraLoaderModelOnly": ["moss_image_edit_lora_rank_64_bf16.safetensors"],
            "LoadRembgByBiRefNetModel": [],
        }

        def schema(host, name):
            if name in options:
                input_name = {
                    "UNETLoader": "unet_name",
                    "CLIPLoader": "clip_name",
                    "VAELoader": "vae_name",
                    "LoraLoaderModelOnly": "lora_name",
                    "LoadRembgByBiRefNetModel": "model",
                }[name]
                return {"input": {"required": {input_name: [options[name]]}}}
            return {"input": {"required": {}}}

        with patch("integrations.comfyui.comfyui_ui._json_request", side_effect=request), patch(
            "integrations.comfyui.comfyui_ui._node_schema", side_effect=schema
        ):
            result = _run_status(Namespace(host="http://comfy:8188", backend="moss"))

        self.assertTrue(result["ok"])
        self.assertTrue(result["moss_ready"])
        self.assertTrue(result["moss_edit_ready"])
        self.assertEqual(result["backends"]["moss"]["missing_models"], [])

    def test_status_flags_missing_edit_lora(self):
        def request(host, path, timeout=15.0):
            if path == "/system_stats":
                return {"system": {"comfyui_version": "0.43.0"}, "devices": []}
            return {}

        options = {
            "UNETLoader": ["moss_image_sft_int8_convrot.safetensors"],
            "CLIPLoader": ["qwen3.5_9b_w4a8_gptq.safetensors"],
            "VAELoader": ["flux2-vae_small.safetensors"],
            "LoraLoaderModelOnly": [],
            "LoadRembgByBiRefNetModel": [],
        }

        def schema(host, name):
            if name in options:
                input_name = {
                    "UNETLoader": "unet_name",
                    "CLIPLoader": "clip_name",
                    "VAELoader": "vae_name",
                    "LoraLoaderModelOnly": "lora_name",
                    "LoadRembgByBiRefNetModel": "model",
                }[name]
                return {"input": {"required": {input_name: [options[name]]}}}
            return {"input": {"required": {}}}

        with patch("integrations.comfyui.comfyui_ui._json_request", side_effect=request), patch(
            "integrations.comfyui.comfyui_ui._node_schema", side_effect=schema
        ):
            result = _run_status(Namespace(host="http://comfy:8188", backend="moss"))

        self.assertTrue(result["ok"])
        self.assertFalse(result["moss_edit_ready"])
        self.assertEqual(
            result["backends"]["moss"]["missing_edit_models"],
            ["moss_image_edit_lora_rank_64_bf16.safetensors"],
        )

    def test_allow_text_suffix_only_applies_to_moss(self):
        moss_free = _append_suffix("prompt", "moss")
        moss_text = _append_suffix("prompt", "moss", allow_text=True)
        moss_component_text = _append_suffix("prompt", "moss", allow_text=True, intent="component")
        qwen_text = _append_suffix("prompt", "qwen21", allow_text=True)
        self.assertIn("text-free", moss_free)
        self.assertIn("fully legible", moss_text)
        self.assertNotIn("fully legible", moss_free)
        self.assertIn("pure magenta", moss_component_text)
        self.assertNotIn("fully legible", moss_component_text)
        # Only MOSS modes have an allow-text variant.
        self.assertIn("text-free", qwen_text)
        self.assertNotIn("fully legible", qwen_text)


if __name__ == "__main__":
    unittest.main()

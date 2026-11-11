#!/usr/bin/env python3
"""Generate game UI assets through a running ComfyUI server.

This module is intentionally standard-library first. Pillow is optional and only
used to report image dimensions/alpha after generation.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import math
import mimetypes
import os
import random
import re
import sys
import time
import uuid
from pathlib import Path
from typing import Any, Dict, List, Optional, Tuple
from urllib import error, parse, request

try:
    from PIL import Image
except Exception:  # pragma: no cover - Pillow is optional for the CLI
    Image = None


DEFAULT_HOST = "http://127.0.0.1:8188"
_DIRECT_OPENER = request.build_opener(request.ProxyHandler({}))


def _urlopen(req: request.Request, timeout: float):
    """Bypass system HTTP proxies for local/LAN ComfyUI connections."""
    return _DIRECT_OPENER.open(req, timeout=timeout)


DEFAULT_MODEL = "flux3-image-klein-int8-convrot.safetensors"
DEFAULT_CLIP = "qwen3vl_4b_int8_convrot.safetensors"
DEFAULT_VAE = "flux2-vae.safetensors"
DEFAULT_BIREFNET = "General.safetensors"
DEFAULT_QWEN21_MODEL = "qwen_image_2.1_int8_convrot.safetensors"
DEFAULT_QWEN21_CLIP = "qwen3vl_8b_int8_convrot.safetensors"
DEFAULT_QWEN21_VAE = "qwen_image_2.1_vae_bf16.safetensors"
# MOSS-Image: SFT checkpoint by default. Base has no post-training, so it needs
# the higher CFG/steps the official pipeline uses; SFT is what ComfyUI ships
# templates for and has clearly better text grouping and layout.
DEFAULT_MOSS_MODEL = "moss_image_sft_int8_convrot.safetensors"
DEFAULT_MOSS_CLIP = "qwen3.5_9b_w4a8_gptq.safetensors"
DEFAULT_MOSS_VAE = "flux2-vae_small.safetensors"
DEFAULT_MOSS_EDIT_LORA = "moss_image_edit_lora_rank_64_bf16.safetensors"
MOSS_EDIT_FORMAT = "Moss-Image-Edit"
MOSS_NEGATIVE = "nsfw, worst quality, bad anatomy, watermark, jpeg artifact"
# Official guidance: the negative branch skips a high DiT layer; 22 matches the
# SFT templates, 24/26 keep more detail on anime-style work.
MOSS_SKIP_LAYER = "22"
MOSS_SHIFT = 5.0

TEXT_FREE_PAGE = (
    "Strict requirement: the entire UI is text-free. Use blank label plates, "
    "unlabelled buttons, empty tooltip boxes and icon-only controls. No readable "
    "text, no letters, no numbers, no typographic labels, no captions, no logos, "
    "no watermarks, no signatures. Flat front-facing orthographic game screen, "
    "no device mockup, no perspective."
)
TEXT_FREE_COMPONENT = (
    "Strict requirement: this is one isolated game UI component, centered with "
    "generous padding, on a solid pure magenta background. It contains no readable "
    "text, letters, numbers, labels, logos, watermarks or signatures. Leave label "
    "areas blank. Clean complete silhouette, no cropping, no other components, "
    "front-facing orthographic view."
)
TEXT_FREE_PANEL = (
    "Strict requirement: this is one square game UI panel designed for nine-slice "
    "scaling. Uniform border thickness, symmetrical corners, a completely blank and "
    "uncluttered center, isolated on a solid pure magenta background. No readable "
    "text, letters, numbers, labels, logos, watermarks or signatures. Centered with "
    "generous padding, front-facing orthographic view."
)
TEXT_FREE_REFERENCE = (
    "Strict requirement: preserve the reference composition while improving the "
    "visual design. The result is text-free: no readable text, no letters, no numbers, "
    "no labels, no pseudo-writing, no logos, no watermarks. Use blank label plates "
    "and icon-only controls where text would normally appear."
)
TEXT_FREE_LAYOUT = (
    "Strict requirement: the reference image is a structural layout only. Preserve "
    "its zones, grid, slots, spacing and primary action placement while replacing it "
    "with polished game UI art. Do not copy any text from the reference. The result "
    "is text-free: no readable text, letters, numbers, labels, pseudo-writing, logos "
    "or watermarks."
)

TEXT_ALLOWED_UI = (
    "The interface text must be rendered accurately and be fully legible: real "
    "letters, correct spelling, consistent type hierarchy. Use short game UI labels. "
    "No gibberish, no pseudo-writing, no duplicated or mirrored glyphs, no watermark "
    "or signature. Flat front-facing orthographic game screen, no device mockup, "
    "no perspective."
)

MODE_DEFAULTS: Dict[str, Dict[str, Any]] = {
    "page": {"aspect": "16:9", "megapixels": 1.0, "denoise": 1.0},
    "component": {"aspect": "1:1", "megapixels": 1.0, "denoise": 1.0},
    "panel": {"aspect": "1:1", "megapixels": 1.0, "denoise": 1.0},
    "reference": {"aspect": "16:9", "megapixels": 1.0, "denoise": 1.0},
    "layout": {"aspect": "16:9", "megapixels": 1.0, "denoise": 0.55},
    "cutout": {},
    "qwen21": {
        "aspect": "16:9",
        "megapixels": 1.0,
        "denoise": 1.0,
        "steps": 25,
        "cfg": 1.0,
        "sampler": "euler",
        "scheduler": "simple",
        "model": DEFAULT_QWEN21_MODEL,
        "clip": DEFAULT_QWEN21_CLIP,
        "vae": DEFAULT_QWEN21_VAE,
        "cache_device": "cpu",
        "cache_dtype": "int8",
    },
    "qwen21-edit": {
        "denoise": 1.0,
        "steps": 25,
        "cfg": 1.0,
        "sampler": "euler",
        "scheduler": "simple",
        "model": DEFAULT_QWEN21_MODEL,
        "clip": DEFAULT_QWEN21_CLIP,
        "vae": DEFAULT_QWEN21_VAE,
        "cache_device": "cpu",
        "cache_dtype": "int8",
    },
    # Templates run 25 steps / CFG 2.5 / er_sde; the official pipeline uses 50
    # steps / CFG 3. The faster numbers are the default here for the same reason
    # ComfyUI ships them: usable turnaround on a 12GB card.
    "moss": {
        "aspect": "16:9",
        "megapixels": 1.0,
        "denoise": 1.0,
        "steps": 25,
        "cfg": 2.5,
        "sampler": "er_sde",
        "scheduler": "simple",
        "model": DEFAULT_MOSS_MODEL,
        "clip": DEFAULT_MOSS_CLIP,
        "vae": DEFAULT_MOSS_VAE,
        "skip_layer": MOSS_SKIP_LAYER,
        "shift": MOSS_SHIFT,
        "negative": MOSS_NEGATIVE,
    },
    "moss-layout": {
        "aspect": "16:9",
        "megapixels": 1.0,
        "denoise": 1.0,
        "steps": 25,
        "cfg": 2.5,
        "sampler": "er_sde",
        "scheduler": "simple",
        "model": DEFAULT_MOSS_MODEL,
        "clip": DEFAULT_MOSS_CLIP,
        "vae": DEFAULT_MOSS_VAE,
        "skip_layer": MOSS_SKIP_LAYER,
        "shift": MOSS_SHIFT,
        "negative": MOSS_NEGATIVE,
    },
    "moss-edit": {
        "denoise": 1.0,
        "steps": 30,
        "cfg": 4.0,
        "sampler": "euler",
        "scheduler": "normal",
        "model": DEFAULT_MOSS_MODEL,
        "clip": DEFAULT_MOSS_CLIP,
        "vae": DEFAULT_MOSS_VAE,
        "edit_lora": DEFAULT_MOSS_EDIT_LORA,
        "edit_lora_strength": 1.0,
        "edit_format": MOSS_EDIT_FORMAT,
        "image_strength": 1.0,
        "skip_layer": MOSS_SKIP_LAYER,
        "shift": MOSS_SHIFT,
        "negative": MOSS_NEGATIVE,
    },
}

SUFFIX_BY_MODE = {
    "page": TEXT_FREE_PAGE,
    "component": TEXT_FREE_COMPONENT,
    "panel": TEXT_FREE_PANEL,
    "reference": TEXT_FREE_REFERENCE,
    "layout": TEXT_FREE_LAYOUT,
    "qwen21": TEXT_FREE_PAGE,
    "moss": TEXT_FREE_PAGE,
    "moss-layout": TEXT_FREE_PAGE,
}

# Only MOSS-Image renders text well enough to be worth asking for, so only its
# modes have an allow-text variant.
TEXT_ALLOWED_BY_MODE = {
    "moss": TEXT_ALLOWED_UI,
    "moss-layout": TEXT_ALLOWED_UI,
}


class ComfyUIError(RuntimeError):
    """Raised when ComfyUI rejects or cannot complete a request."""


def _write_utf8_console() -> None:
    for stream in (sys.stdout, sys.stderr):
        try:
            stream.reconfigure(encoding="utf-8")
        except Exception:
            pass


def _normalize_host(host: str) -> str:
    return host.rstrip("/")


def _read_host_config(path: Path) -> Optional[str]:
    if not path.is_file():
        return None
    try:
        payload = json.loads(path.read_text(encoding="utf-8"))
    except Exception as exc:
        raise ValueError("invalid host config %s: %s" % (path, exc)) from exc
    if not isinstance(payload, dict):
        raise ValueError("host config must be a JSON object: %s" % path)
    host = payload.get("host") or payload.get("comfyui_host")
    if not host:
        return None
    return _normalize_host(str(host))


def resolve_host(explicit_host: Optional[str], base_dir: Path) -> str:
    """Resolve --host, environment, project config, user config, then localhost."""
    if explicit_host:
        return _normalize_host(str(explicit_host))
    env_host = os.environ.get("COMFYUI_HOST")
    if env_host:
        return _normalize_host(env_host)
    candidates = [
        base_dir / "comfyui-host.json",
        Path.home() / ".config" / "game-ui-comfyui" / "host.json",
        Path.home() / ".game-ui-comfyui.json",
    ]
    for path in candidates:
        configured = _read_host_config(path)
        if configured:
            return configured
    return DEFAULT_HOST


def _json_request(
    host: str,
    path: str,
    data: Optional[Dict[str, Any]] = None,
    timeout: float = 30.0,
) -> Any:
    url = _normalize_host(host) + path
    body = None
    headers = {"Accept": "application/json"}
    if data is not None:
        body = json.dumps(data, ensure_ascii=False).encode("utf-8")
        headers["Content-Type"] = "application/json; charset=utf-8"
    req = request.Request(url, data=body, headers=headers, method="POST" if data is not None else "GET")
    try:
        with _urlopen(req, timeout=timeout) as response:
            raw = response.read()
            if not raw:
                return None
            return json.loads(raw.decode("utf-8"))
    except error.HTTPError as exc:
        detail = exc.read().decode("utf-8", errors="replace")
        raise ComfyUIError("ComfyUI HTTP %s for %s: %s" % (exc.code, path, detail)) from exc
    except error.URLError as exc:
        raise ComfyUIError(
            "ComfyUI is not reachable at %s: %s. Start ComfyUI and retry, or pass --host." % (host, exc.reason)
        ) from exc
    except TimeoutError as exc:
        raise ComfyUIError("ComfyUI request timed out: %s" % path) from exc


def _upload_image(host: str, image_path: Path, timeout: float = 120.0) -> str:
    data = image_path.read_bytes()
    suffix = image_path.suffix.lower() or ".png"
    upload_name = "gameui_ref_%s%s" % (uuid.uuid4().hex[:12], suffix)
    mime = mimetypes.guess_type(upload_name)[0] or "application/octet-stream"
    boundary = "----GameUIComfy%s" % uuid.uuid4().hex

    body = bytearray()
    body.extend(("--%s\r\n" % boundary).encode("utf-8"))
    body.extend(
        ('Content-Disposition: form-data; name="image"; filename="%s"\r\n' % upload_name).encode("utf-8")
    )
    body.extend(("Content-Type: %s\r\n\r\n" % mime).encode("utf-8"))
    body.extend(data)
    body.extend(("\r\n--%s--\r\n" % boundary).encode("utf-8"))

    req = request.Request(
        _normalize_host(host) + "/upload/image",
        data=bytes(body),
        headers={
            "Content-Type": "multipart/form-data; boundary=%s" % boundary,
            "Accept": "application/json",
        },
        method="POST",
    )
    try:
        with _urlopen(req, timeout=timeout) as response:
            payload = json.loads(response.read().decode("utf-8"))
    except error.HTTPError as exc:
        detail = exc.read().decode("utf-8", errors="replace")
        raise ComfyUIError("ComfyUI image upload failed (HTTP %s): %s" % (exc.code, detail)) from exc
    except error.URLError as exc:
        raise ComfyUIError("ComfyUI image upload failed: %s" % exc.reason) from exc

    name = payload.get("name")
    subfolder = payload.get("subfolder") or ""
    if not name:
        raise ComfyUIError("ComfyUI upload response did not include a filename: %s" % payload)
    return "%s/%s" % (subfolder, name) if subfolder else name


def _node_schema(host: str, node_name: str) -> Optional[Dict[str, Any]]:
    try:
        payload = _json_request(host, "/object_info/%s" % parse.quote(node_name), timeout=15.0)
    except ComfyUIError:
        return None
    if not isinstance(payload, dict):
        return None
    if node_name in payload and isinstance(payload[node_name], dict):
        return payload[node_name]
    return payload


def _combo_options(schema: Optional[Dict[str, Any]], input_name: str) -> List[str]:
    if not schema:
        return []
    required = (schema.get("input") or {}).get("required") or {}
    raw = required.get(input_name)
    if not raw:
        return []
    head = raw[0]
    if isinstance(head, list):
        return [str(item) for item in head]
    if head == "COMBO" and len(raw) > 1 and isinstance(raw[1], dict):
        options = raw[1].get("options") or []
        if isinstance(options, list):
            return [str(item) for item in options]
    return []


def dimensions_from_aspect(aspect: str, megapixels: float, multiple: int = 16) -> Tuple[int, int]:
    """Return model-friendly dimensions for an aspect ratio and megapixel budget."""
    match = re.fullmatch(r"\s*(\d+(?:\.\d+)?)\s*:\s*(\d+(?:\.\d+)?)\s*", aspect)
    if not match:
        raise ValueError("aspect must look like 16:9, 9:16, 4:3 or 1:1")
    ratio_w = float(match.group(1))
    ratio_h = float(match.group(2))
    if ratio_w <= 0 or ratio_h <= 0:
        raise ValueError("aspect values must be positive")
    if megapixels <= 0:
        raise ValueError("megapixels must be positive")
    ratio = ratio_w / ratio_h
    total_pixels = megapixels * 1024 * 1024
    height = (total_pixels / ratio) ** 0.5
    width = height * ratio
    width_i = max(multiple, int(round(width / multiple)) * multiple)
    height_i = max(multiple, int(round(height / multiple)) * multiple)
    return width_i, height_i


def _validate_dimensions(width: int, height: int) -> None:
    if width <= 0 or height <= 0:
        raise ValueError("width and height must be positive")
    if width % 16 or height % 16:
        raise ValueError(
            "FLUX latent dimensions must be divisible by 16; got %sx%s. Try %sx%s."
            % (
                width,
                height,
                max(16, int(round(width / 16)) * 16),
                max(16, int(round(height / 16)) * 16),
            )
        )


def _append_suffix(prompt: str, mode: str, allow_text: bool = False) -> str:
    text_allowed = TEXT_ALLOWED_BY_MODE.get(mode)
    if allow_text and text_allowed:
        return (prompt.strip() + "\n\n" + text_allowed).strip()
    suffix = SUFFIX_BY_MODE.get(mode)
    if not suffix:
        return prompt.strip()
    return (prompt.strip() + "\n\n" + suffix).strip()


def extract_prompt_from_markdown(text: str) -> str:
    """Extract the generation prompt from a stage prompt file."""
    patterns = [
        r"(?ms)^##\s*(?:图像生成提示词|Prompt|Image Generation Prompt)\s*\n(.*?)(?=^##\s|\Z)",
        r"(?ms)^###\s*(?:图像生成提示词|Prompt|Image Generation Prompt)\s*\n(.*?)(?=^###\s|\Z)",
    ]
    for pattern in patterns:
        match = re.search(pattern, text)
        if match and match.group(1).strip():
            return match.group(1).strip()
    return text.strip()


def _resolve_prompt(config: Dict[str, Any], base_dir: Path) -> str:
    prompt_file = config.get("prompt_file")
    prompt = config.get("prompt")
    if prompt_file:
        path = Path(str(prompt_file))
        if not path.is_absolute():
            path = base_dir / path
        if not path.is_file():
            raise FileNotFoundError("prompt file not found: %s" % path)
        prompt = extract_prompt_from_markdown(path.read_text(encoding="utf-8"))
    if prompt is None or not str(prompt).strip():
        raise ValueError("a non-empty --prompt or --prompt-file is required")
    return str(prompt).strip()


def _load_layout_elements(config: Dict[str, Any], base_dir: Path) -> Optional[List[Dict[str, Any]]]:
    """Read layout boxes from --layout (inline JSON) or --layout-file."""
    inline = config.get("layout")
    layout_file = config.get("layout_file")
    payload = None
    source = "inline layout"
    if layout_file:
        path = _resolve_path(layout_file, base_dir)
        if not path.is_file():
            raise FileNotFoundError("layout file not found: %s" % path)
        payload = json.loads(path.read_text(encoding="utf-8"))
        source = str(path)
    elif inline:
        payload = json.loads(str(inline))
    if payload is None:
        return None
    if isinstance(payload, dict):
        for key in ("items", "elements", "boxes"):
            if isinstance(payload.get(key), list):
                payload = payload[key]
                break
        else:
            if "bbox" in payload:
                payload = [payload]
    if not isinstance(payload, list) or not payload:
        raise ValueError("%s must be a non-empty JSON array of layout elements" % source)
    for index, element in enumerate(payload):
        if not isinstance(element, dict):
            raise ValueError("%s element %s must be an object" % (source, index))
    return payload


def _resolve_dimensions(config: Dict[str, Any], mode: str) -> Tuple[int, int]:
    width = config.get("width")
    height = config.get("height")
    if (width is None) != (height is None):
        raise ValueError("pass both --width and --height, or neither")
    if width is None or height is None:
        width, height = dimensions_from_aspect(
            str(config.get("aspect") or MODE_DEFAULTS[mode]["aspect"]),
            float(config.get("megapixels") or MODE_DEFAULTS[mode]["megapixels"]),
        )
    width, height = int(width), int(height)
    _validate_dimensions(width, height)
    return width, height


def _resolve_path(value: Any, base_dir: Path) -> Path:
    path = Path(str(value))
    if not path.is_absolute():
        path = base_dir / path
    return path


def build_t2i_workflow(
    prompt: str,
    negative: str,
    width: int,
    height: int,
    seed: int,
    steps: int,
    cfg: float,
    sampler: str,
    scheduler: str,
    denoise: float,
    prefix: str,
    model: str = DEFAULT_MODEL,
    clip: str = DEFAULT_CLIP,
    vae: str = DEFAULT_VAE,
) -> Dict[str, Any]:
    """Build an API-format FLUX 3 Klein text-to-image workflow."""
    return {
        "1": {"class_type": "UNETLoader", "inputs": {"unet_name": model, "weight_dtype": "default"}},
        "2": {"class_type": "CLIPLoader", "inputs": {"clip_name": clip, "type": "flux3", "device": "default"}},
        "3": {"class_type": "VAELoader", "inputs": {"vae_name": vae}},
        "4": {"class_type": "CLIPTextEncode", "inputs": {"text": prompt, "clip": ["2", 0]}},
        "5": {"class_type": "CLIPTextEncode", "inputs": {"text": negative, "clip": ["2", 0]}},
        "6": {
            "class_type": "ModelSamplingFlux",
            "inputs": {"model": ["1", 0], "max_shift": 2.77259, "base_shift": 2.77259, "width": width, "height": height},
        },
        "7": {"class_type": "EmptyFlux2LatentImage", "inputs": {"width": width, "height": height, "batch_size": 1}},
        "8": {
            "class_type": "KSampler",
            "inputs": {
                "model": ["6", 0],
                "seed": seed,
                "steps": steps,
                "cfg": cfg,
                "sampler_name": sampler,
                "scheduler": scheduler,
                "positive": ["4", 0],
                "negative": ["5", 0],
                "latent_image": ["7", 0],
                "denoise": denoise,
            },
        },
        "9": {"class_type": "VAEDecode", "inputs": {"samples": ["8", 0], "vae": ["3", 0]}},
        "10": {"class_type": "SaveImage", "inputs": {"images": ["9", 0], "filename_prefix": prefix}},
    }


def build_reference_workflow(
    uploaded_image: str,
    prompt: str,
    negative: str,
    width: int,
    height: int,
    seed: int,
    steps: int,
    cfg: float,
    sampler: str,
    scheduler: str,
    denoise: float,
    prefix: str,
    mode: str,
    model: str = DEFAULT_MODEL,
    clip: str = DEFAULT_CLIP,
    vae: str = DEFAULT_VAE,
) -> Dict[str, Any]:
    """Build an API-format FLUX 3 Klein reference/layout workflow."""
    if mode not in ("reference", "layout"):
        raise ValueError("mode must be reference or layout")
    workflow: Dict[str, Any] = {
        "1": {"class_type": "LoadImage", "inputs": {"image": uploaded_image}},
        "2": {
            "class_type": "ImageScale",
            "inputs": {
                "image": ["1", 0],
                "upscale_method": "lanczos",
                "width": width,
                "height": height,
                "crop": "center",
            },
        },
        "3": {"class_type": "UNETLoader", "inputs": {"unet_name": model, "weight_dtype": "default"}},
        "4": {"class_type": "CLIPLoader", "inputs": {"clip_name": clip, "type": "flux3", "device": "default"}},
        "5": {"class_type": "VAELoader", "inputs": {"vae_name": vae}},
        "6": {"class_type": "CLIPTextEncode", "inputs": {"text": prompt, "clip": ["4", 0]}},
        "7": {"class_type": "CLIPTextEncode", "inputs": {"text": negative, "clip": ["4", 0]}},
        "8": {
            "class_type": "ReferenceMultiLatent",
            "inputs": {
                "positive": ["6", 0],
                "negative": ["7", 0],
                "vae": ["5", 0],
                "resolution": "resize",
                "resolution.megapixels": 1.0,
                "images.image0": ["2", 0],
            },
        },
        "9": {
            "class_type": "ModelSamplingFlux",
            "inputs": {"model": ["3", 0], "max_shift": 2.77259, "base_shift": 2.77259, "width": width, "height": height},
        },
    }

    if mode == "layout":
        workflow["10"] = {
            "class_type": "VAEEncode",
            "inputs": {"pixels": ["2", 0], "vae": ["5", 0]},
        }
        latent_source = ["10", 0]
    else:
        workflow["10"] = {
            "class_type": "EmptyFlux2LatentImage",
            "inputs": {"width": width, "height": height, "batch_size": 1},
        }
        latent_source = ["10", 0]

    workflow["11"] = {
        "class_type": "KSampler",
        "inputs": {
            "model": ["9", 0],
            "seed": seed,
            "steps": steps,
            "cfg": cfg,
            "sampler_name": sampler,
            "scheduler": scheduler,
            "positive": ["8", 0],
            "negative": ["8", 1],
            "latent_image": latent_source,
            "denoise": denoise,
        },
    }
    workflow["12"] = {"class_type": "VAEDecode", "inputs": {"samples": ["11", 0], "vae": ["5", 0]}}
    workflow["13"] = {"class_type": "SaveImage", "inputs": {"images": ["12", 0], "filename_prefix": prefix}}
    return workflow


def build_cutout_workflow(
    uploaded_image: str,
    prefix: str,
    birefnet_model: str = DEFAULT_BIREFNET,
) -> Dict[str, Any]:
    """Build an API-format BiRefNet cutout workflow."""
    return {
        "1": {"class_type": "LoadImage", "inputs": {"image": uploaded_image}},
        "2": {
            "class_type": "LoadRembgByBiRefNetModel",
            "inputs": {"model": birefnet_model, "device": "AUTO", "use_weight": False, "dtype": "float16"},
        },
        "3": {"class_type": "RembgByBiRefNet", "inputs": {"model": ["2", 0], "images": ["1", 0]}},
        "4": {"class_type": "SaveImage", "inputs": {"images": ["3", 0], "filename_prefix": prefix}},
    }


def build_qwen21_t2i_workflow(
    prompt: str,
    negative: str,
    width: int,
    height: int,
    seed: int,
    steps: int,
    cfg: float,
    sampler: str,
    scheduler: str,
    denoise: float,
    prefix: str,
    resolution: int = 1024,
    cache_device: str = "cpu",
    cache_dtype: str = "int8",
    model: str = DEFAULT_QWEN21_MODEL,
    clip: str = DEFAULT_QWEN21_CLIP,
    vae: str = DEFAULT_QWEN21_VAE,
) -> Dict[str, Any]:
    """Build the official ComfyUI Qwen-Image 2.1 text-to-image API workflow."""
    return {
        "1": {"class_type": "UNETLoader", "inputs": {"unet_name": model, "weight_dtype": "default"}},
        "2": {"class_type": "CLIPLoader", "inputs": {"clip_name": clip, "type": "qwen_image", "device": "default"}},
        "3": {"class_type": "VAELoader", "inputs": {"vae_name": vae}},
        "4": {
            "class_type": "TextEncodeQwenImage21",
            "inputs": {
                "clip": ["2", 0],
                "prompt": prompt,
                "negative_prompt": negative,
                "resolution": resolution,
            },
        },
        "5": {"class_type": "EmptyLatentImage", "inputs": {"width": width, "height": height, "batch_size": 1}},
        "6": {
            "class_type": "QwenImage21Cache",
            "inputs": {"model": ["1", 0], "device": cache_device, "dtype": cache_dtype},
        },
        "7": {
            "class_type": "KSampler",
            "inputs": {
                "model": ["6", 0],
                "seed": seed,
                "steps": steps,
                "cfg": cfg,
                "sampler_name": sampler,
                "scheduler": scheduler,
                "positive": ["4", 0],
                "negative": ["4", 1],
                "latent_image": ["5", 0],
                "denoise": denoise,
            },
        },
        "8": {"class_type": "VAEDecode", "inputs": {"samples": ["7", 0], "vae": ["3", 0]}},
        "9": {"class_type": "SaveImage", "inputs": {"images": ["8", 0], "filename_prefix": prefix}},
    }


def build_qwen21_edit_workflow(
    uploaded_images: List[str],
    prompt: str,
    negative: str,
    seed: int,
    steps: int,
    cfg: float,
    sampler: str,
    scheduler: str,
    denoise: float,
    prefix: str,
    resolution: int = 1024,
    cache_device: str = "cpu",
    cache_dtype: str = "int8",
    model: str = DEFAULT_QWEN21_MODEL,
    clip: str = DEFAULT_QWEN21_CLIP,
    vae: str = DEFAULT_QWEN21_VAE,
) -> Dict[str, Any]:
    """Build a reference-driven Qwen-Image 2.1 edit API workflow."""
    if not uploaded_images:
        raise ValueError("Qwen-Image 2.1 edit requires at least one image")
    workflow: Dict[str, Any] = {}
    for index, filename in enumerate(uploaded_images, 1):
        workflow[str(index)] = {"class_type": "LoadImage", "inputs": {"image": filename}}
    workflow["20"] = {"class_type": "CLIPLoader", "inputs": {"clip_name": clip, "type": "qwen_image", "device": "default"}}
    workflow["21"] = {"class_type": "VAELoader", "inputs": {"vae_name": vae}}
    workflow["22"] = {"class_type": "UNETLoader", "inputs": {"unet_name": model, "weight_dtype": "default"}}
    encode_inputs: Dict[str, Any] = {
        "clip": ["20", 0],
        "vae": ["21", 0],
        "prompt": prompt,
        "negative_prompt": negative,
        "resolution": resolution,
    }
    for index in range(1, len(uploaded_images) + 1):
        encode_inputs["images.image_%s" % index] = [str(index), 0]
    workflow["23"] = {"class_type": "TextEncodeQwenImage21", "inputs": encode_inputs}
    workflow["24"] = {
        "class_type": "QwenImage21Cache",
        "inputs": {"model": ["22", 0], "device": cache_device, "dtype": cache_dtype},
    }
    workflow["25"] = {
        "class_type": "KSampler",
        "inputs": {
            "model": ["24", 0],
            "seed": seed,
            "steps": steps,
            "cfg": cfg,
            "sampler_name": sampler,
            "scheduler": scheduler,
            "positive": ["23", 0],
            "negative": ["23", 1],
            "latent_image": ["23", 2],
            "denoise": denoise,
        },
    }
    workflow["26"] = {"class_type": "VAEDecode", "inputs": {"samples": ["25", 0], "vae": ["21", 0]}}
    workflow["27"] = {"class_type": "SaveImage", "inputs": {"images": ["26", 0], "filename_prefix": prefix}}
    return workflow


def build_qwen21_inpaint_workflow(
    uploaded_image: str,
    uploaded_mask: str,
    prompt: str,
    negative: str = "",
    seed: int = 42,
    steps: int = 25,
    cfg: float = 1.0,
    sampler: str = "euler",
    scheduler: str = "simple",
    denoise: float = 1.0,
    prefix: str = "game-ui/qwen21-inpaint",
    resolution: int = 1024,
    cache_device: str = "cpu",
    cache_dtype: str = "int8",
    model: str = DEFAULT_QWEN21_MODEL,
    clip: str = DEFAULT_QWEN21_CLIP,
    vae: str = DEFAULT_QWEN21_VAE,
) -> Dict[str, Any]:
    """Build a mask-constrained Qwen-Image 2.1 inpaint workflow."""
    workflow: Dict[str, Any] = {
        "1": {"class_type": "LoadImage", "inputs": {"image": uploaded_image}},
        "2": {"class_type": "LoadImageMask", "inputs": {"image": uploaded_mask, "channel": "red"}},
        "20": {"class_type": "CLIPLoader", "inputs": {"clip_name": clip, "type": "qwen_image", "device": "default"}},
        "21": {"class_type": "VAELoader", "inputs": {"vae_name": vae}},
        "22": {"class_type": "UNETLoader", "inputs": {"unet_name": model, "weight_dtype": "default"}},
        "23": {
            "class_type": "TextEncodeQwenImage21",
            "inputs": {
                "clip": ["20", 0],
                "vae": ["21", 0],
                "prompt": prompt,
                "negative_prompt": negative,
                "resolution": resolution,
                "images.image_1": ["1", 0],
            },
        },
        "24": {
            "class_type": "QwenImage21Cache",
            "inputs": {"model": ["22", 0], "device": cache_device, "dtype": cache_dtype},
        },
        "29": {
            "class_type": "VAEEncode",
            "inputs": {"pixels": ["1", 0], "vae": ["21", 0]},
        },
        "25": {
            "class_type": "SetLatentNoiseMask",
            "inputs": {"samples": ["29", 0], "mask": ["2", 0]},
        },
        "26": {
            "class_type": "KSampler",
            "inputs": {
                "model": ["24", 0],
                "seed": seed,
                "steps": steps,
                "cfg": cfg,
                "sampler_name": sampler,
                "scheduler": scheduler,
                "positive": ["23", 0],
                "negative": ["23", 1],
                "latent_image": ["25", 0],
                "denoise": denoise,
            },
        },
        "27": {"class_type": "VAEDecode", "inputs": {"samples": ["26", 0], "vae": ["21", 0]}},
        "28": {"class_type": "SaveImage", "inputs": {"images": ["27", 0], "filename_prefix": prefix}},
    }
    return workflow


def build_moss_t2i_workflow(
    prompt: str,
    negative: str,
    width: int,
    height: int,
    seed: int,
    steps: int,
    cfg: float,
    sampler: str,
    scheduler: str,
    denoise: float,
    prefix: str,
    model: str = DEFAULT_MOSS_MODEL,
    clip: str = DEFAULT_MOSS_CLIP,
    vae: str = DEFAULT_MOSS_VAE,
    skip_layer: str = MOSS_SKIP_LAYER,
    shift: float = MOSS_SHIFT,
) -> Dict[str, Any]:
    """Build an API-format MOSS-Image text-to-image workflow.

    Mirrors the bundled ComfyUI template: UNET -> skip-layer guidance ->
    AuraFlow shift, flux2 latent, KSampler decoding through the small VAE.
    """
    return {
        "1": {"class_type": "UNETLoader", "inputs": {"unet_name": model, "weight_dtype": "default"}},
        "2": {"class_type": "CLIPLoader", "inputs": {"clip_name": clip, "type": "moss_image", "device": "default"}},
        "3": {"class_type": "VAELoader", "inputs": {"vae_name": vae}},
        "4": {"class_type": "CLIPTextEncode", "inputs": {"text": prompt, "clip": ["2", 0]}},
        "5": {"class_type": "CLIPTextEncode", "inputs": {"text": negative, "clip": ["2", 0]}},
        "6": {"class_type": "EmptyFlux2LatentImage", "inputs": {"width": width, "height": height, "batch_size": 1}},
        "7": {
            "class_type": "ModelSamplingAuraFlow",
            "inputs": {"model": ["1", 0], "shift": shift, "sampling": "flow"},
        },
        "8": {
            "class_type": "SkipLayerGuidanceDiTSimple",
            "inputs": {
                "model": ["7", 0],
                "double_layers": "",
                "single_layers": skip_layer,
                "start_percent": 0.0,
                "end_percent": 1.0,
            },
        },
        "9": {
            "class_type": "KSampler",
            "inputs": {
                "model": ["8", 0],
                "seed": seed,
                "steps": steps,
                "cfg": cfg,
                "sampler_name": sampler,
                "scheduler": scheduler,
                "positive": ["4", 0],
                "negative": ["5", 0],
                "latent_image": ["6", 0],
                "denoise": denoise,
            },
        },
        "10": {"class_type": "VAEDecode", "inputs": {"samples": ["9", 0], "vae": ["3", 0]}},
        "11": {"class_type": "SaveImage", "inputs": {"images": ["10", 0], "filename_prefix": prefix}},
    }


def build_moss_edit_workflow(
    uploaded_images: List[str],
    prompt: str,
    negative: str,
    seed: int,
    steps: int,
    cfg: float,
    sampler: str,
    scheduler: str,
    denoise: float,
    prefix: str,
    model: str = DEFAULT_MOSS_MODEL,
    clip: str = DEFAULT_MOSS_CLIP,
    vae: str = DEFAULT_MOSS_VAE,
    edit_lora: str = DEFAULT_MOSS_EDIT_LORA,
    edit_lora_strength: float = 1.0,
    edit_format: str = MOSS_EDIT_FORMAT,
    image_strength: float = 1.0,
    skip_layer: str = MOSS_SKIP_LAYER,
    shift: float = MOSS_SHIFT,
    scale_to_megapixels: float = 1.0,
) -> Dict[str, Any]:
    """Build an API-format MOSS-Image edit workflow.

    The edit LoRA runs on the SFT checkpoint and the instruction is encoded
    together with the references, so each reference is scaled to the target
    pixel budget before encoding.
    """
    if not uploaded_images:
        raise ValueError("MOSS-Image edit requires at least one image")
    workflow: Dict[str, Any] = {}
    for index, filename in enumerate(uploaded_images, 1):
        workflow[str(index)] = {"class_type": "LoadImage", "inputs": {"image": filename}}
    scale_pixels = max(1.0, float(scale_to_megapixels)) * 1024 * 1024
    for index in range(1, len(uploaded_images) + 1):
        workflow["1%d" % index] = {
            "class_type": "ImageScaleToTotalPixels",
            "inputs": {
                "image": [str(index), 0],
                "upscale_method": "lanczos",
                "megapixels": round(scale_pixels / (1024 * 1024), 4),
                "resolution_steps": 16,
            },
        }
    workflow["20"] = {"class_type": "CLIPLoader", "inputs": {"clip_name": clip, "type": "moss_image", "device": "default"}}
    workflow["21"] = {"class_type": "VAELoader", "inputs": {"vae_name": vae}}
    workflow["22"] = {"class_type": "UNETLoader", "inputs": {"unet_name": model, "weight_dtype": "default"}}
    workflow["23"] = {
        "class_type": "LoraLoaderModelOnly",
        "inputs": {"model": ["22", 0], "lora_name": edit_lora, "strength_model": edit_lora_strength},
    }
    workflow["24"] = {"class_type": "GetImageSize", "inputs": {"image": ["11", 0]}}
    workflow["25"] = {
        "class_type": "EmptyFlux2LatentImage",
        "inputs": {"width": ["24", 0], "height": ["24", 1], "batch_size": 1},
    }
    workflow["26"] = {
        "class_type": "ModelSamplingAuraFlow",
        "inputs": {"model": ["23", 0], "shift": shift, "sampling": "flow"},
    }
    workflow["27"] = {
        "class_type": "SkipLayerGuidanceDiTSimple",
        "inputs": {
            "model": ["26", 0],
            "double_layers": "",
            "single_layers": skip_layer,
            "start_percent": 0.0,
            "end_percent": 1.0,
        },
    }

    def _encode(node_id: str, text: str) -> Dict[str, Any]:
        inputs: Dict[str, Any] = {
            "clip": ["20", 0],
            "prompt": text,
            "vae": ["21", 0],
            "edit_format": edit_format,
            "image_strength": image_strength,
        }
        for index in range(1, len(uploaded_images) + 1):
            inputs["images.image_%d" % (index - 1)] = ["1%d" % index, 0]
        return {"class_type": "TextEncodeMOSSImageEdit", "inputs": inputs}

    workflow["28"] = _encode("28", prompt)
    workflow["29"] = _encode("29", negative)
    workflow["30"] = {
        "class_type": "KSampler",
        "inputs": {
            "model": ["27", 0],
            "seed": seed,
            "steps": steps,
            "cfg": cfg,
            "sampler_name": sampler,
            "scheduler": scheduler,
            "positive": ["28", 0],
            "negative": ["29", 0],
            "latent_image": ["25", 0],
            "denoise": denoise,
        },
    }
    workflow["31"] = {"class_type": "VAEDecode", "inputs": {"samples": ["30", 0], "vae": ["21", 0]}}
    workflow["32"] = {"class_type": "SaveImage", "inputs": {"images": ["31", 0], "filename_prefix": prefix}}
    return workflow


def build_moss_layout_prompt(
    prompt: str,
    elements: List[Dict[str, Any]],
    width: int,
    height: int,
    character_boxes: str = "",
) -> str:
    """Build the MOSS-Image layout JSON without the frontend bounding-box node.

    `MOSSImageLayoutPrompt` in ComfyUI only converts 0-1000 normalised boxes to
    centre-relative `yxyx` pixel edges and wraps them in a JSON envelope, so the
    same string can be produced here and passed as a plain prompt.
    """
    characters = {int(value) for value in re.findall(r"\d+", character_boxes or "")}
    items: List[Dict[str, Any]] = []
    for index, element in enumerate(elements or []):
        is_text = str(element.get("type") or "obj") == "text"
        if is_text:
            label = "text"
        elif index + 1 in characters:
            label = "character"
        else:
            label = "object"
        item: Dict[str, Any] = {"label": label, "caption": str(element.get("desc") or "")}
        if is_text:
            item["text"] = str(element.get("text") or "")
        palette = element.get("color_palette")
        if palette:
            item["palette"] = palette
        bbox = element.get("bbox")
        if not (isinstance(bbox, (list, tuple)) and len(bbox) == 4):
            raise ValueError("layout element %s needs a bbox of four 0-1000 values" % index)
        y0, x0, y1, x1 = (float(value) for value in bbox)
        item["bbox"] = [
            math.floor(round(y0 * height / 1000, 9)) - height // 2,
            math.floor(round(x0 * width / 1000, 9)) - width // 2,
            math.ceil(round(y1 * height / 1000, 9)) - height // 2,
            math.ceil(round(x1 * width / 1000, 9)) - width // 2,
        ]
        items.append(item)
    if not items:
        return prompt
    layout = {
        "summary": {"caption": prompt.strip()},
        "items": items,
        "bbox_coord_space": "abs_centralized",
        "bbox_format": "yxyx",
    }
    return json.dumps(layout, ensure_ascii=False, separators=(",", ":"))


def _build_workflow(config: Dict[str, Any], uploaded_images: Optional[List[str]], uploaded_mask: Optional[str] = None) -> Dict[str, Any]:
    mode = config["mode"]
    prompt = config.get("prompt_final")
    if mode in ("page", "component", "panel"):
        return build_t2i_workflow(
            prompt=prompt,
            negative=config.get("negative", ""),
            width=int(config["width"]),
            height=int(config["height"]),
            seed=int(config["seed"]),
            steps=int(config["steps"]),
            cfg=float(config["cfg"]),
            sampler=config["sampler"],
            scheduler=config["scheduler"],
            denoise=float(config["denoise"]),
            prefix=config["prefix"],
            model=config["model"],
            clip=config["clip"],
            vae=config["vae"],
        )
    if mode in ("reference", "layout"):
        if not uploaded_images:
            raise ValueError("reference/layout mode requires an uploaded image")
        return build_reference_workflow(
            uploaded_image=uploaded_images[0],
            prompt=prompt,
            negative=config.get("negative", ""),
            width=int(config["width"]),
            height=int(config["height"]),
            seed=int(config["seed"]),
            steps=int(config["steps"]),
            cfg=float(config["cfg"]),
            sampler=config["sampler"],
            scheduler=config["scheduler"],
            denoise=float(config["denoise"]),
            prefix=config["prefix"],
            mode=mode,
            model=config["model"],
            clip=config["clip"],
            vae=config["vae"],
        )
    if mode in ("moss", "moss-layout"):
        return build_moss_t2i_workflow(
            prompt=prompt,
            negative=config.get("negative", ""),
            width=int(config["width"]),
            height=int(config["height"]),
            seed=int(config["seed"]),
            steps=int(config["steps"]),
            cfg=float(config["cfg"]),
            sampler=config["sampler"],
            scheduler=config["scheduler"],
            denoise=float(config["denoise"]),
            prefix=config["prefix"],
            model=config["model"],
            clip=config["clip"],
            vae=config["vae"],
            skip_layer=str(config.get("skip_layer") or MOSS_SKIP_LAYER),
            shift=float(config.get("shift") or MOSS_SHIFT),
        )
    if mode == "moss-edit":
        return build_moss_edit_workflow(
            uploaded_images=uploaded_images or [],
            prompt=prompt,
            negative=config.get("negative", ""),
            seed=int(config["seed"]),
            steps=int(config["steps"]),
            cfg=float(config["cfg"]),
            sampler=config["sampler"],
            scheduler=config["scheduler"],
            denoise=float(config["denoise"]),
            prefix=config["prefix"],
            model=config["model"],
            clip=config["clip"],
            vae=config["vae"],
            edit_lora=config.get("edit_lora", DEFAULT_MOSS_EDIT_LORA),
            edit_lora_strength=float(config.get("edit_lora_strength") or 1.0),
            edit_format=config.get("edit_format") or MOSS_EDIT_FORMAT,
            image_strength=float(config.get("image_strength") or 1.0),
            skip_layer=str(config.get("skip_layer") or MOSS_SKIP_LAYER),
            shift=float(config.get("shift") or MOSS_SHIFT),
            scale_to_megapixels=float(config.get("megapixels") or 1.0),
        )
    if mode == "qwen21":
        return build_qwen21_t2i_workflow(
            prompt=prompt,
            negative=config.get("negative", ""),
            width=int(config["width"]),
            height=int(config["height"]),
            seed=int(config["seed"]),
            steps=int(config["steps"]),
            cfg=float(config["cfg"]),
            sampler=config["sampler"],
            scheduler=config["scheduler"],
            denoise=float(config["denoise"]),
            prefix=config["prefix"],
            resolution=int(config.get("resolution", 1024)),
            cache_device=config.get("cache_device", "cpu"),
            cache_dtype=config.get("cache_dtype", "int8"),
            model=config["model"],
            clip=config["clip"],
            vae=config["vae"],
        )
    if mode == "qwen21-edit":
        return build_qwen21_edit_workflow(
            uploaded_images=uploaded_images or [],
            prompt=prompt,
            negative=config.get("negative", ""),
            seed=int(config["seed"]),
            steps=int(config["steps"]),
            cfg=float(config["cfg"]),
            sampler=config["sampler"],
            scheduler=config["scheduler"],
            denoise=float(config["denoise"]),
            prefix=config["prefix"],
            resolution=int(config.get("resolution", 1024)),
            cache_device=config.get("cache_device", "cpu"),
            cache_dtype=config.get("cache_dtype", "int8"),
            model=config["model"],
            clip=config["clip"],
            vae=config["vae"],
        )
    if mode == "qwen21-inpaint":
        if not uploaded_images or not uploaded_mask:
            raise ValueError("qwen21-inpaint mode requires source image and mask")
        return build_qwen21_inpaint_workflow(
            uploaded_image=uploaded_images[0],
            uploaded_mask=uploaded_mask,
            prompt=prompt,
            negative=config.get("negative", ""),
            seed=int(config["seed"]),
            steps=int(config["steps"]),
            cfg=float(config["cfg"]),
            sampler=config["sampler"],
            scheduler=config["scheduler"],
            denoise=float(config["denoise"]),
            prefix=config["prefix"],
            resolution=int(config.get("resolution", 1024)),
            cache_device=config.get("cache_device", "cpu"),
            cache_dtype=config.get("cache_dtype", "int8"),
            model=config["model"],
            clip=config["clip"],
            vae=config["vae"],
        )
    if mode == "cutout":
        return build_cutout_workflow(
            uploaded_image=(uploaded_images or [""])[0],
            prefix=config["prefix"],
            birefnet_model=config.get("birefnet", DEFAULT_BIREFNET),
        )
    raise ValueError("unsupported mode: %s" % mode)


def _normalize_generation_config(raw: Dict[str, Any], mode: str, base_dir: Path) -> Dict[str, Any]:
    config: Dict[str, Any] = dict(MODE_DEFAULTS.get(mode, {}))
    config.update({key: value for key, value in raw.items() if value is not None})
    config["mode"] = mode

    if mode == "cutout":
        image = config.get("image")
        if not image:
            raise ValueError("cutout mode requires --image")
        config["image_path"] = _resolve_path(image, base_dir)
        if not config["image_path"].is_file():
            raise FileNotFoundError("input image not found: %s" % config["image_path"])
        config.setdefault("prefix", "game-ui-cutout")
        config.setdefault("birefnet", DEFAULT_BIREFNET)
        return config

    if mode == "qwen21-inpaint":
        images = config.get("image")
        if isinstance(images, str):
            images = [images]
        mask = config.get("mask")
        if not images:
            raise ValueError("qwen21-inpaint mode requires --image")
        if not mask:
            raise ValueError("qwen21-inpaint mode requires --mask")
        config["image_paths"] = [_resolve_path(image, base_dir) for image in images[:1]]
        config["mask_path"] = _resolve_path(mask, base_dir)
        for image_path in config["image_paths"]:
            if not image_path.is_file():
                raise FileNotFoundError("input image not found: %s" % image_path)
        if not config["mask_path"].is_file():
            raise FileNotFoundError("mask image not found: %s" % config["mask_path"])
        config["prompt_final"] = _resolve_prompt(config, base_dir)
        config.setdefault("negative", "")
        config.setdefault("seed", 42)
        if int(config["seed"]) < 0:
            config["seed"] = random.randint(0, 2**31 - 1)
        config["seed"] = int(config["seed"])
        config.setdefault("steps", 25)
        config.setdefault("cfg", 1.0)
        config.setdefault("sampler", "euler")
        config.setdefault("scheduler", "simple")
        config.setdefault("denoise", 1.0)
        config.setdefault("resolution", 1024)
        config.setdefault("cache_device", "cpu")
        config.setdefault("cache_dtype", "int8")
        config.setdefault("model", DEFAULT_QWEN21_MODEL)
        config.setdefault("clip", DEFAULT_QWEN21_CLIP)
        config.setdefault("vae", DEFAULT_QWEN21_VAE)
        config.setdefault("prefix", "game-ui/qwen21-inpaint")
        return config

    if mode == "qwen21-edit":
        images = config.get("image")
        if isinstance(images, str):
            images = [images]
        if not images:
            raise ValueError("qwen21-edit mode requires at least one --image")
        config["image_paths"] = [_resolve_path(image, base_dir) for image in images]
        for image_path in config["image_paths"]:
            if not image_path.is_file():
                raise FileNotFoundError("input image not found: %s" % image_path)
        config["prompt_final"] = _resolve_prompt(config, base_dir)
        config.setdefault("negative", "")
        config.setdefault("seed", 42)
        if int(config["seed"]) < 0:
            config["seed"] = random.randint(0, 2**31 - 1)
        config["seed"] = int(config["seed"])
        config.setdefault("steps", 25)
        config.setdefault("cfg", 1.0)
        config.setdefault("sampler", "euler")
        config.setdefault("scheduler", "simple")
        config.setdefault("denoise", 1.0)
        config.setdefault("resolution", 1024)
        config.setdefault("cache_device", "cpu")
        config.setdefault("cache_dtype", "int8")
        config.setdefault("model", DEFAULT_QWEN21_MODEL)
        config.setdefault("clip", DEFAULT_QWEN21_CLIP)
        config.setdefault("vae", DEFAULT_QWEN21_VAE)
        config.setdefault("prefix", "game-ui/qwen21-edit")
        return config

    if mode == "moss-edit":
        images = config.get("image")
        if isinstance(images, str):
            images = [images]
        if not images:
            raise ValueError("moss-edit mode requires at least one --image")
        config["image_paths"] = [_resolve_path(image, base_dir) for image in images]
        for image_path in config["image_paths"]:
            if not image_path.is_file():
                raise FileNotFoundError("input image not found: %s" % image_path)
        config["prompt_final"] = _resolve_prompt(config, base_dir)
        config.setdefault("seed", 42)
        if int(config["seed"]) < 0:
            config["seed"] = random.randint(0, 2**31 - 1)
        config["seed"] = int(config["seed"])
        config.setdefault("model", DEFAULT_MOSS_MODEL)
        config.setdefault("clip", DEFAULT_MOSS_CLIP)
        config.setdefault("vae", DEFAULT_MOSS_VAE)
        config.setdefault("edit_lora", DEFAULT_MOSS_EDIT_LORA)
        config.setdefault("edit_lora_strength", 1.0)
        config.setdefault("edit_format", MOSS_EDIT_FORMAT)
        config.setdefault("image_strength", 1.0)
        config.setdefault("skip_layer", MOSS_SKIP_LAYER)
        config.setdefault("shift", MOSS_SHIFT)
        config.setdefault("megapixels", 1.0)
        config.setdefault("prefix", "game-ui/moss-edit")
        # Edit output follows the first scaled reference, so width/height come
        # from that image rather than from an aspect ratio.
        config.setdefault("width", None)
        config.setdefault("height", None)
        return config

    if mode in ("moss", "moss-layout"):
        config["layout_elements"] = _load_layout_elements(config, base_dir)
        layout_elements = config["layout_elements"]
        if mode == "moss-layout" and not layout_elements:
            raise ValueError("moss-layout mode requires --layout-file or --layout JSON")
        base_prompt = _resolve_prompt(config, base_dir)
        width, height = _resolve_dimensions(config, mode)
        if layout_elements:
            config["prompt_final"] = build_moss_layout_prompt(
                base_prompt,
                layout_elements,
                width,
                height,
                str(config.get("character_boxes") or ""),
            )
        elif config.get("raw_prompt"):
            # Keep the prompt exactly as written; the UI-only text suffix would
            # otherwise distort photorealistic or non-UI test prompts.
            config["prompt_final"] = base_prompt.strip()
        else:
            config["prompt_final"] = _append_suffix(base_prompt, mode, bool(config.get("allow_text")))
        config.setdefault("negative", config.get("negative") or MOSS_NEGATIVE)
        config.setdefault("seed", 42)
        if int(config["seed"]) < 0:
            config["seed"] = random.randint(0, 2**31 - 1)
        config["seed"] = int(config["seed"])
        config["width"] = width
        config["height"] = height
        config.setdefault("model", DEFAULT_MOSS_MODEL)
        config.setdefault("clip", DEFAULT_MOSS_CLIP)
        config.setdefault("vae", DEFAULT_MOSS_VAE)
        config.setdefault("prefix", "game-ui/" + mode)
        return config

    if mode in ("reference", "layout"):
        image = config.get("image")
        if not image:
            raise ValueError("%s mode requires --image" % mode)
        config["image_path"] = _resolve_path(image, base_dir)
        if not config["image_path"].is_file():
            raise FileNotFoundError("input image not found: %s" % config["image_path"])

    config["prompt_final"] = _append_suffix(_resolve_prompt(config, base_dir), mode)
    config.setdefault("negative", "")
    width, height = _resolve_dimensions(config, mode)
    config["width"] = width
    config["height"] = height
    config.setdefault("seed", 42)
    if int(config["seed"]) < 0:
        config["seed"] = random.randint(0, 2**31 - 1)
    config["seed"] = int(config["seed"])
    config.setdefault("steps", 16)
    config.setdefault("cfg", 1.0)
    config.setdefault("sampler", "euler")
    config.setdefault("scheduler", "simple")
    config.setdefault("denoise", MODE_DEFAULTS[mode]["denoise"])
    config.setdefault("model", DEFAULT_MODEL)
    config.setdefault("clip", DEFAULT_CLIP)
    config.setdefault("vae", DEFAULT_VAE)
    config.setdefault("prefix", "game-ui/" + mode)
    return config


def _extract_images(history_entry: Dict[str, Any]) -> List[Dict[str, Any]]:
    images: List[Dict[str, Any]] = []
    outputs = history_entry.get("outputs") or {}
    for node_output in outputs.values():
        if not isinstance(node_output, dict):
            continue
        for image in node_output.get("images") or []:
            if isinstance(image, dict) and image.get("filename"):
                images.append(image)
    return images


def _format_history_error(history_entry: Dict[str, Any]) -> str:
    status = history_entry.get("status") or {}
    messages = status.get("messages") or []
    if messages:
        try:
            return json.dumps(messages, ensure_ascii=False, indent=2)
        except Exception:
            return str(messages)
    return str(status)


def _submit_and_wait(
    host: str,
    workflow: Dict[str, Any],
    timeout: float,
    poll_interval: float,
) -> Tuple[str, Dict[str, Any]]:
    client_id = "game-ui-comfyui-%s" % uuid.uuid4().hex[:12]
    response = _json_request(
        host,
        "/prompt",
        {"prompt": workflow, "client_id": client_id},
        timeout=60.0,
    )
    if not isinstance(response, dict):
        raise ComfyUIError("ComfyUI /prompt returned an unexpected response: %s" % response)
    if response.get("node_errors"):
        raise ComfyUIError(
            "ComfyUI node validation failed:\n%s"
            % json.dumps(response["node_errors"], ensure_ascii=False, indent=2)
        )
    prompt_id = response.get("prompt_id")
    if not prompt_id:
        raise ComfyUIError("ComfyUI did not return prompt_id: %s" % response)

    deadline = time.monotonic() + timeout
    last_error: Optional[Exception] = None
    while time.monotonic() < deadline:
        try:
            history = _json_request(host, "/history/%s" % parse.quote(str(prompt_id)), timeout=30.0)
        except ComfyUIError as exc:
            last_error = exc
            time.sleep(poll_interval)
            continue
        if isinstance(history, dict):
            entry = history.get(prompt_id)
            if isinstance(entry, dict):
                status = entry.get("status") or {}
                if status.get("status_str") == "error":
                    raise ComfyUIError("ComfyUI generation failed:\n%s" % _format_history_error(entry))
                if status.get("completed") or status.get("status_str") == "success" or _extract_images(entry):
                    return str(prompt_id), entry
        time.sleep(poll_interval)

    try:
        queue = _json_request(host, "/queue", timeout=10.0)
        queue_note = " queue=%s" % json.dumps(queue, ensure_ascii=False)
    except Exception:
        queue_note = ""
    raise ComfyUIError(
        "Timed out after %ss waiting for prompt %s.%s Last error: %s"
        % (timeout, prompt_id, queue_note, last_error or "none")
    )


def _download_image(host: str, image: Dict[str, Any], destination: Path) -> None:
    query = parse.urlencode(
        {
            "filename": image.get("filename", ""),
            "subfolder": image.get("subfolder", ""),
            "type": image.get("type", "output"),
        }
    )
    url = _normalize_host(host) + "/view?" + query
    try:
        with _urlopen(url, timeout=120.0) as response:
            data = response.read()
    except error.HTTPError as exc:
        detail = exc.read().decode("utf-8", errors="replace")
        raise ComfyUIError("ComfyUI output download failed (HTTP %s): %s" % (exc.code, detail)) from exc
    except error.URLError as exc:
        raise ComfyUIError("ComfyUI output download failed: %s" % exc.reason) from exc
    destination.parent.mkdir(parents=True, exist_ok=True)
    destination.write_bytes(data)


def _inspect_image(path: Path) -> Dict[str, Any]:
    info: Dict[str, Any] = {
        "path": str(path),
        "bytes": path.stat().st_size,
        "sha256": hashlib.sha256(path.read_bytes()).hexdigest(),
    }
    if Image is None:
        return info
    try:
        with Image.open(path) as image:
            info["dimensions"] = [image.width, image.height]
            info["mode"] = image.mode
            info["format"] = image.format
            has_alpha = image.mode in ("RGBA", "LA") or "transparency" in image.info
            info["has_alpha"] = has_alpha
            if image.mode == "RGBA":
                info["alpha_extrema"] = list(image.getchannel("A").getextrema())
    except Exception as exc:
        info["inspect_error"] = str(exc)
    return info


def _destination_paths(output: str, image_count: int, host: str, prompt_id: str) -> List[Path]:
    raw = Path(output)
    if raw.suffix.lower() not in ("", ".png"):
        raw = raw.with_suffix(".png")
    if raw.suffix == "":
        raw = raw.with_suffix(".png")
    is_dir = str(output).endswith(("/", "\\")) or raw.is_dir()
    if is_dir or image_count > 1:
        base = raw if is_dir else raw.with_suffix("")
        base.mkdir(parents=True, exist_ok=True)
        stem = base.name or "game-ui"
        return [base / ("%s-%02d.png" % (stem, index + 1)) for index in range(image_count)]
    return [raw]


def _run_generation(
    raw_config: Dict[str, Any],
    mode: str,
    host: str,
    base_dir: Path,
    force: bool,
    dry_run: bool,
    timeout: float,
    poll_interval: float,
) -> Dict[str, Any]:
    config = _normalize_generation_config(raw_config, mode, base_dir)
    uploaded_images: Optional[List[str]] = None
    uploaded_mask: Optional[str] = None
    if mode in ("reference", "layout", "cutout"):
        if dry_run:
            uploaded_images = ["<uploaded-image>"]
        else:
            uploaded_images = [_upload_image(host, config["image_path"])]
    elif mode in ("qwen21-edit", "moss-edit"):
        if dry_run:
            uploaded_images = ["<uploaded-image-%02d>" % (index + 1) for index in range(len(config["image_paths"]))]
        else:
            uploaded_images = [_upload_image(host, image_path) for image_path in config["image_paths"]]
    elif mode == "qwen21-inpaint":
        if dry_run:
            uploaded_images = ["<uploaded-image>"]
            uploaded_mask = "<uploaded-mask>"
        else:
            uploaded_images = [_upload_image(host, config["image_paths"][0])]
            uploaded_mask = _upload_image(host, config["mask_path"])
    workflow = _build_workflow(config, uploaded_images, uploaded_mask)

    if dry_run:
        return {
            "ok": True,
            "dry_run": True,
            "mode": mode,
            "workflow": workflow,
            "requested": {
                "width": config.get("width"),
                "height": config.get("height"),
                "seed": config.get("seed"),
                "steps": config.get("steps"),
            },
        }

    prompt_id, entry = _submit_and_wait(host, workflow, timeout=timeout, poll_interval=poll_interval)
    images = _extract_images(entry)
    if not images:
        raise ComfyUIError("ComfyUI completed prompt %s but returned no images" % prompt_id)

    output_path = _resolve_path(config["output"], base_dir)
    destination_paths = _destination_paths(str(output_path), len(images), host, prompt_id)
    if any(path.exists() for path in destination_paths) and not force:
        raise FileExistsError(
            "output already exists; use a versioned path or --force: %s"
            % ", ".join(str(path) for path in destination_paths if path.exists())
        )
    saved: List[Dict[str, Any]] = []
    for image, destination in zip(images, destination_paths):
        _download_image(host, image, destination)
        saved.append(_inspect_image(destination))

    result: Dict[str, Any] = {
        "ok": True,
        "dry_run": False,
        "mode": mode,
        "host": host,
        "prompt_id": prompt_id,
        "seed": config.get("seed"),
        "steps": config.get("steps"),
        "requested_dimensions": [config.get("width"), config.get("height")] if config.get("width") else None,
        "images": saved,
    }
    if mode == "cutout":
        result["has_alpha"] = all(item.get("has_alpha") for item in saved)
    return result


def _load_manifest(path: Path) -> Dict[str, Any]:
    suffix = path.suffix.lower()
    text = path.read_text(encoding="utf-8")
    if suffix in (".yaml", ".yml"):
        try:
            import yaml  # type: ignore
        except ImportError as exc:
            raise RuntimeError("PyYAML is required for YAML batch manifests; use JSON or install PyYAML") from exc
        payload = yaml.safe_load(text)
    else:
        payload = json.loads(text)
    if not isinstance(payload, dict):
        raise ValueError("manifest must be a YAML/JSON object")
    return payload


def _append_run_ledger(path_value: Optional[str], record: Dict[str, Any]) -> None:
    if not path_value:
        return
    path = Path(path_value).expanduser().resolve()
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("a", encoding="utf-8") as handle:
        handle.write(json.dumps(record, ensure_ascii=False, sort_keys=True) + "\n")


def _prompt_fingerprint(config: Dict[str, Any], base_dir: Path) -> Optional[str]:
    prompt = config.get("prompt")
    if isinstance(prompt, str) and prompt:
        return hashlib.sha256(prompt.encode("utf-8")).hexdigest()
    prompt_file = config.get("prompt_file")
    if isinstance(prompt_file, str) and prompt_file:
        path = Path(prompt_file)
        if not path.is_absolute():
            path = base_dir / path
        if path.is_file():
            return hashlib.sha256(path.read_bytes()).hexdigest()
    return None


def _run_batch(args: argparse.Namespace) -> Dict[str, Any]:
    manifest_path = Path(args.manifest).resolve()
    manifest = _load_manifest(manifest_path)
    defaults = manifest.get("defaults") or {}
    assets = manifest.get("assets") or []
    if not isinstance(defaults, dict) or not isinstance(assets, list) or not assets:
        raise ValueError("manifest must contain a non-empty assets list and an optional defaults object")
    base_dir = manifest_path.parent
    results: List[Dict[str, Any]] = []
    all_ok = True
    for index, item in enumerate(assets):
        if not isinstance(item, dict):
            results.append({"ok": False, "index": index, "error": "asset item must be an object"})
            all_ok = False
            if not args.continue_on_error:
                break
            continue
        mode = str(item.get("mode") or "component")
        config = dict(defaults)
        config.update(item)
        if "name" not in config:
            config["name"] = "asset-%02d" % (index + 1)
        if "output" not in config:
            config["output"] = "assets/%s.png" % config["name"]
        started_at = time.monotonic()
        try:
            result = _run_generation(
                config,
                mode,
                args.host,
                base_dir,
                args.force,
                args.dry_run,
                args.timeout,
                args.poll_interval,
            )
            result["name"] = config["name"]
            results.append(result)
            ledger_record = {
                "event": "batch_asset_completed",
                "timestamp": time.strftime("%Y-%m-%dT%H:%M:%S%z"),
                "name": config.get("name"),
                "mode": mode,
                "ok": True,
                "duration_ms": round((time.monotonic() - started_at) * 1000, 1),
                "prompt_id": result.get("prompt_id"),
                "seed": result.get("seed"),
                "steps": result.get("steps"),
                "requested_dimensions": result.get("requested_dimensions"),
                "output": config.get("output"),
                "prompt_file": config.get("prompt_file"),
                "prompt_hash": _prompt_fingerprint(config, base_dir),
                "outputs": [item.get("path") for item in result.get("images", []) if isinstance(item, dict)],
            }
            _append_run_ledger(getattr(args, "run_ledger", None), ledger_record)
        except Exception as exc:
            all_ok = False
            failure = {"ok": False, "name": config.get("name"), "mode": mode, "error": str(exc)}
            results.append(failure)
            _append_run_ledger(
                getattr(args, "run_ledger", None),
                {
                    "event": "batch_asset_failed",
                    "timestamp": time.strftime("%Y-%m-%dT%H:%M:%S%z"),
                    "name": config.get("name"),
                    "mode": mode,
                    "ok": False,
                    "duration_ms": round((time.monotonic() - started_at) * 1000, 1),
                    "output": config.get("output"),
                    "prompt_file": config.get("prompt_file"),
                    "prompt_hash": _prompt_fingerprint(config, base_dir),
                    "error": str(exc),
                },
            )
            if not args.continue_on_error:
                break
    return {"ok": all_ok, "manifest": str(manifest_path), "results": results}


def _run_status(args: argparse.Namespace) -> Dict[str, Any]:
    host = _normalize_host(args.host)
    stats = _json_request(host, "/system_stats", timeout=15.0)
    queue = _json_request(host, "/queue", timeout=10.0)

    common_nodes = {
        "UNETLoader",
        "CLIPLoader",
        "VAELoader",
        "KSampler",
        "VAEDecode",
        "SaveImage",
    }
    backend_nodes = {
        "flux3": common_nodes
        | {
            "CLIPTextEncode",
            "ModelSamplingFlux",
            "EmptyFlux2LatentImage",
            "LoadImage",
            "ReferenceMultiLatent",
            "ImageScale",
            "VAEEncode",
        },
        "qwen21": common_nodes
        | {
            "LoadImage",
            "TextEncodeQwenImage21",
            "QwenImage21Cache",
            "EmptyLatentImage",
        },
        "moss": common_nodes
        | {
            "CLIPTextEncode",
            "EmptyFlux2LatentImage",
            "ModelSamplingAuraFlow",
            "SkipLayerGuidanceDiTSimple",
            "LoadImage",
            "ImageScaleToTotalPixels",
            "LoraLoaderModelOnly",
            "TextEncodeMOSSImageEdit",
            "GetImageSize",
        },
    }
    birefnet_nodes = {
        "LoadImage",
        "LoadRembgByBiRefNetModel",
        "RembgByBiRefNet",
        "SaveImage",
    }
    model_inputs = (
        (DEFAULT_MODEL, "unet_name"),
        (DEFAULT_CLIP, "clip_name"),
        (DEFAULT_VAE, "vae_name"),
        (DEFAULT_QWEN21_MODEL, "unet_name"),
        (DEFAULT_QWEN21_CLIP, "clip_name"),
        (DEFAULT_QWEN21_VAE, "vae_name"),
        (DEFAULT_MOSS_MODEL, "unet_name"),
        (DEFAULT_MOSS_CLIP, "clip_name"),
        (DEFAULT_MOSS_VAE, "vae_name"),
    )
    backend_inputs = {
        "flux3": model_inputs[0:3],
        "qwen21": model_inputs[3:6],
        "moss": model_inputs[6:9],
    }
    all_nodes = set().union(*backend_nodes.values(), birefnet_nodes)
    schemas = {name: _node_schema(host, name) for name in sorted(all_nodes)}

    unet_options = _combo_options(schemas.get("UNETLoader"), "unet_name")
    clip_options = _combo_options(schemas.get("CLIPLoader"), "clip_name")
    vae_options = _combo_options(schemas.get("VAELoader"), "vae_name")
    lora_options = _combo_options(schemas.get("LoraLoaderModelOnly"), "lora_name")
    birefnet_options = _combo_options(schemas.get("LoadRembgByBiRefNetModel"), "model")
    model_options = {
        "unet_name": set(unet_options),
        "clip_name": set(clip_options),
        "vae_name": set(vae_options),
    }

    backends: Dict[str, Dict[str, Any]] = {}
    for backend, required_nodes in backend_nodes.items():
        missing_nodes = [name for name in sorted(required_nodes) if schemas.get(name) is None]
        missing_models = [
            name
            for name, input_name in backend_inputs[backend]
            if name not in model_options[input_name]
        ]
        backends[backend] = {
            "ready": not missing_nodes and not missing_models,
            "missing_nodes": missing_nodes,
            "missing_models": missing_models,
        }
    # The edit backend only needs the LoRA on top of the generation weights.
    backends["moss"]["edit_ready"] = backends["moss"]["ready"] and DEFAULT_MOSS_EDIT_LORA in lora_options
    if DEFAULT_MOSS_EDIT_LORA not in lora_options:
        backends["moss"]["missing_edit_models"] = [DEFAULT_MOSS_EDIT_LORA]

    birefnet_missing_nodes = [
        name for name in sorted(birefnet_nodes) if schemas.get(name) is None
    ]
    birefnet_missing_models = (
        [] if DEFAULT_BIREFNET in birefnet_options else [DEFAULT_BIREFNET]
    )
    birefnet_ready = not birefnet_missing_nodes and not birefnet_missing_models
    ready_backends = [name for name, details in backends.items() if details["ready"]]
    selected = getattr(args, "backend", "auto") or "auto"
    if selected == "auto":
        ok = bool(ready_backends)
        if ready_backends:
            missing_nodes: List[str] = []
            missing_models: List[str] = []
        else:
            missing_nodes = sorted(
                {name for details in backends.values() for name in details["missing_nodes"]}
            )
            missing_models = [
                name
                for name, _ in model_inputs
                if any(name in details["missing_models"] for details in backends.values())
            ]
    else:
        ok = backends[selected]["ready"]
        missing_nodes = list(backends[selected]["missing_nodes"])
        missing_models = list(backends[selected]["missing_models"])

    devices = stats.get("devices") or [] if isinstance(stats, dict) else []
    device = devices[0] if devices else {}
    return {
        "ok": ok,
        "backend": selected,
        "ready_backends": ready_backends,
        "backends": backends,
        "birefnet_ready": birefnet_ready,
        "birefnet": {
            "ready": birefnet_ready,
            "missing_nodes": birefnet_missing_nodes,
            "missing_models": birefnet_missing_models,
        },
        "host": host,
        "comfyui_version": (stats.get("system") or {}).get("comfyui_version") if isinstance(stats, dict) else None,
        "gpu": {
            "name": device.get("name"),
            "vram_total_gb": round((device.get("vram_total") or 0) / (1024**3), 2),
            "vram_free_gb": round((device.get("vram_free") or 0) / (1024**3), 2),
        },
        "queue": queue,
        "flux3_ready": backends["flux3"]["ready"],
        "qwen21_ready": backends["qwen21"]["ready"],
        "moss_ready": backends["moss"]["ready"],
        "moss_edit_ready": backends["moss"].get("edit_ready", False),
        "missing_nodes": missing_nodes,
        "missing_models": missing_models,
        "models": {
            "unet": unet_options,
            "clip": clip_options,
            "vae": vae_options,
            "birefnet": birefnet_options,
        },
    }


def _add_generation_args(parser: argparse.ArgumentParser, image_action: Optional[str] = None) -> None:
    parser.add_argument("--host", default=None, help="ComfyUI base URL; overrides project/env configuration")
    prompt_group = parser.add_mutually_exclusive_group()
    prompt_group.add_argument("--prompt", help="Inline positive prompt")
    prompt_group.add_argument("--prompt-file", help="Markdown prompt file; reads the ## 图像生成提示词 section")
    parser.add_argument("--negative", default="", help="Optional negative prompt (CFG 1.0 usually ignores it)")
    parser.add_argument("--image", action=image_action, help="Reference or cutout input image; repeat for multi-image edit")
    parser.add_argument("--output", required=True, help="Output PNG path or directory")
    parser.add_argument("--width", type=int, help="Output width; must be divisible by 16")
    parser.add_argument("--height", type=int, help="Output height; must be divisible by 16")
    parser.add_argument("--aspect", default=None, help="Aspect when width/height are omitted, e.g. 16:9 or 9:16")
    parser.add_argument("--megapixels", type=float, default=None, help="Pixel budget, default 1.0")
    parser.add_argument("--seed", type=int, default=None, help="Deterministic seed; -1 randomizes")
    parser.add_argument("--steps", type=int, default=None, help="Sampling steps, default 16")
    parser.add_argument("--cfg", type=float, default=None, help="CFG, default 1.0")
    parser.add_argument("--sampler", default=None, help="Sampler, default euler")
    parser.add_argument("--scheduler", default=None, help="Scheduler, default simple")
    parser.add_argument("--denoise", type=float, default=None, help="Override denoise; layout defaults to 0.55")
    parser.add_argument("--model", default=DEFAULT_MODEL, help="Diffusion model filename")
    parser.add_argument("--clip", default=DEFAULT_CLIP, help="Text encoder filename")
    parser.add_argument("--vae", default=DEFAULT_VAE, help="VAE filename")
    parser.add_argument("--resolution", type=int, default=None, help="Qwen-Image 2.1 reference resolution, default 1024")
    parser.add_argument("--cache-device", default=None, help="Qwen 2.1 cache device: auto/gpu/cpu/off")
    parser.add_argument("--cache-dtype", default=None, help="Qwen 2.1 cache dtype: default/int8/int4")
    parser.add_argument("--allow-text", action="store_true", help="MOSS only: render real UI text instead of blank label plates")
    parser.add_argument("--raw-prompt", action="store_true", help="MOSS only: send the prompt verbatim, without the UI text suffix")
    parser.add_argument("--layout", default=None, help="MOSS only: inline JSON array of layout elements")
    parser.add_argument("--layout-file", default=None, help="MOSS only: path to a JSON array of layout elements")
    parser.add_argument("--character-boxes", default="", help="MOSS only: 1-based box numbers to label as characters")
    parser.add_argument("--edit-lora", default=None, help="MOSS edit LoRA filename")
    parser.add_argument("--edit-lora-strength", type=float, default=None, help="MOSS edit LoRA strength, default 1.0")
    parser.add_argument("--edit-format", default=None, help="MOSS edit LoRA layout: ai-toolkit, ai-toolkit (kv_cache off), Moss-Image-Edit")
    parser.add_argument("--image-strength", type=float, default=None, help="MOSS edit: how strongly references steer the result")
    parser.add_argument("--skip-layer", default=None, help="MOSS skip-layer guidance layer, default 22")
    parser.add_argument("--shift", type=float, default=None, help="MOSS sampling shift, default 5.0")
    parser.add_argument("--prefix", default=None, help="ComfyUI output filename prefix")
    parser.add_argument("--force", action="store_true", help="Overwrite an existing output")
    parser.add_argument("--dry-run", action="store_true", help="Print the API workflow without submitting")
    parser.add_argument("--timeout", type=float, default=900.0, help="Generation timeout in seconds")
    parser.add_argument("--poll-interval", type=float, default=1.0, help="History polling interval in seconds")


def _build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description=__doc__)
    subparsers = parser.add_subparsers(dest="command", required=True)

    status = subparsers.add_parser("status", help="Check ComfyUI, required nodes and model availability")
    status.add_argument("--host", default=None)
    status.add_argument(
        "--backend",
        choices=("auto", "flux3", "qwen21", "moss"),
        default="auto",
        help="Generation backend to validate; auto passes when any backend is ready",
    )
    status.add_argument("--strict", action="store_true", help="Exit nonzero when the selected backend is not ready")

    for mode, help_text in [
        ("page", "Generate a full-page UI visual"),
        ("component", "Generate one isolated UI component on magenta"),
        ("panel", "Generate one nine-slice panel on magenta"),
        ("reference", "Generate from a composition reference"),
        ("layout", "Generate from a structural layout with stronger preservation"),
        ("cutout", "Remove the background with BiRefNet"),
    ]:
        sub = subparsers.add_parser(mode, help=help_text)
        _add_generation_args(sub)

    moss = subparsers.add_parser("moss", help="Generate with MOSS-Image (strong text rendering)")
    _add_generation_args(moss)
    moss.set_defaults(
        model=DEFAULT_MOSS_MODEL,
        clip=DEFAULT_MOSS_CLIP,
        vae=DEFAULT_MOSS_VAE,
        negative=MOSS_NEGATIVE,
    )

    moss_layout = subparsers.add_parser(
        "moss-layout",
        help="Generate with MOSS-Image native layout control (JSON boxes)",
    )
    _add_generation_args(moss_layout)
    moss_layout.set_defaults(
        model=DEFAULT_MOSS_MODEL,
        clip=DEFAULT_MOSS_CLIP,
        vae=DEFAULT_MOSS_VAE,
        negative=MOSS_NEGATIVE,
    )

    moss_edit = subparsers.add_parser("moss-edit", help="Edit images with MOSS-Image and a reference-driven LoRA")
    _add_generation_args(moss_edit, image_action="append")
    moss_edit.set_defaults(
        model=DEFAULT_MOSS_MODEL,
        clip=DEFAULT_MOSS_CLIP,
        vae=DEFAULT_MOSS_VAE,
        edit_lora=DEFAULT_MOSS_EDIT_LORA,
        negative=MOSS_NEGATIVE,
    )

    qwen21 = subparsers.add_parser("qwen21", help="Generate with Qwen-Image 2.1 text-to-image")
    _add_generation_args(qwen21)
    qwen21.set_defaults(
        model=DEFAULT_QWEN21_MODEL,
        clip=DEFAULT_QWEN21_CLIP,
        vae=DEFAULT_QWEN21_VAE,
        steps=25,
        cfg=1.0,
        cache_device="cpu",
        cache_dtype="int8",
    )

    qwen21_edit = subparsers.add_parser("qwen21-edit", help="Edit or restyle with one or more reference images")
    _add_generation_args(qwen21_edit, image_action="append")
    qwen21_edit.set_defaults(
        model=DEFAULT_QWEN21_MODEL,
        clip=DEFAULT_QWEN21_CLIP,
        vae=DEFAULT_QWEN21_VAE,
        steps=25,
        cfg=1.0,
        cache_device="cpu",
        cache_dtype="int8",
    )

    qwen21_inpaint = subparsers.add_parser("qwen21-inpaint", help="Mask-constrained local edit with Qwen-Image 2.1")
    _add_generation_args(qwen21_inpaint)
    qwen21_inpaint.add_argument("--mask", required=True, help="Mask image: white pixels are editable, black pixels are preserved")
    qwen21_inpaint.set_defaults(
        model=DEFAULT_QWEN21_MODEL,
        clip=DEFAULT_QWEN21_CLIP,
        vae=DEFAULT_QWEN21_VAE,
        steps=25,
        cfg=1.0,
        cache_device="cpu",
        cache_dtype="int8",
    )

    batch = subparsers.add_parser("batch", help="Generate a manifest of assets sequentially")
    batch.add_argument("manifest", help="YAML or JSON generation manifest")
    batch.add_argument("--host", default=None)
    batch.add_argument("--force", action="store_true")
    batch.add_argument("--dry-run", action="store_true")
    batch.add_argument("--continue-on-error", action="store_true")
    batch.add_argument("--timeout", type=float, default=900.0)
    batch.add_argument("--poll-interval", type=float, default=1.0)
    batch.add_argument(
        "--run-ledger",
        help="Append one JSONL record per batch item; useful for timing and reproducibility.",
    )
    return parser


def main(argv: Optional[List[str]] = None) -> int:
    _write_utf8_console()
    parser = _build_parser()
    args = parser.parse_args(argv)
    try:
        args.host = resolve_host(getattr(args, "host", None), Path.cwd())
        if args.command == "status":
            result = _run_status(args)
            print(json.dumps(result, ensure_ascii=False, indent=2))
            return 0 if result["ok"] or not args.strict else 1
        if args.command == "batch":
            result = _run_batch(args)
            print(json.dumps(result, ensure_ascii=False, indent=2))
            return 0 if result["ok"] else 1

        raw_config = vars(args).copy()
        result = _run_generation(
            raw_config=raw_config,
            mode=args.command,
            host=args.host,
            base_dir=Path.cwd(),
            force=args.force,
            dry_run=args.dry_run,
            timeout=args.timeout,
            poll_interval=args.poll_interval,
        )
        print(json.dumps(result, ensure_ascii=False, indent=2))
        return 0
    except Exception as exc:
        print(json.dumps({"ok": False, "error": str(exc)}, ensure_ascii=False, indent=2), file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())

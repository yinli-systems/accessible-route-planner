#!/usr/bin/env python3
"""Local multimodal crop reviewer for AccessCity.

RampNet remains the detector. This module reviews crops against a short
UK DfT Inclusive Mobility (2021) rubric and emits structured JSON. Output is
review-only (``forRouteDecision: false``) and never writes RouteSafetyCost.

Primary local model (Apple Silicon / MLX, ~36–64 GB unified memory):
``mlx-community/Qwen3-VL-8B-Instruct-4bit``.

This is not a UK F1 claim and not multimodal SOTA.
"""
from __future__ import annotations

import argparse
import base64
import json
import os
import re
import time
import urllib.error
import urllib.request
from dataclasses import dataclass
from pathlib import Path
from typing import Any, Protocol

FOR_ROUTE_DECISION = False
INCLUSIVE_MOBILITY_CITATION = (
    "Department for Transport, Inclusive Mobility: A Guide to Best Practice on "
    "Access to Pedestrian and Transport Infrastructure (2021), "
    "https://www.gov.uk/government/publications/inclusive-mobility-a-guide-to-best-practice-on-access-to-pedestrian-and-transport-infrastructure"
)
INCLUSIVE_MOBILITY_RUBRIC = """\
UK DfT Inclusive Mobility (2021) — cite, do not quote the PDF in full:
- Dropped kerbs at pedestrian crossing points; upstand preferably 0–6 mm (flush/lowered).
- Blister tactile paving at controlled and uncontrolled crossings.
- Ramp gradient preferably 1:20, maximum 1:12. Do not invent a slope number.
- Unobstructed footway width preferably 2.0 m, absolute minimum 1.5 m.
- Firm, even, slip-resistant surface; cobbles/loose gravel are hostile on desire lines.
"""

# Independent May 2026 Mac caption eval winner at 48 GB+ (OCR/scene/anti-hallucination).
# 4-bit MLX weights are ~5.7 GB; 8-bit is the quality upgrade on 48 GB+.
PRIMARY_MLX_MODEL = "mlx-community/Qwen3-VL-8B-Instruct-4bit"
QUALITY_MLX_MODEL = "mlx-community/Qwen3-VL-8B-Instruct-8bit"
OLLAMA_FALLBACK_MODEL = "qwen3-vl:8b"
DEFAULT_PORT = 8096
REVIEW_REQUIRED_KEYS = (
    "ramp",
    "tactile",
    "surface",
    "obstacle",
    "confidence",
    "abstain",
    "explanation",
)
ALLOWED_RAMP = {"ramp", "no_ramp"}
HERE = Path(__file__).resolve().parent
DEFAULT_CACHE_DIR = HERE / "models" / "local-vlm"
FIXTURE_JPEG = HERE / "fixtures" / "kerb_crop.jpg"
JPEG_MAGIC = b"\xff\xd8\xff"


class VlmBackend(Protocol):
    name: str
    model_id: str

    def generate_text(self, prompt: str, images: list[bytes]) -> str:
        ...


def cache_dir() -> Path:
    override = (os.environ.get("ACCESSCITY_LOCAL_VLM_CACHE") or "").strip()
    path = Path(override) if override else DEFAULT_CACHE_DIR
    path.mkdir(parents=True, exist_ok=True)
    return path


def configure_hf_cache(target: Path | None = None) -> Path:
    """Point Hugging Face downloads at the gitignored local-vlm cache."""
    target = target or cache_dir()
    hub = target / "hub"
    hub.mkdir(parents=True, exist_ok=True)
    os.environ.setdefault("HF_HOME", str(target))
    os.environ.setdefault("HUGGINGFACE_HUB_CACHE", str(hub))
    os.environ.setdefault("HF_HUB_CACHE", str(hub))
    return target


def resolve_model_id(model: str | None = None) -> str:
    return (
        (model or "").strip()
        or (os.environ.get("ACCESSCITY_LOCAL_VLM_MODEL") or "").strip()
        or PRIMARY_MLX_MODEL
    )


def local_snapshot_path(model_id: str, target: Path | None = None) -> Path | None:
    target = target or cache_dir()
    slug = model_id.split("/")[-1]
    candidate = target / slug
    if (candidate / "config.json").is_file() or any(candidate.glob("*.safetensors")):
        return candidate
    return None


def download_model(model_id: str | None = None, target: Path | None = None) -> Path:
    """Download MLX weights into the gitignored cache. Requires huggingface_hub."""
    model_id = resolve_model_id(model_id)
    target = configure_hf_cache(target)
    slug = model_id.split("/")[-1]
    local_dir = target / slug
    try:
        from huggingface_hub import snapshot_download
    except ImportError as exc:
        raise RuntimeError(
            "huggingface_hub is required to download weights. "
            "pip install -r tools/accessibility_vision/requirements-local-vlm.txt"
        ) from exc
    snapshot_download(
        repo_id=model_id,
        local_dir=str(local_dir),
    )
    return local_dir


def is_jpeg(data: bytes) -> bool:
    return len(data) >= 3 and data[:3] == JPEG_MAGIC


def decode_image_input(payload: dict[str, Any] | str | bytes | None) -> bytes | None:
    """Accept base64, data URL, or raw bytes. Return JPEG/PNG bytes or None."""
    if payload is None:
        return None
    if isinstance(payload, (bytes, bytearray)):
        data = bytes(payload)
        return data if data else None
    if isinstance(payload, str):
        return _decode_data_url_or_b64(payload)
    if isinstance(payload, dict):
        raw = (
            payload.get("imageBase64")
            or payload.get("image_base64")
            or payload.get("b64")
            or payload.get("data")
        )
        if raw:
            return _decode_data_url_or_b64(str(raw))
        url = (payload.get("url") or payload.get("imageUrl") or "").strip()
        if url.startswith("data:"):
            return _decode_data_url_or_b64(url)
        if url.startswith("http://") or url.startswith("https://"):
            return _fetch_url_bytes(url)
        path = payload.get("path") or payload.get("cropPath") or payload.get("crop_path")
        if path and Path(str(path)).is_file():
            return Path(str(path)).read_bytes()
    return None


def _decode_data_url_or_b64(text: str) -> bytes | None:
    text = text.strip()
    if not text:
        return None
    if text.startswith("data:"):
        _, _, encoded = text.partition(",")
        text = encoded
    try:
        return base64.b64decode(text, validate=False)
    except (ValueError, TypeError):
        return None


def _fetch_url_bytes(url: str, timeout: float = 12.0) -> bytes | None:
    request = urllib.request.Request(url, headers={"User-Agent": "AccessCity-local-vlm/1"})
    try:
        with urllib.request.urlopen(request, timeout=timeout) as response:
            return response.read()
    except (urllib.error.URLError, TimeoutError, ValueError):
        return None


def file_to_data_url(path: Path) -> str:
    data = path.read_bytes()
    mime = "image/jpeg" if is_jpeg(data) else "image/png"
    return f"data:{mime};base64,{base64.b64encode(data).decode('ascii')}"


def abstain_result(reason: str, *, provider: str = "stub", model: str = "none") -> dict[str, Any]:
    return {
        "ramp": None,
        "tactile": None,
        "surface": None,
        "obstacle": None,
        "confidence": 0.0,
        "abstain": True,
        "explanation": reason,
        "forRouteDecision": FOR_ROUTE_DECISION,
        "provider": provider,
        "model": model,
        "inclusiveMobility": INCLUSIVE_MOBILITY_CITATION,
        "grounding": None,
    }


def build_review_prompt(
    osm: dict[str, Any] | None,
    slope_pct: float | None,
    extra: str | None = None,
) -> str:
    osm_text = json.dumps(osm or {"snapped": False}, ensure_ascii=False)
    slope_text = (
        f"{slope_pct:.1f} percent from a real DSM"
        if slope_pct is not None
        else "unknown (OS Terrain / EA LIDAR not wired; do not invent)"
    )
    extra_text = (extra or "").strip()
    extra_block = f"\nAdditional observation: {extra_text}\n" if extra_text else ""
    return f"""{INCLUSIVE_MOBILITY_RUBRIC}

Citation: {INCLUSIVE_MOBILITY_CITATION}

You are reviewing a sidewalk crop. RampNet already proposed a localisation.
You are not a detector. Do not recommend a route or an edge cost.
forRouteDecision is always false.

Nearby OSM tags (may be missing or wrong): {osm_text}
Slope: {slope_text}
{extra_block}
Return a single JSON object with exactly these keys:
{{
  "ramp": "ramp" or "no_ramp" or null,
  "tactile": true or false or null,
  "surface": string or null,
  "obstacle": true or false or null,
  "confidence": number between 0 and 1,
  "abstain": true or false,
  "explanation": string,
  "grounding": {{"x": 0.0-1.0, "y": 0.0-1.0, "note": string}} or null
}}

Rules:
- JSON only. No markdown.
- If the crop is ambiguous, night, occluded, or not a footway, set abstain=true.
- Do not invent a slope, kerb height, or UK F1 score.
- Optional grounding x/y are relative crop coordinates (0,0 top-left) of the kerb/ramp/obstacle.
"""


def _extract_json(text: str) -> str:
    text = text.strip()
    text = re.sub(r"<think>.*?</think>", "", text, flags=re.S | re.I).strip()
    if text.startswith("```"):
        text = re.sub(r"^```(?:json)?", "", text).removesuffix("```").strip()
    match = re.search(r"\{.*\}", text, flags=re.S)
    return match.group(0) if match else text


def _as_bool(value: Any) -> bool | None | object:
    if value is None or value == "null":
        return None
    if isinstance(value, bool):
        return value
    if isinstance(value, str):
        lowered = value.strip().lower()
        if lowered in {"true", "yes", "present"}:
            return True
        if lowered in {"false", "no", "absent"}:
            return False
        if lowered in {"", "null", "unknown"}:
            return None
    return object()


def parse_review(raw: Any) -> dict[str, Any] | None:
    """Strict schema. Missing keys, bad types, or non-JSON -> None (caller abstains)."""
    if isinstance(raw, str):
        try:
            raw = json.loads(_extract_json(raw))
        except json.JSONDecodeError:
            return None
    if not isinstance(raw, dict):
        return None
    if any(key not in raw for key in REVIEW_REQUIRED_KEYS):
        return None
    ramp = raw.get("ramp")
    if ramp in ("", "null"):
        ramp = None
    if ramp is not None:
        if not isinstance(ramp, str):
            return None
        ramp = ramp.strip().lower()
        if ramp not in ALLOWED_RAMP:
            return None
    try:
        confidence = float(raw.get("confidence") if raw.get("confidence") is not None else 0.0)
    except (TypeError, ValueError):
        return None
    if confidence < 0.0 or confidence > 1.0:
        return None
    tactile = _as_bool(raw.get("tactile"))
    obstacle = _as_bool(raw.get("obstacle"))
    if tactile is object() or obstacle is object():
        return None
    surface = raw.get("surface")
    if surface in ("", "null"):
        surface = None
    if surface is not None:
        if not isinstance(surface, str):
            return None
        surface = surface.strip()[:64]
        if not surface:
            surface = None
    explanation = raw.get("explanation")
    if not isinstance(explanation, str):
        return None
    explanation = explanation.strip()[:800]
    grounding = _parse_grounding(raw.get("grounding"))
    abstain = bool(raw.get("abstain"))
    return {
        "ramp": ramp,
        "tactile": tactile,
        "surface": surface,
        "obstacle": obstacle,
        "confidence": confidence,
        "abstain": abstain,
        "explanation": explanation,
        "forRouteDecision": FOR_ROUTE_DECISION,
        "grounding": grounding,
    }


def _parse_grounding(raw: Any) -> dict[str, Any] | None:
    if raw in (None, "", "null"):
        return None
    if not isinstance(raw, dict):
        return None
    try:
        x = float(raw.get("x"))
        y = float(raw.get("y"))
    except (TypeError, ValueError):
        return None
    if not (0.0 <= x <= 1.0 and 0.0 <= y <= 1.0):
        return None
    note = raw.get("note")
    return {
        "x": round(x, 4),
        "y": round(y, 4),
        "note": note.strip()[:160] if isinstance(note, str) else None,
    }


def review_to_candidates(review: dict[str, Any]) -> dict[str, Any]:
    """OpenAI-compat candidate heads used by AccessCity ``Provider=vlm``."""
    evidence = (review.get("explanation") or "Local VLM crop review.").strip()
    confidence = float(review.get("confidence") or 0.0)
    candidates: list[dict[str, Any]] = []
    if not review.get("abstain"):
        if review.get("ramp") == "ramp":
            candidates.append(
                {"attribute": "curb_ramp", "value": "true", "confidence": confidence, "evidence": evidence}
            )
        elif review.get("ramp") == "no_ramp":
            candidates.append(
                {"attribute": "curb_ramp", "value": "false", "confidence": confidence, "evidence": evidence}
            )
        if review.get("tactile") is True:
            candidates.append(
                {"attribute": "tactile_paving", "value": "true", "confidence": confidence, "evidence": evidence}
            )
        elif review.get("tactile") is False:
            candidates.append(
                {"attribute": "tactile_paving", "value": "false", "confidence": confidence, "evidence": evidence}
            )
        if review.get("obstacle") is True:
            candidates.append(
                {"attribute": "obstacle", "value": "true", "confidence": confidence, "evidence": evidence}
            )
        elif review.get("obstacle") is False:
            candidates.append(
                {"attribute": "obstacle", "value": "false", "confidence": confidence, "evidence": evidence}
            )
        if review.get("surface"):
            candidates.append(
                {
                    "attribute": "surface",
                    "value": review["surface"],
                    "confidence": confidence,
                    "evidence": evidence,
                }
            )
    summary = evidence if review.get("abstain") else (
        f"Local VLM crop review produced {len(candidates)} review-only candidate(s)."
    )
    return {
        "summary": summary,
        "model": review.get("model") or PRIMARY_MLX_MODEL,
        "candidates": candidates,
        "forRouteDecision": FOR_ROUTE_DECISION,
    }


def stub_generate(prompt: str, osm: dict[str, Any] | None) -> str:
    """Deterministic JSON. Prefers abstain unless OSM kerb is explicit."""
    kerb = (osm or {}).get("kerb")
    if kerb in {"lowered", "flush"}:
        tactile = (osm or {}).get("tactile_paving")
        payload = {
            "ramp": "ramp",
            "tactile": True if tactile == "yes" else False if tactile == "no" else None,
            "surface": (osm or {}).get("surface"),
            "obstacle": False,
            "confidence": 0.42,
            "abstain": False,
            "explanation": (
                "Stub backend: OSM kerb is lowered/flush. Pixel model not loaded. "
                "Human review still required."
            ),
            "grounding": None,
        }
        return json.dumps(payload)
    payload = {
        "ramp": None,
        "tactile": None,
        "surface": None,
        "obstacle": None,
        "confidence": 0.0,
        "abstain": True,
        "explanation": "Stub backend: crop is ambiguous without an explicit OSM kerb tag.",
        "grounding": None,
    }
    # Keep tests that only pass prompt (no OSM) honest.
    _ = prompt
    return json.dumps(payload)


@dataclass
class StubBackend:
    name: str = "stub"
    model_id: str = "stub-local-vlm"
    osm: dict[str, Any] | None = None

    def generate_text(self, prompt: str, images: list[bytes]) -> str:
        _ = images
        return stub_generate(prompt, self.osm)


class MlxBackend:
    name = "mlx-vlm"

    def __init__(self, model_id: str | None = None, max_tokens: int = 400) -> None:
        self.model_id = resolve_model_id(model_id)
        self.max_tokens = max_tokens
        self._model = None
        self._processor = None
        self._config = None
        self._load_error: str | None = None

    def load(self) -> None:
        if self._model is not None:
            return
        configure_hf_cache()
        try:
            from mlx_vlm import load
            from mlx_vlm.utils import load_config
        except ImportError as exc:
            self._load_error = (
                "mlx-vlm is not installed. pip install -r "
                "tools/accessibility_vision/requirements-local-vlm.txt"
            )
            raise RuntimeError(self._load_error) from exc
        path: str | Path = self.model_id
        snapshot = local_snapshot_path(self.model_id)
        if snapshot is not None:
            path = snapshot
        self._model, self._processor = load(str(path))
        self._config = load_config(str(path))

    def generate_text(self, prompt: str, images: list[bytes]) -> str:
        self.load()
        from mlx_vlm import generate
        from mlx_vlm.prompt_utils import apply_chat_template
        from PIL import Image
        import io

        pil_images = []
        for blob in images:
            pil_images.append(Image.open(io.BytesIO(blob)).convert("RGB"))
        if not pil_images:
            formatted = apply_chat_template(self._processor, self._config, prompt, num_images=0)
            output = generate(
                self._model,
                self._processor,
                formatted,
                max_tokens=self.max_tokens,
                temperature=0.0,
                verbose=False,
            )
        else:
            formatted = apply_chat_template(
                self._processor, self._config, prompt, num_images=len(pil_images)
            )
            output = generate(
                self._model,
                self._processor,
                formatted,
                pil_images,
                max_tokens=self.max_tokens,
                temperature=0.0,
                verbose=False,
            )
        return _generation_text(output)


class OllamaBackend:
    name = "ollama"

    def __init__(
        self,
        model_id: str | None = None,
        host: str | None = None,
        timeout: float = 120.0,
    ) -> None:
        self.model_id = (
            (model_id or "").strip()
            or (os.environ.get("ACCESSCITY_OLLAMA_VLM_MODEL") or "").strip()
            or OLLAMA_FALLBACK_MODEL
        )
        self.host = (host or os.environ.get("OLLAMA_HOST") or "http://127.0.0.1:11434").rstrip("/")
        self.timeout = timeout

    def generate_text(self, prompt: str, images: list[bytes]) -> str:
        encoded = [base64.b64encode(image).decode("ascii") for image in images]
        payload = {
            "model": self.model_id,
            "stream": False,
            "format": "json",
            "options": {"temperature": 0},
            "messages": [
                {
                    "role": "user",
                    "content": prompt,
                    "images": encoded,
                }
            ],
        }
        request = urllib.request.Request(
            self.host + "/api/chat",
            data=json.dumps(payload).encode("utf-8"),
            headers={"Content-Type": "application/json"},
            method="POST",
        )
        try:
            with urllib.request.urlopen(request, timeout=self.timeout) as response:
                body = json.loads(response.read().decode("utf-8"))
        except (urllib.error.URLError, TimeoutError, json.JSONDecodeError) as exc:
            raise RuntimeError(f"ollama chat failed: {exc}") from exc
        message = (body.get("message") or {}).get("content")
        if not isinstance(message, str):
            raise RuntimeError("ollama response had no message content")
        return message


def _generation_text(output: Any) -> str:
    if output is None:
        return ""
    if isinstance(output, str):
        return output
    text = getattr(output, "text", None)
    if isinstance(text, str):
        return text
    if isinstance(output, dict) and output.get("text"):
        return str(output["text"])
    return str(output)


def detect_backend_name() -> str:
    requested = (os.environ.get("ACCESSCITY_LOCAL_VLM_BACKEND") or "auto").strip().lower()
    if requested in {"stub", "mlx", "mlx-vlm", "ollama"}:
        return "mlx" if requested == "mlx-vlm" else requested
    try:
        import mlx_vlm  # noqa: F401

        return "mlx"
    except ImportError:
        pass
    if _ollama_alive():
        return "ollama"
    return "stub"


def _ollama_alive(host: str | None = None) -> bool:
    host = (host or os.environ.get("OLLAMA_HOST") or "http://127.0.0.1:11434").rstrip("/")
    try:
        with urllib.request.urlopen(host + "/api/tags", timeout=0.4) as response:
            return 200 <= response.status < 300
    except (urllib.error.URLError, TimeoutError, ValueError):
        return False


def make_backend(name: str | None = None, model_id: str | None = None) -> VlmBackend:
    chosen = (name or detect_backend_name()).strip().lower()
    if chosen in {"mlx", "mlx-vlm"}:
        return MlxBackend(model_id=model_id)
    if chosen == "ollama":
        return OllamaBackend(model_id=model_id)
    return StubBackend()


def review_crop(
    images: list[Any],
    osm: dict[str, Any] | None = None,
    slope_percent: float | None = None,
    extra: str | None = None,
    backend: VlmBackend | None = None,
    model_id: str | None = None,
) -> dict[str, Any]:
    """Review one or more crops. Always returns the schema; parse failure abstains."""
    started = time.perf_counter()
    blobs: list[bytes] = []
    for item in images:
        decoded = decode_image_input(item)
        if decoded:
            blobs.append(decoded)
    engine = backend or make_backend(model_id=model_id)
    if isinstance(engine, StubBackend):
        engine.osm = osm
    if not blobs:
        result = abstain_result(
            "No decodable crop image was supplied.",
            provider=engine.name,
            model=engine.model_id,
        )
        result["latencyMs"] = round((time.perf_counter() - started) * 1000.0, 1)
        return result
    prompt = build_review_prompt(osm, slope_percent, extra=extra)
    try:
        raw = engine.generate_text(prompt, blobs)
    except Exception as exc:  # noqa: BLE001 — fail closed to abstain
        result = abstain_result(
            f"Local VLM backend {engine.name} failed: {exc}",
            provider=engine.name,
            model=engine.model_id,
        )
        result["latencyMs"] = round((time.perf_counter() - started) * 1000.0, 1)
        return result
    parsed = parse_review(raw)
    if parsed is None:
        result = abstain_result(
            "Local VLM output failed JSON schema validation.",
            provider=engine.name,
            model=engine.model_id,
        )
        result["raw"] = (raw or "")[:500]
        result["latencyMs"] = round((time.perf_counter() - started) * 1000.0, 1)
        return result
    parsed["provider"] = engine.name
    parsed["model"] = engine.model_id
    parsed["inclusiveMobility"] = INCLUSIVE_MOBILITY_CITATION
    parsed["forRouteDecision"] = FOR_ROUTE_DECISION
    parsed["latencyMs"] = round((time.perf_counter() - started) * 1000.0, 1)
    return parsed


def mlx_available() -> bool:
    try:
        import mlx  # noqa: F401
        import mlx_vlm  # noqa: F401

        return True
    except ImportError:
        return False


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="AccessCity local multimodal crop reviewer")
    parser.add_argument("--download", action="store_true", help="Download the primary MLX model into the cache")
    parser.add_argument("--smoke", action="store_true", help="Run one crop review (mlx if available, else stub)")
    parser.add_argument("--backend", default=None, help="auto, mlx, ollama, or stub")
    parser.add_argument("--model", default=None, help="HF repo id or Ollama tag")
    parser.add_argument("--image", default=None, help="Path to a crop JPEG")
    parser.add_argument("--osm-kerb", default=None, help="Optional OSM kerb tag for the prompt")
    args = parser.parse_args(argv)

    if args.download:
        path = download_model(args.model)
        print(json.dumps({"downloaded": str(path), "model": resolve_model_id(args.model)}, indent=2))
        return 0

    if args.smoke:
        image_path = Path(args.image) if args.image else FIXTURE_JPEG
        if not image_path.is_file():
            print(json.dumps({"error": f"missing fixture {image_path}"}), flush=True)
            return 2
        osm = {"kerb": args.osm_kerb} if args.osm_kerb else None
        backend = make_backend(args.backend, model_id=args.model)
        result = review_crop(
            [{"path": str(image_path)}],
            osm=osm,
            backend=backend,
            model_id=args.model,
        )
        print(json.dumps(result, indent=2, ensure_ascii=False))
        return 0 if result.get("forRouteDecision") is False else 1

    parser.print_help()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

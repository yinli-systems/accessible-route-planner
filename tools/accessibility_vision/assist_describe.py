#!/usr/bin/env python3
"""Traveller-facing scene / OCR assist. Separate from crop review.

Crop review stays in ``local_vlm.review_crop`` / ``POST /v1/local-vlm/review``.
This module never writes overlays and never returns ``{ramp, tactile, F1}``.
"""
from __future__ import annotations

import json
from pathlib import Path
from typing import Any

from local_vlm import (
    FOR_ROUTE_DECISION,
    PRIMARY_MLX_MODEL,
    VlmBackend,
    decode_image_input,
    _extract_json,
)

HERE = Path(__file__).resolve().parent
PROMPTS_DIR = HERE / "prompts"
ASSIST_MODES = ("scene", "ocr", "obstacle")
CROP_KEYS = ("ramp", "tactile", "F1", "f1", "surface", "grounding")

STUB_SCENE = {
    "mode": "scene",
    "utterance": "Door on your right, about three steps. Sign reads Way Out.",
    "clock": "1 o'clock",
    "ocr": ["WAY OUT"],
    "hazard": None,
    "confidence": 0.5,
    "abstain": False,
}


def load_prompt(mode: str) -> str:
    name = {
        "scene": "assist_scene.txt",
        "ocr": "assist_ocr.txt",
        "obstacle": "assist_obstacle.txt",
    }.get(mode, "assist_scene.txt")
    path = PROMPTS_DIR / name
    if path.is_file():
        return path.read_text(encoding="utf-8").strip()
    return (
        "Describe what is in front of a blind traveller. "
        "JSON: utterance, clock, ocr, hazard, abstain, forRouteDecision false. "
        "No ramp/tactile/F1. Distances in steps. GuideDog S1/S2/S3."
    )


def _abstain(mode: str, utterance: str, *, confidence: float = 0.0) -> dict[str, Any]:
    return {
        "mode": mode,
        "utterance": utterance,
        "clock": None,
        "ocr": [],
        "hazard": None,
        "confidence": confidence,
        "abstain": True,
        "forRouteDecision": FOR_ROUTE_DECISION,
        "model": PRIMARY_MLX_MODEL,
        "writesOverlays": False,
        "notCropReview": True,
    }


def parse_describe(raw: Any, mode: str = "scene") -> dict[str, Any] | None:
    """Assist schema. Crop-shaped JSON without utterance is a parse failure."""
    if isinstance(raw, str):
        try:
            raw = json.loads(_extract_json(raw))
        except json.JSONDecodeError:
            return None
    if not isinstance(raw, dict):
        return None
    utterance = raw.get("utterance")
    if not isinstance(utterance, str) or not utterance.strip():
        return None
    clock = raw.get("clock")
    if clock in ("", "null"):
        clock = None
    if clock is not None and not isinstance(clock, str):
        return None
    ocr = raw.get("ocr") or []
    if not isinstance(ocr, list):
        return None
    ocr_text = [str(item).strip() for item in ocr if str(item).strip()][:12]
    hazard = raw.get("hazard")
    if hazard in ("", "null"):
        hazard = None
    if hazard is not None and not isinstance(hazard, str):
        return None
    try:
        confidence = float(raw.get("confidence") if raw.get("confidence") is not None else 0.0)
    except (TypeError, ValueError):
        return None
    if confidence < 0.0 or confidence > 1.0:
        return None
    out_mode = str(raw.get("mode") or mode).strip().lower()
    if out_mode not in ASSIST_MODES:
        out_mode = mode if mode in ASSIST_MODES else "scene"
    return {
        "mode": out_mode,
        "utterance": utterance.strip()[:800],
        "clock": clock.strip()[:32] if isinstance(clock, str) else None,
        "ocr": ocr_text,
        "hazard": hazard.strip()[:200] if isinstance(hazard, str) else None,
        "confidence": confidence,
        "abstain": bool(raw.get("abstain")),
        "forRouteDecision": FOR_ROUTE_DECISION,
    }


def strip_crop_fields(payload: dict[str, Any]) -> dict[str, Any]:
    cleaned = dict(payload)
    for key in CROP_KEYS:
        cleaned.pop(key, None)
    cleaned["forRouteDecision"] = FOR_ROUTE_DECISION
    cleaned["writesOverlays"] = False
    cleaned["notCropReview"] = True
    return cleaned


def describe_scene(
    photos: list[dict[str, Any] | str | bytes],
    *,
    mode: str = "scene",
    heading: float | None = None,
    current_step: str | None = None,
    extra: str | None = None,
    backend: VlmBackend,
) -> dict[str, Any]:
    mode = mode if mode in ASSIST_MODES else "scene"
    images: list[bytes] = []
    for photo in photos:
        blob = decode_image_input(photo)
        if blob:
            images.append(blob)
    if not images:
        return _abstain(
            mode,
            "I cannot see a photo. Point the camera and try again.",
        )

    if getattr(backend, "name", "") == "stub":
        stub = dict(STUB_SCENE)
        if mode == "ocr":
            stub = {
                "mode": "ocr",
                "utterance": "Sign reads Way Out.",
                "clock": None,
                "ocr": ["WAY OUT"],
                "hazard": None,
                "confidence": 0.55,
                "abstain": False,
            }
        result = strip_crop_fields({**stub, "forRouteDecision": FOR_ROUTE_DECISION})
        result["model"] = getattr(backend, "model_id", "stub")
        return result

    prompt = load_prompt(mode)
    extras: list[str] = []
    if heading is not None:
        extras.append(f"Traveller heading degrees: {heading:.0f}. 12 o'clock is ahead.")
    if current_step:
        extras.append(f"Current route step (do not change the route): {current_step.strip()[:240]}")
    if extra:
        extras.append(extra.strip()[:400])
    if extras:
        prompt = prompt + "\n\n" + "\n".join(extras)

    raw = backend.generate_text(prompt, images)
    parsed = parse_describe(raw, mode=mode)
    if parsed is None:
        return _abstain(
            mode,
            "I am not sure what is in front of you. Try again, or follow your cane and the spoken route.",
        )
    result = strip_crop_fields(parsed)
    result["model"] = getattr(backend, "model_id", PRIMARY_MLX_MODEL)
    return result

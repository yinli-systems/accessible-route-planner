#!/usr/bin/env python3
"""Fail-closed crop-VLM second stage for RampNet peaks.

Crops around heatmap peaks and emits a structured review proposal. Output is
review-queue only (``forRouteDecision: false``). Never writes RouteSafetyCost.
Abstain and malformed proposals do not become overlays.

Inclusive Mobility is cited as rubric text, not dumped as a PDF.
Slope is an interface plus TODO — this module does not invent OS Terrain /
EA LIDAR values.
"""
from __future__ import annotations

import base64
import json
import os
import re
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
Return JSON only. If the crop is ambiguous, set abstain=true.
"""
ALLOWED_RAMP = {"ramp", "no_ramp"}
CROP_HALF_PX = 176  # ~352 px crop at 4096×2048, similar to RampNet stage-1 height.


class SlopeProvider(Protocol):
    name: str

    def slope_percent(self, lon: float, lat: float) -> float | None:
        ...


@dataclass
class UnimplementedOsTerrainSlopeProvider:
    """OS Terrain 50 / Environment Agency LIDAR DSM — not wired.

    Do not invent slope. Callers must treat ``None`` as unknown.
    """

    name: str = "unimplemented_os_terrain_ea_lidar"

    def slope_percent(self, lon: float, lat: float) -> float | None:
        return None  # TODO: OS Terrain 50 / EA LIDAR DSM lookup.


def crop_equirect(image: Any, x_norm: float, y_norm: float, half_px: int = CROP_HALF_PX) -> Any:
    width, height = image.size
    cx = int(round(x_norm * width))
    cy = int(round(y_norm * height))
    left = cx - half_px
    right = cx + half_px
    upper = max(0, cy - half_px)
    lower = min(height, cy + half_px)
    if left >= 0 and right <= width:
        return image.crop((left, upper, right, lower))
    # Equirectangular wrap in longitude.
    from PIL import Image as PilImage

    canvas = PilImage.new("RGB", (2 * half_px, lower - upper))
    if left < 0:
        canvas.paste(image.crop((width + left, upper, width, lower)), (0, 0))
        canvas.paste(image.crop((0, upper, right, lower)), (-left, 0))
    else:
        overflow = right - width
        canvas.paste(image.crop((left, upper, width, lower)), (0, 0))
        canvas.paste(image.crop((0, upper, overflow, lower)), (width - left, 0))
    return canvas


def snap_osm_tags(
    lon: float,
    lat: float,
    nodes: list[dict[str, Any]] | None,
    radius_m: float = 25.0,
) -> dict[str, Any] | None:
    if not nodes:
        return None
    best = None
    best_d = radius_m
    for node in nodes:
        nlon = float(node.get("lon") or node.get("lng") or 0.0)
        nlat = float(node.get("lat") or 0.0)
        dlat = (nlat - lat) * 111320.0
        dlon = (nlon - lon) * 111320.0 * max(0.01, __import__("math").cos(__import__("math").radians(lat)))
        dist = (dlat * dlat + dlon * dlon) ** 0.5
        if dist <= best_d:
            best_d = dist
            best = node
    if best is None:
        return None
    tags = dict(best.get("tags") or {})
    return {
        "osmId": best.get("id"),
        "distanceM": best_d,
        "kerb": tags.get("kerb"),
        "tactile_paving": tags.get("tactile_paving"),
        "crossing": tags.get("crossing") or tags.get("highway"),
        "surface": tags.get("surface"),
        "tags": tags,
    }


def build_prompt(osm: dict[str, Any] | None, slope_pct: float | None) -> str:
    osm_text = json.dumps(osm or {"snapped": False}, ensure_ascii=False)
    slope_text = (
        f"{slope_pct:.1f} percent from a real DSM"
        if slope_pct is not None
        else "unknown (OS Terrain / EA LIDAR not wired; do not invent)"
    )
    return f"""{INCLUSIVE_MOBILITY_RUBRIC}

Citation: {INCLUSIVE_MOBILITY_CITATION}

Nearby OSM tags (may be missing): {osm_text}
Slope: {slope_text}

Return JSON with this exact shape:
{{"ramp":"ramp"|"no_ramp"|null,"tactile":true|false|null,"surface":string|null,"obstacle":true|false|null,"confidence":0.0,"abstain":true|false}}

Rules:
- Review candidate only. forRouteDecision is always false (do not set it true).
- Do not recommend a route or an edge cost.
- If unsure, abstain=true.
"""


def parse_proposal(raw: Any) -> dict[str, Any] | None:
    """Drop malformed / abstain-invalid payloads. Never invent a metric."""
    if isinstance(raw, str):
        try:
            raw = json.loads(_extract_json(raw))
        except json.JSONDecodeError:
            return None
    if not isinstance(raw, dict):
        return None
    abstain = bool(raw.get("abstain"))
    ramp = raw.get("ramp")
    if ramp in ("", "null"):
        ramp = None
    if ramp is not None and ramp not in ALLOWED_RAMP:
        return None
    try:
        confidence = float(raw.get("confidence") if raw.get("confidence") is not None else 0.0)
    except (TypeError, ValueError):
        return None
    if confidence < 0.0 or confidence > 1.0:
        return None
    tactile = raw.get("tactile")
    if tactile not in (True, False, None):
        return None
    obstacle = raw.get("obstacle")
    if obstacle not in (True, False, None):
        return None
    surface = raw.get("surface")
    if surface is not None:
        if not isinstance(surface, str) or not surface.strip():
            return None
        surface = surface.strip()[:64]
    explanation = raw.get("explanation")
    if explanation is None:
        explanation = ""
    elif not isinstance(explanation, str):
        return None
    else:
        explanation = explanation.strip()[:800]
    return {
        "ramp": ramp,
        "tactile": tactile,
        "surface": surface,
        "obstacle": obstacle,
        "confidence": confidence,
        "abstain": abstain,
        "explanation": explanation,
        "forRouteDecision": FOR_ROUTE_DECISION,
    }


def _extract_json(text: str) -> str:
    text = text.strip()
    if text.startswith("```"):
        text = re.sub(r"^```(?:json)?", "", text).removesuffix("```").strip()
    match = re.search(r"\{.*\}", text, flags=re.S)
    return match.group(0) if match else text


def proposal_to_overlay(proposal: dict[str, Any] | None, *, human_accepted: bool = False) -> dict[str, Any] | None:
    """Python mirror of CropVlmProposal.ToOverlay. Abstain/malformed -> None."""
    parsed = parse_proposal(proposal)
    if parsed is None or parsed["abstain"]:
        return None
    if parsed["ramp"] is None and parsed["obstacle"] is None and parsed["tactile"] is None and parsed["surface"] is None:
        return None
    kind = "obstacle" if parsed["obstacle"] is True else "curb_ramp" if parsed["ramp"] is not None else "surface"
    overlay = {
        "kind": kind,
        "hasCurbRamp": True if parsed["ramp"] == "ramp" else False if parsed["ramp"] == "no_ramp" else None,
        "hasBarrier": parsed["obstacle"],
        "hasTactilePaving": parsed["tactile"],
        "surfaceType": parsed["surface"],
        "promotionState": "accepted" if human_accepted else "pending",
        "confidence": parsed["confidence"],
        "requiresSecondReview": not human_accepted,
        "forRouteDecision": FOR_ROUTE_DECISION,
        "canAffectRouteCost": False,
    }
    if not human_accepted:
        overlay["canAffectRouteCost"] = False
    else:
        overlay["canAffectRouteCost"] = overlay["confidence"] >= 0.55
    return overlay


def stub_vlm(_prompt: str, osm: dict[str, Any] | None) -> dict[str, Any]:
    """Deterministic local stub. Prefers abstain unless OSM kerb is explicit."""
    kerb = (osm or {}).get("kerb")
    if kerb in {"lowered", "flush"}:
        tactile = (osm or {}).get("tactile_paving")
        return {
            "ramp": "ramp",
            "tactile": True if tactile == "yes" else False if tactile == "no" else None,
            "surface": (osm or {}).get("surface"),
            "obstacle": False,
            "confidence": 0.42,
            "abstain": False,
            "forRouteDecision": FOR_ROUTE_DECISION,
            "provider": "stub",
            "explanation": "Stub: OSM kerb is lowered/flush. Pixel VLM not loaded.",
        }
    return {
        "ramp": None,
        "tactile": None,
        "surface": None,
        "obstacle": None,
        "confidence": 0.0,
        "abstain": True,
        "forRouteDecision": FOR_ROUTE_DECISION,
        "provider": "stub",
        "explanation": "Stub: crop is ambiguous without an explicit OSM kerb tag.",
    }


def call_openai_compatible(prompt: str, image_data_url: str | None, endpoint: str, api_key: str, model: str) -> dict[str, Any] | None:
    payload = {
        "model": model,
        "temperature": 0,
        "response_format": {"type": "json_object"},
        "messages": [
            {
                "role": "system",
                "content": "You extract sidewalk accessibility candidates. JSON only. Never set forRouteDecision true.",
            },
            {
                "role": "user",
                "content": (
                    [{"type": "text", "text": prompt}]
                    + (
                        [{"type": "image_url", "image_url": {"url": image_data_url, "detail": "low"}}]
                        if image_data_url
                        else []
                    )
                ),
            },
        ],
    }
    request = urllib.request.Request(
        endpoint.rstrip("/") + "/chat/completions",
        data=json.dumps(payload).encode("utf-8"),
        headers={
            "Content-Type": "application/json",
            "Authorization": f"Bearer {api_key}",
        },
        method="POST",
    )
    try:
        with urllib.request.urlopen(request, timeout=30) as response:
            body = json.loads(response.read().decode("utf-8"))
    except (urllib.error.URLError, TimeoutError, json.JSONDecodeError):
        return None
    try:
        content = body["choices"][0]["message"]["content"]
    except (KeyError, IndexError, TypeError):
        return None
    return parse_proposal(content)


def call_local_vlm_review(
    osm: dict[str, Any] | None,
    image_data_url: str | None,
    slope_pct: float | None,
    endpoint: str,
) -> dict[str, Any] | None:
    """POST /v1/local-vlm/review. Cloud Gemini is not the Development default."""
    payload: dict[str, Any] = {
        "osmTags": osm,
        "slopePercent": slope_pct,
        "images": [],
    }
    if image_data_url:
        if image_data_url.startswith("data:"):
            payload["images"] = [{"url": image_data_url}]
        else:
            payload["images"] = [{"imageBase64": image_data_url}]
    request = urllib.request.Request(
        endpoint.rstrip("/") + "/v1/local-vlm/review",
        data=json.dumps(payload).encode("utf-8"),
        headers={"Content-Type": "application/json"},
        method="POST",
    )
    timeout = float(os.environ.get("ACCESSCITY_LOCAL_VLM_TIMEOUT") or 120)
    try:
        with urllib.request.urlopen(request, timeout=timeout) as response:
            body = json.loads(response.read().decode("utf-8"))
    except (urllib.error.URLError, TimeoutError, json.JSONDecodeError):
        return None
    return parse_proposal(body)


def infer_crop_proposal(
    prompt: str,
    osm: dict[str, Any] | None,
    image_data_url: str | None = None,
    slope_pct: float | None = None,
) -> dict[str, Any]:
    local_endpoint = (os.environ.get("ACCESSCITY_LOCAL_VLM_ENDPOINT") or "").strip()
    if not local_endpoint and (os.environ.get("ACCESSCITY_LOCAL_VLM") or "").strip() in {"1", "true", "yes"}:
        local_endpoint = "http://127.0.0.1:8096"
    if local_endpoint:
        parsed = call_local_vlm_review(osm, image_data_url, slope_pct, local_endpoint)
        if parsed:
            parsed["provider"] = parsed.get("provider") or "local-vlm"
            return parsed
    in_process = (os.environ.get("ACCESSCITY_LOCAL_VLM_BACKEND") or "").strip().lower()
    if in_process in {"mlx", "mlx-vlm", "ollama", "stub"}:
        try:
            from local_vlm import review_crop

            reviewed = review_crop(
                [{"url": image_data_url}] if image_data_url else [],
                osm=osm,
                slope_percent=slope_pct,
            )
            parsed = parse_proposal(reviewed)
            if parsed:
                parsed["provider"] = reviewed.get("provider") or in_process
                parsed["explanation"] = reviewed.get("explanation") or parsed.get("explanation") or ""
                return parsed
        except Exception:
            pass
    endpoint = (os.environ.get("ACCESSCITY_VLM_ENDPOINT") or os.environ.get("OPENAI_BASE_URL") or "").strip()
    openai_key = (os.environ.get("OPENAI_API_KEY") or "").strip()
    gemini_key = (os.environ.get("GEMINI_API_KEY") or os.environ.get("GOOGLE_API_KEY") or "").strip()
    if endpoint and openai_key:
        parsed = call_openai_compatible(
            prompt,
            image_data_url,
            endpoint,
            openai_key,
            os.environ.get("ACCESSCITY_VLM_MODEL") or "gpt-4o-mini",
        )
        if parsed:
            parsed["provider"] = "openai-compatible"
            return parsed
    if openai_key and not endpoint:
        parsed = call_openai_compatible(
            prompt,
            image_data_url,
            "https://api.openai.com/v1",
            openai_key,
            os.environ.get("OPENAI_MODEL") or "gpt-4o-mini",
        )
        if parsed:
            parsed["provider"] = "openai"
            return parsed
    if gemini_key:
        # Optional Gemini path uses the OpenAI-compatible stub interface when a
        # proxy endpoint is set. Without a proxy, abstain rather than invent.
        _ = gemini_key
    stub = stub_vlm(prompt, osm)
    stub["provider"] = stub.get("provider") or "stub"
    return stub


def review_item_from_peak(
    pano_id: str,
    detection: dict[str, Any],
    osm: dict[str, Any] | None,
    slope_provider: SlopeProvider | None = None,
    lon: float | None = None,
    lat: float | None = None,
) -> dict[str, Any]:
    slope = None
    if slope_provider is not None and lon is not None and lat is not None:
        slope = slope_provider.slope_percent(lon, lat)
    prompt = build_prompt(osm, slope)
    image_data_url = None
    crop_b64 = detection.get("cropImageBase64") or detection.get("imageBase64")
    if isinstance(crop_b64, str) and crop_b64.strip():
        image_data_url = crop_b64.strip()
        if not image_data_url.startswith("data:"):
            image_data_url = "data:image/jpeg;base64," + image_data_url
    else:
        crop_path = detection.get("cropPath") or detection.get("crop_path")
        if crop_path and Path(str(crop_path)).is_file():
            blob = Path(str(crop_path)).read_bytes()
            image_data_url = "data:image/jpeg;base64," + base64.b64encode(blob).decode("ascii")
    proposal = infer_crop_proposal(prompt, osm, image_data_url=image_data_url, slope_pct=slope)
    overlay = proposal_to_overlay(proposal, human_accepted=False)
    return {
        "panoId": pano_id,
        "detection": detection,
        "osm": osm,
        "slopePercent": slope,
        "slopeProvider": getattr(slope_provider, "name", None),
        "inclusiveMobility": INCLUSIVE_MOBILITY_CITATION,
        "proposal": proposal,
        "overlay": overlay,
        "forRouteDecision": FOR_ROUTE_DECISION,
        "humanAccepted": False,
    }


def write_review_queue(path: Path, items: list[dict[str, Any]]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    payload = {
        "schemaVersion": "accesscity-crop-vlm-review.v1",
        "forRouteDecision": FOR_ROUTE_DECISION,
        "note": "Crop VLM proposals never write RouteSafetyCost. Human accept only.",
        "inclusiveMobility": INCLUSIVE_MOBILITY_CITATION,
        "items": items,
    }
    path.write_text(json.dumps(payload, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

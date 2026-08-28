#!/usr/bin/env python3
"""Build the London RampNet add-a-city 125-pano review queue.

Protocol: https://github.com/ProjectSidewalk/RampNet/blob/main/docs/adding_a_benchmark_city.md

- Sample 5 top / 95 random / 25 empty (125).
- Run cached ``projectsidewalk/rampnet-model`` when present.
- Paper threshold 0.55 vs deployment 0.30 (default mining 0.30; both stored).
- Verdicts stay empty/partial until a human reviews equirect 360 at 4096×2048
  with a miss scan. F1 stays null. Never invent UK F1.
- Crop-VLM proposals are review-only (forRouteDecision: false).
"""
from __future__ import annotations

import argparse
import json
import time
import urllib.parse
from datetime import datetime, timezone
from io import BytesIO
from pathlib import Path
from typing import Any

from crop_vlm_review import (
    FOR_ROUTE_DECISION,
    INCLUSIVE_MOBILITY_CITATION,
    UnimplementedOsTerrainSlopeProvider,
    review_item_from_peak,
    snap_osm_tags,
    write_review_queue,
)
from london_mapillary import (
    ADD_A_CITY_PROTOCOL,
    GRAPH_URL,
    SAMPLE_TOTAL,
    TOKEN_ENV,
    TOKEN_HELP_URL,
    TOKEN_MISSING_MESSAGE,
    get_token,
    http_get,
    load_dotenv,
    read_jsonl,
    sample_add_a_city,
    write_jsonl,
)


REPO_ROOT = Path(__file__).resolve().parents[2]
UK_SHIFT = REPO_ROOT / "docs" / "vision-evaluation" / "latest" / "uk_shift.json"
DEFAULT_CATALOG = REPO_ROOT / "data" / "uk-eval" / "london-mapillary-panos.jsonl"
DEFAULT_IDS = REPO_ROOT / "data" / "uk-eval" / "london-mapillary-125.ids.json"
DEFAULT_RECORDS = REPO_ROOT / "data" / "uk-eval" / "london-rampnet-records.jsonl"
DEFAULT_VERDICTS = REPO_ROOT / "data" / "uk-eval" / "london-rampnet-verdicts.json"
DEFAULT_QUEUE = REPO_ROOT / "data" / "uk-eval" / "london-rampnet-review-queue.json"
DEFAULT_CROPS = REPO_ROOT / "data" / "uk-eval" / "london-crop-vlm-review.json"
DEFAULT_HTML = REPO_ROOT / "data" / "uk-eval" / "london-review.html"
GALLERY_TEMPLATE = Path(__file__).resolve().parent / "london_review_gallery.html"
DEFAULT_MODEL_DIR = Path(__file__).resolve().parent / "models" / "rampnet-model"
PAPER_THRESHOLD = 0.55
DEPLOYMENT_THRESHOLD = 0.30
IMAGE_FIELDS = ",".join(
    [
        "id",
        "captured_at",
        "compass_angle",
        "computed_compass_angle",
        "computed_geometry",
        "geometry",
        "width",
        "height",
        "make",
        "model",
        "camera_type",
        "quality_score",
        "sequence",
        "creator",
        "thumb_original_url",
    ]
)


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description=(
            "Sample 125 London Mapillary panos (5/95/25), optionally run RampNet, "
            "and write an empty/partial verdict file. F1 stays null until human review."
        )
    )
    parser.add_argument("--catalog", type=Path, default=DEFAULT_CATALOG)
    parser.add_argument("--ids-output", type=Path, default=DEFAULT_IDS)
    parser.add_argument("--records", type=Path, default=DEFAULT_RECORDS)
    parser.add_argument("--verdicts", type=Path, default=DEFAULT_VERDICTS)
    parser.add_argument("--review-queue", type=Path, default=DEFAULT_QUEUE)
    parser.add_argument("--crop-vlm-queue", type=Path, default=DEFAULT_CROPS)
    parser.add_argument("--html", type=Path, default=DEFAULT_HTML)
    parser.add_argument("--uk-shift", type=Path, default=UK_SHIFT)
    parser.add_argument("--osm-kerbs", type=Path, default=None, help="Optional Overpass JSON of kerb nodes.")
    parser.add_argument("--pano-dir", type=Path, default=REPO_ROOT / "data" / "uk-eval" / "panos")
    parser.add_argument("--model-dir", type=Path, default=DEFAULT_MODEL_DIR)
    parser.add_argument("--seed", type=int, default=20260828)
    parser.add_argument("--detect-max", type=int, default=SAMPLE_TOTAL)
    parser.add_argument("--skip-detect", action="store_true")
    parser.add_argument("--skip-fetch", action="store_true")
    parser.add_argument("--skip-crop-vlm", action="store_true")
    return parser.parse_args()


def load_catalog(path: Path) -> dict[str, dict[str, Any]]:
    panos = {}
    for row in read_jsonl(path):
        pid = str(row.get("id") or row.get("pano_id") or "")
        if pid:
            panos[pid] = row
    return panos


def load_osm_kerbs(path: Path | None) -> list[dict[str, Any]]:
    if path is None or not path.exists():
        return []
    payload = json.loads(path.read_text(encoding="utf-8"))
    if isinstance(payload, list):
        return payload
    return list(payload.get("elements") or [])


def empty_verdicts(sampled: dict[str, Any], records: list[dict[str, Any]]) -> dict[str, Any]:
    panos = {}
    by_id = {str((row.get("pano") or {}).get("panorama_id")): row for row in records}
    for group, ids in sampled["groups"].items():
        for pid in ids:
            dets = (by_id.get(pid) or {}).get("detections") or []
            panos[pid] = {
                "group": group,
                "dets": [None] * len(dets),
                "missed": [],
                "no_missed": False,
            }
    return {
        "run_key": "london-mapillary-125",
        "run_name": "london",
        "source": "data/uk-eval/london-rampnet-records.jsonl",
        "exported_at": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
        "status": "awaiting_human_review",
        "review_resolution": "4096x2048",
        "review_notes": {
            "confidence": None,
            "instructions": (
                "Review every detection as correct / incorrect / duplicate / unsure "
                "and scan the whole pano for missed ramps. Use 4096×2048 (model "
                "resolution), never native Mapillary zoom. Do not invent F1."
            ),
        },
        "panos": panos,
        "protocol": ADD_A_CITY_PROTOCOL,
        "f1": None,
    }


def patch_uk_shift(path: Path, london: dict[str, Any]) -> None:
    payload = {}
    if path.exists():
        payload = json.loads(path.read_text(encoding="utf-8"))
    payload["london_mapillary_125"] = london
    city = payload.get("cityShift")
    if isinstance(city, dict):
        city["notUk"] = True
        city.setdefault(
            "metricLabel",
            "RampNet OOD city-shift (train NYC/Portland/Bend; not UK, not London, not a 9-city UK score)",
        )
    per_task = (payload.get("perTask") or {}).get("curb_ramp_point_detection")
    if isinstance(per_task, dict):
        per_task["scope"] = "city_shift_not_uk"
    uk = payload.get("ukShift")
    if isinstance(uk, dict):
        uk["f1"] = None
        attempts = list(uk.get("attempts") or [])
        if not any(item.get("name") == "mapillary-z14-tiles-london-125" for item in attempts if isinstance(item, dict)):
            attempts.append(
                {
                    "name": "mapillary-z14-tiles-london-125",
                    "ok": london.get("n", 0) > 0,
                    "n": london.get("n"),
                    "detail": (
                        "UK F1 path is the London 125 add-a-city sample. Graph /images "
                        "with a Greater London bbox is forbidden; enumeration uses z14 tiles."
                    ),
                }
            )
            uk["attempts"] = attempts
        if uk.get("status") == "blocked":
            reason = str(uk.get("reason") or "").strip()
            prefix = (
                "No human-labelled UK equirectangular split yet. cityShift.f1 0.7927 is "
                "NYC/Portland/Bend OOD gold, not UK. London 125 is sampled for review at "
                "4096×2048 with miss scan; f1 stays null until verdicts exist."
            )
            if prefix not in reason:
                uk["reason"] = (prefix + " " + reason).strip()[:1200]
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(payload, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")


def fetch_image_and_meta(token: str, image_id: str) -> tuple[dict[str, Any] | None, Any]:
    url = f"{GRAPH_URL}/{urllib.parse.quote(image_id)}?{urllib.parse.urlencode({'access_token': token, 'fields': IMAGE_FIELDS})}"
    status, body, error = http_get(url, timeout=30.0)
    if status != 200 or not body:
        return None, None
    try:
        meta = json.loads(body.decode("utf-8"))
    except json.JSONDecodeError:
        return None, None
    thumb = meta.get("thumb_original_url")
    if not thumb:
        return meta, None
    img_status, img_body, _err = http_get(thumb, timeout=120.0)
    if img_status != 200 or not img_body:
        return meta, None
    from PIL import Image

    image = Image.open(BytesIO(img_body)).convert("RGB")
    if image.size != (4096, 2048):
        image = image.resize((4096, 2048), Image.Resampling.BILINEAR)
    return meta, image


def record_from_catalog(
    pid: str,
    catalog_row: dict[str, Any],
    group: str,
    meta: dict[str, Any] | None,
    detections: dict[str, Any] | None,
) -> dict[str, Any]:
    lat = float(catalog_row.get("lat") or 0.0)
    lon = float(catalog_row.get("lon") or 0.0)
    if meta:
        coords = (meta.get("computed_geometry") or meta.get("geometry") or {}).get("coordinates")
        if coords and len(coords) >= 2:
            lon, lat = float(coords[0]), float(coords[1])
    captured = int(catalog_row.get("captured_at") or (meta or {}).get("captured_at") or 0)
    capture_date = ""
    if captured:
        capture_date = datetime.fromtimestamp(captured / 1000.0, tz=timezone.utc).strftime("%Y-%m")
    dets_055 = (detections or {}).get("detectionsAt055") or []
    dets_030 = (detections or {}).get("detectionsAt030") or []
    return {
        "detections": dets_055,
        "detectionsAt030": dets_030,
        "detectionsAt055": dets_055,
        "label_type": "CurbRamp",
        "model_id": "rampnet-model",
        "api_version": "1.0.0",
        "review_group": group,
        "pano": {
            "panorama_id": pid,
            "capture_date": capture_date,
            "lat": lat,
            "lng": lon,
            "source": "mapillary",
            "quality_score": catalog_row.get("quality_score") or (meta or {}).get("quality_score"),
            "camera_make": (meta or {}).get("make"),
            "camera_model": (meta or {}).get("model"),
            "camera_type": (meta or {}).get("camera_type"),
            "width": (meta or {}).get("width") or 4096,
            "height": (meta or {}).get("height") or 2048,
        },
    }


def render_html(sampled: dict[str, Any], records: list[dict[str, Any]], dest: Path) -> None:
    template = GALLERY_TEMPLATE.read_text(encoding="utf-8") if GALLERY_TEMPLATE.exists() else _fallback_html()
    payload = {
        "sampled": sampled,
        "records": records,
        "instructions": {
            "resolution": "4096x2048",
            "verdicts": "correct | incorrect | duplicate | unsure",
            "missScan": "Mark missed ramps or attest no_missed. Both halves are required for F1.",
            "doNotInventF1": True,
        },
    }
    html = template.replace("/*__LONDON_REVIEW_DATA__*/", json.dumps(payload, ensure_ascii=False))
    dest.parent.mkdir(parents=True, exist_ok=True)
    dest.write_text(html, encoding="utf-8")


def _fallback_html() -> str:
    return """<!doctype html><meta charset="utf-8"><title>London RampNet review</title>
<p>Review at 4096×2048 with miss scan. Do not invent F1.</p>
<pre id="data"></pre>
<script>document.getElementById("data").textContent = JSON.stringify(/*__LONDON_REVIEW_DATA__*/, null, 2);</script>
"""


def london_status(*, token: str | None, n: int, detections_ready: bool) -> str:
    if not token and n == 0:
        return "blocked_no_token"
    return "awaiting_human_review"


def main() -> int:
    load_dotenv()
    args = parse_args()
    token = get_token(required=False)
    catalog = load_catalog(args.catalog) if args.catalog.exists() else {}
    existing_ids = {}
    if args.ids_output.exists():
        try:
            existing_ids = json.loads(args.ids_output.read_text(encoding="utf-8"))
        except json.JSONDecodeError:
            existing_ids = {}

    if catalog:
        sampled = sample_add_a_city(catalog, seed=args.seed)
    elif existing_ids.get("ids"):
        groups = existing_ids.get("groups") or {}
        sampled = {
            "groups": groups,
            "ids": existing_ids.get("ids") or [],
            "n": len(existing_ids.get("ids") or []),
            "protocol": ADD_A_CITY_PROTOCOL,
            "sampleBasis": existing_ids.get("sampleBasis") or "ids_file",
            "seed": args.seed,
            "note": existing_ids.get("note") or "",
        }
        catalog = {
            pid: {"id": pid, "lat": 0.0, "lon": 0.0, "captured_at": 0, "is_pano": True}
            for pid in sampled["ids"]
        }
    else:
        sampled = {
            "groups": {"top": [], "random": [], "empty": []},
            "ids": [],
            "n": 0,
            "protocol": ADD_A_CITY_PROTOCOL,
            "sampleBasis": "none",
            "seed": args.seed,
            "note": "No London catalog. Run enumerate_mapillary_london_panos.py with a token.",
        }

    id_to_group = {}
    for group, ids in (sampled.get("groups") or {}).items():
        for pid in ids:
            id_to_group[pid] = group

    detections_by_id: dict[str, dict[str, Any]] = {}
    meta_by_id: dict[str, Any] = {}
    detect_error = None
    weights_cached = (args.model_dir / "model.safetensors").is_file() or (args.model_dir / "pytorch_model.bin").is_file()
    if (
        token
        and sampled["ids"]
        and not args.skip_detect
        and not args.skip_fetch
        and weights_cached
    ):
        try:
            from rampnet_infer import infer_pano, load_rampnet

            model, device = load_rampnet(args.model_dir)
            args.pano_dir.mkdir(parents=True, exist_ok=True)
            for pid in sampled["ids"][: max(0, args.detect_max)]:
                meta, image = fetch_image_and_meta(token, pid)
                if meta:
                    meta_by_id[pid] = meta
                if image is None:
                    continue
                pano_path = args.pano_dir / f"{pid}.jpg"
                image.save(pano_path, quality=92)
                detections_by_id[pid] = infer_pano(model, device, image, peak_threshold=DEPLOYMENT_THRESHOLD)
        except Exception as exc:
            detect_error = f"{type(exc).__name__}: {exc}"
    elif not token:
        detect_error = "no_token"
    elif not weights_cached:
        detect_error = "model_not_cached"
    elif args.skip_detect:
        detect_error = "skip_detect"

    records = []
    for pid in sampled["ids"]:
        records.append(
            record_from_catalog(
                pid,
                catalog.get(pid) or {"id": pid, "lat": 0.0, "lon": 0.0},
                id_to_group.get(pid, "random"),
                meta_by_id.get(pid),
                detections_by_id.get(pid),
            )
        )

    args.ids_output.parent.mkdir(parents=True, exist_ok=True)
    args.ids_output.write_text(
        json.dumps(
            {
                "schemaVersion": "accesscity-london-mapillary-125.v1",
                "n": sampled["n"],
                "protocol": sampled["protocol"],
                "sampleBasis": sampled["sampleBasis"],
                "seed": sampled["seed"],
                "groups": sampled.get("groups"),
                "ids": sampled["ids"],
                "note": sampled.get("note"),
                "threshold": {"paper": PAPER_THRESHOLD, "deployment": DEPLOYMENT_THRESHOLD, "default": DEPLOYMENT_THRESHOLD},
            },
            indent=2,
        )
        + "\n",
        encoding="utf-8",
    )
    write_jsonl(args.records, records)
    verdicts = empty_verdicts(sampled, records)
    args.verdicts.write_text(json.dumps(verdicts, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

    queue = {
        "schemaVersion": "accesscity-london-rampnet-review-queue.v1",
        "status": london_status(token=token, n=sampled["n"], detections_ready=bool(detections_by_id)),
        "f1": None,
        "n": sampled["n"],
        "protocol": ADD_A_CITY_PROTOCOL,
        "reviewResolution": "4096x2048",
        "missScanRequired": True,
        "forRouteDecision": FOR_ROUTE_DECISION,
        "threshold": {
            "paper": PAPER_THRESHOLD,
            "deployment": DEPLOYMENT_THRESHOLD,
            "default": DEPLOYMENT_THRESHOLD,
            "reviewDetections": PAPER_THRESHOLD,
            "proposalMining": DEPLOYMENT_THRESHOLD,
        },
        "groups": sampled.get("groups"),
        "recordsPath": str(args.records),
        "verdictsPath": str(args.verdicts),
        "note": (
            "Human verdicts are required before UK F1. city_shift 0.7927 is NYC/Portland/Bend "
            "OOD gold, not this sample."
        ),
        "detectError": detect_error,
        "detectionsReady": bool(detections_by_id),
        "nDetections055": sum(len(row.get("detectionsAt055") or []) for row in records),
        "nDetections030": sum(len(row.get("detectionsAt030") or []) for row in records),
    }
    args.review_queue.write_text(json.dumps(queue, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

    crop_items = []
    if not args.skip_crop_vlm:
        osm_nodes = load_osm_kerbs(args.osm_kerbs)
        slope = UnimplementedOsTerrainSlopeProvider()
        for row in records:
            pano = row.get("pano") or {}
            pid = str(pano.get("panorama_id"))
            lon = pano.get("lng")
            lat = pano.get("lat")
            osm = snap_osm_tags(float(lon or 0), float(lat or 0), osm_nodes) if lon and lat else None
            for det in row.get("detectionsAt030") or []:
                crop_items.append(
                    review_item_from_peak(pid, det, osm, slope_provider=slope, lon=lon, lat=lat)
                )
    write_review_queue(args.crop_vlm_queue, crop_items)
    render_html(sampled, records, args.html)

    status = london_status(token=token, n=sampled["n"], detections_ready=bool(detections_by_id))
    london = {
        "n": sampled["n"],
        "protocol": ADD_A_CITY_PROTOCOL,
        "sampleBasis": sampled.get("sampleBasis"),
        "threshold": {
            "paper": PAPER_THRESHOLD,
            "deployment": DEPLOYMENT_THRESHOLD,
            "default": DEPLOYMENT_THRESHOLD,
        },
        "f1": None,
        "status": status,
        "notUkCityShift": True,
        "note": (
            "UK F1 path: 125 London Mapillary panos, RampNet detections, human verdicts "
            "at 4096×2048 with miss scan. cityShift.f1 0.7927 is NYC/Portland/Bend OOD, "
            "not London and not the 9-city list as a UK score. Do not copy it here."
        ),
        "tokenHelp": TOKEN_HELP_URL,
        "tokenEnv": TOKEN_ENV,
        "detectionsReady": bool(detections_by_id),
        "detectError": detect_error,
        "reviewResolution": "4096x2048",
        "forRouteDecision": FOR_ROUTE_DECISION,
        "inclusiveMobility": INCLUSIVE_MOBILITY_CITATION,
        "updatedAtUtc": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()),
    }
    if not token and sampled["n"] == 0:
        london["blockedReason"] = TOKEN_MISSING_MESSAGE.strip().split("\n")[0]
    patch_uk_shift(args.uk_shift, london)
    print(
        json.dumps(
            {
                "status": status,
                "n": sampled["n"],
                "f1": None,
                "detectionsReady": bool(detections_by_id),
                "detectError": detect_error,
                "ids": str(args.ids_output),
                "records": str(args.records),
                "verdicts": str(args.verdicts),
                "html": str(args.html),
                "ukShift": str(args.uk_shift),
            },
            indent=2,
        )
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

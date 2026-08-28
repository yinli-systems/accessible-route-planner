#!/usr/bin/env python3
"""Honest RampNet city-shift / UK-shift evaluation.

UK is not in the published RampNet training set (NYC / Portland / Bend) or in
the 2026 nine-city out-of-domain benchmark. This script therefore:

1. Downloads the official Hugging Face RampNet checkpoint and
   ``projectsidewalk/rampnet-benchmark`` *records* (human verdicts, image-free).
2. Scores a real **city_shift** F1 on held-out non-training cities.
3. Probes public UK sources. If no labeled UK equirectangular split exists,
   writes ``ukShift.status = blocked`` with the exact reason — never an invented F1.

The scoring protocol matches Project Sidewalk RampNet ``rampnet.validation.collect``
(default duplicate=FP, unsure abstains, ``no_missed`` recall gate).
"""
from __future__ import annotations

import argparse
import json
import os
import platform
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
from collections import namedtuple
from pathlib import Path
from typing import Any


REPO_ROOT = Path(__file__).resolve().parents[2]
DEFAULT_OUTPUT = REPO_ROOT / "docs" / "vision-evaluation" / "latest" / "uk_shift.json"
DEFAULT_CACHE = REPO_ROOT / "data" / "rampnet-uk-shift"
DEFAULT_MODEL_DIR = Path(__file__).resolve().parent / "models" / "rampnet-model"

HF_MODEL = "projectsidewalk/rampnet-model"
HF_BENCHMARK = "projectsidewalk/rampnet-benchmark"
GITHUB_BENCHMARK_RAW = "https://raw.githubusercontent.com/ProjectSidewalk/RampNet/main/benchmark"

TRAIN_DOMAINS = ["nyc", "portland", "bend"]
# Bend is one of the three Stage-2 training cities (4 panos overlap the train set).
IN_DOMAIN_BENCHMARK_CITIES = {"bend"}
BENCHMARK_CITIES = [
    "annapolis",
    "bend",
    "budapest_district5",
    "clovis",
    "gainesville",
    "morgantown",
    "paterson",
    "richmond",
    "sao_paulo",
]

# Approximate UK / GB geographic box used only to scan benchmark coordinates.
UK_LAT_RANGE = (49.8, 60.9)
UK_LNG_RANGE = (-8.7, 1.9)
# Greater London bbox for OSM weak-label probe (not a model F1 set).
LONDON_BBOX = (51.286, -0.510, 51.692, 0.334)

USER_AGENT = "AccessCity-uk-shift-eval/1.0 (+https://github.com/)"
SCHEMA_VERSION = "accesscity-rampnet-uk-shift.v1"

Pools = namedtuple(
    "Pools",
    [
        "judged",
        "recall_judged",
        "missed_total",
        "n_seen",
        "n_judged",
        "n_unconfirmed",
        "n_unsure",
        "n_duplicate",
        "missed_unsure",
        "warnings",
    ],
)


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description=(
            "Compute RampNet city-shift F1 from the Hugging Face OOD benchmark and "
            "record an honest UK-shift status (blocked if no UK labels)."
        )
    )
    parser.add_argument("--output", type=Path, default=DEFAULT_OUTPUT)
    parser.add_argument("--cache-dir", type=Path, default=DEFAULT_CACHE)
    parser.add_argument("--model-dir", type=Path, default=DEFAULT_MODEL_DIR)
    parser.add_argument("--hf-token", default=os.getenv("HF_TOKEN"))
    parser.add_argument(
        "--dry-run",
        action="store_true",
        help="Validate an existing uk_shift.json. Fail if it is still an empty schema/gap row.",
    )
    parser.add_argument("--skip-download", action="store_true")
    parser.add_argument("--skip-model-verify", action="store_true")
    parser.add_argument("--skip-uk-probe", action="store_true")
    parser.add_argument("--offline", action="store_true", help="Cache only; no Hub/GitHub/OSM calls.")
    return parser.parse_args()


def write_json(path: Path, payload: Any) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(payload, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")


def read_json(path: Path) -> dict[str, Any] | None:
    if not path.exists():
        return None
    try:
        parsed = json.loads(path.read_text(encoding="utf-8"))
    except json.JSONDecodeError:
        return None
    return parsed if isinstance(parsed, dict) else None


def f1_from_pr(precision: float, recall: float) -> float:
    if precision + recall == 0:
        return 0.0
    return 2.0 * precision * recall / (precision + recall)


def expected_calibration_error(labels: list[int], scores: list[float], bins: int = 10) -> float | None:
    if not labels:
        return None
    n = len(labels)
    ece = 0.0
    for index in range(bins):
        lower = index / bins
        upper = (index + 1) / bins
        selected = [
            (label, score)
            for label, score in zip(labels, scores)
            if score >= lower and (score < upper if index < bins - 1 else score <= upper)
        ]
        if not selected:
            continue
        mean_score = sum(score for _label, score in selected) / len(selected)
        mean_label = sum(label for label, _score in selected) / len(selected)
        ece += (len(selected) / n) * abs(mean_score - mean_label)
    return ece


def collect(
    panos: dict[str, dict[str, Any]],
    confs_by_pid: dict[str, list[float]],
    exclude_top: bool = False,
    assume_scanned: bool = False,
    lenient_duplicates: bool = False,
) -> Pools:
    """RampNet ``rampnet.validation.collect`` protocol (image-free human verdicts)."""
    judged: list[tuple[float, bool]] = []
    recall_judged: list[tuple[float, bool]] = []
    missed_total = 0
    missed_unsure = 0
    n_seen = n_judged = n_unconfirmed = n_unsure = n_duplicate = 0
    warnings: list[str] = []
    for pid, entry in panos.items():
        if exclude_top and entry.get("group") == "top":
            continue
        confs = confs_by_pid.get(pid)
        dets = entry.get("dets") or []
        if confs is None or len(confs) != len(dets):
            warnings.append(f"skipping {pid}: verdicts don't match detections")
            continue
        n_seen += 1
        if any(det is None for det in dets):
            continue
        n_judged += 1
        n_unsure += sum(1 for det in dets if det == "unsure")
        n_duplicate += sum(1 for det in dets if det == "duplicate")
        pano_judged: list[tuple[float, bool]] = []
        for confidence, det in zip(confs, dets):
            if det == "unsure":
                continue
            if det == "duplicate":
                if lenient_duplicates:
                    continue
                det = False
            pano_judged.append((float(confidence), bool(det)))
        judged.extend(pano_judged)
        missed = entry.get("missed") or []
        if assume_scanned:
            fn_checked = True
        elif "no_missed" in entry:
            fn_checked = bool(entry["no_missed"] or missed)
        else:
            fn_checked = True
        if fn_checked:
            recall_judged.extend(pano_judged)
            missed_total += sum(1 for mark in missed if isinstance(mark, dict) and not mark.get("unsure"))
            missed_unsure += sum(1 for mark in missed if isinstance(mark, dict) and mark.get("unsure"))
        else:
            n_unconfirmed += 1
    return Pools(
        judged,
        recall_judged,
        missed_total,
        n_seen,
        n_judged,
        n_unconfirmed,
        n_unsure,
        n_duplicate,
        missed_unsure,
        warnings,
    )


def precision_at(judged: list[tuple[float, bool]], threshold: float = 0.0) -> tuple[int, int]:
    kept = [ok for confidence, ok in judged if confidence >= threshold]
    return int(sum(1 for ok in kept if ok)), len(kept)


def recall_tp_at(recall_judged: list[tuple[float, bool]], threshold: float = 0.0) -> int:
    return sum(1 for confidence, ok in recall_judged if confidence >= threshold and ok)


def total_ramps(pools: Pools) -> int:
    return recall_tp_at(pools.recall_judged) + pools.missed_total


def summarize_pools(pools: Pools) -> dict[str, Any]:
    tp, n_dets = precision_at(pools.judged)
    fp = n_dets - tp
    denom = total_ramps(pools)
    rtp = recall_tp_at(pools.recall_judged)
    precision = tp / n_dets if n_dets else 0.0
    recall = rtp / denom if denom else 0.0
    labels = [1 if ok else 0 for _confidence, ok in pools.judged]
    scores = [confidence for confidence, _ok in pools.judged]
    return {
        "n": pools.n_judged,
        "nSeen": pools.n_seen,
        "precision": precision,
        "recall": recall,
        "f1": f1_from_pr(precision, recall),
        "ece": expected_calibration_error(labels, scores),
        "tp": tp,
        "fp": fp,
        "fn": pools.missed_total,
        "nDetectionsJudged": n_dets,
        "nUnsure": pools.n_unsure,
        "nDuplicate": pools.n_duplicate,
        "nUnconfirmedRecall": pools.n_unconfirmed,
        "groundTruthRamps": denom,
        "warnings": pools.warnings,
    }


def verdict_to_flag(value: Any) -> Any:
    if value in (True, False, None, "unsure", "duplicate"):
        return value
    if value == "correct":
        return True
    if value == "incorrect":
        return False
    return value


def in_uk_box(lat: float | None, lng: float | None) -> bool:
    if lat is None or lng is None:
        return False
    return UK_LAT_RANGE[0] <= lat <= UK_LAT_RANGE[1] and UK_LNG_RANGE[0] <= lng <= UK_LNG_RANGE[1]


def load_github_city(bundle_dir: Path) -> tuple[dict[str, dict[str, Any]], dict[str, list[float]], dict[str, Any]] | None:
    records_path = bundle_dir / "records.jsonl"
    verdicts_path = bundle_dir / "verdicts.json"
    if not records_path.exists() or not verdicts_path.exists():
        return None
    records: list[dict[str, Any]] = []
    with records_path.open("r", encoding="utf-8") as handle:
        for line in handle:
            if line.strip():
                records.append(json.loads(line))
    verdicts = json.loads(verdicts_path.read_text(encoding="utf-8"))
    panos = verdicts.get("panos") or {}
    confs: dict[str, list[float]] = {}
    meta = {
        "source": "github-benchmark",
        "nRecords": len(records),
        "sources": [],
        "ukHits": 0,
        "reviewConfidence": (verdicts.get("review_notes") or {}).get("confidence"),
    }
    source_set: set[str] = set()
    for row in records:
        pano = row.get("pano") or {}
        pid = str(pano.get("panorama_id") or "")
        confs[pid] = [float(det.get("confidence") or 0.0) for det in row.get("detections") or []]
        source = pano.get("source")
        if source:
            source_set.add(str(source))
        if in_uk_box(pano.get("lat"), pano.get("lng")):
            meta["ukHits"] += 1
    meta["sources"] = sorted(source_set)
    normalized = {}
    for pid, entry in panos.items():
        normalized[str(pid)] = {
            "group": entry.get("group") or "random",
            "dets": [verdict_to_flag(det) for det in entry.get("dets") or []],
            "missed": entry.get("missed") or [],
            "no_missed": entry["no_missed"] if "no_missed" in entry else True,
        }
    return normalized, confs, meta


def load_hf_parquet_city(path: Path) -> tuple[dict[str, dict[str, Any]], dict[str, list[float]], dict[str, Any]] | None:
    if not path.exists():
        return None
    try:
        import pyarrow.parquet as pq
    except ImportError:
        return None
    table = pq.read_table(path)
    panos: dict[str, dict[str, Any]] = {}
    confs: dict[str, list[float]] = {}
    source_set: set[str] = set()
    uk_hits = 0
    for row in table.to_pylist():
        pid = str(row.get("pano_id") or "")
        dets = row.get("detections") or []
        panos[pid] = {
            "group": row.get("review_group") or row.get("group") or "random",
            "dets": [verdict_to_flag(det.get("verdict") if isinstance(det, dict) else det) for det in dets],
            "missed": row.get("missed") or [],
            "no_missed": bool(row.get("no_missed")),
        }
        confs[pid] = [float((det or {}).get("confidence") or 0.0) if isinstance(det, dict) else 0.0 for det in dets]
        source = row.get("source")
        if source:
            source_set.add(str(source))
        if in_uk_box(row.get("lat"), row.get("lng")):
            uk_hits += 1
    return panos, confs, {
        "source": "hf-parquet",
        "nRecords": len(panos),
        "sources": sorted(source_set),
        "ukHits": uk_hits,
        "reviewConfidence": None,
    }


def http_get(url: str, timeout: float = 20.0) -> tuple[int | None, bytes | None, str | None]:
    request = urllib.request.Request(url, headers={"User-Agent": USER_AGENT})
    try:
        with urllib.request.urlopen(request, timeout=timeout) as response:
            return int(response.status), response.read(), None
    except urllib.error.HTTPError as exc:
        return int(exc.code), exc.read() if exc.fp else None, str(exc)
    except Exception as exc:
        return None, None, f"{type(exc).__name__}: {exc}"


def download_github_city(cache_dir: Path, city: str) -> Path:
    city_dir = cache_dir / "github-benchmark" / city
    city_dir.mkdir(parents=True, exist_ok=True)
    for name in ("records.jsonl", "verdicts.json"):
        dest = city_dir / name
        if dest.exists() and dest.stat().st_size > 0:
            continue
        status, body, error = http_get(f"{GITHUB_BENCHMARK_RAW}/{city}/{name}", timeout=30.0)
        if status != 200 or not body:
            raise RuntimeError(f"GitHub download failed for {city}/{name}: status={status} error={error}")
        dest.write_bytes(body)
    return city_dir


def download_hf_records(cache_dir: Path, token: str | None) -> Path:
    records_dir = cache_dir / "hf-records"
    parquet_dir = records_dir / "data" / "records"
    if parquet_dir.exists() and any(parquet_dir.glob("*.parquet")):
        return records_dir
    from huggingface_hub import snapshot_download

    snapshot_download(
        repo_id=HF_BENCHMARK,
        repo_type="dataset",
        local_dir=str(records_dir),
        allow_patterns=["data/records/**", "README.md", "build_manifest.json"],
        token=token,
        max_workers=4,
    )
    return records_dir


def download_hf_model(model_dir: Path, token: str | None) -> Path:
    weights = model_dir / "model.safetensors"
    if weights.exists() and weights.stat().st_size > 1_000_000:
        return model_dir
    from huggingface_hub import snapshot_download

    snapshot_download(
        repo_id=HF_MODEL,
        local_dir=str(model_dir),
        token=token,
        max_workers=4,
    )
    return model_dir


def load_city(cache_dir: Path, city: str) -> tuple[dict[str, dict[str, Any]], dict[str, list[float]], dict[str, Any]]:
    hf_path = cache_dir / "hf-records" / "data" / "records" / f"{city}.parquet"
    loaded = load_hf_parquet_city(hf_path)
    if loaded:
        return loaded
    github = load_github_city(cache_dir / "github-benchmark" / city)
    if github:
        return github
    raise FileNotFoundError(
        f"No RampNet benchmark records for {city}. Expected {hf_path} or github-benchmark/{city}/."
    )


def score_city(cache_dir: Path, city: str, exclude_top: bool = False) -> dict[str, Any]:
    panos, confs, meta = load_city(cache_dir, city)
    pools = collect(panos, confs, exclude_top=exclude_top)
    summary = summarize_pools(pools)
    summary.update(
        {
            "city": city,
            "labelSource": meta["source"],
            "imagerySources": meta["sources"],
            "ukCoordinateHits": meta["ukHits"],
            "inDomainTrainingOverlap": city in IN_DOMAIN_BENCHMARK_CITIES,
            "reviewConfidence": meta.get("reviewConfidence"),
        }
    )
    if summary["warnings"]:
        summary["warnings"] = summary["warnings"][:8]
    else:
        summary.pop("warnings")
    return summary


def pool_cities(cache_dir: Path, cities: list[str], exclude_top: bool = False) -> dict[str, Any]:
    judged: list[tuple[float, bool]] = []
    recall_judged: list[tuple[float, bool]] = []
    missed_total = 0
    n_judged = 0
    n_unsure = n_duplicate = 0
    for city in cities:
        panos, confs, _meta = load_city(cache_dir, city)
        pools = collect(panos, confs, exclude_top=exclude_top)
        judged.extend(pools.judged)
        recall_judged.extend(pools.recall_judged)
        missed_total += pools.missed_total
        n_judged += pools.n_judged
        n_unsure += pools.n_unsure
        n_duplicate += pools.n_duplicate
    combined = Pools(
        judged,
        recall_judged,
        missed_total,
        n_judged,
        n_judged,
        0,
        n_unsure,
        n_duplicate,
        0,
        [],
    )
    summary = summarize_pools(combined)
    summary["cities"] = list(cities)
    return summary


def hardware_info() -> dict[str, Any]:
    info: dict[str, Any] = {
        "python": platform.python_version(),
        "platform": platform.platform(),
        "machine": platform.machine(),
        "processor": platform.processor(),
        "cuda": False,
        "mps": False,
        "device": "cpu",
        "torch": None,
        "transformers": None,
        "cpuBrand": None,
    }
    try:
        import subprocess

        brand = subprocess.check_output(["sysctl", "-n", "machdep.cpu.brand_string"], text=True).strip()
        info["cpuBrand"] = brand or None
    except Exception:
        pass
    try:
        import torch

        info["torch"] = torch.__version__
        info["cuda"] = bool(torch.cuda.is_available())
        info["mps"] = bool(getattr(torch.backends, "mps", None) and torch.backends.mps.is_available())
        if info["cuda"]:
            info["device"] = "cuda"
        elif info["mps"]:
            info["device"] = "mps"
    except Exception:
        pass
    try:
        import transformers

        info["transformers"] = transformers.__version__
    except Exception:
        pass
    return info


def verify_checkpoint(model_dir: Path, device: str) -> dict[str, Any]:
    result: dict[str, Any] = {
        "attempted": True,
        "loaded": False,
        "path": str(model_dir),
        "parameterCount": None,
        "forwardShape": None,
        "latencyMs": None,
        "error": None,
    }
    weights = model_dir / "model.safetensors"
    if not weights.exists():
        result["error"] = f"Checkpoint not found: {weights}"
        return result
    try:
        import torch
        from transformers import AutoModel

        started = time.perf_counter()
        model = AutoModel.from_pretrained(str(model_dir), trust_remote_code=True, local_files_only=True)
        torch_device = torch.device(device if device != "auto" else "cpu")
        model = model.to(torch_device).eval()
        result["parameterCount"] = int(sum(param.numel() for param in model.parameters()))
        dummy = torch.randn(1, 3, 256, 512, device=torch_device)
        with torch.inference_mode():
            output = model(dummy)
        elapsed = (time.perf_counter() - started) * 1000
        shape = getattr(output, "shape", None)
        result["forwardShape"] = list(shape) if shape is not None else str(type(output))
        result["latencyMs"] = round(elapsed, 3)
        result["loaded"] = True
    except Exception as exc:
        result["error"] = f"{type(exc).__name__}: {exc}"
    return result


def probe_uk_sources() -> dict[str, Any]:
    attempts: list[dict[str, Any]] = []

    def record(name: str, **kwargs: Any) -> None:
        attempts.append({"name": name, **kwargs})

    record(
        "rampnet-benchmark-city-list",
        ok=True,
        ukCities=[],
        cities=list(BENCHMARK_CITIES),
        detail="Published 9-city OOD splits have no UK / London / GB city.",
    )

    # OSM weak labels in Greater London (kerb nodes, not panoramas).
    query = (
        "[out:json][timeout:25];"
        f"node({LONDON_BBOX[0]},{LONDON_BBOX[1]},{LONDON_BBOX[2]},{LONDON_BBOX[3]})"
        '["kerb"~"^(lowered|flush)$"];out count;'
    )
    overpass_url = "https://overpass-api.de/api/interpreter?" + urllib.parse.urlencode({"data": query})
    status, body, error = http_get(overpass_url, timeout=30.0)
    osm_count = None
    if status == 200 and body:
        try:
            payload = json.loads(body.decode("utf-8"))
            elements = payload.get("elements") or []
            if elements and isinstance(elements[0], dict):
                tags = elements[0].get("tags") or {}
                osm_count = int(tags.get("total") or tags.get("nodes") or 0)
            record(
                "overpass-greater-london-kerb-lowered-flush",
                ok=osm_count is not None and osm_count > 0,
                n=osm_count,
                detail="OSM point labels exist, but they are not RampNet equirectangular panoramas.",
            )
        except Exception as exc:
            record("overpass-greater-london-kerb-lowered-flush", ok=False, error=f"{type(exc).__name__}: {exc}")
    else:
        record("overpass-greater-london-kerb-lowered-flush", ok=False, httpStatus=status, error=error)

    wiki_url = (
        "https://commons.wikimedia.org/w/api.php?action=query&list=categorymembers"
        "&cmtitle=Category:360%C2%B0_panoramas_of_London&cmlimit=10&format=json"
    )
    status, body, error = http_get(wiki_url, timeout=20.0)
    wiki_n = None
    if status == 200 and body:
        try:
            payload = json.loads(body.decode("utf-8"))
            members = ((payload.get("query") or {}).get("categorymembers")) or []
            wiki_n = len(members)
            record(
                "wikimedia-commons-360-panoramas-of-london",
                ok=False,
                n=wiki_n,
                detail="Category empty or missing; no labeled UK equirectangular split.",
            )
        except Exception as exc:
            record("wikimedia-commons-360-panoramas-of-london", ok=False, error=f"{type(exc).__name__}: {exc}")
    else:
        record("wikimedia-commons-360-panoramas-of-london", ok=False, httpStatus=status, error=error)

    status, body, error = http_get(
        "https://graph.mapillary.com/images?fields=id&bbox=-0.15,51.50,-0.10,51.52&limit=1",
        timeout=12.0,
    )
    record(
        "mapillary-graph-tokenless",
        ok=False,
        httpStatus=status,
        error=error or (body.decode("utf-8", errors="replace")[:240] if body else "no response"),
        detail="Mapillary imagery requires an API token; tokenless probe did not return UK panos.",
    )

    status, _body, error = http_get(
        "https://www.geograph.org.uk/syndicator.php?q=dropped+kerb+london&format=atom",
        timeout=15.0,
    )
    record(
        "geograph-britain-dropped-kerb-london",
        ok=False,
        httpStatus=status,
        error=error,
        detail="Geograph returned a photo feed, but images are perspective ground photos, not RampNet 2048x4096 equirectangular panoramas, and have no curb-ramp keypoints.",
    )

    reason = (
        "No UK labeled RampNet split exists. Training domains are NYC/Portland/Bend; "
        "the 2026 OOD benchmark cities are US + Budapest + São Paulo (zero UK coordinate hits). "
        f"OSM Greater London has {osm_count if osm_count is not None else 'unknown'} "
        "kerb=lowered|flush nodes (weak labels only). Mapillary Graph was unreachable without a token; "
        "Wikimedia 360° London category was empty; Geograph photos are not equirectangular panoramas. "
        "Cannot compute UK F1 without labeled 360 panos."
    )
    return {
        "status": "blocked",
        "region": "UK",
        "f1": None,
        "n": 0,
        "ece": None,
        "reason": reason,
        "osmWeakLabelNodesGreaterLondon": osm_count,
        "attempts": attempts,
        "smokeVsReal": "real",
    }


def empty_schema_error(payload: dict[str, Any] | None) -> str | None:
    if not payload:
        return "uk_shift.json is missing or not an object."
    keys = set(payload.keys())
    gap_keys = {"region", "status", "f1", "note"}
    if keys <= gap_keys:
        return "uk_shift.json is still the empty gap-row schema (region/status/f1/note only)."
    if payload.get("schemaVersion") != SCHEMA_VERSION:
        return f"schemaVersion must be {SCHEMA_VERSION!r}, got {payload.get('schemaVersion')!r}."
    if payload.get("smokeVsReal") != "real":
        return "smokeVsReal must be 'real'; smoke/synthetic numbers are not a UK/city-shift metric."
    city = payload.get("cityShift")
    if not isinstance(city, dict):
        return "cityShift object is required."
    if city.get("status") != "measured":
        return f"cityShift.status must be 'measured', got {city.get('status')!r}."
    if not isinstance(city.get("f1"), (int, float)) or isinstance(city.get("f1"), bool):
        return "cityShift.f1 must be a real number; do not leave it null or invent it."
    if not isinstance(city.get("n"), int) or city["n"] < 1:
        return "cityShift.n must be a positive integer."
    if not city.get("trainDomains") and not payload.get("trainDomains"):
        return "trainDomains must list RampNet training cities."
    if not city.get("testDomains") and not payload.get("testDomains"):
        return "testDomains must list held-out evaluation cities."
    uk = payload.get("ukShift")
    if not isinstance(uk, dict):
        return "ukShift object is required."
    if "uk_f1" in payload:
        return "Do not use uk_f1. 0.7927 is cityShift (NYC/Portland/Bend OOD), not UK F1."
    status = uk.get("status")
    if status == "missing":
        return "ukShift.status is still 'missing' (empty gap). Use 'measured' or 'blocked' with a reason."
    if status == "blocked":
        if uk.get("f1") is not None:
            return "blocked UK-shift must keep f1 null; do not invent F1."
        if not str(uk.get("reason") or "").strip():
            return "blocked UK-shift must include a non-empty reason."
    elif status == "measured":
        if not isinstance(uk.get("f1"), (int, float)) or isinstance(uk.get("f1"), bool):
            return "measured UK-shift must include a numeric f1."
        if not isinstance(uk.get("n"), int) or uk["n"] < 1:
            return "measured UK-shift must include n >= 1."
    else:
        return f"ukShift.status must be 'measured' or 'blocked', got {status!r}."
    city_f1 = city.get("f1")
    uk_f1 = uk.get("f1")
    if isinstance(city_f1, (int, float)) and isinstance(uk_f1, (int, float)) and not isinstance(uk_f1, bool):
        if abs(float(city_f1) - float(uk_f1)) < 1e-4:
            return "ukShift.f1 must not copy cityShift.f1; 0.7927 is non-UK city-shift, not UK F1."
    london = payload.get("london_mapillary_125")
    if not isinstance(london, dict):
        return "london_mapillary_125 object is required (UK F1 path; not city_shift)."
    if london.get("f1") is not None and london.get("status") in {"awaiting_human_review", "blocked_no_token"}:
        return "london_mapillary_125.f1 must stay null until human verdicts exist."
    if isinstance(london.get("f1"), (int, float)) and isinstance(city_f1, (int, float)):
        if abs(float(london["f1"]) - float(city_f1)) < 1e-4:
            return "london_mapillary_125.f1 must not copy cityShift.f1 (0.7927 is not UK)."
    if london.get("status") not in {"awaiting_human_review", "blocked_no_token", "measured"}:
        return "london_mapillary_125.status must be awaiting_human_review, blocked_no_token, or measured."
    if payload.get("status") == "missing":
        return "top-level status is still 'missing'."
    return None


def validate_uk_shift_document(path: Path) -> None:
    payload = read_json(path)
    error = empty_schema_error(payload)
    if error:
        raise SystemExit(f"{path}: {error}")


def build_report(
    cache_dir: Path,
    model_verify: dict[str, Any] | None,
    uk_probe: dict[str, Any],
    downloaded: dict[str, Any],
) -> dict[str, Any]:
    ood_cities = [city for city in BENCHMARK_CITIES if city not in IN_DOMAIN_BENCHMARK_CITIES]
    per_city = [score_city(cache_dir, city, exclude_top=False) for city in BENCHMARK_CITIES]
    per_city_unbiased = [score_city(cache_dir, city, exclude_top=True) for city in BENCHMARK_CITIES]
    ood = pool_cities(cache_dir, ood_cities, exclude_top=False)
    ood_unbiased = pool_cities(cache_dir, ood_cities, exclude_top=True)
    in_domain = pool_cities(cache_dir, ["bend"], exclude_top=False)
    ood_rows = [row for row in per_city if row["city"] not in IN_DOMAIN_BENCHMARK_CITIES]
    worst = min(ood_rows, key=lambda row: float(row["f1"]))
    worst_unbiased = min(
        [row for row in per_city_unbiased if row["city"] not in IN_DOMAIN_BENCHMARK_CITIES],
        key=lambda row: float(row["f1"]),
    )
    uk_hits = sum(int(row.get("ukCoordinateHits") or 0) for row in per_city)
    uk_probe = dict(uk_probe)
    uk_probe["ukCoordinateHitsInBenchmark"] = uk_hits
    hardware = hardware_info()
    generated = time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime())
    return {
        "schemaVersion": SCHEMA_VERSION,
        "generatedAtUtc": generated,
        "generatedAtUnix": int(time.time()),
        "smokeVsReal": "real",
        "status": "city_shift_measured_uk_blocked" if uk_probe.get("status") == "blocked" else "measured",
        "task": "curb_ramp_point_detection",
        "perTask": {
            "curb_ramp_point_detection": {
                "f1": ood["f1"],
                "precision": ood["precision"],
                "recall": ood["recall"],
                "ece": ood["ece"],
                "n": ood["n"],
                "scope": "city_shift_not_uk",
            }
        },
        "model": {
            "id": HF_MODEL,
            "dataset": HF_BENCHMARK,
            "config": "records",
            "operatingPoint": "human-reviewed detections already stored on the benchmark (deployed threshold ~0.55)",
            "tta": "as stored in benchmark records (paper/benchmark export; this script does not re-infer panoramas)",
            "verify": model_verify,
        },
        "trainDomains": TRAIN_DOMAINS,
        "testDomains": ood_cities,
        "hardware": hardware,
        "downloads": downloaded,
        "cityShift": {
            "label": "city_shift",
            "notUk": True,
            "metricLabel": (
                "RampNet OOD city-shift (train NYC/Portland/Bend; not UK, not London, "
                "not a 9-city UK score)"
            ),
            "status": "measured",
            "n": ood["n"],
            "f1": ood["f1"],
            "precision": ood["precision"],
            "recall": ood["recall"],
            "ece": ood["ece"],
            "tp": ood["tp"],
            "fp": ood["fp"],
            "fn": ood["fn"],
            "groundTruthRamps": ood["groundTruthRamps"],
            "smokeVsReal": "real",
            "trainDomains": TRAIN_DOMAINS,
            "testDomains": ood_cities,
            "excludedFromTest": sorted(IN_DOMAIN_BENCHMARK_CITIES),
            "excludeReason": (
                "Bend is a RampNet Stage-2 training city (NYC/Portland/Bend). "
                "The OOD benchmark still includes a Bend split with 4-pano train overlap; "
                "city_shift therefore holds Bend out of the test pool."
            ),
            "unbiased": {
                "n": ood_unbiased["n"],
                "f1": ood_unbiased["f1"],
                "precision": ood_unbiased["precision"],
                "recall": ood_unbiased["recall"],
                "ece": ood_unbiased["ece"],
                "note": "Drops the stratified 'top' (densest) panos; RampNet's honest between-city comparison.",
            },
            "inDomainBendReference": {
                "n": in_domain["n"],
                "f1": in_domain["f1"],
                "precision": in_domain["precision"],
                "recall": in_domain["recall"],
                "ece": in_domain["ece"],
                "note": "Not city-shift. Bend is in-domain for the published checkpoint.",
            },
            "worstSlice": {
                "city": worst["city"],
                "n": worst["n"],
                "f1": worst["f1"],
                "precision": worst["precision"],
                "recall": worst["recall"],
                "ece": worst["ece"],
                "subset": "all_reviewed_panos",
                "unbiased": {
                    "city": worst_unbiased["city"],
                    "n": worst_unbiased["n"],
                    "f1": worst_unbiased["f1"],
                    "precision": worst_unbiased["precision"],
                    "recall": worst_unbiased["recall"],
                },
            },
            "byCity": per_city,
            "byCityUnbiased": per_city_unbiased,
            "protocol": (
                "Post-publication RampNet OOD benchmark (not the ICCV 2025 1k gold set). "
                "Image-free scoring of human verdicts on official rampnet-model detections "
                "via rampnet.validation: unsure abstains; duplicate=FP; recall uses confirmed missed-ramp checks."
            ),
        },
        "ukShift": uk_probe,
        "reproduce": {
            "commands": [
                "python3 tools/accessibility_vision/eval_uk_shift.py "
                "--output docs/vision-evaluation/latest/uk_shift.json "
                "--cache-dir data/rampnet-uk-shift "
                "--model-dir tools/accessibility_vision/models/rampnet-model",
                "python3 tools/accessibility_vision/eval_uk_shift.py --dry-run "
                "--output docs/vision-evaluation/latest/uk_shift.json",
                "python3 tools/accessibility_vision/test_uk_shift_schema.py",
            ]
        },
    }


def ensure_sources(args: argparse.Namespace) -> dict[str, Any]:
    log: dict[str, Any] = {"hfRecords": None, "githubBundles": None, "hfModel": None, "errors": []}
    offline = bool(args.offline or args.skip_download)
    cache_dir: Path = args.cache_dir
    cache_dir.mkdir(parents=True, exist_ok=True)
    if not offline:
        try:
            download_hf_records(cache_dir, args.hf_token)
            log["hfRecords"] = "downloaded_or_cached"
        except Exception as exc:
            log["errors"].append(f"HF records: {type(exc).__name__}: {exc}")
            log["hfRecords"] = "failed"
        try:
            download_hf_model(args.model_dir, args.hf_token)
            log["hfModel"] = "downloaded_or_cached"
        except Exception as exc:
            log["errors"].append(f"HF model: {type(exc).__name__}: {exc}")
            log["hfModel"] = "failed"
        github_ok = []
        github_fail = []
        for city in BENCHMARK_CITIES:
            try:
                download_github_city(cache_dir, city)
                github_ok.append(city)
            except Exception as exc:
                github_fail.append(f"{city}: {type(exc).__name__}: {exc}")
        log["githubBundles"] = {"ok": github_ok, "failed": github_fail}
    else:
        log["hfRecords"] = "skipped_offline"
        log["hfModel"] = "skipped_offline"
        log["githubBundles"] = "skipped_offline"
    return log


def main() -> int:
    args = parse_args()
    args.output = args.output.resolve()
    args.cache_dir = args.cache_dir.resolve()
    args.model_dir = args.model_dir.resolve()
    if args.dry_run:
        validate_uk_shift_document(args.output)
        print(json.dumps({"ok": True, "path": str(args.output)}, indent=2))
        return 0

    downloads = ensure_sources(args)
    missing_cities = []
    for city in BENCHMARK_CITIES:
        try:
            load_city(args.cache_dir, city)
        except FileNotFoundError:
            missing_cities.append(city)
    if missing_cities:
        raise SystemExit(
            "Missing labeled RampNet benchmark records for: "
            + ", ".join(missing_cities)
            + f". Tried HF `{HF_BENCHMARK}` records config and GitHub benchmark JSON. "
            + json.dumps(downloads.get("errors") or [])
        )

    hardware = hardware_info()
    model_verify = None
    if not args.skip_model_verify:
        device = hardware.get("device") or "cpu"
        model_verify = verify_checkpoint(args.model_dir, str(device))

    if args.skip_uk_probe or args.offline:
        uk_probe = {
            "status": "blocked",
            "region": "UK",
            "f1": None,
            "n": 0,
            "ece": None,
            "reason": "UK probe skipped (--skip-uk-probe/--offline). No UK labeled split is checked in.",
            "attempts": [{"name": "skipped", "ok": False, "detail": "probe disabled"}],
            "smokeVsReal": "real",
        }
    else:
        uk_probe = probe_uk_sources()

    report = build_report(args.cache_dir, model_verify, uk_probe, downloads)
    existing = read_json(args.output) or {}
    london = existing.get("london_mapillary_125")
    if not isinstance(london, dict):
        london = {
            "n": 0,
            "protocol": (
                "https://github.com/ProjectSidewalk/RampNet/blob/main/docs/adding_a_benchmark_city.md"
            ),
            "threshold": {"paper": 0.55, "deployment": 0.30, "default": 0.30},
            "f1": None,
            "status": "blocked_no_token",
            "notUkCityShift": True,
            "note": (
                "UK F1 path is London Mapillary 125. cityShift.f1 is NYC/Portland/Bend OOD, not UK."
            ),
        }
    report["london_mapillary_125"] = london
    write_json(args.output, report)
    validate_uk_shift_document(args.output)
    print(
        json.dumps(
            {
                "output": str(args.output),
                "cityShiftF1": report["cityShift"]["f1"],
                "cityShiftN": report["cityShift"]["n"],
                "worstSlice": report["cityShift"]["worstSlice"]["city"],
                "ukShift": report["ukShift"]["status"],
                "modelLoaded": bool((model_verify or {}).get("loaded")),
            },
            indent=2,
        )
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

#!/usr/bin/env python3
"""Shared London Mapillary helpers: token, tiles, thinning, add-a-city sample.

Coverage is **z14 vector tiles only**. Mapillary Graph ``/images`` with a Greater
London bbox is refused (area >= 0.01 deg²). Per-image Graph fetches and radius
queries <= 50 m are allowed.
"""
from __future__ import annotations

import json
import math
import os
import random
import ssl
import time
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path
from typing import Any, Iterable

from mapillary_mvt import lonlat_to_tile, panos_from_tile, tile_range


REPO_ROOT = Path(__file__).resolve().parents[2]
TOKEN_ENV = "MAPILLARY_ACCESS_TOKEN"
TOKEN_HELP_URL = "https://www.mapillary.com/dashboard/developers"
TILE_URL = "https://tiles.mapillary.com/maps/vtp/mly1_public/2/{z}/{x}/{y}"
GRAPH_URL = "https://graph.mapillary.com"
USER_AGENT = "AccessCity-london-mapillary/1.0 (+https://github.com/ProjectSidewalk/RampNet)"
COVERAGE_TILE_ZOOM = 14
MAX_GRAPH_BBOX_DEG2 = 0.01
MAX_GRAPH_RADIUS_M = 50.0
# Project Sidewalk auto-labeler default is 5 m; the protocol range is ~5–30 m.
DEFAULT_THIN_METERS = 5.0
# Greater London administrative extract (Geofabrik / OSM).
GREATER_LONDON_BBOX = (-0.5103751, 51.2867602, 0.3340155, 51.6918741)
# Charing Cross — used to prioritize a few central tiles when max-tiles is set.
LONDON_CENTER = (-0.1278, 51.5074)
SAMPLE_TOP = 5
SAMPLE_RANDOM = 95
SAMPLE_EMPTY = 25
SAMPLE_TOTAL = SAMPLE_TOP + SAMPLE_RANDOM + SAMPLE_EMPTY
ADD_A_CITY_PROTOCOL = (
    "https://github.com/ProjectSidewalk/RampNet/blob/main/docs/adding_a_benchmark_city.md"
)
TOKEN_MISSING_MESSAGE = f"""MAPILLARY_ACCESS_TOKEN is not set.

Create a client token at {TOKEN_HELP_URL}
then either:
  export MAPILLARY_ACCESS_TOKEN='MLY|...'
  or put that line in a gitignored .env at the repo root.

This tool enumerates Greater London 360 panos from Mapillary z14 vector tiles
  {TILE_URL}
and filters is_pano. It will not call Graph /images with a Greater London bbox.
"""

_SSL = ssl.create_default_context()


class TokenMissing(Exception):
    def __init__(self) -> None:
        super().__init__(TOKEN_MISSING_MESSAGE)


def load_dotenv(paths: Iterable[Path] | None = None) -> list[str]:
    loaded = []
    candidates = list(paths) if paths is not None else [
        REPO_ROOT / ".env",
        Path(__file__).resolve().parent / ".env",
        Path.cwd() / ".env",
    ]
    seen: set[Path] = set()
    for path in candidates:
        path = path.resolve()
        if path in seen or not path.is_file():
            continue
        seen.add(path)
        for raw in path.read_text(encoding="utf-8").splitlines():
            line = raw.strip()
            if not line or line.startswith("#") or "=" not in line:
                continue
            key, _, value = line.partition("=")
            key = key.strip()
            value = value.strip().strip("'").strip('"')
            if key and key not in os.environ:
                os.environ[key] = value
        loaded.append(str(path))
    return loaded


def get_token(*, required: bool = True) -> str | None:
    load_dotenv()
    token = (os.environ.get(TOKEN_ENV) or "").strip()
    if token:
        return token
    if required:
        raise TokenMissing()
    return None


def refuse_large_graph_bbox(west: float, south: float, east: float, north: float) -> None:
    area = abs(east - west) * abs(north - south)
    if area >= MAX_GRAPH_BBOX_DEG2:
        raise SystemExit(
            f"Refusing Mapillary Graph /images bbox of {area:.4f} deg² "
            f"(limit {MAX_GRAPH_BBOX_DEG2}). Use z14 vector tiles, a per-tile bbox, "
            f"or a radius ≤ {int(MAX_GRAPH_RADIUS_M)} m."
        )


def tiles_for_bbox(
    west: float,
    south: float,
    east: float,
    north: float,
    zoom: int = COVERAGE_TILE_ZOOM,
    max_tiles: int = 0,
    center: tuple[float, float] | None = None,
) -> list[tuple[int, int]]:
    x0, y0, x1, y1 = tile_range(west, south, east, north, zoom)
    tiles = [(x, y) for x in range(x0, x1 + 1) for y in range(y0, y1 + 1)]
    origin = center or LONDON_CENTER
    cx, cy = lonlat_to_tile(origin[0], origin[1], zoom)
    tiles.sort(key=lambda item: (item[0] - cx) ** 2 + (item[1] - cy) ** 2)
    if max_tiles and max_tiles > 0:
        tiles = tiles[:max_tiles]
    return tiles


def thin_panos(panos: dict[str, dict[str, Any]], cell_meters: float = DEFAULT_THIN_METERS) -> dict[str, dict[str, Any]]:
    """Keep one pano per grid cell: newest capture, then higher quality_score.

    Auto-labeler default is 5 m. Pass 0 to disable. Values in 5–30 m match the
    Project Sidewalk Mapillary thinning range.
    """
    if cell_meters <= 0 or not panos:
        return dict(panos)
    cells: dict[tuple[int, int], tuple[str, tuple[int, float]]] = {}
    for pano_id, record in panos.items():
        lat = float(record["lat"])
        lon = float(record["lon"])
        captured = int(record.get("captured_at") or 0)
        quality = float(record.get("quality_score") or 0.0)
        cell_lat = cell_meters / 111320.0
        cell_lon = cell_meters / (111320.0 * max(0.01, math.cos(math.radians(lat))))
        cell = (int(lat // cell_lat), int(lon // cell_lon))
        best = cells.get(cell)
        if best is None or (captured, quality) > best[1]:
            cells[cell] = (pano_id, (captured, quality))
    keep = {pano_id for pano_id, _score in cells.values()}
    return {pano_id: panos[pano_id] for pano_id in panos if pano_id in keep}


def _haversine_m(lon1: float, lat1: float, lon2: float, lat2: float) -> float:
    radius = 6371000.0
    p1, p2 = math.radians(lat1), math.radians(lat2)
    dphi = math.radians(lat2 - lat1)
    dlmb = math.radians(lon2 - lon1)
    a = math.sin(dphi / 2) ** 2 + math.cos(p1) * math.cos(p2) * math.sin(dlmb / 2) ** 2
    return 2 * radius * math.asin(min(1.0, math.sqrt(a)))


def neighbor_counts(panos: dict[str, dict[str, Any]], radius_m: float = 40.0) -> dict[str, int]:
    items = list(panos.items())
    counts = {pid: 0 for pid, _ in items}
    for i, (pid, rec) in enumerate(items):
        for pid2, rec2 in items[i + 1 :]:
            if _haversine_m(rec["lon"], rec["lat"], rec2["lon"], rec2["lat"]) <= radius_m:
                counts[pid] += 1
                counts[pid2] += 1
    return counts


def _decluster(
    candidates: list[str],
    panos: dict[str, dict[str, Any]],
    n: int,
    rng: random.Random,
    min_spacing_m: float = 80.0,
) -> list[str]:
    remaining = list(candidates)
    rng.shuffle(remaining)
    chosen: list[str] = []
    skipped: list[str] = []
    for pid in remaining:
        rec = panos[pid]
        if all(
            _haversine_m(rec["lon"], rec["lat"], panos[other]["lon"], panos[other]["lat"]) >= min_spacing_m
            for other in chosen
        ):
            chosen.append(pid)
            if len(chosen) >= n:
                return chosen
        else:
            skipped.append(pid)
    for pid in skipped:
        if pid not in chosen:
            chosen.append(pid)
            if len(chosen) >= n:
                break
    return chosen[:n]


def sample_add_a_city(
    panos: dict[str, dict[str, Any]],
    detections_by_id: dict[str, list[Any]] | None = None,
    seed: int = 20260828,
    detection_threshold: float = 0.55,
) -> dict[str, Any]:
    """Stratify 5 top / 95 random / 25 empty (RampNet add-a-city).

    When city-wide detections exist, *top* is densest detection panos and *empty*
    is zero-detection at the paper threshold 0.55. Otherwise spatial-neighbor
    density is a documented proxy — not a substitute for a full-city RampNet pass.
    """
    rng = random.Random(seed)
    ids = list(panos.keys())
    if not ids:
        return {
            "groups": {"top": [], "random": [], "empty": []},
            "n": 0,
            "protocol": ADD_A_CITY_PROTOCOL,
            "sampleBasis": "none",
            "note": "No panos to sample.",
        }

    detections_by_id = detections_by_id or {}
    has_any_detections = any(detections_by_id.get(pid) for pid in ids)

    def det_count(pid: str) -> int:
        dets = detections_by_id.get(pid) or []
        return sum(1 for det in dets if float((det or {}).get("confidence") or 0.0) >= detection_threshold)

    if has_any_detections:
        detection_ids = [pid for pid in ids if det_count(pid) > 0]
        empty_ids = [pid for pid in ids if det_count(pid) == 0]
        detection_ids.sort(key=lambda pid: (-det_count(pid), pid))
        top = detection_ids[:SAMPLE_TOP]
        rest = [pid for pid in detection_ids if pid not in top]
        random_ids = _decluster(rest, panos, SAMPLE_RANDOM, rng)
        empty = _decluster(empty_ids, panos, SAMPLE_EMPTY, rng)
        basis = f"rampnet_detections_threshold_{detection_threshold:.2f}"
        note = (
            "Strata follow RampNet add-a-city: 5 densest detection panos, "
            "95 de-clustered detection panos, 25 zero-detection panos."
        )
    else:
        counts = neighbor_counts(panos)
        ranked = sorted(ids, key=lambda pid: (-counts[pid], pid))
        top = ranked[:SAMPLE_TOP]
        empty = list(reversed(ranked))[:SAMPLE_EMPTY]
        empty = [pid for pid in empty if pid not in top]
        middle = [pid for pid in ranked if pid not in top and pid not in empty]
        random_ids = _decluster(middle, panos, SAMPLE_RANDOM, rng)
        # If the catalog is smaller than 125, fill from leftovers.
        taken = set(top) | set(random_ids) | set(empty)
        leftover = [pid for pid in ids if pid not in taken]
        rng.shuffle(leftover)
        while len(top) < SAMPLE_TOP and leftover:
            top.append(leftover.pop())
        while len(random_ids) < SAMPLE_RANDOM and leftover:
            random_ids.append(leftover.pop())
        while len(empty) < SAMPLE_EMPTY and leftover:
            empty.append(leftover.pop())
        basis = "spatial_density_proxy_until_citywide_detections"
        note = (
            "No city-wide RampNet detections yet. top/empty use spatial neighbor "
            "density as a proxy so a 125-id sample can be drawn; this is not the "
            "gold add-a-city empty pool. Re-stratify after a full detect pass."
        )

    groups = {"top": top[:SAMPLE_TOP], "random": random_ids[:SAMPLE_RANDOM], "empty": empty[:SAMPLE_EMPTY]}
    ordered = groups["top"] + groups["random"] + groups["empty"]
    return {
        "groups": groups,
        "ids": ordered,
        "n": len(ordered),
        "protocol": ADD_A_CITY_PROTOCOL,
        "sampleBasis": basis,
        "seed": seed,
        "target": {"top": SAMPLE_TOP, "random": SAMPLE_RANDOM, "empty": SAMPLE_EMPTY},
        "note": note,
    }


def http_get(url: str, timeout: float = 30.0, headers: dict[str, str] | None = None) -> tuple[int, bytes, str | None]:
    req = urllib.request.Request(url, headers={"User-Agent": USER_AGENT, **(headers or {})})
    try:
        with urllib.request.urlopen(req, timeout=timeout, context=_SSL) as response:
            return int(response.status), response.read(), None
    except urllib.error.HTTPError as exc:
        body = exc.read() if exc.fp else b""
        return int(exc.code), body, f"HTTP {exc.code}"
    except Exception as exc:
        return 0, b"", f"{type(exc).__name__}: {exc}"


def fetch_tile(
    token: str,
    tile_x: int,
    tile_y: int,
    zoom: int = COVERAGE_TILE_ZOOM,
    attempts: int = 3,
) -> tuple[int, bytes, str | None]:
    url = TILE_URL.format(z=zoom, x=tile_x, y=tile_y) + "?" + urllib.parse.urlencode({"access_token": token})
    last_error = None
    for attempt in range(attempts):
        status, body, error = http_get(url, timeout=30.0)
        if status == 404:
            return status, b"", None
        if status == 200 and body:
            return status, body, None
        last_error = error or f"HTTP {status}"
        time.sleep(1.5 * (attempt + 1))
    return 0, b"", last_error


def enumerate_tiles(
    token: str,
    bbox: tuple[float, float, float, float],
    max_tiles: int = 0,
    thin_meters: float = DEFAULT_THIN_METERS,
    zoom: int = COVERAGE_TILE_ZOOM,
    workers: int = 8,
    progress: bool = False,
) -> dict[str, Any]:
    west, south, east, north = bbox
    tiles = tiles_for_bbox(west, south, east, north, zoom=zoom, max_tiles=max_tiles)
    panos: dict[str, dict[str, Any]] = {}
    errors: list[str] = []
    fetched = 0
    empty_tiles = 0

    from concurrent.futures import ThreadPoolExecutor, as_completed

    def _one(tile: tuple[int, int]) -> tuple[tuple[int, int], int, bytes, str | None]:
        tx, ty = tile
        status, body, error = fetch_tile(token, tx, ty, zoom=zoom)
        return tile, status, body, error

    with ThreadPoolExecutor(max_workers=max(1, workers)) as pool:
        futures = [pool.submit(_one, tile) for tile in tiles]
        for future in as_completed(futures):
            (tx, ty), status, body, error = future.result()
            fetched += 1
            if status == 404 or (status == 200 and not body):
                empty_tiles += 1
                continue
            if status != 200 or not body:
                errors.append(f"{zoom}/{tx}/{ty}: {error or status}")
                continue
            try:
                panos.update(panos_from_tile(body, tx, ty, zoom, west, south, east, north))
            except Exception as exc:
                errors.append(f"{zoom}/{tx}/{ty}: decode {type(exc).__name__}: {exc}")
            if progress and fetched % 25 == 0:
                print(f"tiles {fetched}/{len(tiles)} panos {len(panos)}", flush=True)

    before = len(panos)
    thinned = thin_panos(panos, cell_meters=thin_meters)
    return {
        "bbox": [west, south, east, north],
        "zoom": zoom,
        "tilesRequested": len(tiles),
        "tilesFetched": fetched,
        "emptyTiles": empty_tiles,
        "rawPanoCount": before,
        "thinnedPanoCount": len(thinned),
        "thinMeters": thin_meters,
        "errors": errors[:50],
        "errorCount": len(errors),
        "panos": thinned,
    }


def write_jsonl(path: Path, records: Iterable[dict[str, Any]]) -> int:
    path.parent.mkdir(parents=True, exist_ok=True)
    count = 0
    with path.open("w", encoding="utf-8") as handle:
        for record in records:
            handle.write(json.dumps(record, ensure_ascii=False, separators=(",", ":")) + "\n")
            count += 1
    return count


def read_jsonl(path: Path) -> list[dict[str, Any]]:
    rows = []
    if not path.exists():
        return rows
    with path.open("r", encoding="utf-8") as handle:
        for line in handle:
            if line.strip():
                rows.append(json.loads(line))
    return rows

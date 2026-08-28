#!/usr/bin/env python3
"""Enumerate Greater London Mapillary 360 panos from z14 vector tiles.

Does **not** call Graph ``/images`` with a Greater London bbox. Coverage comes
from ``https://tiles.mapillary.com/maps/vtp/mly1_public/2/{z}/{x}/{y}`` with
``is_pano`` filtering and 5–30 m thinning (Project Sidewalk auto-labeler).

Token: ``MAPILLARY_ACCESS_TOKEN`` from the environment or a gitignored ``.env``.
Create one at https://www.mapillary.com/dashboard/developers
"""
from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path

from london_mapillary import (
    ADD_A_CITY_PROTOCOL,
    COVERAGE_TILE_ZOOM,
    DEFAULT_THIN_METERS,
    GREATER_LONDON_BBOX,
    SAMPLE_TOTAL,
    TOKEN_HELP_URL,
    TOKEN_MISSING_MESSAGE,
    TokenMissing,
    enumerate_tiles,
    get_token,
    load_dotenv,
    sample_add_a_city,
    tiles_for_bbox,
    write_jsonl,
)


REPO_ROOT = Path(__file__).resolve().parents[2]
DEFAULT_OUTPUT = REPO_ROOT / "data" / "uk-eval" / "london-mapillary-panos.jsonl"
DEFAULT_SAMPLE = REPO_ROOT / "data" / "uk-eval" / "london-mapillary-panos.sample.jsonl"
DEFAULT_IDS = REPO_ROOT / "data" / "uk-eval" / "london-mapillary-125.ids.json"


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description=(
            "Enumerate Greater London Mapillary 360 panos via z14 vector tiles "
            "(is_pano). Requires MAPILLARY_ACCESS_TOKEN. Never uses Graph /images "
            "with a Greater London bbox."
        )
    )
    parser.add_argument(
        "--bbox",
        default=",".join(str(v) for v in GREATER_LONDON_BBOX),
        help="west,south,east,north (default: Greater London)",
    )
    parser.add_argument("--zoom", type=int, default=COVERAGE_TILE_ZOOM)
    parser.add_argument(
        "--thin-spacing",
        type=float,
        default=DEFAULT_THIN_METERS,
        help="Thinning cell size in metres (auto-labeler default 5; 5–30 is the protocol range; 0 disables).",
    )
    parser.add_argument("--max-tiles", type=int, default=0, help="0 = all tiles in bbox, prioritized from central London.")
    parser.add_argument("--workers", type=int, default=8)
    parser.add_argument("--output", type=Path, default=DEFAULT_OUTPUT)
    parser.add_argument("--sample-output", type=Path, default=DEFAULT_SAMPLE)
    parser.add_argument("--sample-n", type=int, default=20, help="Tiny git-friendly ID sample.")
    parser.add_argument("--ids-output", type=Path, default=DEFAULT_IDS)
    parser.add_argument("--seed", type=int, default=20260828)
    parser.add_argument(
        "--dry-run",
        action="store_true",
        help="Print tile counts; still requires a token (exits non-zero without one).",
    )
    parser.add_argument("--progress", action="store_true")
    return parser.parse_args()


def parse_bbox(raw: str) -> tuple[float, float, float, float]:
    parts = [float(item.strip()) for item in raw.split(",")]
    if len(parts) != 4:
        raise SystemExit("--bbox must be west,south,east,north")
    west, south, east, north = parts
    if east <= west or north <= south:
        raise SystemExit("Invalid bbox: east>west and north>south required")
    return west, south, east, north


def main() -> int:
    load_dotenv()
    args = parse_args()
    bbox = parse_bbox(args.bbox)
    # Graph /images listing is never used here (Greater London is ~0.34 deg²).
    try:
        token = get_token(required=True)
    except TokenMissing:
        print(TOKEN_MISSING_MESSAGE, file=sys.stderr)
        return 2
    tiles = tiles_for_bbox(*bbox, zoom=args.zoom, max_tiles=args.max_tiles)
    area = abs(bbox[2] - bbox[0]) * abs(bbox[3] - bbox[1])
    summary = {
        "source": "mapillary_vector_tiles",
        "tileUrl": "https://tiles.mapillary.com/maps/vtp/mly1_public/2/{z}/{x}/{y}",
        "zoom": args.zoom,
        "bbox": list(bbox),
        "bboxAreaDeg2": area,
        "tiles": len(tiles),
        "thinMeters": args.thin_spacing,
        "graphImagesBbox": "forbidden_for_greater_london",
        "tokenHelp": TOKEN_HELP_URL,
        "addACityProtocol": ADD_A_CITY_PROTOCOL,
    }
    if args.dry_run:
        print(json.dumps({**summary, "dryRun": True, "tokenPresent": True}, indent=2))
        return 0

    result = enumerate_tiles(
        token,  # type: ignore[arg-type]
        bbox,
        max_tiles=args.max_tiles,
        thin_meters=args.thin_spacing,
        zoom=args.zoom,
        workers=args.workers,
        progress=args.progress,
    )
    panos = result.pop("panos")
    records = [panos[pid] for pid in sorted(panos)]
    args.output.parent.mkdir(parents=True, exist_ok=True)
    write_jsonl(args.output, records)
    sample = records[: max(0, args.sample_n)]
    write_jsonl(args.sample_output, sample)
    sampled = sample_add_a_city(panos, seed=args.seed)
    ids_payload = {
        "schemaVersion": "accesscity-london-mapillary-125.v1",
        "n": sampled["n"],
        "protocol": sampled["protocol"],
        "sampleBasis": sampled["sampleBasis"],
        "seed": sampled["seed"],
        "groups": sampled["groups"],
        "ids": sampled["ids"],
        "note": sampled["note"],
        "catalog": {
            "path": str(args.output),
            "thinnedPanoCount": result["thinnedPanoCount"],
            "rawPanoCount": result["rawPanoCount"],
            "tilesRequested": result["tilesRequested"],
            "thinMeters": result["thinMeters"],
        },
    }
    args.ids_output.parent.mkdir(parents=True, exist_ok=True)
    args.ids_output.write_text(json.dumps(ids_payload, indent=2) + "\n", encoding="utf-8")
    print(
        json.dumps(
            {
                **summary,
                **result,
                "output": str(args.output),
                "sampleOutput": str(args.sample_output),
                "idsOutput": str(args.ids_output),
                "sampled125": sampled["n"],
                "target125": SAMPLE_TOTAL,
            },
            indent=2,
        )
    )
    if sampled["n"] < SAMPLE_TOTAL:
        print(
            f"warning: sampled {sampled['n']} < {SAMPLE_TOTAL}; enumerate more tiles",
            file=sys.stderr,
        )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

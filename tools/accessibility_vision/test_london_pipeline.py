#!/usr/bin/env python3
"""Tests for London Mapillary enumeration, UK-shift labelling, and crop-VLM fail-closed."""
from __future__ import annotations

import gzip
import json
import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path


ROOT = Path(__file__).resolve().parents[2]
HERE = Path(__file__).resolve().parent
ENUMERATE = HERE / "enumerate_mapillary_london_panos.py"
BUILD = HERE / "build_london_rampnet_review.py"
UK_SHIFT = ROOT / "docs" / "vision-evaluation" / "latest" / "uk_shift.json"


class EnumerateCliTests(unittest.TestCase):
    def test_help_exits_zero_without_token(self) -> None:
        env = {k: v for k, v in os.environ.items() if k != "MAPILLARY_ACCESS_TOKEN"}
        completed = subprocess.run(
            [sys.executable, str(ENUMERATE), "--help"],
            cwd=str(ROOT),
            env=env,
            capture_output=True,
            text=True,
            check=False,
        )
        self.assertEqual(completed.returncode, 0, completed.stderr)
        self.assertIn("z14", completed.stdout.lower() + completed.stderr.lower())

    def test_dry_run_without_token_exits_nonzero_with_instructions(self) -> None:
        env = {k: v for k, v in os.environ.items() if k != "MAPILLARY_ACCESS_TOKEN"}
        completed = subprocess.run(
            [sys.executable, str(ENUMERATE), "--dry-run"],
            cwd=str(ROOT),
            env=env,
            capture_output=True,
            text=True,
            check=False,
        )
        self.assertNotEqual(completed.returncode, 0)
        combined = completed.stderr + completed.stdout
        self.assertIn("MAPILLARY_ACCESS_TOKEN", combined)
        self.assertIn("https://www.mapillary.com/dashboard/developers", combined)


class MvtAndSampleTests(unittest.TestCase):
    def test_roundtrip_pano_tile(self) -> None:
        from mapillary_mvt import encode_point_layer, panos_from_tile, tile_point_to_lonlat

        px, py, extent = 100, 200, 4096
        blob = encode_point_layer(
            "image",
            [
                {
                    "id": 123,
                    "properties": {"id": 1999999999999999, "is_pano": True, "captured_at": 1700000000000},
                    "geometry": {"type": "Point", "coordinates": [px, py]},
                },
                {
                    "id": 124,
                    "properties": {"id": 2, "is_pano": False},
                    "geometry": {"type": "Point", "coordinates": [10, 10]},
                },
            ],
            extent=extent,
        )
        compressed = gzip.compress(blob)
        panos = panos_from_tile(compressed, 8188, 5447, 14, -1.0, 50.0, 1.0, 52.0)
        self.assertEqual(len(panos), 1)
        pid = next(iter(panos))
        self.assertEqual(pid, "1999999999999999")
        lon, lat = tile_point_to_lonlat(px, py, 8188, 5447, 14, extent)
        self.assertAlmostEqual(panos[pid]["lon"], lon, places=5)
        self.assertTrue(panos[pid]["is_pano"])

    def test_sample_125_and_thin(self) -> None:
        from london_mapillary import sample_add_a_city, thin_panos

        panos = {}
        for i in range(200):
            panos[str(i)] = {
                "id": str(i),
                "lon": -0.12 + (i % 20) * 0.001,
                "lat": 51.50 + (i // 20) * 0.001,
                "captured_at": 1700000000000 + i,
                "is_pano": True,
                "quality_score": 0.5,
            }
        sampled = sample_add_a_city(panos, seed=1)
        self.assertEqual(sampled["n"], 125)
        self.assertEqual(len(sampled["groups"]["top"]), 5)
        self.assertEqual(len(sampled["groups"]["random"]), 95)
        self.assertEqual(len(sampled["groups"]["empty"]), 25)
        thinned = thin_panos(panos, cell_meters=5)
        self.assertLessEqual(len(thinned), len(panos))

    def test_refuse_greater_london_graph_bbox(self) -> None:
        from london_mapillary import GREATER_LONDON_BBOX, refuse_large_graph_bbox

        with self.assertRaises(SystemExit):
            refuse_large_graph_bbox(*GREATER_LONDON_BBOX)


class UkShiftLabelTests(unittest.TestCase):
    def test_checked_in_json_does_not_present_city_shift_as_uk_f1(self) -> None:
        payload = json.loads(UK_SHIFT.read_text(encoding="utf-8"))
        self.assertIsNone(payload.get("uk_f1"))
        self.assertNotIn("uk_f1", payload)
        uk = payload["ukShift"]
        self.assertIsNone(uk.get("f1"))
        city_f1 = float(payload["cityShift"]["f1"])
        self.assertAlmostEqual(city_f1, 0.7927, places=3)
        self.assertNotAlmostEqual(float(uk["f1"] or 0), city_f1)
        london = payload.get("london_mapillary_125")
        self.assertIsInstance(london, dict)
        self.assertIsNone(london.get("f1"))
        self.assertIn(london.get("status"), {"awaiting_human_review", "blocked_no_token"})
        self.assertTrue(payload["cityShift"].get("notUk") or london.get("notUkCityShift"))

    def test_copying_7927_to_uk_f1_fails_schema(self) -> None:
        payload = json.loads(UK_SHIFT.read_text(encoding="utf-8"))
        payload["uk_f1"] = 0.7927
        payload["ukShift"]["f1"] = 0.7927
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "uk_shift.json"
            path.write_text(json.dumps(payload), encoding="utf-8")
            completed = subprocess.run(
                [sys.executable, str(HERE / "eval_uk_shift.py"), "--dry-run", "--output", str(path)],
                cwd=str(ROOT),
                capture_output=True,
                text=True,
                check=False,
            )
            self.assertNotEqual(completed.returncode, 0)
            combined = completed.stderr + completed.stdout
            self.assertTrue("uk_f1" in combined or "cityShift" in combined or "UK" in combined)


class CropVlmFailClosedTests(unittest.TestCase):
    def test_abstain_and_malformed_are_not_overlays(self) -> None:
        from crop_vlm_review import FOR_ROUTE_DECISION, parse_proposal, proposal_to_overlay

        self.assertIs(FOR_ROUTE_DECISION, False)
        self.assertIsNone(proposal_to_overlay({"abstain": True, "confidence": 0.99, "ramp": "ramp"}))
        self.assertIsNone(proposal_to_overlay({"ramp": "maybe", "confidence": 0.9, "abstain": False}))
        self.assertIsNone(parse_proposal("not-json"))
        pending = proposal_to_overlay(
            {"ramp": "no_ramp", "obstacle": True, "confidence": 0.9, "abstain": False, "tactile": None, "surface": None},
            human_accepted=False,
        )
        self.assertIsNotNone(pending)
        self.assertFalse(pending["forRouteDecision"])
        self.assertEqual(pending["promotionState"], "pending")
        self.assertFalse(pending["canAffectRouteCost"])
        accepted = proposal_to_overlay(
            {"ramp": "no_ramp", "obstacle": True, "confidence": 0.9, "abstain": False, "tactile": None, "surface": None},
            human_accepted=True,
        )
        self.assertEqual(accepted["promotionState"], "accepted")

    def test_build_without_token_writes_blocked_or_awaiting(self) -> None:
        env = {k: v for k, v in os.environ.items() if k != "MAPILLARY_ACCESS_TOKEN"}
        with tempfile.TemporaryDirectory() as tmp:
            tmp_path = Path(tmp)
            uk = tmp_path / "uk_shift.json"
            uk.write_text(
                json.dumps(
                    {
                        "schemaVersion": "accesscity-rampnet-uk-shift.v1",
                        "smokeVsReal": "real",
                        "status": "city_shift_measured_uk_blocked",
                        "cityShift": {
                            "status": "measured",
                            "f1": 0.7926981745436358,
                            "n": 999,
                            "trainDomains": ["nyc", "portland", "bend"],
                            "testDomains": ["annapolis"],
                        },
                        "ukShift": {"status": "blocked", "f1": None, "reason": "no UK labels"},
                    }
                ),
                encoding="utf-8",
            )
            completed = subprocess.run(
                [
                    sys.executable,
                    str(BUILD),
                    "--catalog",
                    str(tmp_path / "missing.jsonl"),
                    "--ids-output",
                    str(tmp_path / "ids.json"),
                    "--records",
                    str(tmp_path / "records.jsonl"),
                    "--verdicts",
                    str(tmp_path / "verdicts.json"),
                    "--review-queue",
                    str(tmp_path / "queue.json"),
                    "--crop-vlm-queue",
                    str(tmp_path / "crops.json"),
                    "--html",
                    str(tmp_path / "review.html"),
                    "--uk-shift",
                    str(uk),
                    "--skip-detect",
                    "--skip-fetch",
                ],
                cwd=str(ROOT),
                env=env,
                capture_output=True,
                text=True,
                check=False,
            )
            self.assertEqual(completed.returncode, 0, completed.stderr + completed.stdout)
            patched = json.loads(uk.read_text(encoding="utf-8"))
            london = patched["london_mapillary_125"]
            self.assertIsNone(london["f1"])
            self.assertEqual(london["status"], "blocked_no_token")
            self.assertIsNone(patched["ukShift"]["f1"])
            self.assertAlmostEqual(float(patched["cityShift"]["f1"]), 0.7927, places=3)


if __name__ == "__main__":
    unittest.main()

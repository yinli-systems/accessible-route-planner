#!/usr/bin/env python3
"""Fail if docs/vision-evaluation/latest/uk_shift.json is still an empty gap schema."""
from __future__ import annotations

import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path


ROOT = Path(__file__).resolve().parents[2]
EVAL_SCRIPT = Path(__file__).resolve().parent / "eval_uk_shift.py"
DEFAULT_JSON = ROOT / "docs" / "vision-evaluation" / "latest" / "uk_shift.json"


class UkShiftSchemaTests(unittest.TestCase):
    def test_checked_in_json_passes_dry_run(self) -> None:
        self.assertTrue(DEFAULT_JSON.exists(), f"missing {DEFAULT_JSON}")
        completed = subprocess.run(
            [sys.executable, str(EVAL_SCRIPT), "--dry-run", "--output", str(DEFAULT_JSON)],
            cwd=str(ROOT),
            capture_output=True,
            text=True,
            check=False,
        )
        self.assertEqual(
            completed.returncode,
            0,
            msg=completed.stderr or completed.stdout,
        )

    def test_gap_row_schema_fails_dry_run(self) -> None:
        gap = {
            "region": "UK",
            "status": "missing",
            "f1": None,
            "note": "RampNet/Hugging Face UK-shift evaluation was not run. Do not invent F1.",
        }
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "uk_shift.json"
            path.write_text(json.dumps(gap, indent=2), encoding="utf-8")
            completed = subprocess.run(
                [sys.executable, str(EVAL_SCRIPT), "--dry-run", "--output", str(path)],
                cwd=str(ROOT),
                capture_output=True,
                text=True,
                check=False,
            )
            self.assertNotEqual(completed.returncode, 0)
            combined = (completed.stderr or "") + (completed.stdout or "")
            self.assertIn("empty gap-row schema", combined)

    def test_missing_file_fails_dry_run(self) -> None:
        missing = ROOT / "docs" / "vision-evaluation" / "latest" / "does-not-exist-uk_shift.json"
        completed = subprocess.run(
            [sys.executable, str(EVAL_SCRIPT), "--dry-run", "--output", str(missing)],
            cwd=str(ROOT),
            capture_output=True,
            text=True,
            check=False,
        )
        self.assertNotEqual(completed.returncode, 0)

    def test_city_shift_f1_is_not_uk_f1(self) -> None:
        payload = json.loads(DEFAULT_JSON.read_text(encoding="utf-8"))
        self.assertNotIn("uk_f1", payload)
        self.assertIsNone(payload["ukShift"]["f1"])
        self.assertAlmostEqual(float(payload["cityShift"]["f1"]), 0.7927, places=3)
        london = payload["london_mapillary_125"]
        self.assertIsNone(london["f1"])
        self.assertIn(london["status"], {"awaiting_human_review", "blocked_no_token"})

    def test_copied_uk_f1_fails_dry_run(self) -> None:
        payload = json.loads(DEFAULT_JSON.read_text(encoding="utf-8"))
        payload["uk_f1"] = payload["cityShift"]["f1"]
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "uk_shift.json"
            path.write_text(json.dumps(payload), encoding="utf-8")
            completed = subprocess.run(
                [sys.executable, str(EVAL_SCRIPT), "--dry-run", "--output", str(path)],
                cwd=str(ROOT),
                capture_output=True,
                text=True,
                check=False,
            )
            self.assertNotEqual(completed.returncode, 0)


if __name__ == "__main__":
    unittest.main()

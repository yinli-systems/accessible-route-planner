"""Assist describe is a separate contract from crop review (no GPU)."""
from __future__ import annotations

import json
import unittest
from pathlib import Path

from assist_describe import (
    STUB_SCENE,
    describe_scene,
    load_prompt,
    parse_describe,
    strip_crop_fields,
)
from local_vlm import FIXTURE_JPEG, FOR_ROUTE_DECISION, StubBackend


HERE = Path(__file__).resolve().parent


class PromptTests(unittest.TestCase):
    def test_prompts_are_guidedog_not_rampnet(self) -> None:
        scene = load_prompt("scene")
        ocr = load_prompt("ocr")
        self.assertIn("GuideDog", scene)
        self.assertIn("STEPS", scene)
        self.assertNotIn('"ramp"', scene)
        self.assertNotIn('"tactile"', scene)
        self.assertNotIn('"F1"', scene)
        self.assertIn("ocr", ocr.lower())


class ParseTests(unittest.TestCase):
    def test_crop_json_without_utterance_is_rejected(self) -> None:
        crop = {
            "ramp": "ramp",
            "tactile": True,
            "surface": "asphalt",
            "obstacle": False,
            "confidence": 0.9,
            "abstain": False,
            "explanation": "kerb",
        }
        self.assertIsNone(parse_describe(json.dumps(crop)))

    def test_assist_json_strips_crop_keys(self) -> None:
        raw = {
            "mode": "scene",
            "utterance": "Bin at 11 o'clock, two steps.",
            "clock": "11 o'clock",
            "ocr": [],
            "hazard": None,
            "confidence": 0.6,
            "abstain": False,
            "ramp": "ramp",
            "tactile": True,
        }
        parsed = parse_describe(raw)
        self.assertIsNotNone(parsed)
        cleaned = strip_crop_fields(parsed)  # type: ignore[arg-type]
        self.assertNotIn("ramp", cleaned)
        self.assertNotIn("tactile", cleaned)
        self.assertFalse(cleaned["forRouteDecision"])
        self.assertEqual(cleaned["utterance"], "Bin at 11 o'clock, two steps.")

    def test_malformed_is_none(self) -> None:
        self.assertIsNone(parse_describe("not-json"))
        self.assertIsNone(parse_describe({"utterance": ""}))


class DescribeTests(unittest.TestCase):
    def test_stub_scene_does_not_look_like_crop_review(self) -> None:
        result = describe_scene(
            [{"path": str(FIXTURE_JPEG)}],
            backend=StubBackend(),
        )
        self.assertEqual(result["utterance"], STUB_SCENE["utterance"])
        self.assertFalse(result["forRouteDecision"])
        self.assertIs(result["forRouteDecision"], FOR_ROUTE_DECISION)
        self.assertNotIn("ramp", result)
        self.assertNotIn("tactile", result)
        self.assertTrue(result["notCropReview"])
        self.assertFalse(result["writesOverlays"])

    def test_no_image_abstains(self) -> None:
        result = describe_scene([], backend=StubBackend())
        self.assertTrue(result["abstain"])
        self.assertIn("photo", result["utterance"].lower())

    def test_ocr_mode_stub(self) -> None:
        result = describe_scene(
            [{"path": str(FIXTURE_JPEG)}],
            mode="ocr",
            backend=StubBackend(),
        )
        self.assertEqual(result["mode"], "ocr")
        self.assertIn("WAY OUT", result["ocr"])


class FastApiAssistTests(unittest.TestCase):
    def test_describe_and_review_stay_split(self) -> None:
        try:
            from fastapi.testclient import TestClient
            from serve_local_vlm import create_app
        except ImportError:
            self.skipTest("fastapi is not installed")
        app = create_app(backend=StubBackend())
        with TestClient(app) as client:
            data = FIXTURE_JPEG.read_bytes()
            b64 = __import__("base64").b64encode(data).decode("ascii")
            describe = client.post(
                "/v1/assist/describe",
                json={"images": [{"imageBase64": b64}], "mode": "scene"},
            )
            self.assertEqual(describe.status_code, 200)
            body = describe.json()
            self.assertIn("utterance", body)
            self.assertNotIn("ramp", body)
            self.assertFalse(body["forRouteDecision"])

            review = client.post(
                "/v1/local-vlm/review",
                json={"images": [{"imageBase64": b64}], "osmTags": {"kerb": "lowered"}},
            )
            self.assertEqual(review.status_code, 200)
            crop = review.json()
            self.assertIn("ramp", crop)
            self.assertNotIn("utterance", crop)

            ocr = client.post(
                "/v1/assist/ocr",
                json={"images": [{"imageBase64": b64}]},
            )
            self.assertEqual(ocr.status_code, 200)
            self.assertEqual(ocr.json()["mode"], "ocr")


if __name__ == "__main__":
    unittest.main()

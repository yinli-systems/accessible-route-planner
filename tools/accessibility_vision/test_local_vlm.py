"""Unit tests for the local multimodal crop reviewer (no GPU required)."""
from __future__ import annotations

import json
import unittest
from pathlib import Path

from crop_vlm_review import FOR_ROUTE_DECISION as CROP_FOR_ROUTE
from crop_vlm_review import parse_proposal, proposal_to_overlay
from local_vlm import (
    FIXTURE_JPEG,
    FOR_ROUTE_DECISION,
    INCLUSIVE_MOBILITY_CITATION,
    JPEG_MAGIC,
    PRIMARY_MLX_MODEL,
    StubBackend,
    decode_image_input,
    is_jpeg,
    parse_review,
    review_crop,
    review_to_candidates,
)


HERE = Path(__file__).resolve().parent


class FixtureImageTests(unittest.TestCase):
    def test_tiny_jpeg_is_present_and_decodable(self) -> None:
        self.assertTrue(FIXTURE_JPEG.is_file(), f"missing {FIXTURE_JPEG}")
        data = FIXTURE_JPEG.read_bytes()
        self.assertTrue(is_jpeg(data), "fixture must be a JPEG (SOI marker)")
        self.assertLess(len(data), 80_000)
        decoded = decode_image_input({"path": str(FIXTURE_JPEG)})
        self.assertIsNotNone(decoded)
        self.assertEqual(decoded[:3], JPEG_MAGIC)
        as_b64 = decode_image_input(
            {"imageBase64": __import__("base64").b64encode(data).decode("ascii")}
        )
        self.assertEqual(as_b64[:3], JPEG_MAGIC)


class SchemaTests(unittest.TestCase):
    def test_parse_failure_is_none_then_review_abstains(self) -> None:
        self.assertIsNone(parse_review("not-json"))
        self.assertIsNone(parse_review('{"ramp":"maybe","tactile":null,"surface":null,"obstacle":null,"confidence":0.9,"abstain":false,"explanation":"x"}'))
        self.assertIsNone(parse_review({"ramp": "ramp"}))
        result = review_crop(
            [{"path": str(FIXTURE_JPEG)}],
            backend=_BrokenBackend(),
        )
        self.assertTrue(result["abstain"])
        self.assertFalse(result["forRouteDecision"])
        self.assertIs(result["forRouteDecision"], FOR_ROUTE_DECISION)

    def test_stub_with_fixture_returns_schema_even_without_weights(self) -> None:
        result = review_crop(
            [{"path": str(FIXTURE_JPEG)}],
            osm={"kerb": "lowered", "tactile_paving": "yes", "surface": "asphalt"},
            backend=StubBackend(),
        )
        for key in ("ramp", "tactile", "surface", "obstacle", "confidence", "abstain", "explanation"):
            self.assertIn(key, result)
        self.assertEqual(result["ramp"], "ramp")
        self.assertFalse(result["forRouteDecision"])
        self.assertIn("Inclusive Mobility", result["inclusiveMobility"])
        self.assertIn("gov.uk", INCLUSIVE_MOBILITY_CITATION)
        overlay = proposal_to_overlay(result, human_accepted=False)
        self.assertIsNotNone(overlay)
        self.assertFalse(overlay["forRouteDecision"])
        self.assertFalse(overlay["canAffectRouteCost"])
        self.assertEqual(overlay["promotionState"], "pending")

    def test_stub_without_osm_abstains_and_does_not_overlay(self) -> None:
        result = review_crop([{"path": str(FIXTURE_JPEG)}], backend=StubBackend())
        self.assertTrue(result["abstain"])
        self.assertIsNone(proposal_to_overlay(result, human_accepted=True))

    def test_candidates_mapping_never_sets_route_decision(self) -> None:
        review = review_crop(
            [{"path": str(FIXTURE_JPEG)}],
            osm={"kerb": "flush"},
            backend=StubBackend(),
        )
        mapped = review_to_candidates(review)
        self.assertFalse(mapped["forRouteDecision"])
        self.assertTrue(any(row["attribute"] == "curb_ramp" for row in mapped["candidates"]))

    def test_crop_vlm_client_still_parses_explanation(self) -> None:
        self.assertIs(CROP_FOR_ROUTE, False)
        parsed = parse_proposal(
            json.dumps(
                {
                    "ramp": "no_ramp",
                    "tactile": False,
                    "surface": "cobblestone",
                    "obstacle": True,
                    "confidence": 0.81,
                    "abstain": False,
                    "explanation": "Raised kerb, no blister paving.",
                }
            )
        )
        self.assertIsNotNone(parsed)
        self.assertEqual(parsed["explanation"], "Raised kerb, no blister paving.")
        self.assertFalse(parsed["forRouteDecision"])


class FastApiClientTests(unittest.TestCase):
    def test_review_endpoint_with_fixture(self) -> None:
        try:
            from fastapi.testclient import TestClient
            from serve_local_vlm import create_app
        except ImportError:
            self.skipTest("fastapi is not installed")
        app = create_app(backend=StubBackend())
        with TestClient(app) as client:
            health = client.get("/health")
            self.assertEqual(health.status_code, 200)
            self.assertFalse(health.json()["forRouteDecision"])
            self.assertTrue(health.json()["notUkF1"])
            self.assertEqual(health.json()["primaryModel"], PRIMARY_MLX_MODEL)
            data = FIXTURE_JPEG.read_bytes()
            b64 = __import__("base64").b64encode(data).decode("ascii")
            response = client.post(
                "/v1/local-vlm/review",
                json={
                    "images": [{"imageBase64": b64}],
                    "osmTags": {"kerb": "lowered"},
                    "slopePercent": None,
                },
            )
            self.assertEqual(response.status_code, 200)
            body = response.json()
            self.assertFalse(body["forRouteDecision"])
            self.assertIn("explanation", body)
            self.assertIn(body["ramp"], ("ramp", "no_ramp", None))


class _BrokenBackend:
    name = "broken"
    model_id = "none"

    def generate_text(self, prompt: str, images: list[bytes]) -> str:
        return "this is not json {"


if __name__ == "__main__":
    unittest.main()

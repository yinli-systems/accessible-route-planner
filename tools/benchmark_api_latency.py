#!/usr/bin/env python3
"""Repeatable HTTP latency benchmark for the AccessCity API.

This is intentionally a client-side smoke/load probe, not a production capacity
claim. Run it against the same build, database, cache, route graph, and upstream
configuration for before/after comparisons.
"""

from __future__ import annotations

import argparse
import concurrent.futures
import http.client
import json
import os
import threading
import time
from dataclasses import dataclass
from pathlib import Path
from urllib.parse import urlsplit


ROUTE_BODY = {
    "start": {"x": -1.8904, "y": 52.4862},
    "end": {"x": -1.8894, "y": 52.4862},
    "profile": "standard",
    "safetyWeight": 0.5,
    "preferences": [],
}


@dataclass(frozen=True)
class Endpoint:
    name: str
    method: str
    path: str
    body: dict | None = None
    expected: tuple[int, ...] = (200,)
    auth: bool = False


@dataclass(frozen=True)
class Sample:
    status: int
    elapsed_ms: float
    error: str | None = None


def endpoint_catalog() -> list[Endpoint]:
    return [
        Endpoint("health", "GET", "/health"),
        Endpoint("health.live", "GET", "/health/live"),
        Endpoint("health.ready", "GET", "/health/ready"),
        Endpoint("auth.oauth.providers", "GET", "/api/v1/auth/oauth/providers"),
        Endpoint(
            "auth.oauth.authorize",
            "GET",
            "/api/v1/auth/oauth/google/authorize?redirectUri=https%3A%2F%2Fexample.com%2Foauth%2Fcallback&state=latency",
            expected=(200, 400, 501),
        ),
        Endpoint("auth.session", "GET", "/api/v1/auth/session", auth=True),
        Endpoint("account.profile", "GET", "/api/v1/account/profile", auth=True),
        Endpoint("account.notifications", "GET", "/api/v1/account/notifications", auth=True),
        Endpoint(
            "admin.osm.import_job",
            "GET",
            "/api/v1/admin/osm/import-jobs/00000000-0000-0000-0000-000000000000",
            expected=(200, 403, 404),
            auth=True,
        ),
        Endpoint("dashboard.summary", "GET", "/api/v1/dashboard/summary"),
        Endpoint("dashboard.heat_map", "GET", "/api/v1/dashboard/heat-map"),
        Endpoint("dashboard.infrastructure_feed", "GET", "/api/v1/dashboard/infrastructure-feed?limit=10"),
        Endpoint("hazards.list", "GET", "/api/v1/hazards?minLat=52.45&minLng=-1.95&maxLat=52.52&maxLng=-1.88"),
        Endpoint("hazards.page", "GET", "/api/v1/hazards/page?status=Reported&limit=25"),
        Endpoint("hazards.by_id", "GET", "/api/v1/hazards/00000000-0000-0000-0000-000000000000", expected=(200, 404)),
        Endpoint("hazards.photo", "GET", "/api/v1/hazards/photos/latency-fixture-not-found.jpg", expected=(200, 404)),
        Endpoint("integrations.status", "GET", "/api/v1/integrations/status"),
        Endpoint("spatial.poi", "GET", "/api/v1/spatial/poi?lat=52.4862&lng=-1.8904&radius=500"),
        Endpoint("spatial.overlay.hazards", "GET", "/api/v1/spatial/map-overlay?layerName=hazards"),
        Endpoint("spatial.overlay.infrastructure", "GET", "/api/v1/spatial/map-overlay?layerName=infrastructure"),
        Endpoint("spatial.infrastructure.profile", "GET", "/api/v1/spatial/infrastructure/1/accessibility-profile", expected=(200, 404)),
        Endpoint(
            "spatial.infrastructure.verifications",
            "GET",
            "/api/v1/spatial/infrastructure/1/accessibility-verifications",
            expected=(200, 404),
            auth=True,
        ),
        Endpoint("safe_haven.nearby", "GET", "/api/v1/safe-haven/nearby?lat=52.4862&lng=-1.8904&radius=500", expected=(200, 503)),
        Endpoint("geocoding.search", "GET", "/api/v1/geocoding/search?query=Birmingham", expected=(200, 503)),
        Endpoint("geocoding.reverse", "GET", "/api/v1/geocoding/reverse?lat=52.4778&lon=-1.8983", expected=(200, 503)),
        Endpoint("routing.risk", "GET", "/api/v1/routing/risk-score?lat=52.4862&lng=-1.8904&radius=200"),
        Endpoint("routing.ai_risk", "GET", "/api/v1/routing/ai-risk-score?lat=52.4862&lng=-1.8904&radius=200"),
        Endpoint("routing.hazard_blend", "GET", "/api/v1/routing/hazard-blend-risk?lat=52.4862&lng=-1.8904&radius=200"),
        Endpoint("routing.route_graph_status", "GET", "/api/v1/routing/route-graph/status"),
        Endpoint("routing.job_status", "GET", "/api/v1/routing/jobs/latency-fixture-not-found", expected=(200, 404)),
        Endpoint("ai.hazard_enrichment", "GET", "/api/v1/ai-assist/hazards/00000000-0000-0000-0000-000000000000/enrichment", expected=(200, 404, 503)),
        Endpoint("ai.infrastructure_review", "GET", "/api/v1/ai-assist/infrastructure/1/accessibility-review", expected=(200, 404, 503)),
        Endpoint("tiles.pbf", "GET", "/api/v1/tiles/10/512/340.pbf", expected=(200, 204), auth=True),
        Endpoint("tiles.profile", "GET", "/api/v1/tiles/10/512/340/profile", auth=True),
        Endpoint("offline.bundle", "GET", "/api/v1/offlinemap/bundle?minLat=52.48&minLng=-1.90&maxLat=52.49&maxLng=-1.88", auth=True),
        Endpoint("routing.safe_path", "POST", "/api/v1/routing/safe-path", ROUTE_BODY, expected=(200, 202, 404, 503, 504)),
        Endpoint("routing.safe_path_options", "POST", "/api/v1/routing/safe-path/options", ROUTE_BODY, expected=(200, 202, 404, 503, 504)),
        Endpoint("routing.safe_path_async", "POST", "/api/v1/routing/safe-path/async", ROUTE_BODY, expected=(202, 503)),
    ]


class HttpProbe:
    def __init__(self, base_url: str, token: str | None, timeout: float) -> None:
        parsed = urlsplit(base_url)
        if parsed.scheme not in {"http", "https"} or not parsed.netloc:
            raise ValueError(f"Invalid base URL: {base_url}")
        self.scheme = parsed.scheme
        self.host = parsed.hostname or ""
        self.port = parsed.port or (443 if parsed.scheme == "https" else 80)
        self.base_path = parsed.path.rstrip("/")
        self.token = token
        self.timeout = timeout
        self._connection: http.client.HTTPConnection | http.client.HTTPSConnection | None = None

    def _get_connection(self) -> http.client.HTTPConnection | http.client.HTTPSConnection:
        if self._connection is None:
            self._connection = (
                http.client.HTTPSConnection(self.host, self.port, timeout=self.timeout)
                if self.scheme == "https"
                else http.client.HTTPConnection(self.host, self.port, timeout=self.timeout)
            )
        return self._connection

    def _reset_connection(self) -> None:
        if self._connection is not None:
            self._connection.close()
            self._connection = None

    def request(self, endpoint: Endpoint) -> Sample:
        body = json.dumps(endpoint.body).encode() if endpoint.body is not None else None
        headers = {"Accept": "application/json", "Connection": "keep-alive"}
        if body is not None:
            headers["Content-Type"] = "application/json"
        if endpoint.auth and self.token:
            headers["Authorization"] = f"Bearer {self.token}"

        started = time.perf_counter()
        try:
            connection = self._get_connection()
            connection.request(endpoint.method, f"{self.base_path}{endpoint.path}", body=body, headers=headers)
            response = connection.getresponse()
            response.read()
            elapsed_ms = (time.perf_counter() - started) * 1000
            if response.will_close:
                self._reset_connection()
            return Sample(response.status, elapsed_ms)
        except Exception as exc:  # Keep one failed request from aborting the distribution.
            elapsed_ms = (time.perf_counter() - started) * 1000
            self._reset_connection()
            return Sample(0, elapsed_ms, f"{type(exc).__name__}: {exc}")


def percentile(values: list[float], p: float) -> float | None:
    if not values:
        return None
    if len(values) == 1:
        return values[0]
    rank = (len(values) - 1) * p / 100
    lower = int(rank)
    upper = min(lower + 1, len(values) - 1)
    return values[lower] + (values[upper] - values[lower]) * (rank - lower)


def run_one(probe: HttpProbe, endpoint: Endpoint) -> Sample:
    return probe.request(endpoint)


def measure_endpoint(
    base_url: str,
    token: str | None,
    endpoint: Endpoint,
    warmup: int,
    requests: int,
    concurrency: int,
    timeout: float,
) -> dict:
    cold = HttpProbe(base_url, token, timeout).request(endpoint)
    for _ in range(warmup):
        HttpProbe(base_url, token, timeout).request(endpoint)

    thread_state = threading.local()

    def run_request(_: int) -> Sample:
        probe = getattr(thread_state, "probe", None)
        if probe is None:
            probe = HttpProbe(base_url, token, timeout)
            thread_state.probe = probe
        return run_one(probe, endpoint)

    started = time.perf_counter()
    with concurrent.futures.ThreadPoolExecutor(max_workers=concurrency) as executor:
        samples = list(executor.map(run_request, range(requests)))
    wall_ms = (time.perf_counter() - started) * 1000

    elapsed = sorted(sample.elapsed_ms for sample in samples)
    successful = [sample for sample in samples if sample.status in endpoint.expected]
    status_counts: dict[str, int] = {}
    errors: list[str] = []
    for sample in samples:
        status_counts[str(sample.status)] = status_counts.get(str(sample.status), 0) + 1
        if sample.error and len(errors) < 3:
            errors.append(sample.error)

    return {
        "expectedStatuses": list(endpoint.expected),
        "cold": {
            "status": cold.status,
            "expected": cold.status in endpoint.expected,
            "elapsedMs": round(cold.elapsed_ms, 3),
            "error": cold.error,
        },
        "warm": {
            "requests": requests,
            "concurrency": concurrency,
            "successes": len(successful),
            "failures": requests - len(successful),
            "statusCounts": status_counts,
            "wallMs": round(wall_ms, 3),
            "throughputRps": round(requests / (wall_ms / 1000), 3) if wall_ms else None,
            "p50Ms": round(percentile(elapsed, 50) or 0, 3),
            "p95Ms": round(percentile(elapsed, 95) or 0, 3),
            "p99Ms": round(percentile(elapsed, 99) or 0, 3),
            "minMs": round(min(elapsed), 3) if elapsed else None,
            "maxMs": round(max(elapsed), 3) if elapsed else None,
            "sampleErrors": errors,
        },
    }


def print_summary(results: dict[str, dict]) -> None:
    print("name\tcold_ms\tp50_ms\tp95_ms\tp99_ms\tthroughput_rps\tfailures")
    for name, result in results.items():
        warm = result["warm"]
        print(
            f"{name}\t{result['cold']['elapsedMs']:.2f}\t{warm['p50Ms']:.2f}\t"
            f"{warm['p95Ms']:.2f}\t{warm['p99Ms']:.2f}\t{warm['throughputRps'] or 0:.2f}\t"
            f"{warm['failures']}"
        )


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--base-url", default=os.environ.get("ACCESSCITY_BASE_URL", "http://127.0.0.1:18081"))
    parser.add_argument("--token", default=os.environ.get("ACCESSCITY_TOKEN"))
    parser.add_argument("--requests", type=int, default=20)
    parser.add_argument("--concurrency", type=int, default=8)
    parser.add_argument("--warmup", type=int, default=2)
    parser.add_argument("--timeout", type=float, default=15)
    parser.add_argument("--output", type=Path)
    parser.add_argument("--only", nargs="*", help="Only benchmark endpoint names listed here")
    parser.add_argument(
        "--fail-on-unexpected",
        action="store_true",
        help="Return non-zero if any cold or warm sample has an unexpected status; requires --token for authenticated endpoints.",
    )
    args = parser.parse_args()

    if args.requests < 1 or args.concurrency < 1 or args.warmup < 0:
        parser.error("--requests and --concurrency must be positive; --warmup cannot be negative")

    catalog = endpoint_catalog()
    if args.only:
        wanted = set(args.only)
        catalog = [endpoint for endpoint in catalog if endpoint.name in wanted]
        missing = wanted - {endpoint.name for endpoint in catalog}
        if missing:
            parser.error(f"Unknown endpoint names: {', '.join(sorted(missing))}")

    if args.fail_on_unexpected and any(endpoint.auth for endpoint in catalog) and not args.token:
        parser.error("--fail-on-unexpected requires --token when authenticated endpoints are selected")

    benchmark = {
        "baseUrl": args.base_url,
        "requests": args.requests,
        "concurrency": args.concurrency,
        "warmup": args.warmup,
        "timeoutSeconds": args.timeout,
        "authenticated": bool(args.token),
        "endpoints": {},
    }
    for endpoint in catalog:
        print(f"measuring {endpoint.name} ...", flush=True)
        benchmark["endpoints"][endpoint.name] = measure_endpoint(
            args.base_url,
            args.token,
            endpoint,
            args.warmup,
            args.requests,
            args.concurrency,
            args.timeout,
        )

    print_summary(benchmark["endpoints"])
    unexpected = [
        {
            "name": name,
            "phase": phase,
            "count": 1,
            "status": sample["status"],
            "expectedStatuses": result["expectedStatuses"],
        }
        for name, result in benchmark["endpoints"].items()
        for phase, sample in [("cold", result["cold"])]
        if not sample["expected"]
    ]
    unexpected.extend(
        {
            "name": name,
            "phase": "warm",
            "count": count,
            "status": status,
            "expectedStatuses": result["expectedStatuses"],
        }
        for name, result in benchmark["endpoints"].items()
        for status, count in result["warm"]["statusCounts"].items()
        if int(status) not in result["expectedStatuses"] and count > 0
    )
    benchmark["unexpected"] = unexpected
    benchmark["unexpectedCount"] = sum(sample["count"] for sample in unexpected)
    if unexpected:
        print(f"unexpected_samples={benchmark['unexpectedCount']}")
        for sample in unexpected[:10]:
            print(
                f"unexpected\t{sample['name']}\t{sample['phase']}\tstatus={sample['status']}\n"
                f"  expected={sample['expectedStatuses']}"
            )
    if args.output:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(json.dumps(benchmark, indent=2) + "\n", encoding="utf-8")
        print(f"wrote {args.output}")
    return 1 if args.fail_on_unexpected and unexpected else 0


if __name__ == "__main__":
    raise SystemExit(main())

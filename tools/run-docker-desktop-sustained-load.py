#!/usr/bin/env python3
"""Run a bounded mixed API sustained-load test through a Docker Desktop gateway."""

from __future__ import annotations

import argparse
import json
import os
import statistics
import subprocess
import time
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timezone
from pathlib import Path

from benchmark_api_latency import Endpoint, HttpProbe, endpoint_catalog


SUSTAINED_ENDPOINTS = (
    "health.ready",
    "hazards.list",
    "spatial.poi",
    "routing.risk",
    "routing.safe_path_async",
)


def percentile(values: list[float], p: float) -> float | None:
    if not values:
        return None
    values = sorted(values)
    if len(values) == 1:
        return values[0]
    rank = (len(values) - 1) * p / 100
    lower = int(rank)
    upper = min(lower + 1, len(values) - 1)
    return values[lower] + (values[upper] - values[lower]) * (rank - lower)


def require_docker_desktop() -> None:
    try:
        result = subprocess.run(
            ["docker", "--context", "desktop-linux", "info", "--format", "{{.OperatingSystem}}"],
            check=False,
            capture_output=True,
            text=True,
            timeout=10,
        )
    except (OSError, subprocess.TimeoutExpired) as exc:
        raise SystemExit(f"Docker Desktop check failed: {exc}") from exc

    operating_system = result.stdout.strip()
    context = subprocess.run(
        ["docker", "context", "show"],
        check=False,
        capture_output=True,
        text=True,
        timeout=10,
    ).stdout.strip()
    if result.returncode != 0 or "Docker Desktop" not in operating_system or context != "desktop-linux":
        raise SystemExit(
            "Refusing to run: Docker Desktop context/runtime is not active "
            f"(context={context or 'unavailable'}, engine={operating_system or 'unavailable'})."
        )


def run_worker(
    worker_id: int,
    endpoints: list[Endpoint],
    base_url: str,
    token: str | None,
    deadline: float,
    timeout: float,
    target_rps: float,
    worker_count: int,
) -> list[dict]:
    probe = HttpProbe(base_url, token, timeout)
    interval = worker_count / target_rps if target_rps > 0 else 0.0
    next_due = time.monotonic()
    index = worker_id
    samples: list[dict] = []

    while time.monotonic() < deadline:
        if interval:
            delay = next_due - time.monotonic()
            if delay > 0:
                time.sleep(delay)
            next_due += interval

        endpoint = endpoints[index % len(endpoints)]
        index += worker_count
        sample = probe.request(endpoint)
        samples.append(
            {
                "endpoint": endpoint.name,
                "status": sample.status,
                "elapsedMs": round(sample.elapsed_ms, 3),
                "expected": sample.status in endpoint.expected,
                "error": sample.error,
            }
        )

        # If the process was descheduled for a long time, do not issue a burst
        # to catch up; preserve the requested arrival-rate ceiling.
        if interval and next_due < time.monotonic() - interval:
            next_due = time.monotonic()

    return samples


def summarize(samples: list[dict]) -> dict:
    by_endpoint: dict[str, list[dict]] = {}
    for sample in samples:
        by_endpoint.setdefault(sample["endpoint"], []).append(sample)

    endpoint_summary: dict[str, dict] = {}
    for name, endpoint_samples in sorted(by_endpoint.items()):
        latencies = [float(sample["elapsedMs"]) for sample in endpoint_samples]
        status_counts: dict[str, int] = {}
        unexpected = 0
        errors: list[str] = []
        for sample in endpoint_samples:
            status = str(sample["status"])
            status_counts[status] = status_counts.get(status, 0) + 1
            if not sample["expected"]:
                unexpected += 1
            if sample["error"] and sample["error"] not in errors and len(errors) < 3:
                errors.append(sample["error"])

        endpoint_summary[name] = {
            "requests": len(endpoint_samples),
            "unexpected": unexpected,
            "unexpectedRate": unexpected / len(endpoint_samples),
            "statusCounts": status_counts,
            "p50Ms": percentile(latencies, 50),
            "p95Ms": percentile(latencies, 95),
            "p99Ms": percentile(latencies, 99),
            "minMs": min(latencies),
            "maxMs": max(latencies),
            "meanMs": statistics.fmean(latencies),
            "sampleErrors": errors,
        }

    latencies = [float(sample["elapsedMs"]) for sample in samples]
    unexpected = sum(1 for sample in samples if not sample["expected"])
    return {
        "requests": len(samples),
        "unexpected": unexpected,
        "unexpectedRate": unexpected / len(samples) if samples else 1.0,
        "p50Ms": percentile(latencies, 50),
        "p95Ms": percentile(latencies, 95),
        "p99Ms": percentile(latencies, 99),
        "minMs": min(latencies) if latencies else None,
        "maxMs": max(latencies) if latencies else None,
        "meanMs": statistics.fmean(latencies) if latencies else None,
        "endpoints": endpoint_summary,
    }


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--base-url", default=os.environ.get("ACCESSCITY_BASE_URL", "http://127.0.0.1:8080"))
    parser.add_argument("--token", default=os.environ.get("ACCESSCITY_TOKEN"))
    parser.add_argument("--duration-seconds", type=float, default=float(os.environ.get("DURATION_SECONDS", "300")))
    parser.add_argument("--concurrency", type=int, default=int(os.environ.get("CONCURRENCY", "16")))
    parser.add_argument("--target-rps", type=float, default=float(os.environ.get("TARGET_RPS", "20")))
    parser.add_argument("--timeout", type=float, default=8)
    parser.add_argument("--max-unexpected-rate", type=float, default=0.02)
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()

    if args.duration_seconds <= 0 or args.concurrency <= 0 or args.target_rps <= 0:
        parser.error("duration, concurrency, and target-rps must be positive")
    if not 0 <= args.max_unexpected_rate <= 1:
        parser.error("max-unexpected-rate must be between 0 and 1")

    require_docker_desktop()
    catalog = {endpoint.name: endpoint for endpoint in endpoint_catalog()}
    try:
        endpoints = [catalog[name] for name in SUSTAINED_ENDPOINTS]
    except KeyError as exc:
        raise SystemExit(f"sustained endpoint is missing from benchmark catalog: {exc}") from exc

    ready_probe = HttpProbe(args.base_url, args.token, args.timeout).request(catalog["health.ready"])
    if ready_probe.status != 200:
        raise SystemExit(f"gateway is not ready: status={ready_probe.status} error={ready_probe.error}")

    started = time.monotonic()
    deadline = started + args.duration_seconds
    with ThreadPoolExecutor(max_workers=args.concurrency) as executor:
        futures = [
            executor.submit(
                run_worker,
                worker_id,
                endpoints,
                args.base_url,
                args.token,
                deadline,
                args.timeout,
                args.target_rps,
                args.concurrency,
            )
            for worker_id in range(args.concurrency)
        ]
        samples = [sample for future in futures for sample in future.result()]

    elapsed_seconds = time.monotonic() - started
    result = {
        "baseUrl": args.base_url,
        "startedAtUtc": datetime.now(timezone.utc).isoformat(),
        "durationSeconds": elapsed_seconds,
        "targetRps": args.target_rps,
        "concurrency": args.concurrency,
        "timeoutSeconds": args.timeout,
        "authenticated": bool(args.token),
        "workload": list(SUSTAINED_ENDPOINTS),
        "summary": summarize(samples),
    }
    actual_rps = len(samples) / elapsed_seconds if elapsed_seconds else 0
    result["actualRps"] = actual_rps

    summary = result["summary"]
    print(
        f"requests={summary['requests']} actual_rps={actual_rps:.2f} "
        f"unexpected={summary['unexpected']} rate={summary['unexpectedRate']:.4f} "
        f"p50={summary['p50Ms']:.2f}ms p95={summary['p95Ms']:.2f}ms "
        f"p99={summary['p99Ms']:.2f}ms"
    )
    for name, endpoint in summary["endpoints"].items():
        print(
            f"{name}\trequests={endpoint['requests']} unexpected={endpoint['unexpected']} "
            f"p50={endpoint['p50Ms']:.2f}ms p95={endpoint['p95Ms']:.2f}ms "
            f"p99={endpoint['p99Ms']:.2f}ms status={endpoint['statusCounts']}"
        )

    if args.output:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
        print(f"wrote {args.output}")

    return 1 if summary["unexpectedRate"] > args.max_unexpected_rate else 0


if __name__ == "__main__":
    raise SystemExit(main())

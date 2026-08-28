# API latency benchmark

`tools/benchmark_api_latency.py` measures the API from the client boundary and
reports the first request, warm-cache p50/p95/p99, throughput, status counts, and
failures for the main read, spatial, tile, and routing operations.

It is a reproducibility tool, not a production capacity claim. Record the API
commit, database/cache image, OSM fixture or city extract, route graph version,
OSRM endpoint, CPU architecture, and whether the sample is direct-to-API or
through the gateway before comparing two runs.

The catalog is intentionally explicit. Before promoting a run, compare it with
the runtime OpenAPI document:

```bash
python3 tools/check_api_benchmark_coverage.py \
  --base-url http://127.0.0.1:8080
```

The check fails on uncovered safe GET operations. Identifier-based reads and
mutations are listed separately and need disposable seeded fixtures; they must
not be silently treated as covered by a representative endpoint.

## Run

```bash
python3 tools/benchmark_api_latency.py \
  --base-url http://127.0.0.1:18081 \
  --token "$ACCESSCITY_TOKEN" \
  --requests 20 \
  --concurrency 8 \
  --warmup 2 \
  --fail-on-unexpected \
  --output work/api-latency.json
```

For a focused route comparison:

```bash
python3 tools/benchmark_api_latency.py \
  --only routing.safe_path routing.safe_path_options routing.safe_path_async \
  --token "$ACCESSCITY_TOKEN" \
  --requests 30 --concurrency 8 --fail-on-unexpected
```

For a bounded Docker Desktop sustained-load run through the gateway:

```bash
python3 tools/run-docker-desktop-sustained-load.py \
  --base-url http://127.0.0.1:8080 \
  --duration-seconds 300 --target-rps 20 --concurrency 16 \
  --output work/sustained-load.json
```

The latency runner records unexpected cold and warm statuses. Use
`--fail-on-unexpected` for a promotion gate; that mode requires an
`ACCESSCITY_TOKEN` (or `--token`) whenever an authenticated endpoint is in the
selected catalog. The sustained runner uses a fixed mix of readiness, hazard, POI, risk, and
async route-submit requests. It reports accepted fallback statuses separately
from unexpected statuses and exits non-zero when the unexpected-rate gate is
exceeded.

Compare runs with the same external dependency state. A route request that
falls back after an OSRM timeout is a different workload from a local graph hit;
keep status distributions and dependency metrics beside the latency numbers.

## Promotion gates

Use endpoint-specific gates rather than one global average:

- interactive reads: zero unexpected statuses and p95 under the product SLO;
- route sync: zero 5xx/504 in the supported graph corridor, with timeout/fallback
  rates reported separately;
- async route submit: fast 202 response, followed by a bounded completion rate;
- tiles/POI/offline: bounded payload size and no unvalidated coordinate expansion;
- every gate: repeat cold, warm, sustained, and dependency-failure runs.

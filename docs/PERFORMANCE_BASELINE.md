# Performance baseline and optimization notes

The table below is a historical development baseline captured on 2026-08-07
from the Release build on the local macOS arm64 machine. The API was reached
directly over loopback (`Kestrel -> API`), with task-local PostGIS and Redis,
an authenticated test user, and the repository OSM fixture. These are repeatable
development measurements, not production capacity or public-network SLO
evidence; the Docker Desktop gateway rerun is still pending.

## Measured latency

The benchmark command was:

```bash
python3 tools/benchmark_api_latency.py \
  --base-url http://127.0.0.1:18081 \
  --token "$ACCESSCITY_TOKEN" \
  --requests 15 --concurrency 8 --warmup 2 --timeout 8 \
  --output work/api-latency-final.json
```

Stable warm-path results from the final run:

| Endpoint | p50 | p95 | p99 | Failures |
| --- | ---: | ---: | ---: | ---: |
| dashboard summary | 1.29 ms | 2.47 ms | 2.83 ms | 0 |
| hazards list | 1.52 ms | 2.66 ms | 2.95 ms | 0 |
| hazards page, 100-request confirmation | 3.85 ms | 6.04 ms | 6.72 ms | 0 |
| spatial POI | 2.02 ms | 3.00 ms | 3.39 ms | 0 |
| risk score | 1.75 ms | 3.00 ms | 3.06 ms | 0 |
| vector tile | 1.98 ms | 2.41 ms | 2.70 ms | 0 |
| offline bundle | 9.47 ms | 18.40 ms | 20.38 ms | 0 |
| safe path, warm | 2.10 ms | 5.46 ms | 5.56 ms | 0 |
| safe path options | 1.95 ms | 3.13 ms | 3.15 ms | 0 |
| async route submit | 1.74 ms | 2.91 ms | 3.11 ms | 0 |

The same run had a `safe path` cold request of 983.74 ms. Earlier cold runs
against the public OSRM endpoint ranged from about 1 to 2.4 seconds. That
variance belongs to the upstream route service and network, not the local
PostGIS/Redis hot path. Local Compose and production now default to a
self-hosted OSRM foot instance (`docs/OSRM_SELF_HOSTED.md`). The public demo
host is not a configured default and is rejected outside Development.

## Offline city-sized graph validation

The real Birmingham PBF used by the profile contains 665,590 nodes,
1,437,046 edges, and 1,419 source shards without truncation. With the
production prepartitioned/corridor settings (`0.01` degree shards, `350m`
corridor padding, ALT enabled), four representative routes passed the graph
quality gate:

| Route | Source shards | Redis payload | Artifact | Cold load | Hot load |
| --- | ---: | ---: | ---: | ---: | ---: |
| Birmingham core | 2 | 1.15 MB | 5.39 MB | 19.7 ms | 7.2 ms |
| Cross-city | 13 | 5.80 MB | 27.43 MB | 53.1 ms | 99.4 ms |
| East-west | 4 | 2.24 MB | 10.50 MB | 16.2 ms | 2.7 ms |
| Jewellery core | 6 | 3.74 MB | 17.66 MB | 26.1 ms | 4.7 ms |

The graph quality gate passed with a maximum Redis payload of 5.80 MB and
maximum artifact of 27.43 MB. This validates offline graph construction and
serialization only; gateway latency, Redis/PostGIS runtime behavior, and
sustained request load still require the Docker Desktop runtime drill.

## Changes made

- Propagated request cancellation through spatial, tile, offline, dashboard,
  and safe-haven calls. Shared hazard cache fills are no longer cancelled by
  the first waiter; later requests can wait independently.
- Added deterministic validation for WGS84 coordinates, tile coordinates, and
  offline bounding-box size. This bounds work and payload expansion before a
  database or cache call.
- Added configurable OSRM routing through `ExternalApis:Osrm:BaseUrl` and
  removed the duplicate OSRM attempt in `safe-path/options` when alternatives
  fail. A dependency outage now falls back after one upstream attempt.
- Added a thread-local last-lookup fast path to the immutable H3 risk snapshot.
  Repeated route sample points now avoid the H3 coordinate-conversion
  allocation without locks or stale-snapshot reads.
- Added a monotonically increasing hazard snapshot version to risk-score cache
  keys. Hazard writes now bypass derived scores computed from the previous
  snapshot while the query layer falls back to authoritative PostGIS.
- Standardized API error envelopes and `X-Correlation-Id` propagation, added
  frontend timeout/refresh single-flight behavior, and made endpoint-class
  backpressure charge each request exactly once.
- Added an API benchmark tool with cold request, warm p50/p95/p99,
  concurrency, throughput, status counts, and failure samples. The protocol
  is documented in [API_LATENCY_BENCHMARK.md](API_LATENCY_BENCHMARK.md).
- Made message-bus subscriptions awaitable by hosted services so Kafka
  consumers cannot outlive the route worker during shutdown; added lifecycle
  regression tests for the in-memory subscription, route worker, handler
  unregistration, and periodic recovery service.

## Verification

- API Release build: 0 warnings, 0 errors.
- Test Release build: 0 warnings, 0 errors.
- Frontend lint and TypeScript typecheck passed; Jest: 46 suites, 135 tests
  passed.
- Playwright 1.62.1 executed the local web suite in installed Google Chrome:
  10 local/mock tests passed and 2 real-staging tests were skipped because no
  HTTPS staging URL and test credentials are configured. This proves local UI
  behavior only; the real staging gateway remains unverified.
- Backend Release build and format verification passed with 0 warnings and 0
  errors. The current full PostGIS/Redis suite attempt is 142 passed / 185
  failed out of 327; the failures are connection refusals on `127.0.0.1:5432`
  because Docker Desktop is still locked, not release evidence.
  The new message-bus lifecycle/recovery and route-worker shutdown regression
  tests pass 14/14 without
  external services. The full suite remains a required gate after Docker
  Desktop is unlocked.

## Next production gates

1. Run the benchmark through the real gateway/TLS path with a city-sized OSM
   graph and production-like payloads; loopback numbers cannot establish
   internet-facing SLOs.
2. Use `EXPLAIN (ANALYZE, BUFFERS)` on the paged hazard/spatial queries and
   verify PostGIS GiST indexes after loading representative data.
3. Add sustained 5–15 minute load, upstream timeout, Redis outage, database
   failover, and restore tests. Promote only with zero unexpected statuses and
   an explicit route completion/fallback-rate gate.
4. Export dependency latency/fallback/circuit metrics and correlate them with
   request traces. ASP.NET Core’s OpenTelemetry guidance and Npgsql’s pooling
   and batching guidance are useful references for the production deployment.
5. Rerun the full backend suite after the route-worker shutdown fix, then
   require gateway-path latency, sustained load, dependency-failure tests, and
   restore drills to be green before calling the system production-ready.

References: [ASP.NET Core best practices](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/best-practices),
[Npgsql performance](https://www.npgsql.org/doc/performance.html),
[PostGIS spatial indexes](https://postgis.net/documentation/faq/spatial-indexes/),
[ASP.NET Core OpenTelemetry](https://learn.microsoft.com/en-us/dotnet/core/diagnostics/observability-with-otel),
and [OSRM HTTP API](https://github.com/Project-OSRM/osrm-backend/blob/master/docs/http.md).

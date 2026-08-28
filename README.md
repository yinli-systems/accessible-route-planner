# AccessCity

AccessCity is an accessibility-focused urban routing system. It combines a .NET 9 geospatial API, PostGIS-backed OSM ingestion, Redis/Kafka worker paths, route graph preprocessing, hazard/risk scoring, vector tile support, and an Expo React Native client.

The project is built for safe, reproducible route decisions: AI assistance is limited to text normalization, report summarization, explanations, and review-only vision/VLM candidates. It does not generate routes. Route-edge costs change only after human accept through `RouteEdgeOverlayService`, or if `AiEnrichment__AllowRouteDecisionInfluence` is explicitly set (unsafe, default false).

## Status

AccessCity is an active pre-production system. The local and Kubernetes deployment paths are wired for API replicas, background workers, Kafka, Redis, PostGIS/PgBouncer, observability, SLO alerts, and route graph artifact profiling, but it is not an emergency service and has not yet been proven at global production scale.

Current verification status (2026-08-28):

- **lab-evals** is the docker-free clone gate: `dotnet test --filter Category=LabEval` (GitHub Actions job `lab-evals`). It does not need Postgres or Docker Desktop.
- Frontend static and unit gates pass: Expo Doctor 20/20, npm audit with zero
  vulnerabilities, lint, TypeScript, and Jest 46 suites/135 tests.
- Frontend web export passes. Playwright 1.62.1 executed the local web suite in
  installed Google Chrome: 10 local/mock tests passed and 2 real-staging tests
  were skipped because no HTTPS staging URL and test credentials are configured.
  This is local UI evidence only; the real HTTPS staging-gateway gate remains
  required.
- Backend Release build and format verification pass with 0 warnings and 0
  errors; the route-worker/recovery message-bus lifecycle and production-config
  regression tests pass 14/14. The current full suite attempt is 142 passed /
  185 failed out of 327;
  the failures stop at connection refused on `127.0.0.1:5432` because Docker
  Desktop remains locked. That full suite is **gated** in CI (`continue-on-error`)
  so it is not the default red check. Host-side tests now map the Compose-only `db` name to
  `ACCESSCITY_TEST_POSTGRES_HOST`/`ACCESSCITY_TEST_POSTGRES_PORT`. City-sized
  sustained load, dependency-failure drills, and restore drill still require
  an unlocked Docker Desktop engine.

Historical k6 and Birmingham graph figures in the linked reports are retained
for methodology and comparison, but are not current production-release
evidence until reproduced in this verification run.

See [dependency upgrades](docs/DEPENDENCY_UPGRADES.md), [K6 load results](docs/K6_LOAD_TEST_RESULTS.md), [route graph preprocessing](docs/ROUTE_GRAPH_PREPROCESSING.md), and [distributed load testing](docs/DISTRIBUTED_LOAD_TESTING.md) for methodology and limits.

## Lab evaluation

What we measure: OSM **edge-tag** constraint violations (stairs, barriers, kerb, width, surface) on fixture routes × routing profile. Frozen snapshot: [`docs/route-eval/latest/`](docs/route-eval/latest/SUMMARY.md). Not instruction copy, not k6, not a production SLO.

Smoke vs holdout: this snapshot is fixture **smoke**. Labeled city/holdout ODs that do not snap to checked-in OSM fixtures are recorded as `not_run_on_fixture`. They are not silent passes.

What AI is forbidden to do: generate routes, change `RouteSafetyCost`, or set `forRouteDecision: true`. Unaccepted, pending, low-confidence, malformed, and second-review overlays are dropped. If an explanation claims “no stairs” / “accessible” while the path has `highway=steps` or an overlay barrier, the grader **fails**.

Uncommitted / historical: k6 figures from May 2026 are methodology only, not this run. Mixed-OD k6 lives at `tools/k6/accesscity-mixed-od-profiles.js`. **1M DAU is a future target, not a measured number.** Current mixed-OD status: [K6 UK status](docs/K6_UK_STATUS.md) (historical/local only, or `not_run`). The historical distributed k6 (145k requests / safe-path p95 167 ms) is **not** national UK CCH. CCH is off by default (`Routing__UseCch=false`). Packed CCH topology is opt-in (`Routing__CchPackedArtifacts`, regional 250k-node cap) and is still not UK-national CRP. RampNet **UK-shift F1 is null** until a human reviews London Mapillary 125 panos at 4096×2048 with a miss scan — we do not invent it. city_shift F1 0.7927 is NYC/Portland/Bend OOD gold, not UK and not the 9-city list as a UK score.

Assist has **no published walker task success**. Birmingham tasks A–D in [Assist eval](docs/ASSIST_EVAL.md) are protocol only; the results table is `not_run`.

Serving failures (timeout, queue saturation, calibration drift, OSRM down, circuit open) are **fail-closed**. Production does not fall back to `router.project-osrm.org`.

```bash
dotnet test AccessCity.Tests/AccessCity.Tests.csproj --filter Category=LabEval
# or: tools/emit-route-eval.sh
```

See [CI/CD](docs/CI_CD.md) and [Test Architecture](docs/TEST_ARCHITECTURE.md).

## What It Does

- Accessibility-aware routing for standard, manual wheelchair, power wheelchair, and stroller profiles.
- Assist tab for blind/low-vision and non-speaking / d/Deaf travellers (audio-first or visual+haptic), using a local on-demand VLM (several seconds per photo, not a camera loop or cane replacement). Sensory mode is not a wheelchair profile. **No BLV / d/Deaf user study yet — do not claim task success.** Not a clinical trial. Protocol and empty `not_run` table: [Assist eval](docs/ASSIST_EVAL.md). Product copy: [Assist](docs/ASSIST.md).
- OSM import into a routable pedestrian graph with accessibility tags such as surface, width, incline, kerb, and crossing metadata where available.
- Safe-path scoring using deterministic route costs, nearby hazards, infrastructure signals, lighting/environmental inputs, and profile-specific penalties.
- Hazard reporting, moderation-oriented admin workflows, and live hazard alert broadcasting.
- Map overlays, POI queries, vector tile endpoints, and offline map bundle support.
- Route graph preprocessing with packed artifacts, source shard manifests, ALT landmarks, optional contraction hierarchy support, distributed cache coalescing, and profile quality gates.

## Architecture

![AccessCity architecture](docs/images/architecture.png)

AccessCity is a modular monolith with independently scalable deployment roles:

- API: authentication, HTTP endpoints, WebSocket hazard alerts, cache lookups, job submission, and fast read paths.
- Workers: route jobs, OSM import jobs, tile warming, graph artifact warmup, and CPU-heavy background work.
- PostGIS: source of truth for users, hazards, OSM graph data, imports, and spatial read models.
- Redis: distributed cache for route results, risk summaries, tile data, job status, and packed graph artifacts.
- Kafka: route/import job handoff and multi-replica worker coordination.
- Kubernetes: KEDA-driven API/worker scaling, pod disruption budgets, topology spread, probes, and separate migration jobs.

Module boundaries are documented in [Modular Architecture](docs/MODULAR_ARCHITECTURE.md). Scaling guardrails are documented in [SLO and Scaling](docs/SLO_AND_SCALING.md).

## Prerequisites

- [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)
- Node.js 22.13+ (see `AccessCity.App/.nvmrc`)
- Docker Desktop or Docker Engine with Compose
- Optional: `kubectl`, `kustomize`, and a Kubernetes cluster for distributed validation

## Quick Start

Run the API, PostGIS, Redis, Kafka, self-hosted OSRM (foot), and the routing/import worker:

```bash
# First time (or after replacing the city extract): build Birmingham foot graph files.
# Reuses data/osm/birmingham.osm.pbf when present. See docs/OSRM_SELF_HOSTED.md.
tools/prepare-osrm-foot.sh

docker --context desktop-linux compose --profile worker up -d --build
```

The API is exposed through the local gateway at:

```text
http://localhost:8080
```

Useful local endpoints:

- `GET /health`
- `GET /health/live`
- `GET /health/ready`
- Development OpenAPI: `http://localhost:8080/openapi/v1.json`
- Development Scalar UI: `http://localhost:8080/scalar/v1`

Stop the stack:

```bash
docker --context desktop-linux compose --profile worker down
```

## Run the API on the Host

Keep only the backing services in Docker, then run the API locally:

```bash
docker --context desktop-linux compose up -d db redis kafka osrm

cd AccessCity.API
export ASPNETCORE_ENVIRONMENT=Development
export ConnectionStrings__DefaultConnection="Host=localhost;Port=5432;Database=accesscitydb;Username=accesscity;Password=accesscity123"
export ConnectionStrings__Redis="localhost:6379"
export Messaging__UseKafka=false
export Routing__DispatchJobsToWorker=false
dotnet run
```

The default development launch settings expose HTTP on port 5005 unless overridden. OSRM must already have a foot graph in `data/osrm/` (`tools/prepare-osrm-foot.sh`); the host API uses `http://127.0.0.1:5000/route/v1/foot/`.

## Run the Expo Client

```bash
cd AccessCity.App
npm ci
npm run web
```

For simulator, device, and QR workflows:

```bash
npx expo start
```

The client API base URL is resolved in `AccessCity.App/services/apiConfig.ts`. Override it with `EXPO_PUBLIC_API_URL`, `EXPO_PUBLIC_API_HOST`, or `EXPO_PUBLIC_API_PORT`.

## Configuration

Most runtime settings use ASP.NET configuration keys and can be supplied through environment variables with `__` separators.

High-value settings:

| Setting | Purpose |
| --- | --- |
| `ConnectionStrings__DefaultConnection` | PostGIS primary connection string. |
| `READONLY_DATABASE_URL` | Optional read-only Postgres/PgBouncer path for hot geospatial reads. |
| `ConnectionStrings__Redis` | Redis L2 cache and distributed job status path. |
| `Messaging__UseKafka` | Enables Kafka-backed job publishing and worker consumption. |
| `Kafka__BootstrapServers` | Kafka broker list. |
| `Jwt__Key` / `Jwt__PreviousKeys` | Current and previous JWT signing keys for rotation. |
| `ExternalApis__Osrm__BaseUrl` | Self-hosted OSRM foot endpoint. Compose defaults to `http://osrm:5000/route/v1/foot/`. Host-run Development uses `http://127.0.0.1:5000/route/v1/foot/`. Production rejects the public demo host. |
| `Routing__AsyncFirstForCacheMiss` | Returns `202 Accepted` for cold route misses instead of blocking API pods. |
| `Routing__DispatchJobsToWorker` | Sends route jobs to workers rather than computing in the API process. |
| `Routing__RouteGraphPackedArtifactsEnabled` | Uses compact binary graph artifacts for cache/storage. |
| `Routing__RouteGraphMaxDistributedSnapshotBytes` | Prevents oversized merged route graph bundles from being written to Redis/L2. |
| `Routing__RouteGraphCorridorSlicingEnabled` / `Routing__RouteGraphCorridorPaddingMetres` | Loads a route corridor of reusable graph cells instead of the whole padded rectangle for city-scale routes. |
| `Routing__RouteGraphAdaptiveCorridorWideningEnabled` | Retries a wider route graph corridor when the first slice lacks endpoint coverage or a connected accessible path. |
| `Routing__RouteGraphProfileFailOnQualityGate` | Fails graph profiling when configured artifact/latency budgets are exceeded. |

Secret rotation is documented in [Secret Rotation](docs/SECRET_ROTATION.md). Do not use the checked-in development JWT placeholder in production.

## Testing and Quality Gates

Backend format, build, and tests:

```bash
dotnet format CodeConquerors.sln --verify-no-changes --verbosity minimal
dotnet build CodeConquerors.sln --configuration Release
dotnet test AccessCity.Tests/AccessCity.Tests.csproj --configuration Release --filter "Category=LabEval"
# Full PostGIS suite (Docker Desktop / Compose db required):
# dotnet test AccessCity.Tests/AccessCity.Tests.csproj --configuration Release --no-build --verbosity normal
```

Frontend lint and tests:

```bash
cd AccessCity.App
npm ci
npm run lint
npm run test:ci
```

Dependency vulnerability checks:

```bash
dotnet list CodeConquerors.sln package --vulnerable --include-transitive

cd AccessCity.App
npm audit --audit-level=high --registry=https://registry.npmjs.org
```

Container and Kubernetes config checks:

```bash
docker --context desktop-linux compose config --quiet
docker --context desktop-linux compose --profile worker config --quiet
docker --context desktop-linux compose --profile migrate config --quiet
docker --context desktop-linux compose --profile ai config --quiet
kubectl kustomize deploy/kubernetes >/tmp/accesscity-kustomize.yaml
# Optional self-hosted OSRM example (not in the base kustomization):
# kubectl apply -f deploy/kubernetes/osrm.example.yaml
```

CI gates are documented in [CI/CD](docs/CI_CD.md). Test architecture is documented in [Test Architecture](docs/TEST_ARCHITECTURE.md).

## Route Graph Profiling

Profile a real city OSM extract through the offline graph preprocessing path:

```bash
tools/profile-city-route-graph.sh
```

The script downloads a Birmingham extract by default, builds source shards, packs graph artifacts, profiles warmup routes, and writes:

```text
data/route-graph-artifacts/profile-report.json
```

Use fail mode in release validation:

```bash
Routing__RouteGraphProfileFailOnQualityGate=true \
Routing__RouteGraphProfileMaxRedisPayloadBytes=8388608 \
Routing__RouteGraphProfileMaxArtifactUnpackMilliseconds=150 \
tools/profile-city-route-graph.sh
```

The profile report is intentionally strict. A failed quality gate does not mean the app is broken; it means a city graph or route bundle exceeds the configured production budget and should be split, cached differently, or preprocessed more aggressively before rollout.

## Self-hosted OSRM (foot)

Non-wheelchair safe-path geometry comes from a local OSRM foot graph, not `router.project-osrm.org`. Build the Birmingham extract and start the Compose service:

```bash
tools/prepare-osrm-foot.sh
docker --context desktop-linux compose up -d osrm
```

If image pull or extract is too heavy, copy prebuilt `birmingham.osrm*` files into `data/osrm/` and start `osrm` with that volume. Details, Kubernetes example, and URL overrides are in [Self-hosted OSRM](docs/OSRM_SELF_HOSTED.md).

## Kubernetes Deployment

Render manifests:

```bash
kubectl kustomize deploy/kubernetes
```

Apply the base stack:

```bash
kubectl apply -k deploy/kubernetes
```

The Kubernetes manifests include:

- API and worker deployments
- migration job
- service and ingress
- KEDA scaled objects
- pod disruption budgets
- topology spread constraints
- secret examples and ExternalSecret examples
- k6 distributed load and soak test jobs

Before production, replace example secrets, configure a managed Postgres/PostGIS or CloudNativePG path, point `READONLY_DATABASE_URL` at a read pooler/replica, and run the distributed k6 job in [Distributed Load Testing](docs/DISTRIBUTED_LOAD_TESTING.md).

## Observability

The local observability stack is under `deploy/observability`:

- OpenTelemetry Collector
- Prometheus
- Grafana provisioning
- API performance alerts
- SLO burn-rate alerts

SLOs include safe-path p95, API 5xx rate, route computation saturation, external dependency fallback rate, and shared cache hit ratio. See [SLO and Scaling](docs/SLO_AND_SCALING.md).

## Security Notes

- Production JWT keys must come from a secret manager or Kubernetes Secret/ExternalSecret.
- JWT key rotation supports `Jwt__PreviousKeys`.
- External APIs are guarded by timeout, bulkhead, circuit-breaker, and fallback paths.
- Public Overpass, Police, weather, and environmental APIs should not sit on hot production request paths; use background enrichment and cached signals. Foot routing uses self-hosted OSRM (`docs/OSRM_SELF_HOSTED.md`); do not point production at `router.project-osrm.org`.
- Security reporting and deployment hardening expectations are documented in [Security](SECURITY.md).

## Known Limits

- The verified load tests prove the checked-in distributed path, not unlimited linear scale.
- Long cross-city route bundles can exceed the Redis/L2 payload budget; these are now flagged and kept out of distributed cache.
- City-scale routing still needs stronger graph preprocessing: CCH topology can be packed into `.acrg` artifacts and `.cch.bin` sidecars (`Routing__CchPackedArtifacts`). Query time customizes two metrics without rebuilding nested dissection. Default `Routing__UseCch=false`. Serving cap stays 25k nodes; the documented regional cap is 250k (`CustomizableContractionHierarchy.RegionalNodeCap`). This is still not UK-national CRP.
- UK OSM extracts: Greater London and West Midlands stay the regional graphs. 全英 starts as resume-capable `england-latest.osm.pbf` (FR Content-Length 1941698025) via `tools/download-uk-osm.sh` (Geofabrik first, then `download.openstreetmap.fr`). Great Britain is opt-in. A download in progress is a `.part` file, not a national graph. Status: [OSM UK download](docs/OSM_UK_DOWNLOAD_STATUS.md). Do not treat a regional packed CCH as Great Britain national routing. Tests stay on fixtures. `MaxRouteGraphEdges` is raised only in the import script, not in production defaults.
- Mixed-OD k6 (`tools/k6/accesscity-mixed-od-profiles.js`) is the honest load script. Title any numbers **historical/local**. **1M DAU is a future target, not a measured number.** See [K6 UK status](docs/K6_UK_STATUS.md). Historical May 2026 figures (including the distributed 145k-request / p95 167 ms run) are methodology only. They are not national UK CCH and not a production SLO.
- Accessibility vision is review-only. Crop-VLM proposals stay `forRouteDecision: false` and never auto-write `RouteSafetyCost`. There is no multimodal SOTA claim.
- Local multimodal crop review on Apple Silicon uses `AiEnrichment__Provider=local-vlm` and mlx-vlm `Qwen3-VL-8B-Instruct-4bit` ([docs/LOCAL_MULTIMODAL.md](docs/LOCAL_MULTIMODAL.md)). It is not UK F1 and not a detector; RampNet remains the detector.
- RampNet city-shift F1 0.7927 is NYC/Portland/Bend OOD gold (8 held-out cities; Budapest D5 ~0.64 with low GT confidence). The 9-city list has no UK city. London 125 Mapillary panos are the UK F1 path; F1 stays null until human verdicts at 4096×2048 with miss scan.
- VLM inference (`AiEnrichment__Provider=vlm` or `local-vlm`) emits accessibility task heads / crop JSON. Auto-writing those candidates onto `RouteSafetyCost` is unsafe and off by default.
- Accessibility quality is bounded by OSM/source data completeness. Missing width, kerb, surface, incline, curb ramp, and obstruction tags reduce route confidence.
- AccessCity remains pre-production and should not be represented as an emergency service or globally proven production system.

## Project Layout

```text
AccessCity.API/             .NET 9 API, modules, workers, routing, geospatial services
AccessCity.App/             Expo React Native client
AccessCity.Tests/           xUnit integration, routing, architecture, stress, and benchmark tests
AccessCity.SoakTestRunner/  standalone soak/allocation harness
deploy/kubernetes/          Kubernetes production manifests and load/soak jobs
deploy/observability/       OpenTelemetry, Prometheus, Grafana, and alerts
docs/                       architecture, operations, scaling, security, and test reports
tools/                      city/UK route graph profiling, OSRM foot-extract, mixed-OD k6, and lab-eval snapshot tooling
data/                       local OSM extracts and generated graph artifacts
```

## Documentation Index

- [CI/CD](docs/CI_CD.md)
- [Route eval snapshot](docs/route-eval/latest/SUMMARY.md)
- [Accessibility Vision Evaluation](docs/ACCESSIBILITY_VISION_EVALUATION.md)
- [Distributed Load Testing](docs/DISTRIBUTED_LOAD_TESTING.md)
- [Geospatial Query Audit](docs/GEOSPATIAL_QUERY_AUDIT.md)
- [Assist](docs/ASSIST.md)
- [Assist evaluation protocol](docs/ASSIST_EVAL.md) (`not_run` — do not claim task success)
- [K6 UK status](docs/K6_UK_STATUS.md) (historical/local; never 1M DAU)
- [K6 Load Test Results](docs/K6_LOAD_TEST_RESULTS.md)
- [UK OSM download status](docs/OSM_UK_DOWNLOAD_STATUS.md)
- [Modular Architecture](docs/MODULAR_ARCHITECTURE.md)
- [Multi-Instance Deployment](docs/MULTI_INSTANCE_DEPLOYMENT.md)
- [Route Graph Preprocessing](docs/ROUTE_GRAPH_PREPROCESSING.md)
- [Self-hosted OSRM](docs/OSRM_SELF_HOSTED.md)
- [Scalability and Modularity Report](docs/SCALABILITY_AND_MODULARITY_REPORT.md)
- [Secret Rotation](docs/SECRET_ROTATION.md)
- [SLO and Scaling](docs/SLO_AND_SCALING.md)
- [Soak and Chaos Testing](docs/SOAK_AND_CHAOS_TESTING.md)
- [Stress Test Report](docs/STRESS_TEST_REPORT.md)
- [Test Architecture](docs/TEST_ARCHITECTURE.md)
- [Three-Minute Demo Walkthrough](docs/demo/DEMO.md)

## Contributing

Open an issue or pull request with a clear problem statement, reproduction steps, and the validation commands you ran. For routing changes, include profile-specific route quality tests or benchmark fixtures whenever behavior changes.

See [Contributing](CONTRIBUTING.md) and [Code of Conduct](CODE_OF_CONDUCT.md).

## License

AccessCity is licensed under the [MIT License](LICENSE).

# CI/CD

AccessCity uses GitHub Actions as the primary CI/CD path and keeps GitLab CI as a secondary compatibility path.

## CI gates

`.github/workflows/ci.yml` runs on pull requests, pushes to `main`, `master`, and `codex/**`, and manual dispatches.

- **lab-evals** (required, docker-free): `dotnet test --filter Category=LabEval` on ubuntu with the .NET 9 SDK only. No Postgres, Redis, or Docker Desktop. This is the recruiter-facing routing/AI eval gate and must stay green if the full suite is red.
- Backend: restore, release build, `dotnet format --verify-no-changes`, NuGet vulnerability scan. The PostGIS/Redis integration suite is still executed but **gated** (`continue-on-error` / GitLab `allow_failure`) so a host without Docker is not 185 red checks. Reproduce it locally with `tools/run-backend-suite-docker-desktop.sh`.
- Frontend: `npm ci`, `npx expo install --check`, Expo Doctor, Expo lint, TypeScript typecheck, `npm audit --audit-level=high`, Expo web export, Jest in CI-safe serial mode, and Playwright web E2E.
- A separate manual `Staging real frontend/backend E2E` workflow runs the browser against an HTTPS staging gateway. It requires environment variables `STAGING_WEB_URL` and optionally `STAGING_API_HEALTH_URL`; mocked Playwright tests never substitute for this gate.
- Manifests: Docker Compose config validation (default stack now includes the self-hosted OSRM foot service), worker/migration/AI profile validation, nginx config validation, and Kubernetes plus capacity-test kustomize rendering. The optional `deploy/kubernetes/osrm.example.yaml` is not in the base kustomization.
- The frontend also has a reproducible production web image at `AccessCity.App/Dockerfile`: Node 22.13 builds the Expo static export, nginx serves it on an unprivileged 8080 listener with SPA deep-link fallback, and the image build fails unless `EXPO_PUBLIC_API_URL` is explicitly supplied.

Build it with the deployment's real API origin (the value is intentionally baked into the static JavaScript bundle):

```bash
docker build \
  --build-arg EXPO_PUBLIC_API_URL=https://api.example.com \
  -t accesscity-web:release ./AccessCity.App
```

For a local production-shaped web/API smoke stack, add the `web` profile:

```bash
EXPO_PUBLIC_API_URL=http://127.0.0.1:8080 \
docker --context desktop-linux compose --profile worker --profile web up -d --build
```
- Workflow syntax: CI downloads actionlint v1.7.12 over TLS and verifies its published SHA-256 before linting every workflow; the same binary is available locally under the task toolchain for pre-commit checks.
- Container security: fresh API and accessibility-vision image builds with pulled base layers, then separate Grype fixed high/critical vulnerability gates.
- Pull requests also run GitHub dependency review for new high+ dependency risk.
- CI disables live Overpass hazard enrichment so tests remain deterministic and do not depend on external API tail latency.
- Production proxy deployments must set `ForwardedHeaders__KnownProxies__*` or `ForwardedHeaders__KnownNetworks__*` to the actual trusted ingress ranges and set `AllowedHosts`; ASP.NET Core intentionally ignores forwarded headers from unknown proxies in current servicing releases.
- Production API startup rejects the repository-only Compose Postgres fallback (`db/accesscity/accesscity123`); configure `DATABASE_URL`, `DIRECT_DATABASE_URL`, or `Postgres:ConnectionString` from the deployment secret layer.
- The Kubernetes ingress is HTTPS-only and expects the `accesscity-api-tls` secret; provision that secret with cert-manager/cloud certificate management before a production rollout.
- Production OAuth callback URIs must be configured exactly through `Authentication__OAuth__AllowedRedirectUris__*`; an empty production allow-list fails closed.

## CD path

`.github/workflows/cd.yml` runs on pushes to `main`/`master`, version tags, and manual dispatches.

- Builds the API, frontend web, and accessibility-vision images.
- Pushes immutable branch, tag, SHA, and default-branch `latest` tags to GHCR; deployment manifests consume the published digests.
- Publishes SBOM/provenance metadata through Docker Buildx.
- Scans the pushed digest with Grype.
- Renders Kubernetes manifests pinned to the published image digest and uploads them as an artifact.
- The web image receives `vars.PRODUCTION_API_URL` as its `EXPO_PUBLIC_API_URL` build argument. CD fails closed unless that repository variable is a non-empty HTTPS origin, so an example hostname cannot be published accidentally.

Manual Kubernetes deploys are disabled by default. To enable them, add a GitHub environment secret named `KUBE_CONFIG_B64` containing a base64-encoded kubeconfig, run the `CD` workflow manually, set `deploy=true`, and choose the target environment. The deploy job applies `deploy/kubernetes` with the just-published image digests, waits for the per-release migration Job, and then waits for web, API, worker, and vision rollouts.

## Local parity commands

```bash
dotnet restore CodeConquerors.sln
dotnet build CodeConquerors.sln --configuration Release --no-restore
dotnet format CodeConquerors.sln --verify-no-changes --no-restore --verbosity minimal

# Docker-free lab evals (no Postgres). Preferred clone command:
dotnet test AccessCity.Tests/AccessCity.Tests.csproj --configuration Release --filter "Category=LabEval"

# Or: tools/emit-route-eval.sh

# Full PostGIS suite (requires Docker Desktop / Compose db):
dotnet test AccessCity.Tests/AccessCity.Tests.csproj --configuration Release --no-build

# Host-side tests against the Docker Desktop Postgres port (defaults shown).
export ACCESSCITY_TEST_POSTGRES_HOST=127.0.0.1
export ACCESSCITY_TEST_POSTGRES_PORT=5432

# Or let the disposable Docker Desktop PostGIS + Redis runner set the host
# mappings and tear down only its own test volume/project after the suite:
tools/run-backend-suite-docker-desktop.sh

cd AccessCity.App
npm ci
npm run lint
npx tsc -p tsconfig.json --noEmit
npm audit --audit-level=high
npm run build:web
npm run test:ci
npm run test:e2e
npm run test:e2e:staging # requires E2E_STAGING_WEB_URL=https://...

docker --context desktop-linux compose config --quiet
docker --context desktop-linux compose --profile worker config --quiet
docker --context desktop-linux compose --profile migrate config --quiet
docker --context desktop-linux compose --profile ai config --quiet
kubectl kustomize deploy/kubernetes >/tmp/accesscity-kubernetes.yaml
kubectl kustomize deploy/kubernetes-capacity >/tmp/accesscity-capacity.yaml
docker build --pull -t accesscity-api:ci ./AccessCity.API
docker run --rm -v /var/run/docker.sock:/var/run/docker.sock ghcr.io/anchore/grype:v0.112.0 accesscity-api:ci --only-fixed --fail-on high
docker build --pull -t accesscity-vision:ci ./tools/accessibility_vision
docker run --rm -v /var/run/docker.sock:/var/run/docker.sock ghcr.io/anchore/grype:v0.112.0 accesscity-vision:ci --only-fixed --fail-on high
```

### Sentry build configuration

The Expo config only enables the Sentry build plugin when `SENTRY_ORG`,
`SENTRY_PROJECT`, and `SENTRY_AUTH_TOKEN` are all present. Local web exports
therefore do not emit a misleading Sentry upload warning. EAS/native release
builds should set `ACCESSCITY_REQUIRE_SENTRY=true` (the config also enforces
this automatically for `EAS_BUILD=true`); a missing value fails the build
before an artifact can be produced. Keep `SENTRY_AUTH_TOKEN` in CI/EAS secrets,
not in the repository or client bundle.

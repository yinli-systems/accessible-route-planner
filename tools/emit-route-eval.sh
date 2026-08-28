#!/usr/bin/env bash
set -euo pipefail

# Docker-free lab evals + frozen route-eval snapshot.
# Does not start Postgres, Redis, or Docker Desktop.

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
FILTER="${ACCESSCITY_LAB_EVAL_FILTER:-Category=LabEval}"
export ACCESSCITY_WRITE_ROUTE_EVAL="${ACCESSCITY_WRITE_ROUTE_EVAL:-1}"

run_tests() {
  local -a cmd=("$@")
  (cd "$ROOT_DIR" && "${cmd[@]}")
}

DOTNET_TEST=(
  test AccessCity.Tests/AccessCity.Tests.csproj
  --configuration Release
  --filter "$FILTER"
  --verbosity normal
)

if command -v dotnet >/dev/null 2>&1; then
  run_tests dotnet "${DOTNET_TEST[@]}"
else
  echo "Host dotnet not found; using mcr.microsoft.com/dotnet/sdk:9.0-noble" >&2
  docker run --rm \
    -e ACCESSCITY_WRITE_ROUTE_EVAL \
    -e DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    -e DOTNET_NOLOGO=1 \
    -v "$ROOT_DIR:/src" \
    -w /src \
    mcr.microsoft.com/dotnet/sdk:9.0-noble \
    dotnet "${DOTNET_TEST[@]}"
fi

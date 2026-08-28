#!/usr/bin/env bash
set -euo pipefail

# Run the host-side full backend suite against a disposable PostGIS container.
# The test fixture runs outside the container, so it deliberately publishes
# Postgres and sets the host-test endpoint override. This script never uses
# Colima and never performs a global Docker cleanup.

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
PROJECT="${COMPOSE_PROJECT_NAME:-accesscity-backend-test}"
POSTGRES_PORT="${POSTGRES_HOST_PORT:-5432}"
REDIS_PORT="${REDIS_HOST_PORT:-6379}"
COMPOSE=(docker --context desktop-linux compose --project-name "$PROJECT" --file "$ROOT_DIR/docker-compose.yml")

if [[ "$(docker context show 2>/dev/null || true)" != "desktop-linux" ]]; then
  echo "Refusing to run: Docker context is not desktop-linux." >&2
  exit 2
fi

docker_os="$(python3 - <<'PY'
import subprocess

try:
    result = subprocess.run(
        ["docker", "--context", "desktop-linux", "info", "--format={{.OperatingSystem}}"],
        check=False,
        capture_output=True,
        text=True,
        timeout=10,
    )
    print(result.stdout.strip())
except (OSError, subprocess.TimeoutExpired):
    print("")
PY
)"
if [[ "$docker_os" != *"Docker Desktop"* ]]; then
  echo "Refusing to run: Docker Desktop is unavailable (reported: ${docker_os:-unavailable})." >&2
  exit 2
fi

cleanup() {
  "${COMPOSE[@]}" down --volumes --remove-orphans >/dev/null 2>&1 || true
}
trap cleanup EXIT

export POSTGRES_HOST_PORT="$POSTGRES_PORT"
export REDIS_HOST_PORT="$REDIS_PORT"
"${COMPOSE[@]}" up -d db redis
for _ in $(seq 1 60); do
  if POSTGRES_HOST_PORT="$POSTGRES_PORT" "${COMPOSE[@]}" exec -T db pg_isready -U accesscity -d accesscitydb >/dev/null 2>&1; then
    break
  fi
  sleep 1
done

if ! POSTGRES_HOST_PORT="$POSTGRES_PORT" "${COMPOSE[@]}" exec -T db pg_isready -U accesscity -d accesscitydb >/dev/null 2>&1; then
  echo "PostgreSQL did not become ready within 60 seconds." >&2
  exit 1
fi

for _ in $(seq 1 60); do
  if "${COMPOSE[@]}" exec -T redis redis-cli ping 2>/dev/null | grep -qx PONG; then
    break
  fi
  sleep 1
done

if ! "${COMPOSE[@]}" exec -T redis redis-cli ping 2>/dev/null | grep -qx PONG; then
  echo "Redis did not become ready within 60 seconds." >&2
  exit 1
fi

export ACCESSCITY_TEST_POSTGRES_HOST="${ACCESSCITY_TEST_POSTGRES_HOST:-127.0.0.1}"
export ACCESSCITY_TEST_POSTGRES_PORT="$POSTGRES_PORT"
export ConnectionStrings__Redis="${ACCESSCITY_TEST_REDIS_CONNECTION:-127.0.0.1:${REDIS_PORT}}"
DEFAULT_DOTNET_ROOT="$ROOT_DIR/../toolchain/dotnet"
if [[ -n "${DOTNET_ROOT:-}" && -x "${DOTNET_ROOT}/dotnet" ]]; then
  DOTNET_RUNTIME_ROOT="$DOTNET_ROOT"
elif [[ -x "${DEFAULT_DOTNET_ROOT}/dotnet" ]]; then
  DOTNET_RUNTIME_ROOT="$DEFAULT_DOTNET_ROOT"
elif command -v dotnet >/dev/null 2>&1; then
  DOTNET_RUNTIME_ROOT="$(dirname "$(command -v dotnet)")"
else
  echo "No usable .NET SDK found. Set DOTNET_ROOT to a directory containing an executable dotnet, or install the project SDK." >&2
  exit 2
fi
export DOTNET_ROOT="$DOTNET_RUNTIME_ROOT"
export PATH="$DOTNET_RUNTIME_ROOT:$PATH"
echo "Using .NET SDK from $DOTNET_RUNTIME_ROOT"

cd "$ROOT_DIR"
dotnet restore CodeConquerors.sln
dotnet build CodeConquerors.sln -c Release --no-restore
dotnet format CodeConquerors.sln --verify-no-changes --no-restore
dotnet test AccessCity.Tests/AccessCity.Tests.csproj -c Release --no-build --logger 'console;verbosity=minimal'

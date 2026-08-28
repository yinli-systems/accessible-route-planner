#!/usr/bin/env bash
set -euo pipefail

# Disposable-stack resilience drill. It deliberately refuses Colima/Podman so
# local evidence is produced from Docker Desktop, matching the production
# container runtime used by the team.

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
COMPOSE_FILE="${COMPOSE_FILE:-${ROOT_DIR}/docker-compose.yml}"
PROJECT="${COMPOSE_PROJECT_NAME:-accesscity-drill}"
BASE_URL="${BASE_URL:-http://127.0.0.1:8080}"
OUTPUT_DIR="${OUTPUT_DIR:-${ROOT_DIR}/work/resilience-drill-$(date +%Y%m%d-%H%M%S)}"

mkdir -p "$OUTPUT_DIR"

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

docker_cmd=(docker --context desktop-linux)
compose=(docker --context desktop-linux compose --project-name "$PROJECT" --file "$COMPOSE_FILE")
fault_compose=(docker --context desktop-linux compose --project-name "$PROJECT" --file "$COMPOSE_FILE" --file "$ROOT_DIR/docker-compose.osrm-fault.yml")
if [[ "${DRILL_CONFIRM:-}" != "YES" ]]; then
  echo "This drill stops disposable db/redis/api containers. Re-run with DRILL_CONFIRM=YES." >&2
  exit 2
fi

record() {
  local name="$1"
  shift
  {
    echo "### ${name}"
    date -u +%Y-%m-%dT%H:%M:%SZ
    "$@"
  } | tee "$OUTPUT_DIR/${name}.log"
}

cleanup() {
  # This project is disposable by contract; remove only its own volumes and
  # orphan containers after the restore verification has completed.
  "${compose[@]}" down --volumes --remove-orphans >/dev/null 2>&1 || true
}
trap cleanup EXIT

wait_ready() {
  for _ in $(seq 1 30); do
    if curl --fail --silent --show-error "$BASE_URL/health/ready" >/dev/null; then
      return 0
    fi
    sleep 1
  done
  return 1
}

record compose_up "${compose[@]}" up -d --scale api=2 db redis kafka api-gateway
record readiness_initial wait_ready
record health_initial curl --fail --silent --show-error "$BASE_URL/health"

mapfile -t api_ids < <("${compose[@]}" ps -q api)
if [[ "${#api_ids[@]}" -lt 2 ]]; then
  echo "Expected two API replicas for the failover drill, found ${#api_ids[@]}." >&2
  exit 1
fi
record api_fault_start "${docker_cmd[@]}" stop "${api_ids[0]}"
record api_failover_readiness wait_ready
record health_after_api_failover curl --fail --silent --show-error "$BASE_URL/health"

{
  echo "### postgres_backup"
  date -u +%Y-%m-%dT%H:%M:%SZ
  "${compose[@]}" exec -T db sh -lc \
    'pg_dump -U "${POSTGRES_USER:-accesscity}" -d "${POSTGRES_DB:-accesscitydb}" --format=custom' \
    >"$OUTPUT_DIR/postgres.dump"
  ls -lh "$OUTPUT_DIR/postgres.dump"
} | tee "$OUTPUT_DIR/postgres_backup.log"

record redis_fault_start "${compose[@]}" stop redis
sleep 6
if curl --silent --show-error "$BASE_URL/health/ready" >"$OUTPUT_DIR/redis_fault_readiness.txt"; then
  echo "Redis fault did not make readiness fail; inspect readiness contract." >&2
  exit 1
fi
record redis_recover "${compose[@]}" start redis
wait_ready
record health_after_redis curl --fail --silent --show-error "$BASE_URL/health"

record postgres_fault_start "${compose[@]}" stop db
sleep 6
if curl --silent --show-error "$BASE_URL/health/ready" >"$OUTPUT_DIR/postgres_fault_readiness.txt"; then
  echo "Postgres fault did not make readiness fail; inspect readiness contract." >&2
  exit 1
fi
record postgres_recover "${compose[@]}" start db
wait_ready
record health_after_postgres curl --fail --silent --show-error "$BASE_URL/health"

record osrm_fault_start "${fault_compose[@]}" up -d --force-recreate api
record osrm_fault_ready wait_ready

run_osrm_fault_request() {
  local response_file="$OUTPUT_DIR/osrm_fault_response.json"
  local status
  status=$(curl --silent --show-error --output "$response_file" --write-out '%{http_code}' \
    -X POST "$BASE_URL/api/v1/routing/safe-path" \
    -H 'Content-Type: application/json' \
    --data-raw '{"start":{"x":-1.8904,"y":52.4862},"end":{"x":-1.8894,"y":52.4862},"profile":"standard","safetyWeight":0.5,"preferences":[]}')
  echo "status=${status}"
  cat "$response_file"
  echo
  case "$status" in
    200|202|404|503|504) ;;
    *) echo "OSRM fault produced an unexpected status: ${status}" >&2; return 1 ;;
  esac
}

record osrm_fault_request run_osrm_fault_request
record osrm_recover "${compose[@]}" up -d --force-recreate api
record readiness_after_osrm wait_ready
record health_after_osrm curl --fail --silent --show-error "$BASE_URL/health"

{
  echo "### restore_verify"
  date -u +%Y-%m-%dT%H:%M:%SZ
  restore_database="accesscity_restore_verify"
  "${compose[@]}" exec -T db sh -lc \
    'dropdb -U "${POSTGRES_USER:-accesscity}" --if-exists accesscity_restore_verify && createdb -U "${POSTGRES_USER:-accesscity}" accesscity_restore_verify'
  cat "$OUTPUT_DIR/postgres.dump" | "${compose[@]}" exec -T db pg_restore \
    -U "${POSTGRES_USER:-accesscity}" \
    --dbname "$restore_database" \
    --no-owner --no-privileges --exit-on-error -
  "${compose[@]}" exec -T db psql \
    -U "${POSTGRES_USER:-accesscity}" \
    -d "$restore_database" \
    -tAc "SELECT EXISTS (SELECT 1 FROM information_schema.tables WHERE table_name = 'AspNetUsers');" \
    | tr -d '[:space:]' | grep -qx true
  "${compose[@]}" exec -T db dropdb \
    -U "${POSTGRES_USER:-accesscity}" \
    --if-exists "$restore_database"
  echo "PostgreSQL backup restored into and verified in an isolated disposable database."
} | tee "$OUTPUT_DIR/restore_verify.log"
record final_health curl --fail --silent --show-error "$BASE_URL/health"

echo "Resilience drill passed. Artifacts: $OUTPUT_DIR"

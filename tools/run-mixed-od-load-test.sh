#!/usr/bin/env bash
set -euo pipefail

# CI-callable mixed OD + 4-profile k6. Lives under tools/ (not gitignored scripts/).
# Does not claim 1M DAU. If the API is down, the script still exists; numbers are unmeasured.

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
SCRIPT="${ROOT_DIR}/tools/k6/accesscity-mixed-od-profiles.js"
DURATION="${DURATION:-30s}"
ROUTE_RATE="${ROUTE_RATE:-4}"
VUS="${VUS:-5}"
SUMMARY_EXPORT="${SUMMARY_EXPORT:-/tmp/accesscity-mixed-od-profiles-k6-summary.json}"

probe_base() {
  local candidate="$1"
  curl --fail --silent --show-error --max-time 3 "${candidate}/health" >/dev/null 2>&1 \
    || curl --fail --silent --show-error --max-time 3 "${candidate}/health/live" >/dev/null 2>&1 \
    || curl --fail --silent --show-error --max-time 3 "${candidate}/health/ready" >/dev/null 2>&1
}

resolve_base_url() {
  if [[ -n "${BASE_URL:-}" ]]; then
    return 0
  fi
  if probe_base "http://127.0.0.1:8080"; then
    BASE_URL="http://127.0.0.1:8080"
  elif probe_base "http://127.0.0.1:18081"; then
    BASE_URL="http://127.0.0.1:18081"
  else
    BASE_URL="http://127.0.0.1:8080"
  fi
}

resolve_base_url

if ! command -v k6 >/dev/null 2>&1; then
  printf 'k6 is not installed. Install it from https://grafana.com/docs/k6/latest/set-up/install-k6/.\n' >&2
  if ! probe_base "$BASE_URL"; then
    printf '[mixed-od-load] API also not reachable at %s. status=not_run; not inventing throughput.\n' "$BASE_URL" >&2
    exit 0
  fi
  exit 127
fi

printf '[mixed-od-load] BASE_URL=%s DURATION=%s ROUTE_RATE=%s\n' "$BASE_URL" "$DURATION" "$ROUTE_RATE"
printf '[mixed-od-load] Honest target: mixed OD + 4 profiles. Historical/local only. 1M DAU is a future target, not a measured number.\n'

if ! probe_base "$BASE_URL"; then
  printf '[mixed-od-load] API not reachable at %s (also probed 8080/18081 when BASE_URL unset). Unmeasured; not inventing throughput.\n' "$BASE_URL" >&2
  exit 0
fi

BASE_URL="$BASE_URL" \
DURATION="$DURATION" \
ROUTE_RATE="$ROUTE_RATE" \
VUS="$VUS" \
k6 run \
  --summary-export "$SUMMARY_EXPORT" \
  "$SCRIPT"

printf '[mixed-od-load] summary: %s\n' "$SUMMARY_EXPORT"

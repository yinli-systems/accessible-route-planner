#!/usr/bin/env bash
set -euo pipefail

# Small-bbox Overpass helper for kerb=lowered|flush. Not a RampNet F1 set.
# Default bbox is ~Westminster (well under 0.01 deg²). Do not pass Greater London.

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
BBOX="${BBOX:-51.497,-0.145,51.505,-0.125}"
OUT="${OUT:-$ROOT_DIR/data/uk-eval/westminster-kerb-lowered-flush.json}"
ENDPOINT="${OVERPASS_URL:-https://overpass-api.de/api/interpreter}"

IFS=',' read -r SOUTH WEST NORTH EAST <<<"$BBOX"
area="$(python3 - <<PY
south=float("$SOUTH"); west=float("$WEST"); north=float("$NORTH"); east=float("$EAST")
print(abs(east-west)*abs(north-south))
PY
)"
python3 - <<PY
area=float("$area")
if area >= 0.01:
    raise SystemExit(f"Refusing Overpass bbox area {area:.4f} deg² (limit 0.01). Use a small bbox.")
PY

mkdir -p "$(dirname "$OUT")"
query="[out:json][timeout:25];node[\"kerb\"~\"^(lowered|flush)$\"]($SOUTH,$WEST,$NORTH,$EAST);out body;"
echo "Overpass kerb=lowered|flush bbox=$BBOX area=${area}deg² -> $OUT"
curl --fail --show-error --location --retry 3 --retry-delay 2 \
  --header "Content-Type: application/x-www-form-urlencoded" \
  --data-urlencode "data=$query" \
  --output "$OUT" \
  "$ENDPOINT"
echo "Wrote $OUT"

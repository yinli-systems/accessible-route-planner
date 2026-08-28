#!/usr/bin/env bash
set -euo pipefail

# Build a self-hosted OSRM foot-profile graph from the Birmingham PBF.
# Reuses data/osm/birmingham.osm.pbf when present (same source as
# tools/profile-city-route-graph.sh). Writes prebuilt *.osrm files to data/osrm
# for the Compose/Kubernetes osrm service.

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT_DIR"

OSRM_IMAGE="${OSRM_IMAGE:-ghcr.io/project-osrm/osrm-backend:v5.27.1}"
OSM_URL="${OSM_URL:-https://download.bbbike.org/osm/bbbike/Birmingham/Birmingham.osm.pbf}"
OSM_FILE="${OSM_FILE:-data/osm/birmingham.osm.pbf}"
OSRM_DATA_DIR="${OSRM_DATA_DIR:-data/osrm}"
OSRM_BASENAME="${OSRM_BASENAME:-birmingham}"
OSRM_EXTRACT_MEMORY="${OSRM_EXTRACT_MEMORY:-4g}"
DOCKER_CONTEXT="${DOCKER_CONTEXT:-desktop-linux}"

docker_cmd=(docker)
if [[ "${OSRM_SKIP_DOCKER_DESKTOP_CHECK:-}" != "1" ]]; then
  if [[ "$(docker context show 2>/dev/null || true)" != "$DOCKER_CONTEXT" ]]; then
    echo "Refusing to run: Docker context is not ${DOCKER_CONTEXT}." >&2
    echo "Set OSRM_SKIP_DOCKER_DESKTOP_CHECK=1 to use the current Docker context." >&2
    exit 2
  fi
  docker_cmd=(docker --context "$DOCKER_CONTEXT")
  docker_os="$("${docker_cmd[@]}" info --format '{{.OperatingSystem}}' 2>/dev/null || true)"
  if [[ "$docker_os" != *"Docker Desktop"* ]]; then
    echo "Refusing to run: Docker Desktop is unavailable (reported: ${docker_os:-unavailable})." >&2
    echo "Set OSRM_SKIP_DOCKER_DESKTOP_CHECK=1 to use the current Docker engine." >&2
    exit 2
  fi
fi

mkdir -p data/osm "$OSRM_DATA_DIR"

if [[ ! -s "$OSM_FILE" ]]; then
  echo "Downloading Birmingham OSM extract into $OSM_FILE"
  curl --fail --show-error --location --compressed --retry 3 \
    "$OSM_URL" \
    --output "$OSM_FILE"
fi

if [[ ! -s "$OSM_FILE" ]]; then
  echo "OSM extract is missing or empty: $OSM_FILE" >&2
  exit 1
fi

osrm_pbf="${OSRM_DATA_DIR}/${OSRM_BASENAME}.osm.pbf"
if [[ "$(cd "$(dirname "$OSM_FILE")" && pwd)/$(basename "$OSM_FILE")" != "$(cd "$(dirname "$osrm_pbf")" && pwd)/$(basename "$osrm_pbf")" ]]; then
  cp -f "$OSM_FILE" "$osrm_pbf"
fi

if [[ -n "${OSRM_PLATFORM:-}" ]]; then
  docker_run=("${docker_cmd[@]}" run --rm --platform "$OSRM_PLATFORM")
else
  docker_run=("${docker_cmd[@]}" run --rm)
fi

echo "Pulling $OSRM_IMAGE"
if ! "${docker_cmd[@]}" pull "$OSRM_IMAGE"; then
  echo "Failed to pull $OSRM_IMAGE." >&2
  echo "Place prebuilt ${OSRM_BASENAME}.osrm* files in ${OSRM_DATA_DIR}/ then run:" >&2
  echo "  docker compose up -d osrm" >&2
  echo "The API already defaults to http://osrm:5000/route/v1/foot/ in Compose." >&2
  exit 1
fi

foot_profile="$("${docker_run[@]}" "$OSRM_IMAGE" sh -c \
  'if [ -f /opt/foot.lua ]; then echo /opt/foot.lua; elif [ -f /opt/osrm-backend/profiles/foot.lua ]; then echo /opt/osrm-backend/profiles/foot.lua; else echo MISSING; fi')"
if [[ "$foot_profile" == "MISSING" || -z "$foot_profile" ]]; then
  echo "Could not find foot.lua inside $OSRM_IMAGE" >&2
  exit 1
fi
echo "Using foot profile $foot_profile"

data_mount="$(cd "$OSRM_DATA_DIR" && pwd):/data"

echo "osrm-extract (foot) — this can take several minutes and needs ~${OSRM_EXTRACT_MEMORY} RAM"
"${docker_run[@]}" \
  --memory "$OSRM_EXTRACT_MEMORY" \
  -v "$data_mount" \
  "$OSRM_IMAGE" \
  osrm-extract -p "$foot_profile" "/data/${OSRM_BASENAME}.osm.pbf"

echo "osrm-partition"
"${docker_run[@]}" \
  -v "$data_mount" \
  "$OSRM_IMAGE" \
  osrm-partition "/data/${OSRM_BASENAME}.osrm"

echo "osrm-customize"
"${docker_run[@]}" \
  -v "$data_mount" \
  "$OSRM_IMAGE" \
  osrm-customize "/data/${OSRM_BASENAME}.osrm"

if [[ ! -f "${OSRM_DATA_DIR}/${OSRM_BASENAME}.osrm" ]]; then
  echo "Expected ${OSRM_DATA_DIR}/${OSRM_BASENAME}.osrm after customize, but it is missing." >&2
  exit 1
fi

echo "Foot graph ready in ${OSRM_DATA_DIR}/"
echo "Start the router with:"
echo "  docker --context ${DOCKER_CONTEXT} compose up -d osrm"
echo "Compose API/worker already use ExternalApis__Osrm__BaseUrl=http://osrm:5000/route/v1/foot/"
echo "Host-run API: docker compose up -d osrm, then use http://127.0.0.1:5000/route/v1/foot/"

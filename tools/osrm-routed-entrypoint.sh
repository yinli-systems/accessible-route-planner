#!/bin/sh
set -eu

# Serve a prebuilt OSRM MLD graph (foot profile). Compose mounts this script
# into the official osrm-backend image so a missing extract fails closed
# instead of silently falling back to router.project-osrm.org.

DATA_FILE="${OSRM_DATA_FILE:-/data/birmingham.osrm}"
ALGORITHM="${OSRM_ALGORITHM:-mld}"
PORT="${OSRM_PORT:-5000}"

echo "AccessCity OSRM: waiting for foot graph at ${DATA_FILE}"
echo "Populate ./data/osrm with prebuilt *.osrm files or run tools/prepare-osrm-foot.sh"

i=0
while [ ! -f "${DATA_FILE}" ]; do
  i=$((i + 1))
  if [ "${i}" -eq 1 ] || [ $((i % 12)) -eq 0 ]; then
    echo "Still waiting for ${DATA_FILE} (attempt ${i})" >&2
  fi
  sleep 5
done

echo "Starting osrm-routed (${ALGORITHM}) on port ${PORT} with ${DATA_FILE}"
exec osrm-routed --algorithm "${ALGORITHM}" --port "${PORT}" "${DATA_FILE}"

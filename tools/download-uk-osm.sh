#!/usr/bin/env bash
set -euo pipefail

# Resume-capable Geofabrik / download.openstreetmap.fr PBF fetch.
# Default 全英 path is England (~1.6 GB), plus Greater London and West Midlands.
# Great Britain (~2.0 GB) is opt-in. This does not import a national CRP graph.
#
# Usage:
#   tools/download-uk-osm.sh
#   REGIONS="greater-london west-midlands england" tools/download-uk-osm.sh
#   REGIONS="great-britain" tools/download-uk-osm.sh
#
# Partial files stay at data/osm/<name>.osm.pbf.part so a later run can resume.

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT_DIR"

# shellcheck disable=SC2206
REGIONS=(${REGIONS:-greater-london west-midlands england})
STATUS_FILE="${STATUS_FILE:-docs/OSM_UK_DOWNLOAD_STATUS.md}"
mkdir -p data/osm

stamp() { date -u +"%Y-%m-%dT%H:%M:%SZ"; }

log() {
  printf '[uk-osm %s] %s\n' "$(stamp)" "$*"
}

bytes_of() {
  local path="$1"
  if [[ -s "$path" ]]; then
    wc -c < "$path" | tr -d ' '
  else
    echo 0
  fi
}

{
  echo "# UK OSM PBF download status"
  echo
  echo "Written: \`$(stamp)\`."
  echo "This is a download log, not a claim that a national UK graph is in production."
  echo "Resume with \`tools/download-uk-osm.sh\` (curl \`--continue-at -\`)."
  echo
  echo "| region | dest | bytes | expected_hint | status |"
  echo "| --- | --- | --- | --- | --- |"
} > "$STATUS_FILE"

overall=0
for region in "${REGIONS[@]}"; do
  log "Starting REGION=$region DOWNLOAD_ONLY=1"
  if REGION="$region" DOWNLOAD_ONLY=1 "$ROOT_DIR/tools/import-uk-sidewalk-graph.sh"; then
    dest=""
    case "$region" in
      greater-london|london) dest="data/osm/greater-london-latest.osm.pbf" ;;
      west-midlands|birmingham) dest="data/osm/west-midlands-latest.osm.pbf" ;;
      england) dest="data/osm/england-latest.osm.pbf" ;;
      great-britain|gb|uk) dest="data/osm/great-britain-latest.osm.pbf" ;;
    esac
    got="$(bytes_of "$dest")"
    log "REGION=$region complete ($got bytes at $dest)"
    echo "| $region | \`$dest\` | $got | see Geofabrik listing | complete |" >> "$STATUS_FILE"
  else
    overall=1
    dest=""
    case "$region" in
      greater-london|london) dest="data/osm/greater-london-latest.osm.pbf" ;;
      west-midlands|birmingham) dest="data/osm/west-midlands-latest.osm.pbf" ;;
      england) dest="data/osm/england-latest.osm.pbf" ;;
      great-britain|gb|uk) dest="data/osm/great-britain-latest.osm.pbf" ;;
    esac
    part="${dest}.part"
    got="$(bytes_of "$part")"
    complete="$(bytes_of "$dest")"
    if [[ "$complete" != "0" ]]; then
      log "REGION=$region already had complete file ($complete bytes)"
      echo "| $region | \`$dest\` | $complete | see Geofabrik listing | complete |" >> "$STATUS_FILE"
    else
      log "REGION=$region incomplete. Partial bytes=$got path=$part"
      echo "| $region | \`$part\` | $got | FR england 1941698025 / FR London 149417532 / FR West Midlands 197836543 | interrupted_leave_part |" >> "$STATUS_FILE"
    fi
  fi
done

{
  echo
  echo "Mirrors: Geofabrik first, then \`download.openstreetmap.fr\`."
  echo "Re-run the same command to resume \`.part\` files. Do not treat a partial PBF as an extract."
} >> "$STATUS_FILE"

log "Status written to $STATUS_FILE"
exit "$overall"

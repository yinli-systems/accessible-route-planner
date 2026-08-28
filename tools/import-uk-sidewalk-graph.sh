#!/usr/bin/env bash
set -euo pipefail

# UK sidewalk-expanded route graph import / profile path.
# Uses OsmWalkableGraphBuilder (sidewalk=* expansion). Tests stay on fixtures;
# this script is the UK-wide / regional extract path.
#
# Default REGION is Greater London (~122 MB) then West Midlands (~56 MB).
# Do not download great-britain-latest (~2.0 GB) unless REGION is set explicitly.
# This is not UK-national CRP. Downloads resume with curl --continue-at -.
#
# MaxRouteGraphEdges is raised here only. Production appsettings stay at 20k.

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT_DIR"

REGION="${REGION:-greater-london}"
DOWNLOAD_ONLY="${DOWNLOAD_ONLY:-0}"

case "$REGION" in
  greater-london|london)
    OSM_URL="${OSM_URL:-https://download.geofabrik.de/europe/great-britain/england/greater-london-latest.osm.pbf}"
    OSM_MIRROR_URL="${OSM_MIRROR_URL:-https://download.openstreetmap.fr/extracts/europe/united_kingdom/england/greater_london.osm.pbf}"
    OSM_FILE="${OSM_FILE:-data/osm/greater-london-latest.osm.pbf}"
    EDGE_CAP="${Routing__MaxRouteGraphEdges:-3000000}"
    CCH_NODES="${Routing__RouteGraphMaxCchNodes:-250000}"
    WARMUP_NAME_0="london-westminster"
    WARMUP_0_START_LAT=51.5014
    WARMUP_0_START_LNG=-0.1419
    WARMUP_0_END_LAT=51.5074
    WARMUP_0_END_LNG=-0.1278
    WARMUP_NAME_1="london-southbank"
    WARMUP_1_START_LAT=51.5033
    WARMUP_1_START_LNG=-0.1195
    WARMUP_1_END_LAT=51.4994
    WARMUP_1_END_LNG=-0.1270
    WARMUP_NAME_2="london-kings-cross"
    WARMUP_2_START_LAT=51.5320
    WARMUP_2_START_LNG=-0.1233
    WARMUP_2_END_LAT=51.5255
    WARMUP_2_END_LNG=-0.1350
    WARMUP_NAME_3="london-east-west"
    WARMUP_3_START_LAT=51.5155
    WARMUP_3_START_LNG=-0.0720
    WARMUP_3_END_LAT=51.5130
    WARMUP_3_END_LNG=-0.1580
    ;;
  west-midlands|birmingham)
    OSM_URL="${OSM_URL:-https://download.geofabrik.de/europe/great-britain/england/west-midlands-latest.osm.pbf}"
    OSM_MIRROR_URL="${OSM_MIRROR_URL:-https://download.openstreetmap.fr/extracts/europe/united_kingdom/england/west_midlands.osm.pbf}"
    OSM_FILE="${OSM_FILE:-data/osm/west-midlands-latest.osm.pbf}"
    EDGE_CAP="${Routing__MaxRouteGraphEdges:-4000000}"
    CCH_NODES="${Routing__RouteGraphMaxCchNodes:-250000}"
    WARMUP_NAME_0="birmingham-core"
    WARMUP_0_START_LAT=52.4862
    WARMUP_0_START_LNG=-1.8904
    WARMUP_0_END_LAT=52.4862
    WARMUP_0_END_LNG=-1.8894
    WARMUP_NAME_1="birmingham-cross-city"
    WARMUP_1_START_LAT=52.4814
    WARMUP_1_START_LNG=-1.8985
    WARMUP_1_END_LAT=52.4510
    WARMUP_1_END_LNG=-1.9300
    WARMUP_NAME_2="birmingham-east-west"
    WARMUP_2_START_LAT=52.4835
    WARMUP_2_START_LNG=-1.8885
    WARMUP_2_END_LAT=52.4795
    WARMUP_2_END_LNG=-1.8936
    WARMUP_NAME_3="birmingham-jewellery-core"
    WARMUP_3_START_LAT=52.4855
    WARMUP_3_START_LNG=-1.9125
    WARMUP_3_END_LAT=52.4805
    WARMUP_3_END_LNG=-1.9015
    ;;
  england)
    echo "REGION=england downloads england-latest (~1.6 GB). Resume with curl --continue-at -." >&2
    OSM_URL="${OSM_URL:-https://download.geofabrik.de/europe/great-britain/england-latest.osm.pbf}"
    OSM_MIRROR_URL="${OSM_MIRROR_URL:-https://download.openstreetmap.fr/extracts/europe/united_kingdom/england.osm.pbf}"
    OSM_FILE="${OSM_FILE:-data/osm/england-latest.osm.pbf}"
    EDGE_CAP="${Routing__MaxRouteGraphEdges:-20000000}"
    CCH_NODES="${Routing__RouteGraphMaxCchNodes:-250000}"
    WARMUP_NAME_0="london-westminster"
    WARMUP_0_START_LAT=51.5014
    WARMUP_0_START_LNG=-0.1419
    WARMUP_0_END_LAT=51.5074
    WARMUP_0_END_LNG=-0.1278
    WARMUP_NAME_1="birmingham-core"
    WARMUP_1_START_LAT=52.4862
    WARMUP_1_START_LNG=-1.8904
    WARMUP_1_END_LAT=52.4862
    WARMUP_1_END_LNG=-1.8894
    WARMUP_NAME_2="manchester-core"
    WARMUP_2_START_LAT=53.4808
    WARMUP_2_START_LNG=-2.2426
    WARMUP_2_END_LAT=53.4770
    WARMUP_2_END_LNG=-2.2350
    WARMUP_NAME_3="leeds-core"
    WARMUP_3_START_LAT=53.7997
    WARMUP_3_START_LNG=-1.5492
    WARMUP_3_END_LAT=53.7960
    WARMUP_3_END_LNG=-1.5450
    ;;
  great-britain|gb|uk)
    echo "WARNING: REGION=$REGION downloads great-britain-latest (~2.0 GB)." >&2
    echo "Prefer REGION=greater-london (~122 MB) or REGION=west-midlands (~56 MB)." >&2
    OSM_URL="${OSM_URL:-https://download.geofabrik.de/europe/great-britain-latest.osm.pbf}"
    OSM_MIRROR_URL="${OSM_MIRROR_URL:-https://download.openstreetmap.fr/extracts/europe/united_kingdom.osm.pbf}"
    OSM_FILE="${OSM_FILE:-data/osm/great-britain-latest.osm.pbf}"
    EDGE_CAP="${Routing__MaxRouteGraphEdges:-40000000}"
    CCH_NODES="${Routing__RouteGraphMaxCchNodes:-250000}"
    WARMUP_NAME_0="london-westminster"
    WARMUP_0_START_LAT=51.5014
    WARMUP_0_START_LNG=-0.1419
    WARMUP_0_END_LAT=51.5074
    WARMUP_0_END_LNG=-0.1278
    WARMUP_NAME_1="birmingham-core"
    WARMUP_1_START_LAT=52.4862
    WARMUP_1_START_LNG=-1.8904
    WARMUP_1_END_LAT=52.4862
    WARMUP_1_END_LNG=-1.8894
    WARMUP_NAME_2="glasgow-core"
    WARMUP_2_START_LAT=55.8642
    WARMUP_2_START_LNG=-4.2518
    WARMUP_2_END_LAT=55.8600
    WARMUP_2_END_LNG=-4.2580
    WARMUP_NAME_3="cardiff-core"
    WARMUP_3_START_LAT=51.4816
    WARMUP_3_START_LNG=-3.1791
    WARMUP_3_END_LAT=51.4780
    WARMUP_3_END_LNG=-3.1760
    ;;
  *)
    echo "Unknown REGION=$REGION (greater-london|west-midlands|england|great-britain)" >&2
    exit 2
    ;;
esac

mkdir -p data/osm data/route-graph-artifacts
chmod ugo+rwx data/route-graph-artifacts || true

download_pbf() {
  local dest="$1"
  shift
  local urls=("$@")
  local part="${dest}.part"
  if [[ -s "$dest" ]]; then
    echo "Using existing extract $dest ($(wc -c < "$dest" | tr -d ' ') bytes)"
    return 0
  fi

  local url
  for url in "${urls[@]}"; do
    [[ -n "$url" ]] || continue
    echo "Probing $url"
    if ! curl -sSI --fail --connect-timeout 8 --max-time 15 "$url" >/tmp/accesscity-pbf-head.$$ 2>/tmp/accesscity-pbf-head-err.$$; then
      echo "Skip unreachable extract host: $url" >&2
      sed -n '1,8p' /tmp/accesscity-pbf-head-err.$$ >&2 || true
      continue
    fi
    echo "HEAD:"
    tr -d '\r' < /tmp/accesscity-pbf-head.$$ | grep -iE 'HTTP/|content-length|content-type' | head -5 || true
    echo "Downloading sidewalk-import extract:"
    echo "  $url"
    echo "  -> $part (curl --continue-at -)"
    local stall_s=30
    if [[ "$dest" == *england-latest.osm.pbf || "$dest" == *great-britain-latest.osm.pbf ]]; then
      stall_s=120
    fi
    if curl --fail --show-error --location --retry 2 --retry-delay 3 \
        --connect-timeout 20 \
        --speed-limit 1000 --speed-time "$stall_s" \
        --continue-at - \
        --output "$part" \
        "$url"; then
      mv "$part" "$dest"
      echo "Download complete: $dest"
      return 0
    fi
    echo "Mirror failed: $url" >&2
  done

  echo "PBF download failed or was interrupted. Partial file kept at $part" >&2
  echo "Re-run this script to resume. Network-blocked environments can copy a Geofabrik extract to $dest." >&2
  return 1
}

if ! download_pbf "$OSM_FILE" "$OSM_URL" "${OSM_MIRROR_URL:-}"; then
  if [[ "$DOWNLOAD_ONLY" == "1" ]]; then
    exit 1
  fi
  echo "Continuing without a completed PBF so the regional path stays documented." >&2
  if [[ ! -s "$OSM_FILE" ]]; then
    echo "No extract at $OSM_FILE; skip profile. Place a PBF there and re-run." >&2
    exit 0
  fi
fi

if [[ "$DOWNLOAD_ONLY" == "1" ]]; then
  echo "DOWNLOAD_ONLY=1; skipping Docker profile."
  exit 0
fi

if [[ "$(docker context show 2>/dev/null || true)" != "desktop-linux" ]]; then
  echo "Docker context is not desktop-linux; extract is at $OSM_FILE." >&2
  echo "Re-run on Docker Desktop to profile the sidewalk-expanded graph." >&2
  exit 0
fi

docker_os="$(docker --context desktop-linux info --format '{{.OperatingSystem}}' 2>/dev/null || true)"
if [[ "$docker_os" != *"Docker Desktop"* ]]; then
  echo "Docker Desktop is unavailable (reported: ${docker_os:-unavailable}). Extract: $OSM_FILE" >&2
  exit 0
fi

OSM_CONTAINER_PATH="/app/osm-import/$(basename "$OSM_FILE")"
FAIL_GATE="${Routing__RouteGraphProfileFailOnQualityGate:-true}"
if [[ "$REGION" == "england" || "$REGION" == "great-britain" || "$REGION" == "gb" || "$REGION" == "uk" ]]; then
  FAIL_GATE="${Routing__RouteGraphProfileFailOnQualityGate:-false}"
fi

echo "Building API image for sidewalk-expanded UK profile ($REGION)"
docker --context desktop-linux compose build api

echo "Profiling sidewalk-expanded graph (OsmWalkableGraphBuilder). Edge cap=$EDGE_CAP CCH cap=$CCH_NODES"
docker --context desktop-linux compose run --rm --no-deps \
  -e Messaging__UseKafka=false \
  -e Postgres__AutoMigrate=false \
  -e Postgres__AutoSchemaMaintenance=false \
  -e OsmImport__ReplaceExisting=true \
  -e OsmImport__FilePath="$OSM_CONTAINER_PATH" \
  -e OsmImport__ImportOnStartup=false \
  -e Routing__RouteGraphProfileAndExit=true \
  -e Routing__RouteGraphPrepartitionedShardsEnabled=true \
  -e Routing__RouteGraphPackedArtifactsEnabled=true \
  -e Routing__UseCch=false \
  -e Routing__CchPackedArtifacts=true \
  -e Routing__RouteGraphMaxCchNodes="$CCH_NODES" \
  -e Routing__RouteGraphMaxDistributedSnapshotBytes="${Routing__RouteGraphMaxDistributedSnapshotBytes:-8388608}" \
  -e Routing__RouteGraphFileArtifactStoreEnabled="${Routing__RouteGraphFileArtifactStoreEnabled:-true}" \
  -e Routing__RouteGraphFileArtifactDirectory="${Routing__RouteGraphFileArtifactDirectory:-/app/route-graph-artifacts}" \
  -e Routing__RouteGraphFileArtifactWriteThroughEnabled=true \
  -e Routing__RouteGraphFileArtifactManifestEnabled=true \
  -e Routing__RouteGraphOfflineShardArtifactBuildEnabled=true \
  -e Routing__RouteGraphAltPreprocessingEnabled=true \
  -e Routing__RouteGraphMaxAltPreprocessedNodes="${Routing__RouteGraphMaxAltPreprocessedNodes:-60000}" \
  -e Routing__RouteGraphProfileUseOsmExtract=true \
  -e Routing__RouteGraphProfileOutputPath="${Routing__RouteGraphProfileOutputPath:-/app/route-graph-artifacts/uk-sidewalk-profile-report.json}" \
  -e Routing__RouteGraphProfileFailOnQualityGate="$FAIL_GATE" \
  -e Routing__RouteGraphProfileMaxRedisPayloadBytes="${Routing__RouteGraphProfileMaxRedisPayloadBytes:-33554432}" \
  -e Routing__RouteGraphProfileMaxArtifactBytes="${Routing__RouteGraphProfileMaxArtifactBytes:-268435456}" \
  -e Routing__RouteGraphProfileMaxColdLoadMilliseconds="${Routing__RouteGraphProfileMaxColdLoadMilliseconds:-30000}" \
  -e Routing__RouteGraphProfileMaxHotLoadMilliseconds="${Routing__RouteGraphProfileMaxHotLoadMilliseconds:-500}" \
  -e Routing__RouteGraphProfileMaxArtifactPackMilliseconds="${Routing__RouteGraphProfileMaxArtifactPackMilliseconds:-8000}" \
  -e Routing__RouteGraphProfileMaxArtifactStoreReadMilliseconds="${Routing__RouteGraphProfileMaxArtifactStoreReadMilliseconds:-2000}" \
  -e Routing__RouteGraphProfileMaxArtifactUnpackMilliseconds="${Routing__RouteGraphProfileMaxArtifactUnpackMilliseconds:-5000}" \
  -e Routing__MaxRouteGraphEdges="$EDGE_CAP" \
  -e Routing__RouteGraphWarmupRoutes__0__Name="$WARMUP_NAME_0" \
  -e Routing__RouteGraphWarmupRoutes__0__StartLat="$WARMUP_0_START_LAT" \
  -e Routing__RouteGraphWarmupRoutes__0__StartLng="$WARMUP_0_START_LNG" \
  -e Routing__RouteGraphWarmupRoutes__0__EndLat="$WARMUP_0_END_LAT" \
  -e Routing__RouteGraphWarmupRoutes__0__EndLng="$WARMUP_0_END_LNG" \
  -e Routing__RouteGraphWarmupRoutes__1__Name="$WARMUP_NAME_1" \
  -e Routing__RouteGraphWarmupRoutes__1__StartLat="$WARMUP_1_START_LAT" \
  -e Routing__RouteGraphWarmupRoutes__1__StartLng="$WARMUP_1_START_LNG" \
  -e Routing__RouteGraphWarmupRoutes__1__EndLat="$WARMUP_1_END_LAT" \
  -e Routing__RouteGraphWarmupRoutes__1__EndLng="$WARMUP_1_END_LNG" \
  -e Routing__RouteGraphWarmupRoutes__2__Name="$WARMUP_NAME_2" \
  -e Routing__RouteGraphWarmupRoutes__2__StartLat="$WARMUP_2_START_LAT" \
  -e Routing__RouteGraphWarmupRoutes__2__StartLng="$WARMUP_2_START_LNG" \
  -e Routing__RouteGraphWarmupRoutes__2__EndLat="$WARMUP_2_END_LAT" \
  -e Routing__RouteGraphWarmupRoutes__2__EndLng="$WARMUP_2_END_LNG" \
  -e Routing__RouteGraphWarmupRoutes__3__Name="$WARMUP_NAME_3" \
  -e Routing__RouteGraphWarmupRoutes__3__StartLat="$WARMUP_3_START_LAT" \
  -e Routing__RouteGraphWarmupRoutes__3__StartLng="$WARMUP_3_START_LNG" \
  -e Routing__RouteGraphWarmupRoutes__3__EndLat="$WARMUP_3_END_LAT" \
  -e Routing__RouteGraphWarmupRoutes__3__EndLng="$WARMUP_3_END_LNG" \
  api --profile-route-graph-and-exit

echo "UK sidewalk profile report: data/route-graph-artifacts/uk-sidewalk-profile-report.json"
echo "Still not UK-national CRP. Packed CCH uses Routing__CchPackedArtifacts=true with a regional $CCH_NODES node cap."

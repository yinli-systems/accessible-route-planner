# Self-hosted OSRM (foot)

AccessCity uses OSRM for non-wheelchair safe-path geometry. The public
`router.project-osrm.org` demo is not the default: it is rate-limited, can
place pedestrians on carriageways, and is rejected outside Development.

Local Compose and the optional Kubernetes example talk to a self-hosted
`osrm-routed` process built with the **foot** Lua profile.

## Prerequisites

- Docker Desktop (or another engine with `OSRM_SKIP_DOCKER_DESKTOP_CHECK=1`)
- A Birmingham OSM extract, reused from `data/osm/birmingham.osm.pbf` when present
- Several GB of RAM for `osrm-extract` (the prepare script defaults to a 4g container cap)

Graph files under `data/osrm/` are gitignored. They are large binaries, not source.

## Build the foot extract

```bash
tools/prepare-osrm-foot.sh
```

The script:

1. Reuses `data/osm/birmingham.osm.pbf` if that file already exists.
2. Otherwise downloads the BBBike Birmingham PBF (same URL as `tools/profile-city-route-graph.sh`).
3. Copies the PBF into `data/osrm/` so OSRM side files do not pollute `data/osm/`.
4. Runs `osrm-extract -p foot.lua`, `osrm-partition`, and `osrm-customize`.
5. Leaves `data/osrm/birmingham.osrm` plus the MLD sidecar files.

If the OSRM image cannot be pulled, copy a prebuilt `birmingham.osrm*` set into
`data/osrm/` from a machine that could run the script, then start the service.

Useful overrides:

| Variable | Default | Purpose |
| --- | --- | --- |
| `OSM_FILE` | `data/osm/birmingham.osm.pbf` | Existing PBF to reuse |
| `OSM_URL` | BBBike Birmingham | Download URL when the PBF is missing |
| `OSRM_DATA_DIR` | `data/osrm` | Output directory mounted by Compose |
| `OSRM_IMAGE` | `ghcr.io/project-osrm/osrm-backend:v5.27.1` | Extract/router image |
| `OSRM_EXTRACT_MEMORY` | `4g` | Memory cap for `osrm-extract` |
| `OSRM_PLATFORM` | unset | e.g. `linux/amd64` on Apple Silicon if the tag is amd64-only |
| `OSRM_SKIP_DOCKER_DESKTOP_CHECK` | unset | Set to `1` to use the current Docker context |

## Run OSRM locally

After the graph exists:

```bash
docker --context desktop-linux compose up -d osrm
```

The router listens on `5000` inside the Compose network and on
`${OSRM_HOST_PORT:-5000}` on the host.

Smoke-test a Birmingham pair (lng,lat):

```bash
curl "http://127.0.0.1:5000/route/v1/foot/-1.8985,52.4814;-1.8904,52.4862?overview=false"
```

A `code` of `Ok` means the foot graph is serving.

Bring the API up on the same Compose network (the API already depends on `osrm`
and sets `ExternalApis__Osrm__BaseUrl=http://osrm:5000/route/v1/foot/`):

```bash
docker --context desktop-linux compose --profile worker up -d --build
```

Host-run API (`dotnet run` in `AccessCity.API`) uses
`http://127.0.0.1:5000/route/v1/foot/` from `appsettings.json`. Keep `osrm`
published on localhost port 5000.

Override the endpoint at any time:

```bash
export ExternalApis__Osrm__BaseUrl=http://osrm:5000/route/v1/foot/
```

`docker-compose.osrm-fault.yml` still points the API at a dead loopback URL for
the resilience drill; it does not restore the public demo.

## Kubernetes example

`deploy/kubernetes/osrm.example.yaml` is optional and is not in the base
kustomization. It defines a PVC, Deployment, and Service named
`accesscity-osrm`. Copy prebuilt `birmingham.osrm*` files into the PVC (or
replace the volume with a hostPath that already contains them), then:

```bash
kubectl apply -f deploy/kubernetes/osrm.example.yaml
```

The API/worker config maps already set:

```text
ExternalApis__Osrm__BaseUrl=http://accesscity-osrm:5000/route/v1/foot/
```

Production startup rejects `router.project-osrm.org` and loopback OSRM URLs
unless `ExternalApis__Osrm__AllowPublicDemo=true` is set explicitly.

## What this does not change

Wheelchair/stroller verified-graph routing, sidewalk expansion, CCH, vision, and
profile UI are separate paths. This wiring only replaces the public foot OSRM
demo with a self-hosted foot graph for `RoutingService` / `OsrmClient`.

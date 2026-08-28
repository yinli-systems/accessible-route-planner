# UK OSM PBF download status

Written: `2026-08-28T11:07:40Z` (bytes refreshed in the table when this file was last generated).

This is a download log. It is **not** a national UK routing graph and **not** UK-national CRP.

- Geofabrik `download.geofabrik.de` timed out on TCP 443 in this session.
- Alternate mirror used: `download.openstreetmap.fr`.
- Resume: `tools/download-uk-osm.sh` (Geofabrik first, then FR) or `curl --continue-at -` on the `.part` files.
- Do not import a `.part` file. Great Britain (`united_kingdom.osm.pbf`, 2 575 229 789 bytes on FR) was **not** started; England is the 全英 path.

| region | dest | bytes_now | expected_bytes | status |
| --- | --- | --- | --- | --- |
| Greater London | `data/osm/greater-london-latest.osm.pbf.part` | 1236992 | 149417532 | in_progress (FR `england/greater_london`) |
| West Midlands | `data/osm/west-midlands-latest.osm.pbf.part` | 1228800 | 197836543 | in_progress (FR `england/west_midlands`) |
| England (全英) | `data/osm/england-latest.osm.pbf.part` | 1200128 | 1941698025 | in_progress (FR `united_kingdom/england.osm.pbf`) |
| Birmingham city (kept) | `data/osm/birmingham.osm.pbf` | 56902902 | 56902902 | complete (existing BBBike city extract; not West Midlands) |

Re-run:

```bash
tools/download-uk-osm.sh
# or a single region:
REGION=england DOWNLOAD_ONLY=1 tools/import-uk-sidewalk-graph.sh
```

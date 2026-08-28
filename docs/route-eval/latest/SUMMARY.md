# Route eval snapshot

Schema: `accesscity-route-eval.v1`. Generator: `lab-evals-smoke`. Generated: `2026-08-28T00:00:00Z`.

## Splits

- **Smoke** (fixture OSM): n=9, edge-tag violation rate=0.000, status=`run`.
- **Holdout / labeled city**: n=3, status=`not_run_on_fixture`. Labeled city/holdout ODs that do not snap to the checked-in fixtures. Not executed in lab-evals.

## Fixture × profile (edge tags)

| Fixture | Profile | n | Violating | Rate |
| --- | --- | ---: | ---: | ---: |
| stairs-vs-footway.osm | manual-wheelchair | 3 | 0 | 0.000 |
| stairs-vs-footway.osm | power-wheelchair | 1 | 0 | 0.000 |
| stairs-vs-footway.osm | standard | 2 | 0 | 0.000 |
| stairs-vs-footway.osm | stroller | 1 | 0 | 0.000 |
| test-network.osm | standard | 2 | 0 | 0.000 |

## Vision

- UK-shift F1: **missing** (value `null`). RampNet/Hugging Face UK-shift evaluation was not run. Do not invent F1.

This snapshot is pre-production smoke. It is not a city holdout, not k6, and not a production SLO.

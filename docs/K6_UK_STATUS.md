# k6 mixed-OD status — historical/local only

**Title:** historical/local  
**status:** `not_run`  
**1M DAU:** future target, **not a measured number**. This file must never be retitled as a 1M DAU result.

## This attempt (2026-08-28)

| Check | Result |
| --- | --- |
| `http://127.0.0.1:8080/health` | connection refused |
| `http://127.0.0.1:18081/health` | connection refused |
| `k6` on PATH | not installed |
| requests | `not_run` |
| p95 | `not_run` |
| failures | `not_run` |

No throughput or latency numbers were invented.

Historical May 2026 figures in [`K6_LOAD_TEST_RESULTS.md`](K6_LOAD_TEST_RESULTS.md) remain methodology only. They are not this run and not national UK CCH.

## How to run

1. Start the API (Compose gateway is usually `http://127.0.0.1:8080`; some hosts use `18081`).
2. Install k6: <https://grafana.com/docs/k6/latest/set-up/install-k6/>
3. From the repo root:

```bash
tools/run-mixed-od-load-test.sh
# or:
BASE_URL=http://127.0.0.1:8080 DURATION=30s ROUTE_RATE=4 \
  k6 run --summary-export /tmp/accesscity-mixed-od-profiles-k6-summary.json \
  tools/k6/accesscity-mixed-od-profiles.js
```

The script probes `8080` then `18081` when `BASE_URL` is unset. If the API is down it exits 0 and stays unmeasured.

Record whatever k6 actually prints (`http_reqs`, `http_req_duration` p95, `http_req_failed`) under **historical/local**. Do not scale that into DAU.

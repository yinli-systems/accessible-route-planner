# k6 scripts (CI-callable)

These files live under `tools/k6/` because `scripts/` is gitignored.

| Script | Purpose |
| --- | --- |
| `accesscity-frontend-api.js` | Frontend-shaped mixed API traffic |
| `accesscity-mixed-od-profiles.js` | Mixed origin/destination + 4 routing profiles |

## Mixed OD + 4 profiles

```bash
tools/run-mixed-od-load-test.sh
# or: k6 run tools/k6/accesscity-mixed-od-profiles.js
```

- Profiles: `standard`, `manual-wheelchair`, `power-wheelchair`, `stroller`
- Origins/destinations rotate across Birmingham and London pairs with per-iteration jitter so coalescing cannot collapse the mix
- **Target**: a short local/CI smoke of mixed routing, not a production SLO
- **Measured**: whatever the exported summary contains after a real run
- **Title**: historical/local only (`docs/K6_UK_STATUS.md`)
- **Not claimed**: 1M DAU (future target, not a measured number), city-scale soak, or the historical May 2026 k6 numbers as if they were this run

If the API is not up, `tools/run-mixed-od-load-test.sh` exits 0 and records that numbers are unmeasured.

CI can invoke:

```bash
k6 run --summary-export artifacts/k6-mixed-od.json tools/k6/accesscity-mixed-od-profiles.js
```

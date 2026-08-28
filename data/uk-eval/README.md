# London Mapillary / RampNet UK F1 path

This directory holds the **UK F1 path**: Greater London Mapillary 360 panos sampled
as RampNet add-a-city (5 top / 95 random / 25 empty = 125), detections, and human
verdicts.

`city_shift` F1 **0.7927** in `docs/vision-evaluation/latest/uk_shift.json` is
NYC/Portland/Bend OOD gold. It is **not** UK, **not** London, and **not** a 9-city
UK score. The 9-city list has no UK city (Budapest D5 is the weakest published
slice, with low reviewer confidence).

Until a human reviews the 125 panos at **4096×2048** with a miss scan, `f1` stays
`null` and `status` is `awaiting_human_review` or `blocked_no_token`.

Panorama pixels are gitignored. Do not store Google Street View pixels here.

Crop-VLM on RampNet peaks is review-only (`forRouteDecision: false`). Local mlx-vlm
(`docs/LOCAL_MULTIMODAL.md`) reviews crops after RampNet localises; it does not
write `RouteSafetyCost` and is not UK F1.

```bash
export MAPILLARY_ACCESS_TOKEN='MLY|...'   # https://www.mapillary.com/dashboard/developers
python3 tools/accessibility_vision/enumerate_mapillary_london_panos.py --progress
python3 tools/accessibility_vision/build_london_rampnet_review.py
# Optional local VLM (Apple Silicon): serve_local_vlm.py then ACCESSCITY_LOCAL_VLM=1
open data/uk-eval/london-review.html
```

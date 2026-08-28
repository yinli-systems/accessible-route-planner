# Accessibility Vision Evaluation

AccessCity's vision model is review-only. It can propose accessibility attributes from field photos, but it must not generate routes or dynamically change routing edge costs. A complete evaluation must prove classifier quality, calibration, detection behavior, latency, and data-split discipline before a checkpoint is promoted.

## Evaluation Contract

A release-grade evaluation includes all of the following:

- Classifier holdout metrics on an untouched `test` split: AP, AUROC, F1, precision, recall, threshold, Brier score, ECE, and confusion counts per task.
- Macro quality gates: holdout macro F1 and macro ECE.
- City/domain-shift reporting from exported metadata, kept separate from random holdout numbers, with a worst-slice macro F1 release gate.
- Weak-slice watchlist rows for obstacle and surface-problem heads so data collection targets the domains most likely to hurt accessibility usefulness.
- RampNet-style detection metrics for curb ramps on panorama/keypoint data: point AP, precision, recall, F1, image-level AP/AUROC/F1/ECE, latency p50/p95/p99, and per-city slices.
- Serving latency against the deployed local model endpoint: throughput, failures, p50/p95/p99, model inference latency, and queue wait.
- A machine-readable `full_evaluation.json` and human-readable `full_evaluation.md`.

## Full Evaluation Runner

Use the unified runner after training or before promoting a mounted model:

```bash
python tools/accessibility_vision/run_full_accessibility_vision_eval.py \
  --output-dir runs/accessibility-vision-full-eval/current \
  --dataset-root data/projectsidewalk-rampnet-best-v7 \
  --checkpoint models/accesscity-vision-current/best.pt \
  --checkpoint runs/projectsidewalk-rampnet-best-convnext-tiny-v7-ema-20260525T231819Z/best.pt \
  --serve-endpoint http://127.0.0.1:8095/v1/accessibility-vision/analyze \
  --rampnet-max-examples 512 \
  --run-uk-shift \
  --min-holdout-macro-f1 0.70 \
  --min-city-macro-f1 0.50 \
  --max-holdout-macro-ece 0.12 \
  --max-serving-p95-ms 500 \
  --strict
```

The runner delegates to the existing classifier ensemble evaluator, RampNet detection evaluator, serving latency benchmark, and `eval_uk_shift.py` (city-shift / UK-shift). It writes:

```text
runs/accessibility-vision-full-eval/current/full_evaluation.json
runs/accessibility-vision-full-eval/current/full_evaluation.md
runs/accessibility-vision-full-eval/current/classifier/ensemble_metrics.json
runs/accessibility-vision-full-eval/current/rampnet_detection/rampnet_detection_metrics.json
runs/accessibility-vision-full-eval/current/serving_latency/benchmark_accessibility_vision.json
docs/vision-evaluation/latest/uk_shift.json
```

## Offline Smoke Check

When the real checkpoint/dataset is unavailable, run an offline smoke check. This verifies the evaluation pipeline and report rendering, but it is not a production accuracy result:

```bash
python tools/accessibility_vision/run_full_accessibility_vision_eval.py \
  --output-dir /tmp/accesscity-vision-full-eval \
  --rampnet-synthetic-smoke
```

Expected gate state for a smoke-only local run:

- `classifier_holdout`: `missing` unless `--dataset-root` and `--checkpoint` are supplied.
- `rampnet_point_detection_ap`: `smoke_only`.
- `serving_latency`: `missing` unless `--serve-endpoint` is supplied.

## Promotion Rules

- Select thresholds on validation only; never tune on the final holdout.
- Do not merge holdout errors back into training. Use holdout only to diagnose future data collection.
- Promote an ensemble only if it improves untouched holdout quality and stays within serving latency budget.
- Keep city/domain-shift performance separate from random split performance. A strong random split does not prove cross-city generalization.
- Treat the worst city/domain slice as a production gate, not only a dashboard number.
- Treat `obstacle_present` and `surface_problem_present` as the priority weak heads until they are improved with reviewed, city-diverse examples.
- Deploy with `serve_accessibility_vision.py --require-holdout-metrics --require-temperature-scaling` and enforce the same F1/ECE gates used in this report.

## Current Local Validation

On this workstation, the full runner was validated with synthetic RampNet smoke because no real checkpoint or exported Project Sidewalk dataset is checked into the repo. The generated report correctly marks the classifier and serving checks as missing, and marks RampNet as `smoke_only`. That is the desired behavior: the tooling refuses to convert an offline smoke check into a production accuracy claim.

## Current GPU Validation

The latest L20 GPU evaluation artifacts live under `docs/vision-evaluation/latest/`.

- Classifier holdout passed: macro F1 `0.8178`, macro ECE `0.0809`.
- Worst city/domain macro F1 passed the current release floor: `0.5092` against `>= 0.50`.
- Serving latency passed with zero failed requests: p95 `409.453 ms` on the real RampNet attempt and p95 `105.289 ms` on the smoke run.
- Real RampNet detector evaluation is still missing from the May 2026 L20 GPU host run because that host could not reach Hugging Face and the official RampNet model/data were not cached there.
- **UK-shift F1 remains null**: there is no labelled UK 360 split with human verdicts yet. Do not invent it. OSM Greater London has tens of thousands of `kerb=lowered|flush` nodes, but those are not equirectangular panos with RampNet keypoints.
- **City-shift F1 is measured** on the Hugging Face OOD benchmark (train = NYC/Portland/Bend, test = 8 held-out cities, Bend excluded): n=`999`, F1=`0.7927`, ECE=`0.1321`, worst slice Budapest D5 F1=`0.6385` (reviewer recorded low confidence). This is **not UK**, **not London**, and **not** a 9-city UK score — the 9-city list has no UK city. See `docs/vision-evaluation/latest/uk_shift.json` and `tools/accessibility_vision/eval_uk_shift.py`.
- **London 125** is the UK F1 path: Mapillary z14 tiles, RampNet add-a-city sample (5 top / 95 random / 25 empty), detections at paper 0.55 and deployment 0.30, human review at 4096×2048 with miss scan. See `london_mapillary_125` in `uk_shift.json` (`f1: null`, `status: awaiting_human_review` or `blocked_no_token`).
- Crop-VLM on RampNet crops is review-queue only (`forRouteDecision: false`). Local mlx-vlm (`docs/LOCAL_MULTIMODAL.md`, Qwen3-VL-8B Instruct 4-bit) reviews crops; it is not multimodal SOTA, not UK F1, and does not write `RouteSafetyCost`. RampNet remains the detector.
- Synthetic RampNet smoke passed, but that is only a pipeline check, not a production accuracy metric.

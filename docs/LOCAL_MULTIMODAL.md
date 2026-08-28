# Local multimodal crop review (Apple Silicon)

AccessCity’s assistant path for **street crops** is local-first on Apple Silicon. RampNet still **detects / localises**. A local VLM **reviews crops** against a short UK DfT Inclusive Mobility rubric. A human accept writes overlays. **Nothing here auto-writes `RouteSafetyCost`.**

This is **not UK F1**, **not a detector**, and **not a multimodal SOTA claim**. London 125 Mapillary panos remain the UK F1 path (`tools/accessibility_vision/build_london_rampnet_review.py`). Traveller Assist (BLV / non-speaking / d/Deaf) is a **separate** product: see [`docs/ASSIST.md`](ASSIST.md) and `POST /v1/assist/describe`.

## Chosen model

**Primary:** [`mlx-community/Qwen3-VL-8B-Instruct-4bit`](https://huggingface.co/mlx-community/Qwen3-VL-8B-Instruct-4bit)

| Why | Evidence |
| --- | --- |
| Independent Mac VLM quality winner | [Local AI on Mac: May 2026](https://rememberthis.ai/blog/benchmarks/2026-05-18/local-ai-on-mac-may-2026) scored `lmstudio-community/Qwen3-VL-8B-MLX-4bit` **5/4/5/4** (OCR / setting / multilingual / anti-hallucination) vs weaker Qwen2.5-VL-7B and Gemma 4 26B on OCR. Default for 48 GB+ Apple Silicon photo understanding. |
| Fits 36–64 GB unified memory honestly | 4-bit weights are ~5.7 GB; 8-bit (~9 GB) is the quality upgrade. KV cache + a 352 px crop still leave headroom on M-series Max. |
| Structured JSON | Prompt + schema validation; abstain on parse failure. mlx-vlm has first-class Qwen3-VL support ([Blaizzy/mlx-vlm](https://github.com/Blaizzy/mlx-vlm)). |
| Runtime | **mlx-vlm** on Apple Silicon (the May 2026 bench kept MLX as the VLM runtime; ollama did not match that VLM quality bar). Ollama `qwen3-vl:8b` is the fallback if mlx-vlm is missing. |

**Not chosen as primary**

- **Qwen3.5 / 3.6 dense 9B–27B** — newer, vendor cards claim they beat Qwen3-VL, but those figures are self-reported ([Aug 2026 VRAM guide](https://intelligibberish.com/articles/2026-03-17-best-local-vision-models-2026-vram-tier-comparison/)). Quality > novelty for crop JSON.
- **Molmo2** — best open **pointing/grounding** specialist ([arXiv:2601.10611](https://arxiv.org/abs/2601.10611)); RampNet already localises, and we need rubric JSON more than pixel pointing. Optional `grounding: {x,y}` is accepted when Qwen emits it.
- **Gemma 4 26B-A4B** — cleaner prose, weaker OCR on the Mac caption eval; heavier than needed for a crop.
- **Cloud Gemini** — not the Development default.

**Quality upgrade** on 48 GB+: `mlx-community/Qwen3-VL-8B-Instruct-8bit`.

## Memory / VRAM

Apple unified memory, not discrete VRAM.

| Build | Weights (approx) | Suggested machine |
| --- | --- | --- |
| Qwen3-VL-8B Instruct 4-bit MLX | ~6 GB + KV | 36 GB+ (comfortable on 48–64 GB) |
| Qwen3-VL-8B Instruct 8-bit MLX | ~9 GB + KV | 48 GB+ |
| Ollama `qwen3-vl:8b` | similar + mmproj | 36 GB+ |

First MLX request compiles kernels and is slower; later crops are typically a few seconds on M-series Max (May 2026: ~4.05 s/photo for 8B-4bit captions on M1 Max).

Measured on this work machine (**Apple M5 Max, 36 GB** unified memory), `mlx-community/Qwen3-VL-8B-Instruct-4bit`, fixture crop:

| Phase | Latency |
| --- | --- |
| Weight load | ~3.1 s |
| First review after load | ~6.6 s |
| Warm review | ~5.4 s |

The 48×48 fixture is for JSON-schema tests, not accuracy. The model abstained on that crop (too little spatial detail), which is the fail-closed behaviour we want.

## Run locally

```bash
cd tools/accessibility_vision
python3 -m venv .venv-local-vlm
source .venv-local-vlm/bin/activate
pip install -r requirements-local-vlm.txt

# Optional: download into gitignored tools/accessibility_vision/models/local-vlm/
python local_vlm.py --download

# Stub (CI / no GPU):
python serve_local_vlm.py --backend stub --port 8096

# Real Apple Silicon:
python serve_local_vlm.py --backend mlx --port 8096
# or: ACCESSCITY_LOCAL_VLM_BACKEND=ollama python serve_local_vlm.py
```

API Development already points at this service:

```json
"AiEnrichment": {
  "Provider": "local-vlm",
  "AllowRouteDecisionInfluence": false,
  "VlmEndpoint": "http://127.0.0.1:8096",
  "VlmModel": "mlx-community/Qwen3-VL-8B-Instruct-4bit"
}
```

```bash
dotnet run --project AccessCity.API
# POST /v1/local-vlm/review  (Python)
# AccessCity AiEnrichment provider local-vlm  (C#)
```

London crop queue (compose with Mapillary 125; does not write route costs):

```bash
export ACCESSCITY_LOCAL_VLM=1   # http://127.0.0.1:8096
python build_london_rampnet_review.py
```

If RampNet detections include `cropPath` / `cropImageBase64`, those bytes are sent to the VLM.

## HTTP

`POST /v1/local-vlm/review`

```json
{
  "images": [{"imageBase64": "<jpeg>"}],
  "osmTags": {"kerb": "lowered", "tactile_paving": "yes"},
  "slopePercent": null
}
```

Response (always `forRouteDecision: false`):

```json
{
  "ramp": "ramp",
  "tactile": true,
  "surface": "asphalt",
  "obstacle": false,
  "confidence": 0.62,
  "abstain": false,
  "explanation": "...",
  "grounding": {"x": 0.48, "y": 0.81, "note": "dropped kerb"},
  "forRouteDecision": false
}
```

Malformed model text → `abstain: true`. Abstain / malformed → no overlay. Overlay `promotionState` is `pending` until a human accept in `RouteEdgeOverlayService`.

`POST /v1/chat/completions` is OpenAI-compatible for the older `AiEnrichment__Provider=vlm` path. Development uses **`local-vlm`**, not Gemini.

Traveller Assist (not crop review): `POST /v1/assist/describe` and `POST /v1/assist/ocr` return `{utterance, clock, ocr, hazard, abstain, forRouteDecision:false}`. They never write overlays. See [`docs/ASSIST.md`](ASSIST.md).

## Tests

```bash
python3 tools/accessibility_vision/test_local_vlm.py
python3 tools/accessibility_vision/test_london_pipeline.py
dotnet test AccessCity.Tests --filter Category=LabEval
```

`test_local_vlm.py` uses `tools/accessibility_vision/fixtures/kerb_crop.jpg` and a stub backend (no weights).

Smoke with real MLX (downloads on first run):

```bash
python local_vlm.py --smoke --backend mlx --image fixtures/kerb_crop.jpg
```

## Guardrails

- `forRouteDecision` is always false.
- `AiEnrichment__AllowRouteDecisionInfluence` stays false (unsafe override).
- Inclusive Mobility is a **short cited rubric**, not a PDF dump: [GOV.UK Inclusive Mobility (2021)](https://www.gov.uk/government/publications/inclusive-mobility-a-guide-to-best-practice-on-access-to-pedestrian-and-transport-infrastructure).
- Slope is unknown unless a real DSM is passed; the model must not invent one.
- ConvNeXt `serve_accessibility_vision.py` remains the calibrated **classifier**; RampNet remains the **detector**.

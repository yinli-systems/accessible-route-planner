# AccessCity Assist

Traveller-facing companion for **blind / low vision (BLV)** and **non-speaking / d/Deaf / hard of hearing** people. It is **not** the curb-ramp crop reviewer.

Sensory mode (`blv` | `deaf_mute` | `standard`) is orthogonal to mobility (walking / wheelchair / stroller). Audio-first never turns on wheelchair steep-avoid. Product copy never uses pejorative terms such as 哑巴; use **Non-speaking / d/Deaf / Hard of hearing**.

## What this is not

These four claims are frozen. Do not advertise the opposite.

1. **No BLV / d/Deaf user study yet — do not claim task success.** There is no completion %, no “tested with blind users,” and no published walker results. See [`docs/ASSIST_EVAL.md`](ASSIST_EVAL.md): Birmingham tasks A–D with an empty `not_run` table.
2. **The VLM is on-demand, seconds, not a streaming obstacle radar or cane replacement.** One button, one photo, wait, then speak or caption. No 10 Hz camera loop. **A white cane or guide dog remains primary.**
3. **No sign-language avatar** (intentionally). Captions, large type, and haptics only.
4. **Spatial audio / Soundscape HRTF is not in scope.** Spoken “shop on your left” is allowed. Do not add HRTF in this product.

## Who it is for

| Mode | Channel | What you get |
| --- | --- | --- |
| Audio first (BLV) | Speech + VoiceOver + haptics | Huge **What’s around me** / **Read signs**, spoken route steps with landmark colour (“shop on your left”), live region on the nav banner |
| Visual + haptic (non-speaking / d/Deaf / HoH) | Large type + captions + haptics | Next-turn card, **Speak for me**, optional listen-to-others captions on web, UK 999 SMS / Relay card |
| Standard | Captions, optional speech | Same surface without forcing a disability profile |

In-app freeze (Assist + Profile): `Not a clinical trial / not tested with BLV testers yet.`

## Privacy

- Camera frames are captured only when you press **What’s around me** or **Read signs**. There is no camera loop and no streaming obstacle radar.
- Describe waits several seconds on a **local** model. A white cane or guide dog remains primary.
- Describe calls `http://127.0.0.1:8096/v1/assist/describe` (local Qwen3-VL). Photos are not uploaded to AccessCity routing.
- Crop review (`POST /v1/local-vlm/review`) is a **different** contract for OSM reviewers. Assist never writes overlays or `RouteSafetyCost`.
- `forRouteDecision` is always false.

## How to run

App:

```bash
cd AccessCity.App
# Node 22+ if needed:
# export PATH="/Users/alice/Documents/Codex/2026-08-07/qu/work/toolchain/node/bin:$PATH"
npm run web
# Open Assist tab, or http://localhost:8081/assist
```

Local VLM (same 8B weights, different prompt):

```bash
cd tools/accessibility_vision
source .venv-local-vlm/bin/activate
python serve_local_vlm.py --backend stub --port 8096
# Apple Silicon:
# python serve_local_vlm.py --backend mlx --port 8096
```

If the VLM is down, Assist still speaks **route steps** when navigation is active, and shows “Describe is local — start the VLM server”.

## Haptic codebook (iOS)

| Event | Pattern |
| --- | --- |
| Left | Two medium taps |
| Right | Three medium taps |
| Hazard | Warning notification pulse |
| Arrive | Success notification pulse |

## Prompt templates

Edit (do not fold into crop review):

- `tools/accessibility_vision/prompts/assist_scene.txt` — GuideDog S1/S2/S3, clock-face, distances in steps
- `tools/accessibility_vision/prompts/assist_ocr.txt`
- `tools/accessibility_vision/prompts/assist_obstacle.txt`

PRs: keep JSON `{utterance, clock, ocr, hazard, abstain, forRouteDecision:false}`. Never `{ramp, tactile, F1}`.

Emergency: the in-app card links to [emergencySMS](https://www.emergencysms.org.uk/) and Relay UK **18000**. The app does **not** send 999.

## Evaluation protocol (unpublished)

The scripted Birmingham walks (tasks A–D), empty `not_run` results table, and RNIB-style recruitment email live in [`docs/ASSIST_EVAL.md`](ASSIST_EVAL.md).

No results are published. Do not fill in fake completion rates or claim **task success**. Until testers are recruited, every row stays `not_run`.

When a study is eventually run: (A) outdoor sidewalk OD with a crossing (New Street → Bullring); (B) on-demand “what’s around me”; (C) Speak-for-me with a staff-role actor; (D) the same walk with TTS off for d/Deaf testers. Primary measures would be task completion without experimenter steering, wrong turns, and high-confidence hallucinated hazards (P0 fail; abstain is a pass).

## Recruitment

Do not impersonate testers. Copy the email in [`docs/ASSIST_EVAL.md`](ASSIST_EVAL.md) to a real organisation. The product must not say RNIB (or anyone) already tested Assist.

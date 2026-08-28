# Assist evaluation protocol

**Status: `not_run`.** There is no BLV or d/Deaf user study yet. This file is a protocol and a recruitment draft. It is not a results paper.

Do not claim **task success**, completion %, “tested with blind users,” or walker performance until a study listed below is actually run with recruited testers. Empty cells stay `not_run`. Never invent numbers.

Related product freeze: [ASSIST.md](ASSIST.md), Assist screen copy in `AccessCity.App/constants/assistClaims.ts`.

## What this is not

- Not a clinical trial.
- Not RampNet F1, crop `{ramp, tactile}` accuracy, or BLEU vs another model.
- Not a reason to say Assist replaces a cane, a guide dog, or a human guide.
- Staff walking the script themselves is **pilot engineering**, not a user study. Do not impersonate testers.

## Scripted Birmingham walk (tasks A–D)

Pilot geography matches fixtures already in the repo (New Street → Bullring ~430 m, Bristol Road landmark copy). A sighted experimenter may shadow for safety and must **not** steer unless the tester asks or a safety stop is required. Count that as an intervention.

| ID | Who | Script | Pass if |
| --- | --- | --- | --- |
| **A** | BLV, audio-first | Outdoor sidewalk OD with one crossing: Birmingham New Street (approx. 52.4777, −1.8989) to Bullring (approx. 52.4776, −1.8943), ~400–800 m. Cane or guide dog stays in hand. App speaks next-turn + landmark colour. | Reaches the destination without experimenter steering. |
| **B** | BLV, audio-first | On the same corridor, press **What’s around me** (or **Read signs**) to find a door or bus-stop sign. One photo, wait several seconds on the local VLM. No camera loop. | Identifies the target from the utterance/caption, or the model abstains. A confident invented landmark is a fail. |
| **C** | Non-speaking | At a shop doorway on New Street, use **Speak for me** with a canned phrase to a staff-role actor (not a real customer-service test of Birmingham shops unless they consented). | Actor understands the phrase without the experimenter voicing it. |
| **D** | d/Deaf / hard of hearing | Repeat task A with Visual + haptic mode and TTS off. Next-turn card, captions, haptics only. | Completes the walk from the visual/haptic channel without experimenter steering. |

### Measures (when run)

**Primary:** task completion without experimenter intervention; time; wrong turns; near-misses the app did not mention (cane contact is expected — Assist is not a radar).

**Secondary:** short cognitive-load items; “would you use this alongside your cane / BlindSquare / Apple Maps?” — opinion, not a success rate.

**Safety / P0:** high-confidence **hallucinated hazard** (invented hole, invented vehicle) fails the session. **Abstain** is a pass. Contradiction of OSM (claiming no stairs on `highway=steps`) fails.

**Latency gates (engineering, not walker scores):** local TTS from a GPS step should feel immediate; VLM describe p95 under ~8 s is “on-demand describe,” not live walking radar. If slower, still do not turn on a camera loop.

**AccessEval trap:** mentioning a wheelchair is not BLV success.

Suggested N when a study is funded: ≥6 BLV testers (mix of screen-reader veterans and newer travellers), ≥4 d/Deaf or non-speaking. Recruit through organisations — not lab-mates pretending.

## Results

`status: not_run` for every row. Do not fill completion %.

| Task | status | N recruited | N completed without intervention | completion_pct | wrong_turns | hallucinated_hazard_P0 | notes |
| --- | --- | --- | --- | --- | --- | --- | --- |
| A New Street → Bullring sidewalk + crossing | `not_run` | — | — | `not_run` | — | — | No testers yet |
| B On-demand describe / read signs | `not_run` | — | — | `not_run` | — | — | No testers yet |
| C Speak for me with staff-role actor | `not_run` | — | — | `not_run` | — | — | No testers yet |
| D Same walk, TTS off, visual + haptic | `not_run` | — | — | `not_run` | — | — | No testers yet |

**Aggregate task success:** `not_run`.

## Recruitment email (template)

Send to a real organisation (for example RNIB, a local VI rehab team, or a Deaf club). Do not put a fake “RNIB tested this” line in the product. Do not send this as if testers already completed A–D.

```text
Subject: Invitation to review AccessCity Assist (research protocol, not a trial)

Hello,

We are building AccessCity, a UK pedestrian routing prototype with an Assist
mode for blind / low-vision and non-speaking / d/Deaf travellers. It is
early. It is not a clinical trial, not a cane or guide dog replacement, and
we have not yet run a user study. We must not claim task success until we
have.

We would like help recruiting adults who already travel with a cane, guide
dog, and/or a screen reader, and adults who are d/Deaf, hard of hearing, or
non-speaking and use captions or AAC. Participation would be a scripted
outdoor walk in central Birmingham (New Street to Bullring corridor), about
30–45 minutes, with a safety shadow. Testers keep their own mobility aid.
The camera is on-demand only (one photo, several seconds on a phone-local
model). We can pay a standard research honorarium and travel.

We are asking you to pass this to members who might opt in — we will not
contact individuals without their consent, and we will not list your
organisation as an endorser unless you agree in writing.

If this is useful to discuss, we can share the protocol (tasks A–D) and
consent text. If it is not a fit, please ignore this message.

Thank you,
[name]
[affiliation / email / phone]
```

Ethics, consent, insurance, and DBS/safeguarding are **out of this file** until a host organisation and an ethics path exist. Do not recruit minors for these walks.

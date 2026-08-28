/**
 * Frozen product claims. Do not soften these in UI or docs.
 * No user-study success rates live here on purpose.
 */
export const ASSIST_WHAT_THIS_IS_NOT = [
  {
    id: 'no-user-study',
    title: 'Not a user study',
    body: 'No BLV or d/Deaf user study yet. This is not measured task success.',
  },
  {
    id: 'not-radar',
    title: 'Not a live obstacle radar',
    body: 'Describe is one button, one photo, then wait. Seconds, not a 10 Hz camera loop. A white cane or guide dog remains primary.',
  },
  {
    id: 'no-avatar',
    title: 'Not a sign-language avatar',
    body: 'Captions, large type, and haptics only. There is no signing avatar.',
  },
  {
    id: 'no-hrtf',
    title: 'Not spatial audio',
    body: 'Spoken “shop on your left” is enough. Soundscape-style HRTF is out of scope.',
  },
] as const;

export const CANE_GUIDE_DOG_PRIMARY =
  'A white cane or guide dog remains primary. Assist is a supplement, not a replacement.';

/** One-line product freeze. Do not drop this from Assist or Profile. */
export const CLINICAL_TRIAL_DISCLAIMER =
  'Not a clinical trial / not tested with BLV testers yet.';

/** Visible wait copy for on-demand describe. Do not imply a live camera loop. */
export const VLM_ON_DEMAND_WAIT =
  'What’s around me is on demand only: one photo, wait several seconds on a local model, then a caption or spoken line. It is not a streaming obstacle radar.';

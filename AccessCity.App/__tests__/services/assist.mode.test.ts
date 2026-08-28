import { parseSensoryMode, shouldSpeak } from '@/services/sensoryMode';
import {
  ASSIST_WHAT_THIS_IS_NOT,
  CANE_GUIDE_DOG_PRIMARY,
  CLINICAL_TRIAL_DISCLAIMER,
  VLM_ON_DEMAND_WAIT,
} from '@/constants/assistClaims';
import { HAPTIC_CODEBOOK, playNavHaptic } from '@/services/assistHaptics';
import * as Haptics from 'expo-haptics';
import {
  classifyTurn,
  fallbackGuidanceUtterance,
  landmarkStyleInstruction,
} from '@/services/assistGuidance';
import { normalizeDescribeResult } from '@/services/assistDescribe.service';
import { routeKindTitle } from '@/components/MapView/RouteInfoCard';

describe('frozen Assist claims', () => {
  it('keeps four honesty claims and cane/guide-dog primacy', () => {
    expect(ASSIST_WHAT_THIS_IS_NOT).toHaveLength(4);
    expect(ASSIST_WHAT_THIS_IS_NOT.map((row) => row.id)).toEqual([
      'no-user-study',
      'not-radar',
      'no-avatar',
      'no-hrtf',
    ]);
    expect(CANE_GUIDE_DOG_PRIMARY).toMatch(/cane or guide dog remains primary/i);
    expect(CLINICAL_TRIAL_DISCLAIMER).toMatch(/not a clinical trial/i);
    expect(CLINICAL_TRIAL_DISCLAIMER).toMatch(/not tested with BLV testers yet/i);
    expect(VLM_ON_DEMAND_WAIT).toMatch(/several seconds on a local model/i);
    expect(VLM_ON_DEMAND_WAIT).toMatch(/not a streaming obstacle radar/i);
    const blob = ASSIST_WHAT_THIS_IS_NOT.map((row) => `${row.title} ${row.body}`).join(' ');
    expect(blob).not.toMatch(/tested with blind users/i);
    expect(blob).not.toMatch(/\d+%/);
    expect(blob).toMatch(/10 Hz/);
    expect(blob).toMatch(/sign-language avatar/i);
    expect(blob).toMatch(/HRTF/);
  });
});

describe('sensory mode', () => {
  it('parses blv and deaf_mute without collapsing into wheelchair', () => {
    expect(parseSensoryMode('blv')).toBe('blv');
    expect(parseSensoryMode('deaf')).toBe('deaf_mute');
    expect(parseSensoryMode('non-speaking')).toBe('deaf_mute');
    expect(parseSensoryMode('standard')).toBe('standard');
    expect(shouldSpeak('blv')).toBe(true);
    expect(shouldSpeak('deaf_mute')).toBe(false);
  });
});

describe('assist haptics codebook', () => {
  it('documents left right hazard arrive patterns', () => {
    expect(HAPTIC_CODEBOOK.left).toMatch(/Two medium/);
    expect(HAPTIC_CODEBOOK.right).toMatch(/Three medium/);
    expect(HAPTIC_CODEBOOK.hazard).toMatch(/Warning/);
    expect(HAPTIC_CODEBOOK.arrive).toMatch(/Success/);
  });

  it('plays left as two impacts', async () => {
    await playNavHaptic('left');
    expect(Haptics.impactAsync).toHaveBeenCalledTimes(2);
  });
});

describe('assist guidance copy', () => {
  it('adds landmark colour and classifies turns', () => {
    expect(landmarkStyleInstruction('Turn left onto Bristol Road', 'Pharmacy')).toBe(
      'Turn left onto Bristol Road. Pharmacy on your left.',
    );
    expect(classifyTurn('Turn right.')).toBe('right');
    expect(classifyTurn('Arrive at your destination.')).toBe('arrive');
    expect(fallbackGuidanceUtterance('')).toMatch(/start the VLM server/);
  });
});

describe('assist describe contract', () => {
  it('never forwards crop ramp fields or route costs', () => {
    const result = normalizeDescribeResult(
      {
        utterance: 'Door on your right, about three steps.',
        clock: "1 o'clock",
        ocr: ['WAY OUT'],
        ramp: 'ramp',
        tactile: true,
        forRouteDecision: true,
      },
      'scene',
    );
    expect(result.forRouteDecision).toBe(false);
    expect(result.utterance).toContain('Door on your right');
    expect(result).not.toHaveProperty('ramp');
  });
});

describe('routeKindTitle', () => {
  it('does not call a walking route wheelchair accessible', () => {
    expect(routeKindTitle({ routingProfile: 'standard' })).toBe('Walking route');
    expect(routeKindTitle({ wheelchairAccessible: false })).toBe('Walking route');
    expect(routeKindTitle({ routingProfile: 'manual-wheelchair' })).toBe('Wheelchair accessible route');
    expect(routeKindTitle()).toBe('Recommended route');
  });
});

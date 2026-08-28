import { getItemAsync, setItemAsync } from './sessionStorage';

export const SENSORY_MODE_STORAGE_KEY = 'accesscity_sensory_mode';

export type SensoryMode = 'blv' | 'deaf_mute' | 'standard';

export const SENSORY_MODES: SensoryMode[] = ['blv', 'deaf_mute', 'standard'];

export const SENSORY_MODE_COPY: Record<
  SensoryMode,
  { label: string; shortLabel: string; description: string }
> = {
  blv: {
    label: 'Audio first',
    shortLabel: 'Blind / low vision',
    description: 'Spoken directions, VoiceOver labels, and one on-demand photo describe. A white cane or guide dog remains primary. This does not change wheelchair routing.',
  },
  deaf_mute: {
    label: 'Visual + haptic',
    shortLabel: 'Non-speaking / d/Deaf / Hard of hearing',
    description: 'Large next-turn cards, captions, haptics, and Speak for me. No sign-language avatar. This does not change wheelchair routing.',
  },
  standard: {
    label: 'Standard',
    shortLabel: 'Standard',
    description: 'Captions on, optional speech. Mobility preferences stay separate.',
  },
};

export function parseSensoryMode(value: string | null | undefined): SensoryMode {
  const normalized = String(value ?? '').trim().toLowerCase().replace(/[-\s]+/g, '_');
  if (normalized === 'blv' || normalized === 'blind' || normalized === 'low_vision') return 'blv';
  if (
    normalized === 'deaf_mute'
    || normalized === 'deaf'
    || normalized === 'mute'
    || normalized === 'non_speaking'
    || normalized === 'hard_of_hearing'
  ) {
    return 'deaf_mute';
  }
  return 'standard';
}

export function shouldSpeak(mode: SensoryMode): boolean {
  return mode !== 'deaf_mute';
}

export async function loadSensoryMode(): Promise<SensoryMode> {
  try {
    const stored = await getItemAsync(SENSORY_MODE_STORAGE_KEY);
    return parseSensoryMode(stored);
  } catch {
    return 'standard';
  }
}

export async function saveSensoryMode(mode: SensoryMode): Promise<SensoryMode> {
  const next = parseSensoryMode(mode);
  await setItemAsync(SENSORY_MODE_STORAGE_KEY, next);
  return next;
}

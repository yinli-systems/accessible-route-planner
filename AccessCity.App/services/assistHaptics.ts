import * as Haptics from 'expo-haptics';

import type { AssistNavTurn } from './assistSession';

export const HAPTIC_CODEBOOK = {
  left: 'Two medium taps — turn left',
  right: 'Three medium taps — turn right',
  hazard: 'Warning notification pulse — hazard or caution',
  arrive: 'Success notification pulse — arrived',
  straight: 'No haptic — continue ahead',
} as const;

function wait(ms: number): Promise<void> {
  return new Promise((resolve) => {
    setTimeout(resolve, ms);
  });
}

export async function playNavHaptic(turn: AssistNavTurn): Promise<void> {
  if (turn === 'left') {
    await Haptics.impactAsync(Haptics.ImpactFeedbackStyle.Medium);
    await wait(120);
    await Haptics.impactAsync(Haptics.ImpactFeedbackStyle.Medium);
    return;
  }

  if (turn === 'right') {
    await Haptics.impactAsync(Haptics.ImpactFeedbackStyle.Medium);
    await wait(90);
    await Haptics.impactAsync(Haptics.ImpactFeedbackStyle.Medium);
    await wait(90);
    await Haptics.impactAsync(Haptics.ImpactFeedbackStyle.Medium);
    return;
  }

  if (turn === 'hazard') {
    await Haptics.notificationAsync(Haptics.NotificationFeedbackType.Warning);
    return;
  }

  if (turn === 'arrive') {
    await Haptics.notificationAsync(Haptics.NotificationFeedbackType.Success);
  }
}

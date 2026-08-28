import React from 'react';
import { StyleSheet, Text, View } from 'react-native';

import { AppTheme } from '@/constants/theme';
import { arrowForTurn } from '@/services/assistGuidance';
import type { AssistNavTurn } from '@/services/assistSession';

type NextTurnCardProps = {
  turn: AssistNavTurn;
  instruction: string;
  streetName?: string;
  distanceLabel?: string;
  highContrast?: boolean;
};

export function NextTurnCard({
  turn,
  instruction,
  streetName,
  distanceLabel,
  highContrast = true,
}: NextTurnCardProps) {
  return (
    <View
      accessibilityRole="summary"
      accessibilityLiveRegion="polite"
      accessibilityLabel={`Next turn: ${instruction}`}
      style={[styles.card, highContrast && styles.cardContrast]}
      testID="assist-next-turn"
    >
      <Text
        maxFontSizeMultiplier={1.8}
        style={[styles.arrow, highContrast && styles.arrowContrast]}
        accessibilityElementsHidden
      >
        {arrowForTurn(turn)}
      </Text>
      {distanceLabel ? (
        <Text maxFontSizeMultiplier={1.8} style={[styles.distance, highContrast && styles.distanceContrast]}>
          {distanceLabel}
        </Text>
      ) : null}
      {streetName ? (
        <Text maxFontSizeMultiplier={1.8} style={[styles.street, highContrast && styles.streetContrast]}>
          {streetName}
        </Text>
      ) : null}
      <Text maxFontSizeMultiplier={1.8} style={[styles.instruction, highContrast && styles.instructionContrast]}>
        {instruction}
      </Text>
    </View>
  );
}

const styles = StyleSheet.create({
  card: {
    borderRadius: AppTheme.radius.xl,
    borderWidth: 1,
    borderColor: AppTheme.color.border,
    backgroundColor: AppTheme.color.surface,
    paddingVertical: AppTheme.space.xxl,
    paddingHorizontal: AppTheme.space.xl,
    minHeight: 180,
    alignItems: 'flex-start',
    gap: AppTheme.space.sm,
  },
  cardContrast: {
    backgroundColor: AppTheme.color.ink,
    borderColor: AppTheme.color.ink,
  },
  arrow: {
    fontSize: 72,
    lineHeight: 80,
    fontWeight: '700',
    color: AppTheme.color.accent,
  },
  arrowContrast: {
    color: AppTheme.color.butter,
  },
  distance: {
    fontSize: 28,
    lineHeight: 34,
    fontWeight: '700',
    color: AppTheme.color.text,
  },
  distanceContrast: {
    color: AppTheme.color.textInverse,
  },
  street: {
    fontSize: 22,
    lineHeight: 28,
    fontWeight: '600',
    color: AppTheme.color.textMuted,
  },
  streetContrast: {
    color: AppTheme.color.primaryMuted,
  },
  instruction: {
    fontSize: 22,
    lineHeight: 30,
    fontWeight: '600',
    color: AppTheme.color.text,
  },
  instructionContrast: {
    color: AppTheme.color.textInverse,
  },
});

/**
 * AccessCity visual tokens. Spec: docs/DESIGN_PREMIUM.md
 * Cream paper, one ink, one accent. Premium ≠ low contrast. 48px touch, 13px floor.
 */

import { Platform } from 'react-native';
import { platformShadow } from './platformShadow';

const paper = '#F8F4EA';
const ink = '#171510';
const accent = '#276338';

const uiFont = Platform.select({
  ios: 'system-ui',
  android: 'sans-serif',
  web: "system-ui, -apple-system, BlinkMacSystemFont, 'Segoe UI', sans-serif",
  default: 'sans-serif',
});

export const AppTheme = {
  color: {
    background: paper,
    surface: '#FFFDF8',
    surfaceSubtle: '#F3EEE2',
    surfaceMuted: '#E9E2D4',
    border: '#E6DCCE',
    borderStrong: '#C9BDAA',
    text: ink,
    textMuted: '#4F4A42',
    textSubtle: '#5A554C',
    textInverse: '#FFFFFF',
    primary: ink,
    primaryDark: '#0C0B09',
    primarySoft: '#EFE9DC',
    primaryMuted: '#C9BDAA',
    accent,
    accentSoft: '#E4F0E6',
    warning: '#8A5418',
    warningSoft: '#F8ECD8',
    danger: '#A23A22',
    dangerSoft: '#F8E4DC',
    success: accent,
    successSoft: '#E4F0E6',
    focusRing: 'rgba(23, 21, 16, 0.28)',
    overlay: 'rgba(23, 21, 16, 0.40)',
    chromeFill: 'rgba(255, 253, 248, 0.96)',
    chromeBorder: 'rgba(23, 21, 16, 0.10)',
    // Map-only stains — not login or tab chrome.
    sky: '#D7E2E0',
    skySoft: '#F3F0E8',
    peach: '#C4A48C',
    peachSoft: '#F3EBE3',
    field: '#7A8B62',
    fieldSoft: '#EEF0E4',
    lake: '#E6EEE9',
    lavender: '#E4DFD8',
    butter: '#E8DDB8',
    ink,
    shadow: ink,
  },
  space: {
    xs: 4,
    sm: 8,
    md: 12,
    lg: 16,
    xl: 24,
    xxl: 32,
    xxxl: 48,
  },
  radius: {
    sm: 8,
    md: 12,
    lg: 16,
    xl: 20,
    pill: 999,
  },
  layout: {
    maxContentWidth: 1040,
    maxFormWidth: 520,
    mobileFrameWidth: 430,
    adminContentWidth: 1180,
    minTouchTarget: 48,
    controlHeight: 48,
    inputHeight: 52,
    ctaHeight: 52,
    focusRingWidth: 3,
    hairline: 1,
    emptyMaxWidth: 360,
  },
  type: {
    displayTitle: {
      fontSize: 34,
      lineHeight: 40,
      fontWeight: '600' as const,
      letterSpacing: -0.4,
      fontFamily: uiFont,
    },
    screenTitle: {
      fontSize: 28,
      lineHeight: 34,
      fontWeight: '600' as const,
      letterSpacing: -0.3,
      fontFamily: uiFont,
    },
    headline: {
      fontSize: 22,
      lineHeight: 28,
      fontWeight: '600' as const,
      letterSpacing: -0.2,
      fontFamily: uiFont,
    },
    sectionTitle: {
      fontSize: 18,
      lineHeight: 24,
      fontWeight: '600' as const,
      letterSpacing: 0,
      fontFamily: uiFont,
    },
    cardTitle: {
      fontSize: 17,
      lineHeight: 24,
      fontWeight: '600' as const,
      letterSpacing: 0,
      fontFamily: uiFont,
    },
    body: {
      fontSize: 17,
      lineHeight: 26,
      fontWeight: '400' as const,
      letterSpacing: 0,
      fontFamily: uiFont,
    },
    button: {
      fontSize: 17,
      lineHeight: 22,
      fontWeight: '600' as const,
      letterSpacing: 0,
      fontFamily: uiFont,
    },
    meta: {
      fontSize: 14,
      lineHeight: 20,
      fontWeight: '500' as const,
      letterSpacing: 0,
      fontFamily: uiFont,
    },
    label: {
      fontSize: 13,
      lineHeight: 18,
      fontWeight: '600' as const,
      letterSpacing: 0.2,
      fontFamily: uiFont,
    },
    caption: {
      fontSize: 13,
      lineHeight: 18,
      fontWeight: '500' as const,
      letterSpacing: 0,
      fontFamily: uiFont,
    },
  },
  motion: {
    durationFast: 120,
    duration: 180,
    durationSlow: 280,
    easing: 'cubic-bezier(0.16, 1, 0.3, 1)',
    easingStandard: 'cubic-bezier(0.4, 0, 0.2, 1)',
    springDamping: 18,
    springStiffness: 220,
  },
  shadow: {
    card: platformShadow({
      color: ink,
      offsetX: 0,
      offsetY: 8,
      opacity: 0.04,
      blurRadius: 20,
      elevation: 2,
    }),
    floating: platformShadow({
      color: ink,
      offsetX: 0,
      offsetY: 12,
      opacity: 0.08,
      blurRadius: 28,
      elevation: 6,
    }),
  },
} as const;

export const Colors = {
  light: {
    text: ink,
    background: paper,
    tint: ink,
    icon: '#4F4A42',
    tabIconDefault: '#4F4A42',
    tabIconSelected: ink,
  },
  dark: {
    text: '#F4F0E6',
    background: '#1A1814',
    tint: '#F4F0E6',
    icon: '#C4BDB0',
    tabIconDefault: '#C4BDB0',
    tabIconSelected: '#F4F0E6',
  },
};

export const Fonts = Platform.select({
  ios: {
    /** iOS `UIFontDescriptorSystemDesignDefault` */
    sans: 'system-ui',
    /** iOS `UIFontDescriptorSystemDesignSerif` */
    serif: 'ui-serif',
    /** iOS `UIFontDescriptorSystemDesignRounded` */
    rounded: 'ui-rounded',
    /** iOS `UIFontDescriptorSystemDesignMonospaced` */
    mono: 'ui-monospace',
  },
  default: {
    sans: 'normal',
    serif: 'serif',
    rounded: 'normal',
    mono: 'monospace',
  },
  web: {
    sans: "system-ui, -apple-system, BlinkMacSystemFont, 'Segoe UI', sans-serif",
    serif: "Georgia, 'Times New Roman', serif",
    rounded: "'SF Pro Rounded', 'Hiragino Maru Gothic ProN', Meiryo, 'MS PGothic', sans-serif",
    mono: "SFMono-Regular, Menlo, Monaco, Consolas, 'Liberation Mono', 'Courier New', monospace",
  },
});

import { Platform, type ViewStyle } from 'react-native';

export type PlatformShadowSpec = {
  color: string;
  offsetX: number;
  offsetY: number;
  blurRadius: number;
  opacity: number;
  elevation?: number;
};

function toRgba(color: string, opacity: number) {
  const hex = color.trim().replace(/^#/, '');
  const normalized = hex.length === 3
    ? hex.split('').map((channel) => channel + channel).join('')
    : hex;
  if (/^[0-9a-f]{6}$/i.test(normalized)) {
    const red = Number.parseInt(normalized.slice(0, 2), 16);
    const green = Number.parseInt(normalized.slice(2, 4), 16);
    const blue = Number.parseInt(normalized.slice(4, 6), 16);
    return `rgba(${red}, ${green}, ${blue}, ${opacity})`;
  }

  return color;
}

/**
 * React Native Web no longer recommends the shadowColor/shadowOffset family.
 * Keep native shadow properties on iOS/Android while emitting boxShadow on web.
 */
export function platformShadow(spec: PlatformShadowSpec): ViewStyle {
  if (Platform.OS === 'web') {
    return {
      boxShadow: `${spec.offsetX}px ${spec.offsetY}px ${spec.blurRadius}px ${toRgba(spec.color, spec.opacity)}`,
    };
  }

  return {
    shadowColor: spec.color,
    shadowOffset: { width: spec.offsetX, height: spec.offsetY },
    shadowOpacity: spec.opacity,
    shadowRadius: spec.blurRadius,
    elevation: spec.elevation,
  };
}

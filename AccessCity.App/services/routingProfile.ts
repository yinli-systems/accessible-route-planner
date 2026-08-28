import {
  ACCESSIBILITY_PREFERENCES_STORAGE_KEY,
  DEFAULT_ACCESSIBILITY_PREFERENCES,
  accountService,
  type AccessibilityPreferences,
} from './account.service';
import { getItemAsync } from './sessionStorage';
import type { RouteFilters, RoutingProfile } from '@/components/MapView/MapTypes';

export type { RoutingProfile };

export const ROUTING_PROFILES: RoutingProfile[] = [
  'standard',
  'manual-wheelchair',
  'power-wheelchair',
  'stroller',
];

const DEVICE_TO_PROFILE: Record<AccessibilityPreferences['mobilityDevice'], RoutingProfile> = {
  Walking: 'standard',
  'Manual wheelchair': 'manual-wheelchair',
  'Power wheelchair': 'power-wheelchair',
  Stroller: 'stroller',
};

export function toRoutingProfile(value: string | null | undefined): RoutingProfile {
  if (value == null) return DEVICE_TO_PROFILE[DEFAULT_ACCESSIBILITY_PREFERENCES.mobilityDevice];

  const normalized = value.trim().toLowerCase();
  if (normalized === 'walking' || normalized === 'standard') return 'standard';
  if (normalized === 'manual wheelchair' || normalized === 'manual-wheelchair') {
    return 'manual-wheelchair';
  }
  if (normalized === 'power wheelchair' || normalized === 'power-wheelchair') {
    return 'power-wheelchair';
  }
  if (normalized === 'stroller') return 'stroller';

  return DEVICE_TO_PROFILE[DEFAULT_ACCESSIBILITY_PREFERENCES.mobilityDevice];
}

export function routingProfileLabel(profile: RoutingProfile): string {
  switch (profile) {
    case 'standard':
      return 'Walking';
    case 'manual-wheelchair':
      return 'Manual wheelchair';
    case 'power-wheelchair':
      return 'Power wheelchair';
    case 'stroller':
      return 'Stroller';
  }
}

export function nextRoutingProfile(profile: RoutingProfile): RoutingProfile {
  const index = ROUTING_PROFILES.indexOf(profile);
  return ROUTING_PROFILES[(index + 1) % ROUTING_PROFILES.length];
}

export function preferenceTokensFromAccessibility(
  prefs: Pick<
    AccessibilityPreferences,
    'avoidStairs' | 'avoidSteepIncline' | 'preferCurbRamps' | 'preferSmoothSurface'
  >,
): string[] {
  const tokens: string[] = [];
  if (prefs.avoidStairs) tokens.push('avoid-stairs');
  if (prefs.avoidSteepIncline) tokens.push('avoid-steep-hills');
  if (prefs.preferCurbRamps) tokens.push('prefer-curb-ramps');
  if (prefs.preferSmoothSurface) tokens.push('prefer-smooth-surface');
  return tokens;
}

export function mergePreferenceTokens(...groups: Array<Iterable<string> | undefined>): string[] {
  const seen = new Set<string>();
  const merged: string[] = [];

  for (const group of groups) {
    if (!group) continue;
    for (const token of group) {
      const value = token.trim();
      if (!value) continue;
      const key = value.toLowerCase();
      if (seen.has(key)) continue;
      seen.add(key);
      merged.push(value);
    }
  }

  return merged;
}

export function routeFiltersFromAccessibility(
  prefs: AccessibilityPreferences,
  current?: Partial<RouteFilters>,
): RouteFilters {
  const routingProfile = toRoutingProfile(prefs.mobilityDevice);
  return {
    routingProfile,
    avoidStairs: prefs.avoidStairs,
    avoidSteepHills: prefs.avoidSteepIncline,
    wheelchairAccessible: routingProfile !== 'standard',
    avoidReportedHazards: current?.avoidReportedHazards ?? false,
    preferWellLitStreets: current?.preferWellLitStreets ?? false,
    preferCurbRamps: prefs.preferCurbRamps,
    preferSmoothSurface: prefs.preferSmoothSurface,
    minSafetyScore: current?.minSafetyScore ?? 0,
    maxSafetyScore: current?.maxSafetyScore ?? 100,
  };
}

export function syncWheelchairFilter(
  filters: RouteFilters,
  wheelchairAccessible: boolean,
): RouteFilters {
  return {
    ...filters,
    wheelchairAccessible,
    routingProfile: wheelchairAccessible
      ? (filters.routingProfile === 'standard' ? 'manual-wheelchair' : filters.routingProfile)
      : 'standard',
  };
}

export function applyRoutingProfile(filters: RouteFilters, routingProfile: RoutingProfile): RouteFilters {
  return {
    ...filters,
    routingProfile,
    wheelchairAccessible: routingProfile !== 'standard',
  };
}

/**
 * Maps UI `RouteFilters` to `RouteRequest` fields on the API
 * (`preferences`, `profile`, `safetyWeight` — see AccessCity.API.Models.RouteRequest).
 */
export function buildRouteRequestOptions(routeFilters: RouteFilters): {
  profile: RoutingProfile;
  preferences: string[];
  safetyWeight: number;
} {
  const profile = toRoutingProfile(routeFilters.routingProfile);
  const preferences = mergePreferenceTokens(
    preferenceTokensFromAccessibility({
      avoidStairs: routeFilters.avoidStairs,
      avoidSteepIncline: routeFilters.avoidSteepHills,
      preferCurbRamps: routeFilters.preferCurbRamps,
      preferSmoothSurface: routeFilters.preferSmoothSurface,
    }),
    routeFilters.avoidReportedHazards ? ['avoid-reported-hazards'] : [],
    routeFilters.preferWellLitStreets ? ['low-light-penalty'] : [],
  );

  const mid = (routeFilters.minSafetyScore + routeFilters.maxSafetyScore) / 2;
  const safetyWeight = Math.min(1, Math.max(0, mid / 100));

  return { profile, preferences, safetyWeight };
}

export async function loadAccessibilityPreferences(): Promise<AccessibilityPreferences> {
  const stored = await readStoredAccessibilityPreferences();

  try {
    const profile = await accountService.getProfile();
    if (profile?.accessibilityPreferences) {
      return {
        ...DEFAULT_ACCESSIBILITY_PREFERENCES,
        ...stored,
        ...profile.accessibilityPreferences,
      };
    }
  } catch (error) {
    console.warn('Account accessibility preferences unavailable:', error);
  }

  return {
    ...DEFAULT_ACCESSIBILITY_PREFERENCES,
    ...stored,
  };
}

async function readStoredAccessibilityPreferences(): Promise<Partial<AccessibilityPreferences>> {
  try {
    const raw = await getItemAsync(ACCESSIBILITY_PREFERENCES_STORAGE_KEY);
    if (!raw) return {};
    const parsed = JSON.parse(raw) as Partial<AccessibilityPreferences>;
    return parsed && typeof parsed === 'object' ? parsed : {};
  } catch (error) {
    console.warn('Failed to parse stored accessibility preferences:', error);
    return {};
  }
}

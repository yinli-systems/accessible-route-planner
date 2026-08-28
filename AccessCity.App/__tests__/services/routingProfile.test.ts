import {
  DEFAULT_ACCESSIBILITY_PREFERENCES,
  type AccessibilityPreferences,
} from '@/services/account.service';
import {
  applyRoutingProfile,
  buildRouteRequestOptions,
  mergePreferenceTokens,
  nextRoutingProfile,
  preferenceTokensFromAccessibility,
  routeFiltersFromAccessibility,
  routingProfileLabel,
  syncWheelchairFilter,
  toRoutingProfile,
} from '@/services/routingProfile';

describe('routingProfile mapping', () => {
  it('maps account devices and Walking UI to API slugs', () => {
    expect(toRoutingProfile('Walking')).toBe('standard');
    expect(toRoutingProfile('walking')).toBe('standard');
    expect(toRoutingProfile('standard')).toBe('standard');
    expect(toRoutingProfile('Manual wheelchair')).toBe('manual-wheelchair');
    expect(toRoutingProfile('manual-wheelchair')).toBe('manual-wheelchair');
    expect(toRoutingProfile('Power wheelchair')).toBe('power-wheelchair');
    expect(toRoutingProfile('power-wheelchair')).toBe('power-wheelchair');
    expect(toRoutingProfile('Stroller')).toBe('stroller');
    expect(toRoutingProfile('stroller')).toBe('stroller');
    expect(toRoutingProfile(DEFAULT_ACCESSIBILITY_PREFERENCES.mobilityDevice)).toBe('manual-wheelchair');
  });

  it('never returns walking as an API profile', () => {
    const inputs = [
      'walking',
      'Walking',
      'WALKING',
      'standard',
      'Manual wheelchair',
      'Power wheelchair',
      'Stroller',
      'not-a-profile',
      '',
      null,
      undefined,
    ];

    for (const input of inputs) {
      expect(toRoutingProfile(input)).not.toBe('walking');
      expect(['standard', 'manual-wheelchair', 'power-wheelchair', 'stroller']).toContain(
        toRoutingProfile(input),
      );
    }
  });

  it('hydrates route filters and request options from account preferences', () => {
    const walkingPrefs: AccessibilityPreferences = {
      ...DEFAULT_ACCESSIBILITY_PREFERENCES,
      mobilityDevice: 'Walking',
      avoidStairs: false,
      avoidSteepIncline: false,
      preferCurbRamps: false,
      preferSmoothSurface: false,
    };

    const walkingFilters = routeFiltersFromAccessibility(walkingPrefs);
    expect(walkingFilters.routingProfile).toBe('standard');
    expect(walkingFilters.wheelchairAccessible).toBe(false);
    expect(buildRouteRequestOptions(walkingFilters)).toEqual({
      profile: 'standard',
      preferences: [],
      safetyWeight: 0.5,
    });

    const powerPrefs: AccessibilityPreferences = {
      ...DEFAULT_ACCESSIBILITY_PREFERENCES,
      mobilityDevice: 'Power wheelchair',
    };
    const powerFilters = routeFiltersFromAccessibility(powerPrefs);
    expect(powerFilters.routingProfile).toBe('power-wheelchair');
    expect(powerFilters.wheelchairAccessible).toBe(true);
    expect(buildRouteRequestOptions(powerFilters)).toEqual({
      profile: 'power-wheelchair',
      preferences: [
        'avoid-stairs',
        'avoid-steep-hills',
        'prefer-curb-ramps',
        'prefer-smooth-surface',
      ],
      safetyWeight: 0.5,
    });
  });

  it('keeps FilterModal overrides in sync with the routing profile', () => {
    const filters = routeFiltersFromAccessibility({
      ...DEFAULT_ACCESSIBILITY_PREFERENCES,
      mobilityDevice: 'Stroller',
    });

    expect(syncWheelchairFilter(filters, false).routingProfile).toBe('standard');
    expect(applyRoutingProfile(filters, 'power-wheelchair')).toMatchObject({
      routingProfile: 'power-wheelchair',
      wheelchairAccessible: true,
    });
    expect(nextRoutingProfile('standard')).toBe('manual-wheelchair');
    expect(routingProfileLabel('standard')).toBe('Walking');
  });

  it('merges stored accessibility tokens without duplicating route-mode prefs', () => {
    const tokens = preferenceTokensFromAccessibility(DEFAULT_ACCESSIBILITY_PREFERENCES);
    expect(tokens).toEqual([
      'avoid-stairs',
      'avoid-steep-hills',
      'prefer-curb-ramps',
      'prefer-smooth-surface',
    ]);
    expect(
      mergePreferenceTokens(tokens, ['avoid-reported-hazards', 'avoid-stairs', 'prefer-crossings']),
    ).toEqual([
      'avoid-stairs',
      'avoid-steep-hills',
      'prefer-curb-ramps',
      'prefer-smooth-surface',
      'avoid-reported-hazards',
      'prefer-crossings',
    ]);
  });
});

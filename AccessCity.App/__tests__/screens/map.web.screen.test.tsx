import React from 'react';
import { fireEvent, render, waitFor } from '@testing-library/react-native';

const mockUseLocalSearchParams = jest.fn(() => ({}));

jest.mock('expo-router', () => ({
  useLocalSearchParams: () => mockUseLocalSearchParams(),
  usePathname: () => '/map',
}));

jest.mock('@/components/MapView', () => function MockMapView(props: any) {
  const { Text, View } = require('react-native');
  return (
    <View>
      <Text>web-map</Text>
      <Text>{props.markers.length} markers</Text>
    </View>
  );
});

jest.mock('@/services/hazards.service', () => ({
  hazardsService: {
    getHazardsPage: jest.fn(),
  },
}));

jest.mock('@/services/routing.service', () => ({
  routingService: {
    getSafePathResolved: jest.fn(),
    getSafePathOptionsResolved: jest.fn(),
  },
}));

jest.mock('@/services/aiAssist.service', () => ({
  aiAssistService: {
    explainRoute: jest.fn(),
  },
}));

jest.mock('@/services/geocoding.service', () => ({
  geocodingService: {
    search: jest.fn(),
  },
}));

jest.mock('@/services/account.service', () => {
  const actual = jest.requireActual('@/services/account.service');
  return {
    ...actual,
    accountService: {
      getProfile: jest.fn(),
      updateProfile: jest.fn(),
      getNotificationSettings: jest.fn(),
      updateNotificationSettings: jest.fn(),
      submitSupportContact: jest.fn(),
    },
  };
});

import MapPageWeb from '@/app/(tabs)/map.web';
import { accountService } from '@/services/account.service';
import { hazardsService } from '@/services/hazards.service';
import { routingService } from '@/services/routing.service';
import { geocodingService } from '@/services/geocoding.service';
import { aiAssistService } from '@/services/aiAssist.service';

describe('MapPageWeb', () => {
  beforeEach(() => {
    jest.clearAllMocks();
    mockUseLocalSearchParams.mockReturnValue({});
    const route = {
      path: { type: 'LineString', coordinates: [[-1.89, 52.48], [-1.88, 52.485]] },
      distance: 1200,
      estimatedTime: 18,
      safetyScore: 0.92,
      warnings: [],
      steps: [{ instruction: 'Head east' }],
    };
    jest.mocked(routingService.getSafePathOptionsResolved).mockResolvedValue({
      recommended: route,
      variants: [
        { kind: 'accessible', description: 'Accessible route', route },
        { kind: 'fastest', description: 'Fastest route', route },
      ],
    });
    jest.mocked(routingService.getSafePathResolved).mockResolvedValue(route);
    jest.mocked(aiAssistService.explainRoute).mockResolvedValue({
      forRouteDecision: false,
      provider: 'local-rules',
      explanation: 'This route avoids known hazards and keeps to smoother pavements.',
      reasons: ['Avoids known hazards'],
      limitations: [],
      generatedAtUtc: '2026-05-25T00:00:00Z',
    });
    jest.mocked(accountService.getProfile).mockResolvedValue({
      email: 'user@example.com',
      fullName: 'Test User',
      accessibilityPreferences: {
        mobilityDevice: 'Manual wheelchair',
        avoidStairs: true,
        avoidSteepIncline: true,
        preferCurbRamps: true,
        preferSmoothSurface: true,
        maxDetourToleranceMinutes: 30,
      },
    });
  });

  it('loads live hazards into the web map', async () => {
    jest.mocked(hazardsService.getHazardsPage).mockResolvedValue({
      items: [
        {
          id: 'h1',
          title: 'Blocked pavement',
          type: 'obstruction',
          latitude: 52.4862,
          longitude: -1.8904,
          description: 'Path blocked',
          status: 'Reported',
          locationText: 'Birmingham',
          reportedTime: 'Today',
        },
      ],
      nextCursor: null,
      limit: 100,
      hasMore: false,
    });

    const { getByText } = render(<MapPageWeb />);

    expect(getByText('web-map')).toBeTruthy();
    await waitFor(() => expect(getByText('1 markers')).toBeTruthy());
    expect(getByText('1 city reports')).toBeTruthy();
    expect(getByText('Wheelchair')).toBeTruthy();
    await waitFor(() => expect(routingService.getSafePathOptionsResolved).toHaveBeenCalled());
    expect(routingService.getSafePathOptionsResolved).toHaveBeenCalledWith(
      expect.objectContaining({
        profile: 'manual-wheelchair',
        preferences: expect.arrayContaining(['avoid-reported-hazards', 'prefer-crossings', 'low-light-penalty']),
      }),
    );
    expect(getByText('18 min')).toBeTruthy();
    expect(getByText('1.2 km')).toBeTruthy();
    await waitFor(() => expect(getByText('Compared 3 route options')).toBeTruthy());
    expect(getByText('This route avoids known hazards and keeps to smoother pavements.')).toBeTruthy();
  });

  it('sends API standard when the Walking chip is selected', async () => {
    jest.mocked(hazardsService.getHazardsPage).mockResolvedValue({
      items: [],
      nextCursor: null,
      limit: 100,
      hasMore: false,
    });

    const { getByText } = render(<MapPageWeb />);

    await waitFor(() => expect(routingService.getSafePathOptionsResolved).toHaveBeenCalled());
    fireEvent.press(getByText('Walking'));

    await waitFor(() => {
      expect(routingService.getSafePathOptionsResolved).toHaveBeenCalledWith(
        expect.objectContaining({
          profile: 'standard',
        }),
      );
    });
    const profiles = jest.mocked(routingService.getSafePathOptionsResolved).mock.calls.map(
      (call) => call[0]?.profile,
    );
    expect(profiles).not.toContain('walking');
  });

  it('hydrates the web map profile from the account mobility device', async () => {
    jest.mocked(accountService.getProfile).mockResolvedValue({
      email: 'user@example.com',
      fullName: 'Walker',
      accessibilityPreferences: {
        mobilityDevice: 'Walking',
        avoidStairs: false,
        avoidSteepIncline: true,
        preferCurbRamps: false,
        preferSmoothSurface: false,
        maxDetourToleranceMinutes: 15,
      },
    });
    jest.mocked(hazardsService.getHazardsPage).mockResolvedValue({
      items: [],
      nextCursor: null,
      limit: 100,
      hasMore: false,
    });

    render(<MapPageWeb />);

    await waitFor(() => {
      expect(routingService.getSafePathOptionsResolved).toHaveBeenCalledWith(
        expect.objectContaining({
          profile: 'standard',
          preferences: expect.arrayContaining(['avoid-steep-hills']),
        }),
      );
    });
    const profiles = jest.mocked(routingService.getSafePathOptionsResolved).mock.calls.map(
      (call) => call[0]?.profile,
    );
    expect(profiles).not.toContain('walking');
  });

  it('searches a destination and recalculates the route', async () => {
    jest.mocked(hazardsService.getHazardsPage).mockResolvedValue({
      items: [],
      nextCursor: null,
      limit: 100,
      hasMore: false,
    });
    jest.mocked(geocodingService.search).mockResolvedValue([
      {
        display_name: 'New Street Station, Birmingham',
        lat: '52.4777',
        lon: '-1.8986',
      },
    ]);

    const { getByLabelText, getByText } = render(<MapPageWeb />);

    await waitFor(() => expect(routingService.getSafePathOptionsResolved).toHaveBeenCalledTimes(1));
    fireEvent.changeText(getByLabelText('Destination'), 'New Street Station');
    fireEvent.press(getByLabelText('Search destination'));

    await waitFor(() => {
      expect(geocodingService.search).toHaveBeenCalledWith('New Street Station');
      expect(routingService.getSafePathOptionsResolved).toHaveBeenCalledTimes(2);
    });
    expect(getByText('New Street Station, Birmingham')).toBeTruthy();
  });

  it('starts and ends web guidance from a loaded route', async () => {
    jest.mocked(hazardsService.getHazardsPage).mockResolvedValue({
      items: [],
      nextCursor: null,
      limit: 100,
      hasMore: false,
    });

    const { getByText, findByText, queryByText } = render(<MapPageWeb />);

    await waitFor(() => expect(routingService.getSafePathOptionsResolved).toHaveBeenCalled());
    fireEvent.press(getByText('Start navigation'));

    expect(await findByText('Navigation active')).toBeTruthy();
    expect(await findByText('Head east')).toBeTruthy();

    fireEvent.press(getByText('End'));
    await waitFor(() => expect(queryByText('Head east')).toBeNull());
  });

  it('opens a focused hazard from list navigation params', async () => {
    mockUseLocalSearchParams.mockReturnValue({
      focusHazardId: 'h1',
      focusHazardTitle: 'Blocked pavement',
      focusLat: '52.4862',
      focusLng: '-1.8904',
    });
    jest.mocked(hazardsService.getHazardsPage).mockResolvedValue({
      items: [
        {
          id: 'h1',
          title: 'Blocked pavement',
          type: 'obstruction',
          latitude: 52.4862,
          longitude: -1.8904,
          description: 'Path blocked',
          status: 'Reported',
          locationText: 'Birmingham',
          reportedTime: 'Today',
        },
      ],
      nextCursor: null,
      limit: 100,
      hasMore: false,
    });

    const { findByText } = render(<MapPageWeb />);

    expect(await findByText('Blocked pavement')).toBeTruthy();
    expect(await findByText('Birmingham')).toBeTruthy();
  });
});

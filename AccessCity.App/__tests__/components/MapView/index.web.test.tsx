import React from 'react';
import { render } from '@testing-library/react-native';
import { usePathname } from 'expo-router';
import * as hazardTiles from '@/components/MapView/hazardTiles';

const mapInstances: Array<{
  on: jest.Mock;
  addSource: jest.Mock;
  getZoom: jest.Mock;
}> = [];

jest.mock('maplibre-gl', () => {
  const Map = jest.fn().mockImplementation(() => {
    const handlers: Record<string, () => void> = {};
    const instance = {
      on: jest.fn((event: string, cb: () => void) => {
        handlers[event] = cb;
      }),
      remove: jest.fn(),
      addSource: jest.fn(),
      addLayer: jest.fn(),
      getSource: jest.fn(() => undefined),
      getLayer: jest.fn(() => undefined),
      getZoom: jest.fn(() => 13),
      isStyleLoaded: jest.fn(() => true),
      setLayoutProperty: jest.fn(),
      jumpTo: jest.fn(),
      easeTo: jest.fn(),
      fireLoad() {
        handlers.load?.();
      },
    };
    mapInstances.push(instance);
    return instance;
  });

  const Marker = jest.fn().mockImplementation(() => ({
    setLngLat: jest.fn().mockReturnThis(),
    addTo: jest.fn().mockReturnThis(),
    remove: jest.fn(),
  }));

  return { __esModule: true, default: { Map, Marker }, Map, Marker };
});

import WebMapView from '@/components/MapView/index.web';

describe('WebMapView tile loading', () => {
  beforeEach(() => {
    mapInstances.length = 0;
    jest.mocked(usePathname).mockReturnValue('/');
    jest.clearAllMocks();
  });

  it('does not invoke the tile URL builder on login, landing, or signup', () => {
    const spy = jest.spyOn(hazardTiles, 'buildHazardTileUrlTemplate');

    for (const path of ['/login', '/', '/signup']) {
      jest.mocked(usePathname).mockReturnValue(path);
      render(<WebMapView />);
    }

    expect(spy).not.toHaveBeenCalled();
    expect(mapInstances).toHaveLength(0);
  });
});

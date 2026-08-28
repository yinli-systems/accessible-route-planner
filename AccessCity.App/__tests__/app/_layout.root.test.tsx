import React from 'react';
import { render, act } from '@testing-library/react-native';
jest.mock('expo-status-bar', () => ({
  StatusBar: () => null,
}));

jest.mock('@react-navigation/native', () => {
  const actual = jest.requireActual('@react-navigation/native');
  return {
    ...actual,
    ThemeProvider: ({ children }: { children: React.ReactNode }) => <>{children}</>,
  };
});

jest.mock('expo-router', () => {
  const React = require('react');
  function Stack({ children }: { children: React.ReactNode }) {
    return <>{children}</>;
  }
  Stack.Screen = function Screen() {
    return null;
  };
  return {
    DarkTheme: {},
    DefaultTheme: {},
    ThemeProvider: ({ children }: { children: React.ReactNode }) => <>{children}</>,
    Stack,
    useRouter: () => ({ push: jest.fn(), replace: jest.fn(), back: jest.fn() }),
    useSegments: () => [],
    usePathname: jest.fn(() => '/'),
    Tabs: ({ children }: { children: React.ReactNode }) => <>{children}</>,
  };
});

jest.mock('@/services/auth.service', () => ({
  authService: {
    getSession: jest.fn(() => Promise.resolve(null)),
    login: jest.fn(),
    register: jest.fn(),
    logout: jest.fn(() => Promise.resolve()),
    forgotPassword: jest.fn(),
    resetPassword: jest.fn(),
    clearSession: jest.fn(),
  },
}));

jest.mock('@/hooks/use-color-scheme', () => ({
  useColorScheme: () => 'light',
}));

import RootLayout, { unstable_settings } from '@/app/_layout';

describe('RootLayout', () => {
  it('starts on the landing screen instead of preloading the Map tab', () => {
    expect(unstable_settings.initialRouteName).toBe('index');
    expect((unstable_settings as { initialRouteName?: string; anchor?: string }).anchor).toBeUndefined();
  });

  it('mounts root providers and stack', async () => {
    const { UNSAFE_root } = render(<RootLayout />);
    await act(async () => {
      await Promise.resolve();
    });
    expect(UNSAFE_root).toBeTruthy();
  });
});

import React from 'react';
import { Linking } from 'react-native';
import { render, fireEvent, waitFor } from '@testing-library/react-native';
import { router } from 'expo-router';
import AuthScreen from '@/app/index';
import { createAuthWrapper } from '../testUtils';
import { authService } from '@/services/auth.service';
import * as hazardTiles from '@/components/MapView/hazardTiles';

jest.mock('@/hooks/use-form-animation', () => ({
  useFormAnimation: () => ({
    shake: jest.fn(),
    shakeStyle: {},
  }),
}));

jest.mock('@/services/auth.service', () => ({
  authService: {
    clearSession: jest.fn(() => Promise.resolve()),
    getSession: jest.fn(() => Promise.resolve(null)),
    logout: jest.fn(() => Promise.resolve()),
    forgotPassword: jest.fn(() => Promise.resolve()),
    login: jest.fn(),
    register: jest.fn(),
    createOAuthAuthorizeUrl: jest.fn(),
  },
}));

describe('AuthScreen (index)', () => {
  let signIn: jest.MockedFunction<(email: string, password: string) => Promise<void>>;
  let signUp: jest.MockedFunction<(email: string, password: string, fullName: string) => Promise<void>>;

  beforeEach(() => {
    jest.clearAllMocks();
    signIn = jest.fn(async (_email: string, _password: string) => {});
    signUp = jest.fn(async (_email: string, _password: string, _fullName: string) => {});
  });

  function renderAuth() {
    const Wrapper = createAuthWrapper({ signIn, signUp });
    return render(
      <Wrapper>
        <AuthScreen />
      </Wrapper>,
    );
  }

  it('renders email/password and primary submit after intro animation', () => {
    const { getByPlaceholderText, getByTestId } = renderAuth();
    expect(getByPlaceholderText('Email Address')).toBeTruthy();
    expect(getByPlaceholderText('Password')).toBeTruthy();
    expect(getByTestId('index-auth-submit')).toBeTruthy();
  });

  it('switches to sign up tab and shows full name field', async () => {
    const { getByText, findByPlaceholderText } = renderAuth();
    fireEvent.press(getByText('Sign Up'));
    expect(await findByPlaceholderText('Full Name')).toBeTruthy();
  });

  it('signs in successfully', async () => {
    const { getByPlaceholderText, getByTestId } = renderAuth();

    fireEvent.changeText(getByPlaceholderText('Email Address'), 'x@test.com');
    fireEvent.changeText(getByPlaceholderText('Password'), 'Password123!');
    fireEvent.press(getByTestId('index-auth-submit'));

    await waitFor(() => {
      expect(signIn).toHaveBeenCalledWith('x@test.com', 'Password123!');
      expect(router.replace).toHaveBeenCalledWith('/(tabs)/map');
    });
  });

  it('opens forgot flow and submits email', async () => {
    const { getByText, getByPlaceholderText, findByText } = renderAuth();

    fireEvent.press(getByText('Forgot Password?'));
    fireEvent.changeText(getByPlaceholderText('Email Address'), 'reset@test.com');
    fireEvent.press(getByText('Send Reset Link'));

    await waitFor(() => {
      expect(authService.forgotPassword).toHaveBeenCalledWith('reset@test.com');
    });
    expect(
      await findByText('If your email is registered, you will receive a reset token.'),
    ).toBeTruthy();
  });

  it('opens contact support from the auth footer', async () => {
    jest.spyOn(Linking, 'openURL').mockResolvedValue(undefined);
    const { getByText } = renderAuth();

    fireEvent.press(getByText('Contact Support'));

    await waitFor(() => {
      expect(Linking.openURL).toHaveBeenCalledWith(
        'mailto:support@accesscity.app?subject=AccessCity%20support',
      );
    });
  });

  it('does not invoke the tile URL builder on the landing route', () => {
    const spy = jest.spyOn(hazardTiles, 'buildHazardTileUrlTemplate');
    renderAuth();
    expect(spy).not.toHaveBeenCalled();
    spy.mockRestore();
  });
});

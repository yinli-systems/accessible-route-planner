import { api } from './api';
import { Platform } from 'react-native';
import {
  TOKEN_KEY,
  REFRESH_TOKEN_KEY,
  USER_KEY,
  deleteItemAsync,
  getItemAsync,
  setItemAsync,
} from './sessionStorage';
import {
  LoginRequest,
  RegisterRequest,
  AuthResponse,
  ResetPasswordRequest,
} from '../models/auth';

type StoredUser = {
  email?: string;
  fullName?: string;
};

export type OAuthProvider = {
  provider: string;
  displayName: string;
  configured: boolean;
};

export type OAuthAuthorizeResponse = {
  provider: string;
  authorizationUrl: string;
};

function isNonEmptyString(value: unknown): value is string {
  return typeof value === 'string' && value.trim().length > 0;
}

export const authService = {
  async login(request: LoginRequest): Promise<AuthResponse> {
    const response = await api.post<AuthResponse>('/auth/login', request, {
      skipAuth: true,
    });

    await this.saveSession(response);
    return response;
  },

  async register(request: RegisterRequest): Promise<AuthResponse> {
    const response = await api.post<AuthResponse>('/auth/register', request, {
      skipAuth: true,
    });

    await this.saveSession(response);
    return response;
  },

  async saveSession(data: AuthResponse) {
    if (Platform.OS === 'web') {
      await deleteItemAsync(TOKEN_KEY);
      await deleteItemAsync(REFRESH_TOKEN_KEY);
      await setItemAsync(USER_KEY, JSON.stringify({ email: data.email, fullName: data.fullName }));
      return;
    }

    if (!isNonEmptyString(data?.token)) {
      throw new Error('Missing access token in auth response');
    }

    if (!isNonEmptyString(data?.refreshToken)) {
      throw new Error('Missing refresh token in auth response');
    }

    await setItemAsync(TOKEN_KEY, data.token);
    await setItemAsync(REFRESH_TOKEN_KEY, data.refreshToken);

    const userData: StoredUser = {
      email: data.email,
      fullName: data.fullName,
    };

    await setItemAsync(USER_KEY, JSON.stringify(userData));
  },

  async updateStoredUser(userData: StoredUser) {
    const current = await getItemAsync(USER_KEY);
    let stored: StoredUser = {};
    if (current) {
      try {
        const parsed = JSON.parse(current);
        if (parsed && typeof parsed === 'object' && !Array.isArray(parsed)) {
          stored = parsed as StoredUser;
        }
      } catch (error) {
        console.warn('FAILED TO PARSE STORED USER PROFILE:', error);
      }
    }
    await setItemAsync(USER_KEY, JSON.stringify({ ...stored, ...userData }));
  },

  async getSession() {
    if (Platform.OS === 'web') {
      // Remove credentials left by pre-cookie releases before the first
      // session request. The web adapter never reads them, but leaving stale
      // bearer material in localStorage unnecessarily increases exposure to
      // an unrelated XSS or debugging dump during migration.
      await deleteItemAsync(TOKEN_KEY);
      await deleteItemAsync(REFRESH_TOKEN_KEY);
      try {
        // Keep the browser session bootstrap refreshable. The access cookie
        // may have expired while the HttpOnly refresh cookie is still valid;
        // api.request owns the single-flight refresh and retries this GET
        // once, without ever exposing token material to JavaScript.
        const user = await api.get<StoredUser>('/auth/session');
        await setItemAsync(USER_KEY, JSON.stringify(user));
        return { token: '', refreshToken: null, user };
      } catch {
        await deleteItemAsync(USER_KEY);
        return null;
      }
    }

    const token = await getItemAsync(TOKEN_KEY);
    const refreshToken = await getItemAsync(REFRESH_TOKEN_KEY);
    const userJson = await getItemAsync(USER_KEY);

    if (!isNonEmptyString(token)) {
      return null;
    }

    if (!userJson) {
      return null;
    }

    try {
      const user = JSON.parse(userJson);

      return {
        token,
        refreshToken: isNonEmptyString(refreshToken) ? refreshToken : null,
        user,
      };
    } catch (error) {
      console.warn('FAILED TO PARSE USER SESSION:', error);
      return null;
    }
  },

  async clearSession() {
    await deleteItemAsync(TOKEN_KEY);
    await deleteItemAsync(REFRESH_TOKEN_KEY);
    await deleteItemAsync(USER_KEY);
  },

  async logout() {
    const refreshToken = Platform.OS === 'web' ? null : await getItemAsync(REFRESH_TOKEN_KEY);

    if (Platform.OS === 'web' || isNonEmptyString(refreshToken)) {
      try {
        await api.request('/auth/revoke-token', {
          method: 'POST',
          body: Platform.OS === 'web' ? JSON.stringify({}) : JSON.stringify({ token: refreshToken }),
          skipAuth: true,
        });
      } catch (e) {
        console.warn('BACKEND LOGOUT FAILED:', e);
      }
    }

    await this.clearSession();
  },

  async forgotPassword(email: string): Promise<{ message: string }> {
    return api.post<{ message: string }>(
      '/auth/forgot-password',
      { email },
      { skipAuth: true }
    );
  },

  async resetPassword(
    request: ResetPasswordRequest
  ): Promise<{ message: string }> {
    return api.post<{ message: string }>(
      '/auth/reset-password',
      request,
      { skipAuth: true }
    );
  },

  async getOAuthProviders(): Promise<OAuthProvider[]> {
    return api.get<OAuthProvider[]>('/auth/oauth/providers', { skipAuth: true });
  },

  async createOAuthAuthorizeUrl(provider: string, redirectUri: string): Promise<OAuthAuthorizeResponse> {
    return api.get<OAuthAuthorizeResponse>(
      `/auth/oauth/${encodeURIComponent(provider)}/authorize?redirectUri=${encodeURIComponent(redirectUri)}`,
      { skipAuth: true }
    );
  },
};

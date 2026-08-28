import * as SecureStore from 'expo-secure-store';

describe('api.request', () => {
  const originalFetch = global.fetch;

  beforeEach(() => {
    jest.resetModules();
    (SecureStore.getItemAsync as jest.Mock).mockResolvedValue(null);
    (SecureStore.setItemAsync as jest.Mock).mockResolvedValue(undefined);
    (SecureStore.deleteItemAsync as jest.Mock).mockResolvedValue(undefined);
  });

  afterEach(() => {
    global.fetch = originalFetch;
  });

  it('returns parsed JSON when Content-Type is application/json', async () => {
    global.fetch = jest.fn().mockResolvedValue({
      ok: true,
      status: 200,
      headers: {
        get: (name: string) => (name.toLowerCase() === 'content-type' ? 'application/json' : ''),
      },
      json: async () => ({ ok: true, value: 42 }),
      text: async () => '',
    }) as unknown as typeof fetch;

    const { api } = require('@/services/api');
    await expect(api.get('/ping')).resolves.toEqual({ ok: true, value: 42 });
  });

  it('throws with message from error JSON body', async () => {
    global.fetch = jest.fn().mockResolvedValue({
      ok: false,
      status: 400,
      headers: { get: () => '' },
      json: async () => ({}),
      text: async () => JSON.stringify({ message: 'Invalid request' }),
    }) as unknown as typeof fetch;

    const { api } = require('@/services/api');
    await expect(api.get('/bad')).rejects.toThrow('Invalid request');
  });

  it('sends PATCH requests with JSON bodies', async () => {
    global.fetch = jest.fn().mockResolvedValue({
      ok: true,
      status: 204,
      headers: { get: () => '' },
      json: async () => ({}),
      text: async () => '',
    }) as unknown as typeof fetch;

    const { api } = require('@/services/api');
    await expect(api.patch('/hazards/h1', 1)).resolves.toEqual({});

    expect(global.fetch).toHaveBeenCalledWith(
      expect.stringContaining('/hazards/h1'),
      expect.objectContaining({
        method: 'PATCH',
        body: '1',
      }),
    );
  });

  it('sends refresh tokens in the request body', async () => {
    const secureStore = require('expo-secure-store');
    secureStore.getItemAsync.mockImplementation(async (key: string) => {
      if (key === 'ac_refresh_token') return 'abc+/= token';
      return null;
    });
    global.fetch = jest.fn().mockResolvedValue({
      ok: true,
      status: 200,
      headers: { get: () => 'application/json' },
      json: async () => ({ token: 'new-access', refreshToken: 'new-refresh' }),
      text: async () => '',
    }) as unknown as typeof fetch;

    const { api } = require('@/services/api');
    await expect(api.refreshToken()).resolves.toBe(true);

    expect(global.fetch).toHaveBeenCalledWith(
      expect.stringContaining('/auth/refresh-token'),
      expect.objectContaining({
        method: 'POST',
        body: JSON.stringify({ token: 'abc+/= token' }),
      }),
    );
  });

  it('coalesces concurrent 401 refreshes into one refresh request', async () => {
    const secureStore = require('expo-secure-store');
    secureStore.getItemAsync.mockImplementation(async (key: string) => {
      if (key === 'ac_access_token') return 'expired-access';
      if (key === 'ac_refresh_token') return 'refresh-token';
      return null;
    });

    let protectedRequestCount = 0;
    global.fetch = jest.fn().mockImplementation(async (url: string) => {
      if (url.includes('/auth/refresh-token')) {
        return {
          ok: true,
          status: 200,
          headers: { get: () => 'application/json' },
          json: async () => ({ token: 'fresh-access', refreshToken: 'fresh-refresh' }),
          text: async () => '',
        };
      }

      protectedRequestCount += 1;
      if (protectedRequestCount <= 2) {
        return {
          ok: false,
          status: 401,
          headers: { get: () => '' },
          text: async () => '',
        };
      }

      return {
        ok: true,
        status: 200,
        headers: { get: () => 'application/json' },
        json: async () => ({ ok: true }),
        text: async () => '',
      };
    }) as unknown as typeof fetch;

    const { api } = require('@/services/api');
    await expect(Promise.all([api.get('/one'), api.get('/two')])).resolves.toEqual([
      { ok: true },
      { ok: true },
    ]);

    const refreshCalls = (global.fetch as jest.Mock).mock.calls.filter(([url]) =>
      String(url).includes('/auth/refresh-token'),
    );
    expect(refreshCalls).toHaveLength(1);
    expect(secureStore.setItemAsync).toHaveBeenCalledWith('ac_access_token', 'fresh-access', undefined);
    expect(secureStore.setItemAsync).toHaveBeenCalledWith('ac_refresh_token', 'fresh-refresh', undefined);
  });

  it('exposes structured backend errors and correlation metadata', async () => {
    global.fetch = jest.fn().mockResolvedValue({
      ok: false,
      status: 502,
      headers: new Headers({ 'Content-Type': 'application/json', 'X-Correlation-Id': 'header-id' }),
      text: async () => JSON.stringify({
        error: 'Routing provider unavailable.',
        detail: 'Retry shortly.',
        correlationId: 'body-id',
        upstreamStatus: 504,
      }),
    }) as unknown as typeof fetch;

    const { api, ApiClientError } = require('@/services/api');
    await expect(api.get('/routing')).rejects.toMatchObject({
      name: 'ApiClientError',
      status: 502,
      detail: 'Retry shortly.',
      correlationId: 'body-id',
      upstreamStatus: 504,
    });
    expect(ApiClientError).toBeDefined();
  });

  it('uses the browser cookie session without sending a legacy bearer token', async () => {
    jest.doMock('react-native', () => {
      return { Platform: { OS: 'web' } };
    });
    Object.defineProperty(globalThis, 'document', {
      configurable: true,
      value: { cookie: 'accesscity_csrf=csrf-test' },
    });
    const fetchMock = jest.fn().mockResolvedValue({
      ok: true,
      status: 200,
      headers: { get: () => 'application/json' },
      json: async () => ({ ok: true }),
      text: async () => '',
    });
    global.fetch = fetchMock as unknown as typeof fetch;

    const { api } = require('@/services/api');
    await expect(api.get('/protected')).resolves.toEqual({ ok: true });

    const request = fetchMock.mock.calls[0][1];
    const headers = request.headers as Headers;
    expect(headers.get('Authorization')).toBeNull();
    expect(headers.get('X-AccessCity-Client')).toBe('web');
    expect(request.credentials).toBe('include');

    delete (globalThis as { document?: unknown }).document;
  });

  it('refreshes an expired browser access cookie during session bootstrap', async () => {
    jest.doMock('react-native', () => {
      return { Platform: { OS: 'web' } };
    });
    Object.defineProperty(globalThis, 'document', {
      configurable: true,
      value: { cookie: 'accesscity_csrf=csrf-session' },
    });

    let sessionCalls = 0;
    const fetchMock = jest.fn().mockImplementation(async (url: string) => {
      if (url.includes('/auth/refresh-token')) {
        return {
          ok: true,
          status: 200,
          headers: { get: () => 'application/json' },
          json: async () => ({ email: 'ignored-by-web-cookie-session' }),
          text: async () => '',
        };
      }

      sessionCalls += 1;
      if (sessionCalls === 1) {
        return {
          ok: false,
          status: 401,
          headers: { get: () => '' },
          text: async () => '',
        };
      }

      return {
        ok: true,
        status: 200,
        headers: { get: () => 'application/json' },
        json: async () => ({ email: 'user@example.com', fullName: 'User' }),
        text: async () => '',
      };
    });
    global.fetch = fetchMock as unknown as typeof fetch;

    const { api } = require('@/services/api');
    await expect(api.get('/auth/session')).resolves.toEqual({
      email: 'user@example.com',
      fullName: 'User',
    });

    expect(fetchMock).toHaveBeenCalledTimes(3);
    expect(fetchMock.mock.calls[1][0]).toEqual(expect.stringContaining('/auth/refresh-token'));
    expect(fetchMock.mock.calls[2][0]).toEqual(expect.stringContaining('/auth/session'));

    delete (globalThis as { document?: unknown }).document;
  });

  it('sends browser multipart uploads with cookies and CSRF but no JSON content type', async () => {
    jest.doMock('react-native', () => {
      return { Platform: { OS: 'web' } };
    });
    Object.defineProperty(globalThis, 'document', {
      configurable: true,
      value: { cookie: 'accesscity_csrf=csrf-upload' },
    });
    const fetchMock = jest.fn().mockResolvedValue({
      ok: true,
      status: 200,
      headers: { get: () => 'application/json' },
      json: async () => ({ uploaded: true }),
      text: async () => '',
    });
    global.fetch = fetchMock as unknown as typeof fetch;

    const { api } = require('@/services/api');
    const formData = new FormData();
    formData.append('file', new Blob(['photo'], { type: 'image/jpeg' }), 'photo.jpg');
    await expect(api.request('/hazards/1/photo', { method: 'POST', body: formData }))
      .resolves.toEqual({ uploaded: true });

    const request = fetchMock.mock.calls[0][1] as RequestInit;
    const headers = request.headers as Headers;
    expect(headers.get('Authorization')).toBeNull();
    expect(headers.get('Content-Type')).toBeNull();
    expect(headers.get('X-AccessCity-Client')).toBe('web');
    expect(headers.get('X-CSRF-TOKEN')).toBe('csrf-upload');
    expect(request.credentials).toBe('include');

    delete (globalThis as { document?: unknown }).document;
  });
});

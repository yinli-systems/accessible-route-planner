import { Platform } from 'react-native';
import { resolveApiUrls } from './apiConfig';
import {
  TOKEN_KEY,
  REFRESH_TOKEN_KEY,
  USER_KEY,
  deleteItemAsync,
  getItemAsync,
  setItemAsync,
} from './sessionStorage';

const { apiUrl: API_URL, baseUrl: API_BASE_URL } = resolveApiUrls({
  expoPublicApiUrl: process.env.EXPO_PUBLIC_API_URL,
  expoPublicApiHost: process.env.EXPO_PUBLIC_API_HOST,
  expoPublicApiPort: process.env.EXPO_PUBLIC_API_PORT,
  platformOs: Platform.OS,
});

export { API_URL, API_BASE_URL };
const isWeb = Platform.OS === 'web';

interface RequestOptions extends RequestInit {
  skipAuth?: boolean;
  _retry?: boolean;
  timeoutMs?: number;
}

type RefreshResponse = {
  token?: string;
  accessToken?: string;
  refreshToken?: string;
};

function isNonEmptyString(value: unknown): value is string {
  return typeof value === 'string' && value.trim().length > 0;
}

export class ApiClientError extends Error {
  readonly status: number;
  readonly detail?: string;
  readonly correlationId?: string;
  readonly upstreamStatus?: number;

  constructor(
    message: string,
    options: {
      status?: number;
      detail?: string;
      correlationId?: string;
      upstreamStatus?: number;
    } = {},
  ) {
    super(message);
    this.name = 'ApiClientError';
    this.status = options.status ?? 0;
    this.detail = options.detail;
    this.correlationId = options.correlationId;
    this.upstreamStatus = options.upstreamStatus;
  }
}

const DEFAULT_TIMEOUT_MS = 15_000;
let refreshPromise: Promise<boolean> | null = null;

async function fetchWithTimeout(
  url: string,
  options: RequestInit,
  timeoutMs: number,
): Promise<Response> {
  const effectiveTimeoutMs = Number.isFinite(timeoutMs) && timeoutMs > 0
    ? Math.min(timeoutMs, 120_000)
    : DEFAULT_TIMEOUT_MS;
  const controller = new AbortController();
  const callerSignal = options.signal;
  let timedOut = false;
  let timeoutHandle: ReturnType<typeof setTimeout> | undefined;

  const abortFromCaller = () => controller.abort();
  if (callerSignal) {
    if (callerSignal.aborted) {
      controller.abort();
    } else {
      callerSignal.addEventListener('abort', abortFromCaller, { once: true });
    }
  }

  timeoutHandle = setTimeout(() => {
    timedOut = true;
    controller.abort();
  }, effectiveTimeoutMs);

  try {
    return await fetch(url, { ...options, signal: controller.signal });
  } catch (error) {
    if (timedOut && !callerSignal?.aborted) {
      throw new ApiClientError('Request timed out. Please try again.', {
        status: 408,
      });
    }
    throw error;
  } finally {
    if (timeoutHandle) clearTimeout(timeoutHandle);
    callerSignal?.removeEventListener('abort', abortFromCaller);
  }
}

function getHeader(response: Response, name: string): string | undefined {
  return response.headers?.get(name) || undefined;
}

function getBrowserCookie(name: string): string | undefined {
  if (!isWeb || typeof document === 'undefined') return undefined;
  const escapedName = name.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
  const match = document.cookie.match(new RegExp(`(?:^|; )${escapedName}=([^;]*)`));
  return match ? decodeURIComponent(match[1]) : undefined;
}

function parseErrorMessage(value: unknown): { message: string; detail?: string; correlationId?: string; upstreamStatus?: number } {
  if (!value || typeof value !== 'object') {
    return { message: String(value || 'Request failed.') };
  }

  const data = value as Record<string, unknown>;
  const validationErrors = data.errors && typeof data.errors === 'object'
    ? Object.values(data.errors as Record<string, unknown>)
        .flatMap((entry) => Array.isArray(entry) ? entry : [entry])
        .filter((entry): entry is string => typeof entry === 'string')
    : [];
  const primary = typeof data.error === 'string'
    ? data.error
    : typeof data.title === 'string'
      ? data.title
      : typeof data.message === 'string'
        ? data.message
        : validationErrors[0];
  const detail = typeof data.detail === 'string'
    ? data.detail
    : typeof data.hint === 'string'
      ? data.hint
      : undefined;
  const message = [primary || 'Request failed.', detail]
    .filter((part, index, parts) => typeof part === 'string' && parts.indexOf(part) === index)
    .join('\n\n');

  return {
    message,
    detail,
    correlationId: typeof data.correlationId === 'string' ? data.correlationId : undefined,
    upstreamStatus: typeof data.upstreamStatus === 'number' ? data.upstreamStatus : undefined,
  };
}

async function throwApiError(response: Response): Promise<never> {
  const text = await response.text().catch(() => '');
  let parsed: unknown;
  if (text) {
    try {
      parsed = JSON.parse(text);
    } catch {
      parsed = text;
    }
  }

  const parsedError = typeof parsed === 'string'
    ? { message: parsed }
    : Array.isArray(parsed)
      ? { message: parsed.map((entry) => parseErrorMessage(entry).message).join('\n') }
      : parseErrorMessage(parsed);

  throw new ApiClientError(parsedError.message || `Request failed with status ${response.status}.`, {
    status: response.status,
    detail: parsedError.detail,
    correlationId: parsedError.correlationId || getHeader(response, 'X-Correlation-Id'),
    upstreamStatus: parsedError.upstreamStatus,
  });
}

async function clearStoredSession() {
  await deleteItemAsync(TOKEN_KEY);
  await deleteItemAsync(REFRESH_TOKEN_KEY);
  await deleteItemAsync(USER_KEY);
}

export const api = {
  async request<T>(endpoint: string, options: RequestOptions = {}): Promise<T> {
    const url = `${API_URL}${endpoint}`;
    const { skipAuth, _retry, timeoutMs = DEFAULT_TIMEOUT_MS, ...fetchOptions } = options;
    const headers = new Headers(fetchOptions.headers || {});

    const isFormDataBody = typeof FormData !== 'undefined' && fetchOptions.body instanceof FormData;
    if (!headers.has('Content-Type') && !isFormDataBody) {
      headers.set('Content-Type', 'application/json');
    }
    if (!headers.has('Accept')) {
      headers.set('Accept', 'application/json');
    }

    if (isWeb) {
      headers.set('X-AccessCity-Client', 'web');
      const csrfToken = getBrowserCookie('accesscity_csrf');
      if (csrfToken && ['POST', 'PUT', 'PATCH', 'DELETE'].includes((fetchOptions.method || 'GET').toUpperCase())) {
        headers.set('X-CSRF-TOKEN', csrfToken);
      }
    }

    // Browser sessions are carried by HttpOnly cookies. Never copy a legacy
    // localStorage bearer token into a browser request, even if an older
    // deployment left one behind.
    if (!skipAuth && !isWeb) {
      const token = await getItemAsync(TOKEN_KEY);

      if (isNonEmptyString(token)) {
        headers.set('Authorization', `Bearer ${token}`);
      }
    }

    const response = await fetchWithTimeout(
      url,
      { ...fetchOptions, headers, ...(isWeb ? { credentials: 'include' as RequestCredentials } : {}) },
      timeoutMs,
    );

    if (response.status === 401 && !skipAuth && !_retry) {
      const refreshed = await this.refreshToken();

      if (refreshed) {
        return this.request<T>(endpoint, {
          ...options,
          _retry: true,
        });
      }

      await clearStoredSession();
      throw new ApiClientError('Session expired. Please log in again.', {
        status: response.status,
        correlationId: getHeader(response, 'X-Correlation-Id'),
      });
    }

    if (!response.ok) {
      await throwApiError(response);
    }

    const contentType = response.headers.get('Content-Type') || '';

    if (contentType.includes('application/json')) {
      return response.json() as Promise<T>;
    }

    return {} as T;
  },

  async post<T>(endpoint: string, data: unknown, options: RequestOptions = {}): Promise<T> {
    return this.request<T>(endpoint, {
      ...options,
      method: 'POST',
      body: JSON.stringify(data),
    });
  },

  async get<T>(endpoint: string, options: RequestOptions = {}): Promise<T> {
    return this.request<T>(endpoint, {
      ...options,
      method: 'GET',
    });
  },

  async put<T>(endpoint: string, data: unknown, options: RequestOptions = {}): Promise<T> {
    return this.request<T>(endpoint, {
      ...options,
      method: 'PUT',
      body: JSON.stringify(data),
    });
  },

  async patch<T>(endpoint: string, data: unknown, options: RequestOptions = {}): Promise<T> {
    return this.request<T>(endpoint, {
      ...options,
      method: 'PATCH',
      body: JSON.stringify(data),
    });
  },

  async delete<T>(endpoint: string, options: RequestOptions = {}): Promise<T> {
    return this.request<T>(endpoint, {
      ...options,
      method: 'DELETE',
    });
  },
  async refreshToken(): Promise<boolean> {
    if (refreshPromise) return refreshPromise;

    refreshPromise = this.performRefreshToken().finally(() => {
      refreshPromise = null;
    });
    return refreshPromise;
  },

  async performRefreshToken(): Promise<boolean> {
    try {
      const storedRefreshToken = isWeb ? null : await getItemAsync(REFRESH_TOKEN_KEY);

      if (!isWeb && !isNonEmptyString(storedRefreshToken)) {
        await deleteItemAsync(TOKEN_KEY);
        await deleteItemAsync(REFRESH_TOKEN_KEY);
        return false;
      }

      const response = await fetchWithTimeout(
        `${API_URL}/auth/refresh-token`,
        {
          method: 'POST',
          headers: {
            'Content-Type': 'application/json',
            Accept: 'application/json',
            ...(isWeb ? {
              'X-AccessCity-Client': 'web',
              ...(getBrowserCookie('accesscity_csrf')
                ? { 'X-CSRF-TOKEN': getBrowserCookie('accesscity_csrf')! }
                : {}),
            } : {}),
          },
          ...(isWeb ? {
            credentials: 'include' as RequestCredentials,
          } : {
            body: JSON.stringify({ token: storedRefreshToken }),
          }),
        },
        10_000,
      );

      if (!response.ok) {
        await deleteItemAsync(TOKEN_KEY);
        await deleteItemAsync(REFRESH_TOKEN_KEY);
        return false;
      }

      if (isWeb) {
        // The browser receives rotated HttpOnly cookies. JavaScript must not
        // inspect or persist the access/refresh token values.
        return true;
      }

      const data: RefreshResponse = await response.json();

      if (!data.token || !data.refreshToken) {
        await deleteItemAsync(TOKEN_KEY);
        await deleteItemAsync(REFRESH_TOKEN_KEY);
        return false;
      }

      await setItemAsync(TOKEN_KEY, data.token);
      await setItemAsync(REFRESH_TOKEN_KEY, data.refreshToken);

      return true;
    } catch (e) {
      console.error('TOKEN REFRESH FAILED:', e);
      await deleteItemAsync(TOKEN_KEY);
      await deleteItemAsync(REFRESH_TOKEN_KEY);
      return false;
    }
  }
};

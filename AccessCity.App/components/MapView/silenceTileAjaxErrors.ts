import { useEffect } from 'react';
import { LogBox, Platform } from 'react-native';

import { shouldToastTileAjaxError } from './hazardTiles';

function stringifyConsoleArg(value: unknown): string {
  if (value instanceof Error) {
    return value.message;
  }
  if (typeof value === 'string') {
    return value;
  }
  try {
    return JSON.stringify(value);
  } catch {
    return String(value);
  }
}

/**
 * MapLibre reports failed fetches as `AJAXError: Unauthorized (401): …pbf`.
 * Expo LogBox toasts `console.error`, so auth screens must filter those.
 */
export function useSilenceTileAjaxErrors(pathname: string | null | undefined) {
  useEffect(() => {
    LogBox.ignoreLogs([/AJAXError:.*\/api\/v\d+\/tiles\//]);

    const originalError = console.error;
    console.error = (...args: unknown[]) => {
      const message = args.map(stringifyConsoleArg).join(' ');
      if (!shouldToastTileAjaxError(pathname, message)) {
        return;
      }
      originalError(...(args as Parameters<typeof console.error>));
    };

    const onError = (event: ErrorEvent) => {
      const message = String(event.error?.message || event.message || '');
      if (!shouldToastTileAjaxError(pathname, message)) {
        event.preventDefault();
        event.stopImmediatePropagation();
      }
    };

    const onRejection = (event: PromiseRejectionEvent) => {
      const reason = event.reason as { message?: string } | string | undefined;
      const message = typeof reason === 'string' ? reason : String(reason?.message || reason || '');
      if (!shouldToastTileAjaxError(pathname, message)) {
        event.preventDefault();
      }
    };

    if (Platform.OS === 'web' && typeof window !== 'undefined') {
      window.addEventListener('error', onError, true);
      window.addEventListener('unhandledrejection', onRejection);
    }

    return () => {
      console.error = originalError;
      if (Platform.OS === 'web' && typeof window !== 'undefined') {
        window.removeEventListener('error', onError, true);
        window.removeEventListener('unhandledrejection', onRejection);
      }
    };
  }, [pathname]);
}

/** Hazard PBF tiles are for the Map tab only — never login/landing. */
export const HAZARD_TILE_MIN_ZOOM = 10;
export const HAZARD_TILE_MAX_ZOOM = 18;

const TILE_PATH_RE = /\/api\/v\d+\/tiles\//;
const WORLD_TILE_PATH_RE = /\/api\/v\d+\/tiles\/0\//;

/** Empty PBF so MapLibre can be blocked without calling `/api/v1/tiles/`. */
export const BLOCKED_HAZARD_TILE_URL = 'data:application/vnd.mapbox-vector-tile,';

const AUTH_SCREEN_PATHS = new Set([
  '/',
  '/login',
  '/signup',
  '/forgot-password',
  '/reset-password',
]);

export function normalizeAppPath(pathname: string | null | undefined): string {
  if (!pathname) {
    return '/';
  }

  const withoutQuery = pathname.split(/[?#]/, 1)[0] ?? pathname;
  const trimmed = withoutQuery.replace(/\/+$/, '');
  return trimmed.length > 0 ? trimmed : '/';
}

export function isMapTabPath(pathname: string | null | undefined): boolean {
  const path = normalizeAppPath(pathname);
  return path === '/map' || path.endsWith('/map') || path.includes('/(tabs)/map');
}

export function isUnauthenticatedAuthPath(pathname: string | null | undefined): boolean {
  return AUTH_SCREEN_PATHS.has(normalizeAppPath(pathname));
}

export function isAppTabsPath(pathname: string | null | undefined): boolean {
  const path = normalizeAppPath(pathname);
  if (path.includes('/(tabs)')) {
    return true;
  }

  return ['/map', '/assist', '/hazard', '/profile', '/ops', '/report'].some(
    (root) => path === root || path.startsWith(`${root}/`),
  );
}

export function isAccessCityTileUrl(url: string): boolean {
  return TILE_PATH_RE.test(url);
}

export function isWorldPreviewTileUrl(url: string): boolean {
  return WORLD_TILE_PATH_RE.test(url);
}

/**
 * Vector tiles must not load on `/`, `/login`, or other auth screens.
 * The Map tab itself may load tiles without a session (guest + e2e).
 */
export function shouldLoadHazardVectorTiles(pathname: string | null | undefined): boolean {
  return isMapTabPath(pathname);
}

/** Only call this when adding the MapLibre vector source on `/map`. */
export function buildHazardTileUrlTemplate(apiBaseUrl: string): string {
  const base = apiBaseUrl.replace(/\/+$/, '');
  return `${base}/api/v1/tiles/{z}/{x}/{y}.pbf`;
}

export function rewriteHazardTileRequest(
  url: string,
  pathname: string | null | undefined,
): { url: string } {
  if (!isAccessCityTileUrl(url)) {
    return { url };
  }

  if (!shouldLoadHazardVectorTiles(pathname) || isWorldPreviewTileUrl(url)) {
    return { url: BLOCKED_HAZARD_TILE_URL };
  }

  return { url };
}

/**
 * Expo LogBox / MapLibre toast the AJAXError string. Auth screens must never
 * surface tile 401s — the bug is requesting tiles there, not the 401 itself.
 */
export function shouldToastTileAjaxError(
  pathname: string | null | undefined,
  message: string,
): boolean {
  const text = String(message ?? '');
  const tileAjax =
    text.includes('AJAXError')
    || isAccessCityTileUrl(text)
    || isWorldPreviewTileUrl(text);

  if (!tileAjax) {
    return true;
  }

  if (isUnauthenticatedAuthPath(pathname)) {
    return false;
  }

  if (isWorldPreviewTileUrl(text)) {
    return false;
  }

  return true;
}

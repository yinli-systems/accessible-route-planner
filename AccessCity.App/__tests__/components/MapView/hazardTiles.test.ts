import {
  BLOCKED_HAZARD_TILE_URL,
  buildHazardTileUrlTemplate,
  isAccessCityTileUrl,
  isAppTabsPath,
  isMapTabPath,
  isUnauthenticatedAuthPath,
  isWorldPreviewTileUrl,
  rewriteHazardTileRequest,
  shouldLoadHazardVectorTiles,
  shouldToastTileAjaxError,
} from '@/components/MapView/hazardTiles';

describe('hazardTiles', () => {
  it('treats login and landing paths as off the Map tab', () => {
    expect(isMapTabPath('/')).toBe(false);
    expect(isMapTabPath('/login')).toBe(false);
    expect(isMapTabPath('/signup')).toBe(false);
    expect(isMapTabPath('/forgot-password')).toBe(false);
    expect(isMapTabPath(undefined)).toBe(false);
  });

  it('recognizes Map tab paths', () => {
    expect(isMapTabPath('/map')).toBe(true);
    expect(isMapTabPath('/map/')).toBe(true);
    expect(isMapTabPath('/(tabs)/map')).toBe(true);
  });

  it('does not request hazard tiles off the Map tab', () => {
    expect(shouldLoadHazardVectorTiles('/')).toBe(false);
    expect(shouldLoadHazardVectorTiles('/login')).toBe(false);
    expect(shouldLoadHazardVectorTiles('/signup')).toBe(false);
    expect(shouldLoadHazardVectorTiles('/map')).toBe(true);
  });

  it('does not treat auth screens as app tab routes', () => {
    expect(isUnauthenticatedAuthPath('/')).toBe(true);
    expect(isUnauthenticatedAuthPath('/login')).toBe(true);
    expect(isUnauthenticatedAuthPath('/signup')).toBe(true);
    expect(isAppTabsPath('/')).toBe(false);
    expect(isAppTabsPath('/login')).toBe(false);
    expect(isAppTabsPath('/map')).toBe(true);
    expect(isAppTabsPath('/report/reportpage')).toBe(true);
  });

  it('detects AccessCity tile URLs including the world preview tile', () => {
    const world = 'http://localhost:8080/api/v1/tiles/0/0/0.pbf';
    const city = 'http://localhost:8080/api/v1/tiles/13/4052/2743.pbf';
    expect(isAccessCityTileUrl(world)).toBe(true);
    expect(isWorldPreviewTileUrl(world)).toBe(true);
    expect(isAccessCityTileUrl(city)).toBe(true);
    expect(isWorldPreviewTileUrl(city)).toBe(false);
  });

  it('builds the vector tile template only from an API base URL', () => {
    expect(buildHazardTileUrlTemplate('http://localhost:8080')).toBe(
      'http://localhost:8080/api/v1/tiles/{z}/{x}/{y}.pbf',
    );
  });

  it('rewrites world tiles and auth-screen tile requests away from the API', () => {
    const world = 'http://localhost:8080/api/v1/tiles/0/0/0.pbf';
    const city = 'http://localhost:8080/api/v1/tiles/13/4052/2743.pbf';
    expect(rewriteHazardTileRequest(world, '/map')).toEqual({ url: BLOCKED_HAZARD_TILE_URL });
    expect(rewriteHazardTileRequest(city, '/login')).toEqual({ url: BLOCKED_HAZARD_TILE_URL });
    expect(rewriteHazardTileRequest(city, '/')).toEqual({ url: BLOCKED_HAZARD_TILE_URL });
    expect(rewriteHazardTileRequest(city, '/map')).toEqual({ url: city });
  });

  it('does not toast tile AJAXError on unauthenticated screens', () => {
    const ajax = 'AJAXError: Unauthorized (401): http://localhost:8080/api/v1/tiles/0/0/0.pbf';
    expect(shouldToastTileAjaxError('/login', ajax)).toBe(false);
    expect(shouldToastTileAjaxError('/', ajax)).toBe(false);
    expect(shouldToastTileAjaxError('/signup', ajax)).toBe(false);
    expect(shouldToastTileAjaxError('/map', ajax)).toBe(false);
    expect(shouldToastTileAjaxError('/login', 'Unrelated failure')).toBe(true);
  });
});

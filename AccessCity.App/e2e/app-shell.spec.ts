import { expect, test } from '@playwright/test';

const routePath = {
  type: 'LineString',
  coordinates: [
    [-1.89, 52.48],
    [-1.88, 52.485],
  ],
};

const transparentTile = Buffer.from(
  'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAAC0lEQVQYV2NgAAIAAAUAAarVyFEAAAAASUVORK5CYII=',
  'base64',
);
const emptyVectorTile = Buffer.alloc(0);

function jsonResponse(body: unknown) {
  return {
    status: 200,
    contentType: 'application/json',
    body: JSON.stringify(body),
  };
}

test.beforeEach(async ({ page }) => {
  await page.route('https://tile.openstreetmap.org/**', (route) => route.fulfill({
    status: 200,
    contentType: 'image/png',
    body: transparentTile,
  }));
  await page.route('**/api/v1/**', async (route) => {
    const url = new URL(route.request().url());

    if (url.pathname.includes('/tiles/')) {
      await route.fulfill({
        status: 200,
        contentType: 'application/x-protobuf',
        body: emptyVectorTile,
      });
      return;
    }

    if (url.pathname.endsWith('/hazards/page')) {
      await route.fulfill(jsonResponse({ items: [], nextCursor: null, limit: 100, hasMore: false }));
      return;
    }

    if (url.pathname.endsWith('/routing/safe-path/options')) {
      await route.fulfill(jsonResponse({
        recommended: {
          path: routePath,
          distance: 1000,
          estimatedTime: 12,
          safetyScore: 0.9,
          warnings: [],
          steps: [{ instruction: 'Continue along the accessible route.' }],
        },
        variants: [],
      }));
      return;
    }

    if (url.pathname.endsWith('/ai-assist/route-explanation')) {
      await route.fulfill(jsonResponse({
        forRouteDecision: false,
        provider: 'test',
        explanation: 'Uses the least hazardous available path.',
        reasons: [],
        limitations: [],
        generatedAtUtc: new Date().toISOString(),
      }));
      return;
    }

    if (url.pathname.endsWith('/geocoding/search')) {
      await route.fulfill(jsonResponse([
        { lat: '52.50', lon: '-1.90', display_name: 'Birmingham Library, Birmingham' },
      ]));
      return;
    }

    await route.fulfill(jsonResponse({}));
  });
});

test('loads the map app shell with a usable route card', async ({ page }) => {
  await page.goto('/map');

  await expect(page.getByRole('textbox', { name: 'Destination' })).toBeVisible();
  await expect(page.getByText('Recommended route')).toBeVisible();
  await expect(page.getByText('Start navigation')).toBeVisible();
  await expect(page.getByLabel('Toggle hazard layer')).toBeVisible();
});

test('searches for a destination and exposes it in the route context', async ({ page }) => {
  await page.goto('/map');
  await expect(page.getByText('Recommended route')).toBeVisible({ timeout: 20_000 });

  await page.getByRole('textbox', { name: 'Destination' }).fill('Birmingham Library');
  await page.getByLabel('Search destination').click();

  await expect(page.getByText('Birmingham Library, Birmingham')).toBeVisible({ timeout: 20_000 });
});

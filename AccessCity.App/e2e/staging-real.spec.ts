import { expect, test } from '@playwright/test';

const stagingUrl = process.env.E2E_STAGING_WEB_URL;

test.describe('real staging gateway', () => {
  test.skip(!stagingUrl, 'Set E2E_STAGING_WEB_URL to run against staging; the default suite remains hermetic.');

  test('serves the Expo app over TLS and reaches the real API through the gateway', async ({ page, request }) => {
    expect(stagingUrl).toMatch(/^https:\/\//);

    const apiResponses: Array<{ path: string; status: number }> = [];
    page.on('response', (response) => {
      const pathname = new URL(response.url()).pathname;
      if (pathname.startsWith('/api/v1/')) {
        apiResponses.push({ path: pathname, status: response.status() });
      }
    });

    const health = await request.get(new URL('/health', stagingUrl).toString());
    expect(health.ok()).toBeTruthy();

    const response = await page.goto(new URL('/map', stagingUrl).toString(), {
      waitUntil: 'domcontentloaded',
    });
    expect(response?.ok()).toBeTruthy();
    await expect(page.getByRole('textbox', { name: 'Destination' })).toBeVisible({ timeout: 30_000 });
    await expect(page.getByText('Recommended route')).toBeVisible({ timeout: 30_000 });
    await expect.poll(() => apiResponses.length, {
      message: 'The staging web app did not call a real /api/v1 endpoint through the gateway.',
      timeout: 30_000,
    }).toBeGreaterThan(0);
    expect(apiResponses.every(({ status }) => status < 500)).toBeTruthy();
    expect(apiResponses.some(({ status }) => status >= 200 && status < 300)).toBeTruthy();

    const hazardResponses = apiResponses.filter(({ path }) => path.endsWith('/hazards/page'));
    expect(hazardResponses.length).toBeGreaterThan(0);
    expect(hazardResponses.some(({ status }) => status >= 200 && status < 300)).toBeTruthy();

    const routeResponses = apiResponses.filter(({ path }) => path.includes('/routing/safe-path'));
    expect(routeResponses.length).toBeGreaterThan(0);
    expect(routeResponses.some(({ status }) => [200, 202].includes(status))).toBeTruthy();

    const apiHealthUrl = process.env.E2E_STAGING_API_HEALTH_URL;
    if (apiHealthUrl) {
      const apiHealth = await request.get(apiHealthUrl);
      expect(apiHealth.ok()).toBeTruthy();
    }
  });

  test('real web login uses HttpOnly cookies instead of localStorage bearer tokens', async ({ page }) => {
    const email = process.env.E2E_STAGING_EMAIL;
    const password = process.env.E2E_STAGING_PASSWORD;
    if (!email || !password) {
      if (process.env.E2E_STAGING_REQUIRE_AUTH === 'true') {
        throw new Error('E2E_STAGING_EMAIL and E2E_STAGING_PASSWORD are required for the authenticated staging gate.');
      }
      test.skip(true, 'Set E2E_STAGING_EMAIL and E2E_STAGING_PASSWORD for the authenticated staging gate.');
    }

    await page.goto(new URL('/login', stagingUrl).toString(), { waitUntil: 'domcontentloaded' });
    await page.getByPlaceholder('Email Address').fill(email!);
    await page.getByPlaceholder('Password').fill(password!);
    await page.getByText('Log In', { exact: true }).click();
    await expect(page).toHaveURL(/\/map/, { timeout: 30_000 });

    const storage = await page.evaluate(() => ({
      access: window.localStorage.getItem('ac_access_token'),
      refresh: window.localStorage.getItem('ac_refresh_token'),
    }));
    expect(storage).toEqual({ access: null, refresh: null });

    const cookies = await page.context().cookies();
    const accessCookie = cookies.find((cookie) => cookie.name === 'accesscity_access');
    const refreshCookie = cookies.find((cookie) => cookie.name === 'accesscity_refresh');
    expect(accessCookie?.httpOnly).toBeTruthy();
    expect(refreshCookie?.httpOnly).toBeTruthy();
    expect(accessCookie?.secure).toBeTruthy();
    expect(refreshCookie?.secure).toBeTruthy();
    expect(['Lax', 'Strict', 'None']).toContain(accessCookie?.sameSite);
    expect(['Lax', 'Strict', 'None']).toContain(refreshCookie?.sameSite);
  });
});

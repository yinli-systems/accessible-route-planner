import { expect, test } from '@playwright/test';

test('Assist tab is visible with a primary What’s around me control', async ({ page }) => {
  await page.goto('/assist');

  await expect(page.getByText('Assist', { exact: true }).first()).toBeVisible();
  await expect(page.getByRole('button', { name: "What's around me" })).toBeVisible();
  await expect(page.getByTestId('tab-assist')).toBeVisible();
  await expect(page.getByText('What this is not')).toBeVisible();
  await expect(page.getByText(/white cane or guide dog remains primary/i).first()).toBeVisible();
  await expect(page.getByText(/Not a clinical trial \/ not tested with BLV testers yet/i).first()).toBeVisible();
  await expect(page.getByText(/wait several seconds on a local model/i).first()).toBeVisible();
  await expect(page.getByText(/not a streaming obstacle radar/i).first()).toBeVisible();
});

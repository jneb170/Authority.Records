// The region settings screen (roadmap 3.11, PR 6). The demo has no region administrator, so the walk-through gives a
// visitor's session the jurisdiction-level permission and answers the region's routes in the browser, from the fixture the
// accessibility crawl uses; everything else is the real published host. The server's own rules for the routes are tested
// against the real host in Modules.Records.UI.Tests/Api. What the demo's region sets is read for real, on the agency's page.
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { openAdministration, signInAsAdmin, signInAsVisitor, watchForErrors } from './helpers';

interface Setting {
  key: string;
  value: string | null;
  locked: boolean;
}
const fixture = JSON.parse(
  readFileSync(resolve(import.meta.dirname, '../../scripts/demo-browser/region-settings.json'), 'utf8'),
) as { settings: Setting[]; preview: Record<string, string[]> };

/** Gives the signed-in visitor the region's permission and a region that keeps what it is sent; returns the bodies. */
async function asRegionAdmin(page: Page): Promise<unknown[]> {
  const sent: unknown[] = [];
  let settings = fixture.settings;
  await page.route('**/api/v1/auth/me', async (route) => {
    const response = await route.fetch();
    const me = (await response.json()) as { permissions: string[] };
    await route.fulfill({ response, json: { ...me, permissions: [...me.permissions, 'jurisdiction.settings'] } });
  });
  await page.route('**/api/v1/region/settings', (route) => route.fulfill({ json: settings }));
  await page.route('**/api/v1/region/settings/*/preview', (route) => route.fulfill({ json: fixture.preview }));
  await page.route('**/api/v1/region/settings/*', async (route) => {
    const key = new URL(route.request().url()).pathname.split('/').at(-1);
    const body = route.request().postDataJSON() as { value: string; locked: boolean };
    sent.push({ key, ...body });
    settings = settings.map((s) => (s.key === key ? { ...s, ...body } : s));
    await route.fulfill({ status: 204 });
  });
  return sent;
}

test("an agency's administrator has no region page, and sees what the region set and locked", async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  await page.goto('/app/region/settings');
  await expect(page.getByRole('heading', { name: 'Page not found' })).toBeVisible();
  await openAdministration(page);
  await expect(page.getByRole('link', { name: 'Region settings' })).toHaveCount(0);

  await page.goto('/admin/configurations');
  const limit = page.getByRole('row').filter({ hasText: 'SessionAbsoluteLimitHours' });
  await expect(limit).toContainText('The region');
  await expect(limit.getByRole('button', { name: /Edit/ })).toBeVisible();
  const closeRule = page.getByRole('row').filter({ hasText: 'MustCloseAllArrests' });
  await expect(closeRule).toContainText('Locked by the region');
  await expect(closeRule.getByRole('button', { name: /Edit/ })).toHaveCount(0);
  noErrors();
});

test('a region administrator reviews a change by agency before saving it', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const sent = await asRegionAdmin(page);
  await page.reload();
  await openAdministration(page);
  await page.getByRole('link', { name: 'Region settings' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Region settings' })).toBeVisible();
  await expect(page).toHaveTitle('Region settings — Authority Records');

  const card = page.getByRole('listitem').filter({ has: page.getByRole('heading', { name: 'Idle lock (minutes)' }) });
  await expect(card).toContainText('Limit for every agency');
  await card.getByText(/^3 agencies:/).click();
  await expect(card.getByText('Collin County Sheriff’s Office')).toBeVisible();

  await card.getByRole('button', { name: 'Change Idle lock (minutes)' }).click();
  const dialog = page.getByRole('dialog', { name: 'Change Idle lock (minutes)' });
  await expect(dialog.getByRole('textbox', { name: /Value for the region/ })).toBeFocused();
  await page.keyboard.press('ControlOrMeta+a');
  await page.keyboard.type('25');
  await page.keyboard.press('Enter');
  await expect(dialog.getByRole('heading', { name: 'Check before you save' })).toBeFocused();
  await expect(dialog).toContainText('The region’s value changes from 20 to 25.');
  await expect(dialog).toContainText('Own value used again: Collin County Sheriff’s Office.');
  expect(sent).toEqual([]);

  await dialog.getByRole('button', { name: 'Save for the region' }).click();
  await expect(page.getByText('Idle lock (minutes) is 25 for the region, as a limit.')).toBeVisible();
  expect(sent).toEqual([{ key: 'SessionIdleLockMinutes', value: '25', locked: true }]);
  await expect(card.getByRole('button', { name: 'Change Idle lock (minutes)' })).toBeFocused();
  noErrors();
});

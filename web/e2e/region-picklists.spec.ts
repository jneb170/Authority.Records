// The region's picklists (roadmap 3.11, PR 12, D31). As in region-settings.spec.ts, the demo has no region administrator, so
// the walk-through gives a visitor's session the jurisdiction-level permission and answers the region's routes in the
// browser, from the fixture the accessibility crawl uses. The server's own rules, and what a publish does to an agency's
// list, are tested against the real host and database in Modules.Records.UI.Tests/Api and Infrastructure.IntegrationTests.
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { openAdministration, signInAsAdmin, signInAsVisitor, watchForErrors } from './helpers';

interface Item {
  value: string;
  label: string;
  isActive: boolean;
}
interface List {
  locked: boolean;
  edition: number;
  items: (Item & { published: boolean; cannotBeSwitchedOff: boolean })[];
  agencies: unknown[];
}
interface Publish {
  items: Item[];
  locked: boolean;
  edition: number;
}
const fixture = JSON.parse(
  readFileSync(resolve(import.meta.dirname, '../../scripts/demo-browser/region-picklists.json'), 'utf8'),
) as { lists: unknown[]; list: List; preview: { name: string }[] };

/** Gives the signed-in visitor the region's permission and a list that keeps what is published; returns the bodies. */
async function asRegionAdmin(page: Page): Promise<{ previewed: unknown[]; published: Publish[] }> {
  const sent = { previewed: [] as unknown[], published: [] as Publish[] };
  let list = fixture.list;
  await page.route('**/api/v1/auth/me', async (route) => {
    const response = await route.fetch();
    const me = (await response.json()) as { permissions: string[] };
    await route.fulfill({ response, json: { ...me, permissions: [...me.permissions, 'jurisdiction.settings'] } });
  });
  await page.route('**/api/v1/region/picklists', (route) => route.fulfill({ json: fixture.lists }));
  await page.route('**/api/v1/region/picklists/BookingFacility', async (route) => {
    if (route.request().method() === 'PUT') {
      const body = route.request().postDataJSON() as Publish;
      sent.published.push(body);
      list = {
        ...list,
        locked: body.locked,
        edition: body.edition + 1,
        items: body.items.map((i) => ({ ...i, published: true, cannotBeSwitchedOff: false })),
      };
      await route.fulfill({ json: { copiedTo: fixture.preview.map((a) => a.name), notCopiedTo: [] } });
      return;
    }
    await route.fulfill({ json: list });
  });
  await page.route('**/api/v1/region/picklists/BookingFacility/preview', async (route) => {
    sent.previewed.push(route.request().postDataJSON());
    await route.fulfill({ json: fixture.preview });
  });
  return sent;
}

test("an agency's administrator has no region picklists", async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  for (const address of ['/app/region/picklists', '/app/region/picklists/BookingFacility']) {
    await page.goto(address);
    await expect(page.getByRole('heading', { name: 'Page not found' })).toBeVisible();
  }
  await openAdministration(page);
  await expect(page.getByRole('link', { name: 'Region picklists' })).toHaveCount(0);
  noErrors();
});

test('a region administrator adds a jail, locks the list and publishes it after seeing what each agency gets', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const sent = await asRegionAdmin(page);
  await page.reload();
  await openAdministration(page);
  await page.getByRole('link', { name: 'Region picklists' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Region picklists' })).toBeVisible();
  await expect(page).toHaveTitle('Region picklists — Authority Records');
  await page.getByRole('searchbox', { name: 'Find a picklist' }).fill('arrested');
  await expect(page.getByText('1 of 3 lists match.')).toBeVisible();
  await page.getByRole('link', { name: 'Booking Facility' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Booking Facility' })).toBeVisible();

  await page.getByRole('button', { name: 'Add item' }).click();
  await expect(page.getByRole('textbox', { name: /^Code/ })).toBeFocused();
  await page.keyboard.type('FRISCO');
  await page.keyboard.press('Tab');
  await page.keyboard.type('Frisco City Jail');
  await page.keyboard.press('Enter');
  const items = page.getByRole('row');
  await expect(items.filter({ hasText: 'FRISCO' })).toContainText('New');

  // By keyboard, one place at a time; the button keeps the focus for the next press.
  await page.getByRole('button', { name: 'Move Frisco City Jail up' }).press('Enter');
  await expect(page.getByRole('button', { name: 'Move Frisco City Jail up' })).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(items.nth(2)).toContainText('Frisco City Jail');
  await page.getByText('Lock it for every agency').click();
  await expect(page.getByRole('checkbox', { name: /Lock it for every agency/ })).toBeChecked();

  // Nothing is saved yet, so leaving asks first.
  await page.getByRole('link', { name: 'Region picklists' }).first().click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Stay' }).click();
  expect(sent).toEqual({ previewed: [], published: [] });

  await page.getByRole('button', { name: 'Review and publish' }).click();
  const dialog = page.getByRole('dialog', { name: 'Publish Booking Facility' });
  await expect(dialog.getByRole('heading', { name: 'Check before you publish' })).toBeFocused();
  await expect(dialog).toContainText('2 of 2 agencies change:');
  await expect(dialog).toContainText('2 items the region’s list does not have are switched off.');
  expect(sent.published).toEqual([]);

  await dialog.getByRole('button', { name: 'Publish to the region' }).click();
  await expect(page.getByText('Booking Facility is published. 2 agencies’ lists changed.')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Review and publish' })).toBeFocused();
  const newList = [
    { value: 'COUNTY', label: 'Collin County Detention Facility', isActive: true },
    { value: 'FRISCO', label: 'Frisco City Jail', isActive: true },
    { value: 'PLANO', label: 'Plano City Jail', isActive: true },
    { value: 'OLD', label: 'Old annex', isActive: false },
  ];
  expect(sent.published).toEqual([{ items: newList, locked: true, edition: 2 }]);
  expect(sent.previewed).toEqual([expect.objectContaining({ items: newList, locked: true })]);
  noErrors();
});

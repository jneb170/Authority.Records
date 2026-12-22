// Files on the shared index's records (roadmap 1.8, PR 6b): added, opened and removed on a name, a location, a property
// item and a vehicle without Modify; and a report's file, withheld from users who may not see a protected victim's name,
// cleared by a holder of records.pseudonym (the demo visitor) and its clearance withdrawn.
import type { Locator, Page } from '@playwright/test';
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

// A 1x1 PNG: the server reads the kind from these bytes.
const png = Buffer.from(
  'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==',
  'base64',
);

async function addFile(page: Page, section: Locator, noun: string, title: string) {
  await section.getByRole('button', { name: 'Add a file' }).click();
  const dialog = page.getByRole('dialog', { name: `Add a file to this ${noun}` });
  await dialog.locator('input[type="file"]').setInputFiles({ name: 'e2e.png', mimeType: 'image/png', buffer: png });
  await dialog.getByRole('textbox', { name: /Title/ }).fill(title);
  await dialog.getByRole('button', { name: /Type/ }).click();
  await page.getByRole('option', { name: 'Scene photograph' }).click();
  await dialog.getByRole('button', { name: /Add file/ }).click();
  await expect(dialog).toHaveCount(0);
}

test.describe('the index records', () => {
  for (const [route, noun, prefix] of [
    ['names', 'name', 'NAME'],
    ['locations', 'location', 'LOC'],
    ['property', 'property item', 'PROP'],
    ['vehicles', 'vehicle', 'VEH'],
  ] as const)
    test(`a file is added to a ${noun} without Modify, opened, and removed`, async ({ page }) => {
      const noErrors = watchForErrors(page);
      await signInAsVisitor(page);
      await page.goto(`/app/${route}`);
      await page
        .locator('[role="row"][data-href]')
        .filter({ hasNotText: /Editing|Locked by/ })
        .first()
        .click();
      const section = page.getByRole('region', { name: 'Attachments' });
      await expect(section.getByText(/Other agencies do not see them/)).toBeVisible();

      const title = `Index file ${Date.now()}`;
      await addFile(page, section, noun, title);
      const entry = section.getByRole('article', { name: new RegExp(`${prefix}-A\\d+ ${title}`) });
      await expect(entry).toContainText('PNG image, 70 bytes');
      await expect(page.getByText('You are editing')).toHaveCount(0);

      // Named by the record's number, never by a person's name (D17).
      const download = page.waitForEvent('download');
      await entry.getByRole('button', { name: /Download/ }).click();
      expect((await download).suggestedFilename()).toMatch(new RegExp(`^${prefix}-A\\d+-\\d+\\.png$`));

      await entry.getByRole('button', { name: /Remove/ }).click();
      const remove = page.getByRole('dialog', { name: /^Remove / });
      await remove.getByRole('textbox', { name: /Reason/ }).fill('Added by an end-to-end test');
      await remove.getByRole('button', { name: /Remove file/ }).click();
      await expect(entry).toHaveCount(0);
      noErrors();
    });
});

test('a file on a protected victim’s case is cleared for everyone who may read it, and withheld again', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  // The seeded stalking report, whose victim has the pseudonym "M.V." (DemoRelease.cs); its case takes files at any time.
  await page.goto('/app/search');
  await page.getByRole('searchbox').fill('CFS-26-019160');
  await page.locator('form[role="search"] button[type="submit"]').click();
  await page.locator('main a[href^="/app/incidents/"]').first().click();
  await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}/);
  await page.locator('main a[href^="/app/cases/"]').first().click();
  const section = page.getByRole('region', { name: 'Case attachments' });
  const title = `Diagram ${Date.now()}`;
  await addFile(page, section, 'case', title);

  const entry = section.getByRole('article', { name: new RegExp(title) });
  await expect(entry).toContainText('withheld from users who may not see the victim’s name');
  await entry.getByRole('button', { name: /^Clear/ }).click();
  const clear = page.getByRole('dialog', { name: /^Clear CASE-A\d+ of protected names\?$/ });
  await expect(clear).toContainText('Open the file and check it first');
  await clear.getByRole('button', { name: /Clear file/ }).click();
  await expect(section.getByText(/^File CASE-A\d+ cleared\./)).toBeVisible();
  await expect(entry).not.toContainText('withheld from users');

  await entry.getByRole('button', { name: /Withdraw clearance/ }).click();
  const withdraw = page.getByRole('dialog', { name: /^Withdraw the clearance/ });
  await withdraw.getByRole('textbox', { name: /Reason/ }).fill('End-to-end test');
  await withdraw.getByRole('button', { name: /Withdraw clearance/ }).click();
  await expect(entry).toContainText('withheld from users who may not see the victim’s name');

  await entry.getByRole('button', { name: /Remove/ }).click();
  const remove = page.getByRole('dialog', { name: /^Remove / });
  await remove.getByRole('textbox', { name: /Reason/ }).fill('Added by an end-to-end test');
  await remove.getByRole('button', { name: /Remove file/ }).click();
  await expect(entry).toHaveCount(0);
  noErrors();
});

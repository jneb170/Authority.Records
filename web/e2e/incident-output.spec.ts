import { readFileSync } from 'node:fs';
import { expect, test } from '@playwright/test';
import { openFreeIncident, signInAsVisitor, watchForErrors } from './helpers';

// Print and Export on the incident screens (roadmap 1.7): each is a POST the server logs, and the file is saved under
// the server's name. The demo visitor holds records.print and records.export (the administrator's template).

test('the incident list exports, as filtered, to CSV', async ({ page }) => {
  const check = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/incidents?status=Open');
  await expect(page.getByRole('button', { name: /^Open Status/ })).toBeVisible();

  const download = page.waitForEvent('download');
  await page.getByRole('button', { name: 'Export to CSV' }).click();
  const file = await download;
  expect(file.suggestedFilename()).toMatch(/\.csv$/);
  // The filter went in the body, so the file holds open reports only.
  const csv = readFileSync(await file.path(), 'utf8');
  expect(csv).toContain('Open');
  expect(csv).not.toMatch(/,Draft,/);
  await expect(page.getByRole('status').filter({ hasText: `Downloaded ${file.suggestedFilename()}.` })).toBeVisible();
  check();
});

test('an incident prints its report as a PDF', async ({ page }) => {
  const check = watchForErrors(page);
  await signInAsVisitor(page);
  await openFreeIncident(page, 2);

  const download = page.waitForEvent('download');
  await page.getByRole('button', { name: 'Print report' }).click();
  const file = await download;
  expect(file.suggestedFilename()).toMatch(/\.pdf$/);
  expect(
    readFileSync(await file.path())
      .subarray(0, 4)
      .toString(),
  ).toBe('%PDF');
  await expect(page.getByRole('status').filter({ hasText: 'Downloaded' })).toBeVisible();
  check();
});

test('a report starts a new arrest from itself, as its primary incident', async ({ page }) => {
  const check = watchForErrors(page);
  await signInAsVisitor(page);
  await openFreeIncident(page, 3);
  const id = new URL(page.url()).pathname.split('/').pop() ?? '';
  await page.getByRole('link', { name: 'Add arrest' }).click();
  await expect(page).toHaveURL(new RegExp(`/app/arrests/new\\?incident=${id}$`));
  await expect(page.getByRole('heading', { level: 1, name: 'New arrest' })).toBeVisible();
  check();
});

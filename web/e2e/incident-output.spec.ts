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
  // The filter went in the body, so every row of the file is an open report.
  const rows = csvRows(readFileSync(await file.path(), 'utf8'));
  const status = rows[0]?.indexOf('Status') ?? -1;
  expect(status).toBeGreaterThanOrEqual(0);
  const records = rows.slice(1).filter((r) => /^\d+$/.test(r[0] ?? ''));
  expect(records.length).toBeGreaterThan(0);
  expect(records.map((r) => r[status])).toEqual(records.map(() => 'Open'));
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

/** The file's rows as fields: quoted fields may hold commas; the marking line at the end is a row of its own. */
function csvRows(text: string): string[][] {
  const rows: string[][] = [];
  for (const line of text.replace(/^\uFEFF/, '').split(/\r?\n/)) {
    if (!line) continue;
    const fields: string[] = [];
    let field = '';
    let quoted = false;
    for (let i = 0; i < line.length; i++) {
      const c = line[i];
      if (quoted) {
        if (c === '"' && line[i + 1] === '"') {
          field += '"';
          i++;
        } else if (c === '"') quoted = false;
        else field += c;
      } else if (c === '"') quoted = true;
      else if (c === ',') {
        fields.push(field);
        field = '';
      } else field += c;
    }
    fields.push(field);
    rows.push(fields);
  }
  return rows;
}

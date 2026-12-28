import { readFileSync } from 'node:fs';
import { expect, test } from './test';
import { openFreeIncident, signInAsVisitor, watchForErrors, openPart } from './helpers';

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

for (const [list, path] of [
  ['arrest', '/app/arrests'],
  ['citation', '/app/citations'],
  ['name', '/app/names'],
  ['location', '/app/locations'],
] as const) {
  test(`the ${list} list exports to CSV`, async ({ page }) => {
    const check = watchForErrors(page);
    await signInAsVisitor(page);
    await page.goto(path);

    const download = page.waitForEvent('download');
    await page.getByRole('button', { name: 'Export to CSV' }).click();
    const file = await download;
    expect(file.suggestedFilename()).toMatch(/\.csv$/);
    expect(readFileSync(await file.path(), 'utf8').length).toBeGreaterThan(0);
    await expect(page.getByRole('status').filter({ hasText: `Downloaded ${file.suggestedFilename()}.` })).toBeVisible();
    check();
  });
}

test('an arrest prints its report as a PDF', async ({ page }) => {
  const check = watchForErrors(page);
  await signInAsVisitor(page);
  const list = await page.request.get('/api/v1/arrests?PageSize=1');
  expect(list.status()).toBe(200);
  const first = ((await list.json()) as { items: { id: string }[] }).items[0];
  if (!first) throw new Error('The demo has no arrest.');
  await page.goto(`/app/arrests/${first.id}`);

  const download = page.waitForEvent('download');
  await page.getByRole('button', { name: 'Print report' }).click();
  const file = await download;
  expect(file.suggestedFilename()).toMatch(/\.pdf$/);
  expect(
    readFileSync(await file.path())
      .subarray(0, 4)
      .toString(),
  ).toBe('%PDF');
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

test('a report lists its linked arrests and citations, and each row opens its record', async ({ page }) => {
  const check = watchForErrors(page);
  await signInAsVisitor(page);
  // The seeded report with the most arrests, from the list sorted by arrest count.
  const list = await page.request.get('/api/v1/incidents?Sort=arrests&Descending=true&PageSize=1');
  expect(list.status()).toBe(200);
  const top = (
    (await list.json()) as {
      page: { items: { id: string; arrestCount: number | null; citationCount: number | null }[] };
    }
  ).page.items[0];
  if (!top || !top.arrestCount) throw new Error('The demo has no report with a linked arrest.');
  await page.goto(`/app/incidents/${top.id}`);

  const arrests = page.getByRole('region', { name: 'Arrests' });
  const table = arrests.getByRole('grid', { name: 'Arrests' });
  // Header row plus one row per linked arrest, as many as the report's own count.
  await expect(table.getByRole('row')).toHaveCount(top.arrestCount + 1);
  // Folded away when the report has none (roadmap 4.13).
  const citations = await openPart(page, 'Citations');
  if (top.citationCount)
    await expect(citations.getByRole('grid', { name: 'Citations' }).getByRole('row')).toHaveCount(
      top.citationCount + 1,
    );
  else await expect(citations.getByText('No citations are linked to this report.')).toBeVisible();
  // The People card lists the linked arrests' people in this app (spec web-incidents, PR 5b), not a classic-view link.
  const people = page.getByRole('region', { name: 'People' });
  await expect(people.getByRole('heading', { name: 'From the linked arrests and citations' })).toBeVisible();
  await expect(people.getByRole('link', { name: /classic view/ })).toHaveCount(0);

  await table.getByRole('row').nth(1).click();
  await expect(page).toHaveURL(/\/app\/arrests\/[0-9a-f-]{36}$/);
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

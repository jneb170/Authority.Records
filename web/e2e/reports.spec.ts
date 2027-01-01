import { readFileSync } from 'node:fs';
import type { Locator } from '@playwright/test';
import { expect, test } from './test';
import { followMenu, signInAsVisitor, watchForErrors } from './helpers';

// Reports (roadmap 1.21 PR 6) on the seeded demo agency, read only and without fixed counts, since other tests change
// the seeded records: the catalog, a standard report with its filters in the URL, a figure's drill-down whose rows add
// up to it, Print and Export, the daily activity report, and the analytics page's tiles, charts, drawing and map list.

test('a standard report runs from its URL, and a figure lists exactly the rows it counted', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await followMenu(page, 'Reports');
  await expect(page.getByRole('heading', { level: 1, name: 'Reports' })).toBeVisible();
  await page.getByRole('link', { name: 'Offenses by period and area' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Offenses by period and area' })).toBeVisible();
  await expect(page.getByText('Counts include only the records you may open.').first()).toBeVisible();
  const table = page.getByRole('table', { name: 'Offenses by period and area' });
  await expect(table).toBeVisible();

  // The filters reach the URL only on Run, and the run follows them.
  await page.getByRole('button', { name: /Columns/ }).click();
  await page.getByRole('option', { name: 'None' }).click();
  await page.getByRole('button', { name: /Compare with/ }).click();
  await page.getByRole('option', { name: 'The prior period', exact: true }).click();
  // A rolling period: year to date holds no seeded offense in the first hours of a year.
  await page.getByRole('button', { name: /Period$/ }).click();
  await page.getByRole('option', { name: 'Last 28 days', exact: true }).click();
  await expect(page).not.toHaveURL(/compare=/);
  await page.getByRole('button', { name: 'Run report' }).click();
  await expect(page).toHaveURL(/compare=PriorPeriod/);
  await expect(page).toHaveURL(/columns=none/);
  const total = page.getByRole('table', { name: 'Offenses by period and area' }).getByRole('row', { name: /^Total/ });
  await expect(total.getByText(/^Prior: /)).toBeVisible();

  // The total's figure lists the rows it counted, as many as it says.
  const figure = total.getByRole('link', { name: /list the records counted/ });
  const counted = Number((await figure.innerText()).replace(/[^0-9]/g, ''));
  expect(counted).toBeGreaterThan(0);
  await figure.click();
  await expect(page.getByRole('heading', { level: 1, name: /^Offenses: / })).toBeVisible();
  await expect(page.getByText(new RegExp(`^${counted.toLocaleString('en-US')} offense rows? ·`))).toBeVisible();
  const rows = page.getByRole('grid', { name: /^Offenses: / }).locator('[role="row"][data-href]');
  await expect(rows).toHaveCount(Math.min(counted, 50));
  await expect(rows.first()).toHaveAttribute('data-href', /^\/app\/incidents\/[0-9a-f-]{36}$/);

  // Back to the report, with its run as it was.
  await page.getByRole('link', { name: /Back to Offenses by period and area/ }).click();
  await expect(page).toHaveURL(/compare=PriorPeriod/);
  await expect(page.getByRole('table', { name: 'Offenses by period and area' })).toBeVisible();
  noErrors();
});

test('a report prints as a PDF and exports as a CSV of its figures', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/reports/standard/clearance');
  await expect(page.getByRole('table', { name: 'Clearance rates' })).toBeVisible();

  const pdf = page.waitForEvent('download');
  await page.getByRole('button', { name: 'Print' }).click();
  const printed = await pdf;
  expect(printed.suggestedFilename()).toMatch(/\.pdf$/);
  expect(
    readFileSync(await printed.path())
      .subarray(0, 4)
      .toString(),
  ).toBe('%PDF');

  const csv = page.waitForEvent('download');
  await page.getByRole('button', { name: 'Export to CSV' }).click();
  const exported = await csv;
  expect(exported.suggestedFilename()).toMatch(/\.csv$/);
  expect(readFileSync(await exported.path(), 'utf8')).toContain('Violent crime');
  noErrors();
});

test('the daily activity report lists a day, each row opening its record', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/reports/daily-activity');
  await expect(page.getByRole('heading', { level: 1, name: 'Daily activity' })).toBeVisible();
  await expect(page.getByRole('heading', { name: /^Incidents approved/ })).toBeVisible();
  await expect(page.getByRole('heading', { name: /^Arrests made/ })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Waiting now' })).toBeVisible();
  await expect(page.getByText(/draft reports? not yet submitted/)).toBeVisible();
  noErrors();
});

test('the analytics page shows its figures with their reports, and the records on its map', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await followMenu(page, 'Analytics');
  await expect(page.getByRole('heading', { level: 1, name: 'Analytics' })).toBeVisible();
  const arrests = page.getByRole('listitem', { name: 'Arrests' });
  await expect(arrests.getByText(/^Prior period: /)).toBeVisible();
  await arrests.getByText('How this is counted').click();
  await expect(arrests.getByText(/^Counts arrests/)).toBeVisible();
  // An open count has no comparison and no report of its own.
  await expect(page.getByRole('listitem', { name: 'Open incidents' }).getByRole('link')).toHaveCount(0);

  // The charts are runs of the standard reports: where the period's offenses happened, drawn on the agency's own beats
  // with the count in each, and the last twelve months.
  const where = page.getByRole('region', { name: 'Where it happened' });
  await expect(where.getByRole('img', { name: /^Offenses by area: Patrol beats, Last 7 days/ })).toBeVisible();
  await expect(where.getByRole('link', { name: 'See the report by area' })).toBeVisible();
  await expect(page.getByRole('heading', { level: 2, name: 'The last 12 months' })).toBeVisible();

  const map = page.getByRole('grid', { name: /Records on the activity map/ });
  await expect(map.locator('[role="row"][data-href]').first()).toBeVisible();
  // The records are drawn over the beats at once, with no map key and no call to anybody.
  await expect(
    page.getByRole('img', { name: /^Drawing of [\d,]+ records?, last 7 days, over Patrol beats$/ }),
  ).toBeVisible();
  await page.getByRole('button', { name: /Window/ }).click();
  await page.getByRole('option', { name: 'Last 90 days' }).click();
  await expect(page).toHaveURL(/window=Last90Days/);

  // A hot spot says how many incidents it held, and choosing it lists them with their links. Without the demo's year of
  // history one square just reaches the minimum, and another test's visitor may take a report out of it: then the page says so.
  // The box pressed stays under the pointer: the page neither goes to its top nor moves as the squares come. The charts
  // above it are waited for first: the test's browser does not hold its place when something above grows.
  await expect(page.getByRole('region', { name: 'The last 12 months' })).not.toHaveAttribute('aria-busy');
  const heat = page.locator('label', { hasText: 'Heat map (hot spots)' });
  await heat.evaluate((label) => label.scrollIntoView({ block: 'center' }));
  const topOf = async (label: Locator) => (await label.boundingBox())?.y ?? Number.NaN;
  const pressed = await topOf(heat);
  const nextSquares = async () => {
    const answer = await page.waitForResponse((r) => r.url().includes('/api/v1/analytics/hot-spots') && r.ok());
    return ((await answer.json()) as { cells: { south: number; west: number; count: number }[] }).cells;
  };
  const first = nextSquares();
  await heat.click();
  let cells = await first;
  await expect(page.getByRole('checkbox', { name: 'Heat map (hot spots)' })).toBeChecked();
  const squares = page.getByRole('button', { name: /in this square: press to list them$/ });
  await expect(squares.or(page.getByText('No hot spots to show')).first()).toBeVisible();
  expect(Math.abs((await topOf(heat)) - pressed)).toBeLessThan(4);
  if ((await squares.count()) > 0) {
    await squares.first().click();
    const square = page.getByRole('region', { name: /^[\d,]+ incidents in the square chosen/ });
    await expect(square.getByRole('link', { name: /^Incident / }).first()).toBeVisible();
  }
  // Counting arrests and citations too only adds: no square goes, and none holds fewer. The answers are compared, then the
  // squares drawn are the last answer's.
  for (const kind of ['Arrests', 'Citations']) {
    const reading = nextSquares();
    await page.locator('label', { hasText: new RegExp(`^${kind}$`) }).click();
    const more = await reading;
    for (const { south, west, count } of cells)
      expect(more.find((c) => c.south === south && c.west === west)?.count ?? 0).toBeGreaterThanOrEqual(count);
    cells = more;
  }
  const [most] = cells;
  if (most) await expect(squares.first()).toHaveAccessibleName(new RegExp(`^${most.count} records? in this square`));
  // On a phone's width too, where the controls above the box stand under the title: unticked and ticked, it stays put.
  const wide = page.viewportSize();
  await page.setViewportSize({ width: 360, height: 740 });
  await heat.evaluate((label) => label.scrollIntoView({ block: 'center' }));
  const narrow = await topOf(heat);
  for (const ticked of [false, true]) {
    await heat.click();
    await expect(page.getByRole('checkbox', { name: 'Heat map (hot spots)' })).toBeChecked({ checked: ticked });
    await expect(page.getByRole('button', { name: /Window/ })).toHaveCount(ticked ? 0 : 1);
    expect(Math.abs((await topOf(heat)) - narrow)).toBeLessThan(4);
  }
  if (wide) await page.setViewportSize(wide);

  await arrests.getByRole('link', { name: 'See the report for arrests' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Arrests by charge' })).toBeVisible();
  await expect(page).toHaveURL(/period=Last7Days/);
  noErrors();
});

test('the analytics page keeps each figure’s and chart’s place while it is read, so the map below stays put', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  // The pathnames of the reads that fill the page above the activity map.
  const above = /^\/api\/v1\/(area-layers|analytics\/summary|reports\/standard\/[^/]+\/run)/;
  const mapTop = () =>
    page
      .getByRole('heading', { level: 2, name: 'Activity map' })
      .evaluate((heading) => heading.getBoundingClientRect().top + window.scrollY);
  // How far the map may move: the demo's own rows are not always as many as a place is given (a young database has no
  // "last year" under its areas). Without the places the map moved about 2,000 px on a laptop and 4,000 px on a phone.
  for (const { width, height, within } of [
    { width: 1280, height: 800, within: 80 },
    { width: 390, height: 844, within: 250 },
  ]) {
    await page.setViewportSize({ width, height });
    let answer = () => {};
    const slow = new Promise<void>((resolve) => (answer = resolve));
    await page.route(
      (url) => above.test(url.pathname),
      async (route) => {
        await slow;
        await route.continue();
      },
    );
    await page.goto('/app/analytics');
    await expect(page.getByText('Counting…').first()).toBeAttached();
    const held = await mapTop();
    answer();
    await expect(page.getByRole('region', { name: 'Where it happened' })).toBeVisible();
    await expect(page.getByRole('listitem', { name: 'Arrests' }).getByText(/^Prior period: /)).toBeVisible();
    const year = page.getByRole('region', { name: 'The last 12 months' });
    await expect(year).not.toHaveAttribute('aria-busy');
    await expect(year.getByRole('figure', { name: /Open cases by age/ })).toBeVisible();
    expect(Math.abs((await mapTop()) - held)).toBeLessThan(within);
    await page.unrouteAll({ behavior: 'wait' });
  }
  noErrors();
});

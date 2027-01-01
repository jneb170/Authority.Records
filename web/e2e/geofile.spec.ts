// The agency's beats and districts (roadmap 1.12 PR 9): an administrator loads a draft, sees what it holds and what was left out, and deletes it;
// a visitor looks a beat up; and a report counts by beat. No test puts a draft in force: that cannot be undone, and would change the beats of
// every report after it.
import { expect, test } from './test';
import { signInAsAdmin, signInAsVisitor, watchForErrors } from './helpers';

const square = (west: number, south: number) => [
  [
    [west, south],
    [west + 0.02, south],
    [west + 0.02, south + 0.02],
    [west, south + 0.02],
    [west, south],
  ],
];
const feature = (beat: string | null, coordinates: number[][][]) => ({
  type: 'Feature',
  properties: { OBJECTID: 1, BEAT_NO: beat },
  geometry: { type: 'Polygon', coordinates },
});

test('an administrator loads boundaries as a draft, sees what was left out, and deletes it', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  await page.goto('/app/admin/areas');
  await page.getByRole('row', { name: /Patrol beats/ }).click();
  await expect(page.getByRole('heading', { level: 2, name: /^In force since/ })).toBeVisible();

  await page.getByRole('button', { name: 'Load boundaries' }).click();
  const dialog = page.getByRole('dialog');
  const file = {
    type: 'FeatureCollection',
    features: [
      feature('901', square(-96.72, 33.01)),
      feature('902', square(-96.7, 33.01)),
      // Its ring is not closed.
      feature(
        '903',
        square(-96.68, 33.01).map((ring) => ring.slice(0, 4)),
      ),
    ],
  };
  await dialog.locator('input[type="file"]').setInputFiles({
    name: 'e2e-beats.geojson',
    mimeType: 'application/geo+json',
    buffer: Buffer.from(JSON.stringify(file)),
  });
  await expect(dialog.getByRole('button', { name: /BEAT_NO \(901, 902, 903\)/ })).toBeVisible();
  // Far ahead, so that a draft left behind by a failure would touch nothing.
  await dialog.getByLabel(/First day they apply/).fill('2050-01-01');
  await dialog.getByRole('button', { name: 'Load as a draft' }).click();

  await expect(page.getByText('Loaded as a draft')).toBeVisible();
  const heading = page.getByRole('heading', { level: 2, name: 'Draft, from Jan 1, 2050' });
  await expect(heading).toBeVisible();
  await expect(heading).toBeFocused();
  await expect(page.getByText('1 shape of the file was left out')).toBeVisible();
  await expect(page.getByRole('list', { name: 'What was left out' })).toContainText('Feature 3');
  await expect(page.getByRole('img', { name: /Drawing of 2 areas/ })).toBeVisible();
  await expect(page.getByText(/new 901, 902; no longer there/)).toBeVisible();

  await page.getByRole('button', { name: 'Delete draft' }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Delete draft' }).click();
  await expect(page.getByText('The draft was deleted')).toBeVisible();
  await expect(page.getByRole('heading', { level: 2, name: /^In force since/ })).toBeVisible();
  noErrors();
});

test('a visitor looks a beat up and changes nothing', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/admin/areas');
  await page.getByRole('row', { name: /Patrol beats/ }).click();
  const beat = page.getByRole('list', { name: 'Areas' }).getByRole('button', { name: /^11/ });
  await beat.click();
  await expect(beat).toHaveAttribute('aria-pressed', 'true');
  await expect(page.getByRole('button', { name: 'Load boundaries' })).toHaveCount(0);
  noErrors();
});

test('a report counts by beat, and only the beats chosen', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  // The last 28 days, not the year to date, which holds next to none of the demo's seeded reports in the first days of a year.
  await page.goto('/app/reports/standard/offenses-by-period-and-area?period=Last28Days');
  const filters = page.getByRole('form', { name: 'Report filters' });
  await filters.getByRole('button', { name: /Rows/ }).click();
  await page.getByRole('option', { name: 'Patrol beats' }).click();
  await filters.getByRole('button', { name: /^Areas|Areas$/ }).click();
  await page.getByRole('option', { name: 'Patrol beats' }).click();
  await filters.getByRole('checkbox', { name: /^12/ }).check({ force: true });
  await filters.getByRole('button', { name: 'Run report' }).click();
  await expect(page).toHaveURL(/layer=/);
  const table = page.getByRole('table').first();
  await expect(table.getByRole('row', { name: /^(Beat )?12/ })).toBeVisible();
  await expect(table.getByRole('row', { name: /^(Beat )?21/ })).toHaveCount(0);
  noErrors();
});

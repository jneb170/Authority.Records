import { signInAsVisitor, watchForErrors } from './helpers';
import { expect, test } from './test';

// A card's title (the name or the record number) shares its first line with the badges. Long badges must wrap rather
// than take the line, which left a name one letter wide on a phone.

// About eight characters of the card title's type.
const LEAST_TITLE_PX = 96;

const lists = ['arrests', 'incidents', 'citations', 'names', 'vehicles', 'warrants', 'protection-orders'];

for (const width of [320, 390, 430])
  test(`a list card's title keeps its width beside long badges at ${width} px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 844 });
    const noErrors = watchForErrors(page);
    // Every arrest gets every badge the list can show, whatever the seeded records are missing.
    await page.route(/\/api\/v1\/arrests\/search$/, async (route) => {
      const response = await route.fetch();
      const body = (await response.json()) as { items: object[] };
      await route.fulfill({
        response,
        json: { ...body, items: body.items.map((a) => ({ ...a, stopDataMissing: true, trackingMissing: true })) },
      });
    });
    await signInAsVisitor(page);
    for (const list of lists) {
      await page.goto(`/app/${list}`);
      // A record's row is a link; the row that says "Loading…" is not.
      const titles = page.locator('[data-layout="cards"] [role="row"][data-href] [role="rowheader"]');
      await expect(titles.first()).toBeVisible();
      if (list === 'arrests') // In a row, since a filter has the same words.
        await expect(
          page.locator('[data-layout="cards"] [role="row"][data-href]').getByText('Tracking number missing').first(),
        ).toBeVisible();
      const widths = await titles.evaluateAll((cells) => cells.map((c) => c.getBoundingClientRect().width));
      expect(Math.min(...widths), `${list} at ${width} px`).toBeGreaterThanOrEqual(LEAST_TITLE_PX);
    }
    noErrors();
  });

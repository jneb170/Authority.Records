// Organizations in the name index (roadmap 1.13 PR 5a): the menu entry, a new organization with its type first and its
// premises, the duplicate prompt for the seeded pharmacy, the type on the profile, and classifying one whose type is not
// recorded.
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { focusInView, signInAsVisitor, watchForErrors } from './helpers';

/** The headers an unsafe /api/v1 request needs: the antiforgery token for the signed-in user. */
async function antiforgery(page: Page): Promise<Record<string, string>> {
  const token = (await (await page.request.get('/api/v1/auth/antiforgery')).json()) as {
    headerName: string;
    requestToken: string;
  };
  return { [token.headerName]: token.requestToken };
}

/** Letters only, so no other name in the demo matches it. */
const unique = (prefix: string) => `${prefix}${`${Date.now()}`.replace(/\d/g, (d) => 'abcdefghij'[Number(d)] ?? 'z')}`;

test('a new organization asks its type first, its premises find the seeded pharmacy, and its type shows on the profile', async ({
  page,
}) => {
  // The strong match on create is a 409 the screen shows as the review.
  const noErrors = watchForErrors(page, [409]);
  await signInAsVisitor(page);
  await page
    .getByRole('navigation', { name: 'Primary' })
    .getByRole('link', { name: 'Organizations', exact: true })
    .click();
  await expect(page.getByRole('heading', { level: 1, name: 'Organizations' })).toBeVisible();
  await expect(page.locator('[role="row"][data-href]').filter({ hasText: 'Walgreens' }).first()).toBeVisible();

  await page.getByRole('link', { name: /New name/ }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'New name' })).toBeVisible();
  // The list was of organizations, so the new name starts as one, its type first.
  await page.getByRole('button', { name: /Organization type/ }).click();
  await page.getByRole('option', { name: 'Business', exact: true }).click();
  await page.getByRole('textbox', { name: /Organization name/ }).fill('Walgreen Co.');

  const premises = page.getByRole('combobox', { name: 'Premises' });
  await focusInView(premises);
  await page.keyboard.type('2300');
  await page.getByRole('option').filter({ hasText: 'Walgreens' }).first().click();

  // "Walgreen Co." at the premises of "Walgreens": a strong match, to confirm before creating (D9).
  const panel = page.getByRole('region', { name: 'Possible matches already in the index' });
  await expect(panel.getByRole('link', { name: /Walgreens/ }).first()).toBeVisible();
  await page.getByRole('button', { name: /Create name/ }).click();
  await expect(page.getByRole('heading', { name: 'Possible duplicate: check before creating' })).toBeVisible();

  // Another name at other premises is created (the screen capitalises it), and its profile shows the type.
  const name = unique('Zyx Hardware ');
  await page.getByRole('textbox', { name: /Organization name/ }).fill(name);
  await page.getByRole('button', { name: 'Clear the premises' }).click();
  await page.getByRole('button', { name: /Create name/ }).click();
  await expect(page.getByRole('heading', { level: 1, name: new RegExp(`^${name}`, 'i') })).toBeVisible();
  const card = page.getByRole('region', { name: 'Type and closed date' });
  await expect(card.getByText('Business', { exact: true })).toBeVisible();
  await expect(card.getByText('Still operating')).toBeVisible();
  noErrors();
});

test('an organization whose type is not recorded is listed with its suggestion and classified', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  // An organization of the test's own, first by name, so it is on the first page.
  const name = unique('Aaa Savings Bank ');
  const response = await page.request.post('/api/v1/names', {
    headers: await antiforgery(page),
    data: { nameType: 'Business', lastOrBusinessName: name },
  });
  expect(response.status(), await response.text()).toBe(201);

  await page.goto('/app/names?type=Business&org=none');
  await expect(page.getByRole('heading', { level: 1, name: 'Organizations' })).toBeVisible();
  const row = page.locator('[role="row"][data-href]').filter({ hasText: name });
  await expect(row).toContainText('Financial institution');

  await page.getByRole('link', { name: 'Classify organizations' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Classify organizations' })).toBeVisible();
  const list = page.getByRole('list', { name: 'Organizations to classify' });
  await expect(list.getByRole('button', { name: new RegExp(`Type of ${name}$`) })).toContainText(
    'Financial institution',
  );
  await list.getByRole('button', { name: `Save the type of ${name}` }).click();
  await expect(page.getByText('1 organization classified.')).toBeVisible();
  await expect(list.getByRole('button', { name: new RegExp(`Type of ${name}$`) })).toHaveCount(0);
  noErrors();
});

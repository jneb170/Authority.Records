import { expect, test } from '@playwright/test';
import { signInAsVisitor, watchForErrors } from './helpers';

// The demo agency's six synthetic orders (Modules.Records.UI/Demo/DemoProtectionOrders.cs), one of each kind a reader
// meets: in effect and served, expiring soon, not served, terminated, past its stated expiry, and no period stated.

test('filter the orders by status, open one, and find it on the restrained person’s profile', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page
    .getByRole('navigation', { name: 'Primary' })
    .getByRole('link', { name: 'Protection orders', exact: true })
    .click();
  await expect(page.getByRole('heading', { level: 1, name: 'Protection orders' })).toBeVisible();
  const rows = page.locator('[role="row"][data-href]');
  await expect(rows.first()).toBeVisible();

  // The status filter is the server's, on the agency's today, and lives in the URL.
  // A React Aria select's button reads its value, then its label ("Any status Status").
  const filters = page.getByRole('search', { name: 'Filter protection orders' });
  await filters.getByRole('button', { name: /Status$/ }).click();
  await page.getByRole('option', { name: 'Terminated', exact: true }).click();
  await filters.getByRole('button', { name: 'Search', exact: true }).click();
  await expect(page).toHaveURL(/status=Terminated/);
  await expect(rows.first()).toContainText('Terminated');

  // The order page puts what the agency's records say first.
  await rows.first().click();
  await expect(page.getByRole('heading', { level: 1, name: /^Protection order #\d+$/ })).toBeVisible();
  await expect(page.getByText(/No longer in effect/)).toBeVisible();
  const parties = page.getByRole('region', { name: 'Parties' });
  await expect(parties).toContainText('Restrained person');

  // The restrained person's name profile lists the order in its section.
  const heading = await page.getByRole('heading', { level: 1 }).textContent();
  const number = /#(\d+)/.exec(heading ?? '')?.[1];
  await parties.getByRole('link').first().click();
  const section = page.getByRole('region', { name: 'Protection orders' });
  await expect(section).toBeVisible();
  await expect(section.getByRole('link', { name: `Order #${number}` })).toBeVisible();

  await page.goBack();
  await expect(page.getByRole('heading', { level: 1, name: `Protection order #${number}` })).toBeVisible();
  noErrors();
});

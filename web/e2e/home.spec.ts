// The home page (features/home): the area tiles, the report review queues, the user's own recent work and the work
// waiting for the user. The classic home's counts, activity feed and map are dropped by decision
// (Documents/specs/web-home.md).
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

test('the home page welcomes the user, offers each area, and has no classic-only counts, feed or map', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const lists: string[] = [];
  page.on('request', (r) => {
    const path = new URL(r.url()).pathname;
    if (/^\/api\/v1\/(incidents|arrests|citations|names)(\/search)?$/.test(path)) lists.push(`${r.method()} ${path}`);
  });
  const nav = page.getByRole('navigation', { name: 'Primary' });
  const homeNavLink = nav.getByRole('link', { name: 'Home' });
  await homeNavLink.click();
  await expect(page.getByRole('heading', { level: 1, name: 'Home' })).toBeVisible();
  await expect(homeNavLink).toHaveAttribute('aria-current', 'page');
  await expect(page.getByRole('heading', { level: 2, name: 'Recent activity' })).toHaveCount(0);
  // No record list is read: a list read is audited as naming the records on its page.
  expect(lists).toEqual([]);
  await expect(page.getByText(/Welcome back,/)).toBeVisible();

  for (const area of ['Incidents', 'Arrests', 'Citations', 'Names'])
    await expect(page.getByRole('heading', { level: 3, name: area })).toBeVisible();
  await page.getByRole('link', { name: 'View all names' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Names' })).toBeVisible();
  // Home uses exact matching, so another screen does not keep Home marked current.
  await expect(nav.getByRole('link', { name: 'Names', exact: true })).toHaveAttribute('aria-current', 'page');
  await expect(homeNavLink).not.toHaveAttribute('aria-current', 'page');
  await page.goBack();
  await expect(homeNavLink).toHaveAttribute('aria-current', 'page');

  for (const title of ['Current records', 'Recent activity', 'Activity map'])
    await expect(page.getByRole('heading', { level: 2, name: title })).toHaveCount(0);
  await expect(page.getByRole('link', { name: /classic home page/ })).toHaveCount(0);
  noErrors();
});

test('"My recent work" lists the visitor’s own draft, never anyone else’s, and opens it', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const anti = (await (await page.request.get('/api/v1/auth/antiforgery')).json()) as {
    headerName: string;
    requestToken: string;
  };
  const description = `Home recent work ${Date.now()}`;
  const created = await page.request.post('/api/v1/incidents', {
    headers: { [anti.headerName]: anti.requestToken },
    data: { description },
  });
  expect(created.status(), await created.text()).toBe(201);
  const { id } = (await created.json()) as { id: string };

  await page.getByRole('navigation', { name: 'Primary' }).getByRole('link', { name: 'Home' }).click();
  const block = page.getByRole('region', { name: 'My recent work' });
  const drafts = block.getByRole('grid', { name: 'My drafts' });
  await expect(drafts).toBeVisible();
  // A new visitor's drafts are theirs alone: the seeded agency's records are never listed in their place.
  await expect(drafts.locator('[role="row"][data-href]')).toHaveCount(1);
  const row = drafts.getByRole('row').filter({ hasText: description });
  await expect(row).toHaveAttribute('data-href', `/app/incidents/${id}`);
  await row.click();
  await expect(page).toHaveURL(new RegExp(`/app/incidents/${id}`));
  noErrors();
});

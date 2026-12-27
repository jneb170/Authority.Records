// The home page (features/home): what is waiting for the user, the agency's numbers, the ways to start a record, the
// report review queues and the user's own recent work, in the order of the user's work. The classic home's activity feed
// and map stay dropped by decision (Documents/specs/web-home.md).
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

test('the home page welcomes the user, shows the work waiting, the numbers and the ways to start, and reads no record list', async ({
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
  await expect(page.getByText(/Welcome back,/)).toBeVisible();

  // A visitor supervises: the queues lead the page, then the numbers, then the ways to start.
  const waiting = page.getByRole('region', { name: 'Waiting for you' });
  // The demo's case queues always hold a case; the card gathers them, each a link to its tab of the Cases screen.
  await expect(waiting.getByRole('link', { name: 'Cases waiting' })).toBeVisible();

  // The numbers are the reports' own. On a new database they are refused until the figures are first built, which the
  // page says in words: then Refresh until they are there.
  const numbers = page.getByRole('region', { name: 'The agency’s numbers' });
  await expect(numbers).toBeVisible();
  await expect(async () => {
    if (await numbers.getByText(/being prepared for the first time/).isVisible())
      await numbers.getByRole('button', { name: 'Refresh the numbers' }).click();
    await expect(numbers.getByRole('heading', { level: 3, name: 'Incidents entered' })).toBeVisible({ timeout: 2000 });
  }).toPass({ timeout: 90_000, intervals: [3000] });
  await expect(numbers.getByText('Offenses by month')).toBeVisible();
  await expect(numbers.getByText('Most reported offenses')).toBeVisible();
  await expect(numbers.getByText('Counts include only the records you may open.')).toBeVisible();

  const sections = await page.getByRole('main').getByRole('heading', { level: 2 }).allInnerTexts();
  const at = (title: string) => sections.indexOf(title);
  expect(at('Waiting for you')).toBeGreaterThanOrEqual(0);
  expect(at('Waiting for you')).toBeLessThan(at('The agency’s numbers'));
  expect(at('The agency’s numbers')).toBeLessThan(at('Start'));

  // No record list is read: a list read is audited as naming the records on its page.
  expect(lists).toEqual([]);

  await waiting.getByRole('link', { name: /to screen$/ }).click();
  await expect(page).toHaveURL(/\/app\/cases\?queue=screening$/);
  await expect(page.getByRole('heading', { level: 1, name: 'Cases' })).toBeVisible();
  // Home uses exact matching, so another screen does not keep Home marked current.
  await expect(nav.getByRole('link', { name: 'Cases', exact: true })).toHaveAttribute('aria-current', 'page');
  await expect(homeNavLink).not.toHaveAttribute('aria-current', 'page');
  await page.goBack();
  await expect(homeNavLink).toHaveAttribute('aria-current', 'page');

  await page.getByRole('link', { name: 'New citation' }).click();
  await expect(page).toHaveURL(/\/app\/citations\/new$/);
  await page.goBack();

  for (const title of ['Current records', 'Recent activity', 'Activity map'])
    await expect(page.getByRole('heading', { level: 2, name: title })).toHaveCount(0);
  await expect(page.getByRole('link', { name: /classic home page/ })).toHaveCount(0);
  noErrors();
});

// Not a count of rows: past the demo's hourly cap of new visitor accounts, sign-ins share one account, whose drafts from
// other specs are its own work too (the run-demo skill).
test('"My recent work" lists the draft the visitor just started, and opens it', async ({ page }) => {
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
  const row = drafts.getByRole('row').filter({ hasText: description });
  await expect(row).toHaveAttribute('data-href', `/app/incidents/${id}`);
  await row.click();
  await expect(page).toHaveURL(new RegExp(`/app/incidents/${id}`));
  noErrors();
});

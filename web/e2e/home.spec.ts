// The home page (features/home): what is waiting for the user by the job they do, the ways to start a record, the agency's
// numbers, the user's notifications (roadmap 4.4) and their own recent work.
// The classic home's activity feed and map stay dropped by decision (Documents/specs/web-home.md).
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

  // A visitor supervises patrol and investigations: their notifications and those two kinds of work lead the page, then
  // the ways to start a record, and three of the agency's numbers at the foot.
  const waiting = page.getByRole('region', { name: 'Waiting for you' });
  // The demo's case queues always hold a case: the daily ones are a card each, a link to its tab of the Cases screen.
  await expect(waiting.getByRole('link', { name: 'Cases to screen' })).toBeVisible();
  await expect(waiting.getByRole('list', { name: 'Cases' })).toBeVisible();
  // The records unit's queues are not this job's, though the role may open them: no card, and none of them is read.
  await expect(waiting.getByRole('list', { name: 'Records' })).toHaveCount(0);
  await expect(waiting.getByRole('link', { name: 'Possible duplicate names' })).toHaveCount(0);

  // The numbers are the reports' own. On a new database they are refused until the figures are first built, which the
  // page says in words: then Refresh until they are there.
  const numbers = page.getByRole('region', { name: 'The agency’s numbers' });
  await expect(numbers).toBeVisible();
  await expect(async () => {
    if (await numbers.getByText(/being prepared for the first time/).isVisible())
      await numbers.getByRole('button', { name: 'Refresh the numbers' }).click();
    await expect(numbers.getByRole('heading', { level: 3, name: 'Violent offenses' })).toBeVisible({ timeout: 2000 });
  }).toPass({ timeout: 90_000, intervals: [3000] });
  // Three counts for a supervisor: the charts are the Analytics page's, and command staff's home.
  await expect(numbers.getByRole('heading', { level: 3 })).toHaveCount(3);
  await expect(numbers.getByText('Offenses by month')).toHaveCount(0);
  await expect(numbers.getByText('Counts include only the records you may open.')).toBeVisible();

  const sections = await page.getByRole('main').getByRole('heading', { level: 2 }).allInnerTexts();
  const at = (title: string) => sections.indexOf(title);
  expect(at('Notifications')).toBeGreaterThanOrEqual(0);
  expect(at('Notifications')).toBeLessThan(at('Waiting for you'));
  expect(at('Waiting for you')).toBeLessThan(at('Start'));
  expect(at('Start')).toBeLessThan(at('The agency’s numbers'));

  // No record list is read: a list read is audited as naming the records on its page.
  expect(lists).toEqual([]);

  await waiting.getByRole('link', { name: 'Cases to screen' }).click();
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

  // One press at the foot shows the other queues the visitor may work, for this visit: only then are they read.
  const other = page.getByRole('region', { name: 'Other work you can do' });
  await expect(other).toContainText('You can also work the records queues.');
  await other.getByRole('button', { name: 'Show them' }).click();
  await expect(waiting.getByRole('list', { name: 'Records' })).toBeVisible();
  await expect(other.getByRole('button', { name: 'Hide them' })).toHaveAttribute('aria-expanded', 'true');

  for (const title of ['Current records', 'Recent activity', 'Activity map', 'Reports needing you'])
    await expect(page.getByRole('heading', { level: 2, name: title })).toHaveCount(0);
  await expect(page.getByRole('link', { name: /classic home page/ })).toHaveCount(0);
  noErrors();
});

// A new visitor starts with two (DemoNotices).
test('a notification leads to its record and is then gone', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const homeLink = page.getByRole('navigation', { name: 'Primary' }).getByRole('link', { name: 'Home' });
  await homeLink.click();

  const notices = page.getByRole('region', { name: 'Notifications' });
  await expect(notices.getByRole('listitem')).toHaveCount(2);
  const back = notices.getByRole('link', { name: /^Report 26-004593 you returned was sent in again by / });
  await back.click();
  await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}$/);
  await expect(page.getByRole('heading', { level: 1 })).toContainText('26-004593');
  await homeLink.click();
  await expect(notices.getByRole('listitem')).toHaveCount(1);
  await expect(back).toHaveCount(0);

  // The line goes before the server has answered, and a reload would cut the request off.
  const cleared = page.waitForResponse((r) => r.request().method() === 'DELETE' && r.url().includes('/me/notices/'));
  await notices.getByRole('button', { name: /^Clear: The task you gave on case/ }).click();
  await expect(notices.getByText('Nothing new.')).toBeVisible();
  await expect(notices.getByRole('heading', { name: 'Notifications' })).toBeFocused();

  expect((await cleared).ok()).toBe(true);
  await page.reload();
  await expect(notices.getByText('Nothing new.')).toBeVisible();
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

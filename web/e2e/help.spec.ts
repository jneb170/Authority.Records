// Help (roadmap 1.6, control SA-5): a first page of task titles, the person's own work first, and a page for each task.
// In the menu for anybody signed in. The text itself is checked by the unit tests of web/src/features/help.
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

const menuHelp = (page: Page) => page.getByRole('navigation', { name: 'Primary' }).getByRole('link', { name: 'Help' });
/** The tasks that are not the person's work, folded behind one line. */
const otherHelp = (page: Page) =>
  page.locator('details').filter({ has: page.locator('summary', { hasText: 'Other help' }) });

test('Help offers the tasks of the screen it was opened from, then the person’s work, and a title opens its task', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page); // a supervisor, on the incident list
  await menuHelp(page).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Help' })).toBeVisible();

  // The screen the visitor came from, first.
  const from = page.getByRole('region', { name: /^On Incidents/ });
  await expect(from.getByRole('link', { name: 'Start an incident report' })).toBeVisible();

  // A supervisor's work reaches reviewing, cases and evidence; an administrator's tasks are one step away.
  const work = page.getByRole('region', { name: 'Your work' });
  await expect(work.getByRole('heading', { level: 3, name: 'Cases and evidence' })).toBeVisible();
  await expect(work.getByRole('link', { name: 'Screen and assign new cases' })).toBeVisible();
  await expect(work.getByRole('link', { name: 'Add a user' })).toHaveCount(0);
  await expect(otherHelp(page)).not.toHaveAttribute('open');

  await work.getByRole('link', { name: 'Approve or return a report' }).click();
  await expect(page).toHaveURL(/\/app\/help\/supervisor-review-a-report$/);
  await expect(page.getByRole('heading', { level: 1, name: 'Approve or return a report' })).toBeVisible();
  await expect(page.getByRole('listitem').filter({ hasText: 'Return to author' })).toBeVisible();
  // Its picture, in the theme of the page: only that one is shown, and it has loaded.
  const picture = page.getByRole('img', { name: /^The Supervisor review box/ });
  await expect(picture).toHaveCount(1);
  await picture.scrollIntoViewIfNeeded();
  await expect.poll(() => picture.evaluate((img: HTMLImageElement) => img.naturalWidth)).toBeGreaterThan(0);
  // Beside it, the other tasks of its topic, this one marked as the page.
  const beside = page.getByRole('navigation', { name: 'Incident reports' });
  await expect(beside.getByRole('link', { name: 'Approve or return a report' })).toHaveAttribute(
    'aria-current',
    'page',
  );

  // Straight to the screen the task starts from, and the page's own way back.
  await page.getByRole('link', { name: 'Open Incidents' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Incidents' })).toBeVisible();
  await page.goBack();
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Help' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Help' })).toBeVisible();
  noErrors();
});

test('a patrol officer finds other people’s work one step away, and any task by a word', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page, 'Patrol officer');
  // Opened by its address: no screen came before it, so none is offered first.
  await page.goto('/app/help');
  await expect(page.getByRole('heading', { level: 1, name: 'Help' })).toBeVisible();
  await expect(page.getByRole('region', { name: /^On / })).toHaveCount(0);

  const work = page.getByRole('region', { name: 'Your work' });
  await expect(work.getByRole('link', { name: 'Start an incident report' })).toBeVisible();
  await expect(work.getByRole('link', { name: 'Approve or return a report' })).toHaveCount(0);
  await otherHelp(page).locator('summary').click();
  await expect(otherHelp(page).getByRole('link', { name: 'Approve or return a report' })).toBeVisible();

  const search = page.getByRole('searchbox', { name: 'Search help' });
  await search.fill('ticket');
  const results = page.getByRole('region', { name: 'Search results' });
  await expect(results.getByRole('link').first()).toHaveText('Write a citation');
  await expect(page.getByRole('region', { name: 'Your work' })).toHaveCount(0);
  await search.fill('zebra');
  await expect(page.getByRole('status').filter({ hasText: 'Nothing in Help has those words' })).toBeVisible();

  await search.fill('ticket');
  await results.getByRole('link', { name: 'Write a citation' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Write a citation' })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Open Citations' })).toBeVisible();
  noErrors();
});

test('an address of the one-page Help leads to its task, and an address with no task says so', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/help#officer-write-a-citation');
  await expect(page).toHaveURL(/\/app\/help\/officer-write-a-citation$/);
  await expect(page.getByRole('heading', { level: 1, name: 'Write a citation' })).toBeVisible();

  await page.goto('/app/help/officer-nothing');
  await expect(page.getByRole('heading', { level: 1, name: 'No such Help page' })).toBeVisible();
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Help' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Help' })).toBeVisible();
  noErrors();
});

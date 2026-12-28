// Settings by role and the starting screen (roadmap 3.11 PR 11, D20 to D22): the administrator gives the role of the demo's
// visitors a starting screen, a visitor who signs in starts there and may choose their own, and a page asked for still opens.
// The same with a Home setting: the records queues join the visitors' home page, until one of them chooses otherwise.
// Then the order of the roles, by the buttons and by keyboard. What a test changes for the agency it puts back.
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { signInAsAdmin, watchForErrors } from './helpers';

/** The role every demo visitor holds. */
const visitors = 'Patrol supervisor';

const byRole = (page: Page, setting = 'Starting screen') =>
  page.getByRole('list', { name: `${setting} by role`, exact: true });
const h1 = (page: Page, name: string) => page.getByRole('heading', { level: 1, name, exact: true });

async function openSettingsByRole(page: Page) {
  await page.goto('/app/admin/roles/settings');
  await expect(byRole(page)).toBeVisible();
}

async function give(page: Page, role: string, value: string, setting = 'Starting screen') {
  // The roles with nothing of their own are one line of the list until they are asked for.
  const change = byRole(page, setting).getByRole('button', { name: `Change for ${role}`, exact: true });
  if ((await change.count()) === 0)
    await page.getByRole('button', { name: new RegExp(`^Show all roles ?: ${setting}$`) }).click();
  await expect(change).toBeVisible();
  await change.click();
  const dialog = page.getByRole('dialog', { name: `${setting} for ${role}` });
  await dialog.getByRole('button', { name: /Value/ }).click();
  await page.getByRole('option', { name: value, exact: true }).click();
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(dialog).toBeHidden();
}

async function exploreTheDemo(page: Page, from = '/account/login') {
  await page.goto(from);
  await page.getByRole('button', { name: 'Explore the live demo' }).click();
}

test('a role’s people start on the screen it was given, unless they choose their own or ask for a page', async ({
  page,
  browser,
}) => {
  test.setTimeout(120_000);
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  // From the roles, whose list links here.
  await page.goto('/app/admin/roles');
  await page.getByRole('main').getByRole('link', { name: 'Settings by role' }).click();
  await expect(h1(page, 'Settings by role')).toBeVisible();
  // As the demo comes: the dispatchers start on the search.
  await expect(byRole(page).getByRole('listitem').filter({ hasText: 'Dispatcher' })).toContainText('Search');

  await give(page, visitors, 'Search');
  await expect(page.getByText(`Starting screen for ${visitors}: Search.`)).toBeVisible();
  try {
    const context = await browser.newContext();
    const visitor = await context.newPage();
    const visitorHasNoErrors = watchForErrors(visitor);
    await exploreTheDemo(visitor);
    await expect(h1(visitor, 'Search')).toBeVisible();
    expect(new URL(visitor.url()).pathname).toBe('/app/search');
    // Home stays where the menu says it is.
    await visitor.getByRole('navigation', { name: 'Primary' }).getByRole('link', { name: 'Home' }).click();
    await expect(h1(visitor, 'Home')).toBeVisible();

    await visitor.goto('/app/settings');
    const start = visitor.getByRole('button', { name: /Start on/ });
    await expect(start).toContainText('What my agency gives me: Search');
    // Past the demo's hourly cap of visitor accounts, sign-ins share one, which keeps nothing (the run-demo skill).
    if (await start.isEnabled()) {
      await start.click();
      await visitor.getByRole('option', { name: 'First list you can read (Incidents)' }).click();
      await expect(visitor.getByText('Your starting screen is saved.')).toBeVisible();
      await visitor.goto('/app/start');
      await expect(h1(visitor, 'Incidents')).toBeVisible();
    }
    visitorHasNoErrors();
    await context.close();

    const other = await browser.newContext();
    const asked = await other.newPage();
    await exploreTheDemo(asked, `/account/login?returnUrl=${encodeURIComponent('/app/names')}`);
    await expect(h1(asked, 'Names')).toBeVisible();
    await other.close();
  } finally {
    await give(page, visitors, 'The same as everyone');
  }
  await expect(page.getByText(`Starting screen: ${visitors} has the same as everyone again.`)).toBeVisible();
  noErrors();
});

test('a role’s people get the home page it was given, unless they choose their own', async ({ page, browser }) => {
  test.setTimeout(120_000);
  const setting = 'Home page: records queues';
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  await openSettingsByRole(page);
  await give(page, visitors, 'Shown', setting);
  await expect(page.getByText(`${setting} for ${visitors}: Shown.`)).toBeVisible();
  try {
    const context = await browser.newContext();
    const visitor = await context.newPage();
    const visitorHasNoErrors = watchForErrors(visitor);
    await exploreTheDemo(visitor);
    await expect(h1(visitor, 'Home')).toBeVisible();
    const waiting = visitor.getByRole('region', { name: 'Waiting for you' });
    await expect(waiting.getByRole('list', { name: 'Records' })).toBeVisible();
    await expect(waiting.getByRole('list', { name: 'Review' })).toBeVisible();
    // Nothing the visitor may work is left out now, so the line at the foot is gone.
    const other = visitor.getByRole('region', { name: 'Other work you can do' });
    await expect(other).toHaveCount(0);

    await visitor.goto('/app/settings');
    const choice = visitor.getByRole('button', { name: /Records queues/ });
    await expect(choice).toContainText('What my agency gives me: Shown');
    // Past the demo's hourly cap of visitor accounts, sign-ins share one, which keeps nothing (the run-demo skill).
    if (await choice.isEnabled()) {
      await choice.click();
      await visitor.getByRole('option', { name: 'Not shown', exact: true }).click();
      // Saved, not only chosen: opening another page would cut the request off.
      await expect(visitor.getByText('Your home page is saved.')).toBeVisible();
      await visitor.goto('/app/');
      await expect(waiting.getByRole('list', { name: 'Review' })).toBeVisible();
      await expect(waiting.getByRole('list', { name: 'Records' })).toHaveCount(0);
      await expect(other).toContainText('You can also work the records queues.');
    }
    visitorHasNoErrors();
    await context.close();
  } finally {
    await give(page, visitors, 'The same as everyone', setting);
  }
  noErrors();
});

test('the roles are put in another order by the buttons and by keyboard, and back in the standard one', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  await openSettingsByRole(page);
  const rows = page.getByRole('grid', { name: 'Roles, the highest first' }).getByRole('row');
  const names = async () => (await rows.allInnerTexts()).map((t) => t.replace(/^\d+\s*/, '').trim());
  const before = await names();
  const [first, second, third, fourth] = before as [string, string, string, string];

  await page.getByRole('button', { name: `Move ${second} up`, exact: true }).click();
  await expect(rows.first()).toContainText(second);
  await expect(page.getByRole('button', { name: `Move ${second} down`, exact: true })).toBeFocused();
  await page.getByRole('button', { name: 'Discard' }).click();
  await expect(rows.first()).toContainText(first);

  // By keyboard alone: into the list, down to the third role and onto its handle; Enter picks it up, the arrows choose the
  // place, and Enter drops it there. Discard gave the focus to the section's heading.
  await expect(page.getByRole('heading', { name: 'Order of the roles' })).toBeFocused();
  for (const key of ['Tab', 'Home', 'ArrowDown', 'ArrowDown', 'Tab']) await page.keyboard.press(key);
  await expect(page.getByRole('button', { name: `Drag ${third}` })).toBeFocused();
  // The list takes the arrows from the first frame after the pick-up, so each key waits for the place the one before it
  // chose: on a slow machine an arrow pressed sooner is lost.
  const place = (above: string, below: string) =>
    expect(page.getByRole('button', { name: `Insert between ${above} and ${below}`, exact: true })).toBeFocused();
  await page.keyboard.press('Enter');
  await place(third, fourth);
  await page.keyboard.press('ArrowUp');
  await place(second, third);
  await page.keyboard.press('ArrowUp');
  await place(first, second);
  await page.keyboard.press('Enter');
  await expect.poll(async () => (await names()).indexOf(third)).toBe(1);

  await page.getByRole('button', { name: 'Save the order' }).click();
  await expect(page.getByText('The order of the roles is saved.')).toBeVisible();
  await page.reload();
  await expect.poll(async () => (await names()).indexOf(third)).toBe(1);
  await page.getByRole('button', { name: 'Use the standard order' }).click();
  await expect(page.getByText('The roles are in their standard order again.')).toBeVisible();
  expect(await names()).toEqual(before);
  noErrors();
});

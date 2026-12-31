// Who holds which role, for how long (roadmap 1.3R PR 7, R11), as the administrator changes it on the person's page and as the person
// meets it: a role made from a copy and given for some days opens its part of the menu at their next sign-in, a module limited to a unit
// closes it to whoever is not in the unit and opens it to its members without a restart (the item's own acceptance test, R28, by the
// records release module), and a role revoked is gone at their next request and out of their menu. Everything the test makes it puts back.
import type { Locator, Page } from '@playwright/test';
import { expect, test } from './test';
import {
  antiforgery,
  createUserOnUsersScreen,
  openWholeMenu,
  signInAsAdmin,
  signInWithPassword,
  watchForErrors,
} from './helpers';

const h1 = (page: Page, name: string) => page.getByRole('heading', { level: 1, name, exact: true });

/** The agency's day `n` days from now, as the date fields take it; the demo agency is on Central time. */
const day = (n: number) =>
  new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Chicago' }).format(Date.now() + n * 86_400_000);
/** The same as the screen shows it: "Dec 9, 2026". */
const shown = (date: string) =>
  new Intl.DateTimeFormat('en-US', { dateStyle: 'medium', timeZone: 'UTC' }).format(new Date(`${date}T00:00:00Z`));

/** Sends a change through the API as the administrator who is signed in on `page`, and answers its body. */
async function send<T>(page: Page, method: 'post' | 'put', path: string, data: object): Promise<T> {
  const response = await page.request[method](`/api/v1${path}`, { headers: await antiforgery(page), data });
  expect(response.ok(), `${method} ${path}: ${await response.text()}`).toBe(true);
  const text = await response.text();
  return (text ? JSON.parse(text) : undefined) as T;
}

/** Limits the records release module to these units, or lifts the limit. */
async function limitRelease(page: Page, unitIds: string[] | null) {
  const modules = (await (await page.request.get('/api/v1/modules')).json()) as { key: string; version: number }[];
  const release = modules.find((m) => m.key === 'release');
  await send(page, 'put', '/modules/release/units', {
    limited: unitIds !== null,
    unitIds,
    expectedVersion: release?.version,
    confirmRestrictedAccess: true,
  });
}

/** Presses through the question about restricted access, where the change asks it. */
async function saved(page: Page, notice: Locator) {
  const give = page.getByRole('button', { name: 'Give the access' });
  await expect(give.or(notice).first()).toBeVisible();
  if (await give.isVisible()) await give.click();
  await expect(notice).toBeVisible();
}

test('a role is given for some days, follows the unit limit of its module, and is revoked', async ({
  page,
  browser,
}) => {
  // The person signs in twice, each time with a two-step code of its own.
  test.setTimeout(180_000);
  // 422: what opens restricted access is refused until it is confirmed (R10).
  const noErrors = watchForErrors(page, [422]);
  await signInAsAdmin(page);
  const stamp = Date.now();
  const user = {
    firstName: `Noor${stamp}`,
    lastName: 'Aaldering',
    email: `reserve-${stamp}@e2e.authorityrecords.dev`,
    role: 'Dispatcher',
  };
  const name = `${user.firstName} ${user.lastName}`;
  const role = `Records desk ${stamp}`;
  const password = 'Harbor-Quartz-Meadow-7';
  const temporaryPassword = await createUserOnUsersScreen(page, user);

  let unitId: string | undefined;
  let limited = false;
  let assigned: { id: string; version?: number } | undefined;
  let userId = '';
  let roleKey = '';
  const theirs = await (await browser.newContext()).newPage();
  const requests = theirs.getByRole('navigation', { name: 'Primary' }).getByRole('link', { name: /^Records requests/ });
  const roles = page.getByRole('list', { name: `Roles of ${name}` });
  const row = roles.getByRole('listitem').filter({ has: page.getByRole('heading', { name: role, exact: true }) });
  try {
    // A role of the agency's own, from a copy.
    await page.goto('/app/admin/roles');
    await page.getByRole('link', { name: 'New role' }).click();
    await page.getByRole('textbox', { name: /Name/ }).fill(role);
    await page.getByRole('button', { name: /Starts with/ }).click();
    await page.getByRole('option', { name: 'What Records clerk grants' }).click();
    const make = page.getByRole('button', { name: /^Make the role/ });
    await expect(make).toBeEnabled();
    await make.click();
    await saved(page, page.getByText(`${role} is made.`));
    roleKey = new URL(page.url()).pathname.split('/').pop() ?? '';

    // Given on the person's page, which the Users screen leads to, from today for a week.
    await page.goto('/app/admin/users?size=200');
    await page.getByRole('button', { name: `Edit ${name}`, exact: true }).click();
    await page
      .getByRole('dialog', { name: `Edit ${name}` })
      .getByRole('link', { name: `${name}’s page` })
      .click();
    await expect(h1(page, name)).toBeVisible();
    userId = new URL(page.url()).pathname.split('/').pop() ?? '';
    await expect(roles.getByRole('listitem')).toHaveCount(1);
    await page.getByRole('button', { name: 'Give a role' }).click();
    const dialog = page.getByRole('dialog', { name: `Give ${name} a role` });
    await dialog.getByRole('button', { name: /Role/ }).click();
    await page.getByRole('option', { name: role, exact: true }).click();
    await expect(dialog.getByLabel(/^First day/)).toHaveValue(day(0));
    await dialog.getByLabel(/^Last day/).fill(day(6));
    await expect(dialog).toContainText(`${name} is signed out and signs in again.`);
    await dialog.getByRole('button', { name: 'Give the role' }).click();
    await saved(page, page.getByText(`${name} has ${role} from ${shown(day(0))} to ${shown(day(6))}.`));
    await expect(row).toContainText(`Current · ${shown(day(0))} to ${shown(day(6))}`);

    // Not agency personnel: said once, and still said after the page is read again.
    const marker = page.getByRole('region', { name: 'Agency personnel' });
    await marker.getByText('Not agency personnel', { exact: true }).click();
    await marker.getByRole('button', { name: 'Save' }).click();
    await expect(page.getByText(`${name} is marked: not agency personnel.`)).toBeVisible();
    await page.reload();
    await expect(marker.getByRole('radio', { name: 'Not agency personnel' })).toBeChecked();

    // The person has the role's part of the menu, and its screen opens.
    await signInWithPassword(theirs, user.email, temporaryPassword, undefined, password);
    await theirs.goto('/app/release');
    await expect(h1(theirs, 'Records requests')).toBeVisible();
    await expect(requests).toHaveCount(1);

    // The module limited to a unit they are not in: gone from the menu, the screen and the API, with the same session.
    unitId = (
      await send<{ id: string }>(page, 'post', '/units', {
        name: `Release desk ${stamp}`,
        code: null,
        kind: 0,
        typeLabel: null,
        parentId: null,
      })
    ).id;
    await limitRelease(page, [unitId]);
    limited = true;
    await theirs.goto('/app/');
    await expect(h1(theirs, 'Home')).toBeVisible();
    await openWholeMenu(theirs);
    await expect(requests).toHaveCount(0);
    expect((await theirs.request.get('/api/v1/release-requests')).status()).toBe(403);

    // A member of the unit: back again.
    assigned = await send(page, 'post', `/personnel/${userId}/assignments`, {
      unitId,
      position: 0,
      kind: 0,
      shiftId: null,
      startsOn: day(0),
      endsOn: null,
      confirmRestrictedAccess: true,
    });
    await theirs.reload();
    await openWholeMenu(theirs);
    await expect(requests).toHaveCount(1);
    expect((await theirs.request.get('/api/v1/release-requests')).status()).toBe(200);

    // Revoked: gone at the next request. The open session ends within a minute (server tests), and the next one is without it.
    await row.getByRole('button', { name: /^Revoke now/ }).click();
    const ask = page.getByRole('alertdialog', { name: `Revoke ${role} now?` });
    await expect(ask).toContainText(`${name} is signed out and signs in again.`);
    await ask.getByRole('button', { name: 'Revoke the role' }).click();
    await expect(page.getByText(`${role} is revoked: ${name} no longer has it here.`)).toBeVisible();
    await expect(row).toHaveCount(0);
    await page.getByText('1 role that is over').click();
    await expect(page.getByRole('list', { name: /1 role that is over/ })).toContainText('Revoked');
    expect((await theirs.request.get('/api/v1/release-requests')).status()).toBe(403);
    await theirs.context().clearCookies();
    await signInWithPassword(theirs, user.email, password);
    await theirs.goto('/app/');
    await expect(h1(theirs, 'Home')).toBeVisible();
    await openWholeMenu(theirs);
    await openWholeMenu(theirs);
    await expect(requests).toHaveCount(0);
    noErrors();
  } finally {
    await theirs.context().close();
    if (limited) await limitRelease(page, null);
    if (assigned)
      await page.request.delete(`/api/v1/assignments/${assigned.id}?expectedVersion=${assigned.version ?? 1}`, {
        headers: await antiforgery(page),
      });
    // The account's roles go with it, so the role has nobody left when it is retired.
    await page.goto('/app/admin/users?size=200');
    await page.getByRole('button', { name: `Edit ${name}`, exact: true }).click();
    await page
      .getByRole('dialog', { name: `Edit ${name}` })
      .getByRole('button', { name: 'Delete user', exact: true })
      .click();
    await page
      .getByRole('alertdialog', { name: 'Delete User' })
      .getByRole('button', { name: 'Delete', exact: true })
      .click();
    await expect(page.getByText('User deleted.')).toBeVisible();
    if (unitId) await send(page, 'post', `/units/${unitId}/deactivate`, {});
    if (roleKey) {
      const all = (await (await page.request.get('/api/v1/roles')).json()) as {
        roles: { name: string; version: number }[];
      };
      const made = all.roles.find((r) => r.name === roleKey);
      await send(page, 'post', `/roles/${roleKey}/retire`, { expectedVersion: made?.version });
    }
  }
});

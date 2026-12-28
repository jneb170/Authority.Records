// Start a report and its pickers (Documents/specs/web-incidents.md, PR 2), driven by keyboard and by role and name.
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { changePart, fillDateTime, pressModify, signInAsVisitor, watchForErrors } from './helpers';

/** Opens a draft or open report nobody holds: other tests add reports, so the list's order moves. */
async function openEditableIncident(page: Page) {
  await page
    .locator('[role="row"][data-href]')
    .filter({ hasText: 'Not locked' })
    .filter({ has: page.getByText(/^(Draft|Open)$/) })
    .last()
    .click();
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
}

/** Types into a picker and chooses the first result with the keyboard. */
async function chooseFirst(page: Page, picker: string, text: string) {
  const box = page.getByRole('combobox', { name: picker });
  // Focus, then type as a user does: fill() may scroll the page after the list has opened, and React Aria closes a
  // popover when the page under it scrolls.
  await box.clear();
  // The lookup's answer for the whole term, attached on failure with the signed-in user: an empty answer is the
  // server (or its data), a result not shown the picker.
  const term = `=${encodeURIComponent(text).toLowerCase()}`;
  const answered = page
    .waitForResponse((r) => r.url().includes('/api/v1/') && new URL(r.url()).search.toLowerCase().includes(term))
    .catch(() => undefined);
  await page.keyboard.type(text);
  try {
    // Wait for a result (the list's "Searching…" line is an option to the accessibility tree too). Not the picker's
    // own action ("New location from “Ave”…"), which matches the typed text and is listed before the answer comes:
    // ArrowDown and Enter would then start a new location instead of choosing one.
    await expect(
      page
        .getByRole('option')
        .filter({ hasText: new RegExp(text, 'i') })
        .filter({ hasNotText: /^New \w+ from “/ })
        .first(),
    ).toBeVisible();
  } catch (e) {
    const r = await answered;
    const me = await page.request.get('/api/v1/auth/me').catch(() => undefined);
    await test.info().attach(`The ${picker} lookup for "${text}"`, {
      body: r ? `${r.status()} ${r.url()}\n${await r.text()}` : 'No lookup response with the term was seen.',
      contentType: 'text/plain',
    });
    await test.info().attach('GET /auth/me', {
      body: me ? `${me.status()} ${await me.text()}` : 'No answer.',
      contentType: 'text/plain',
    });
    throw e;
  }
  await box.press('ArrowDown');
  await box.press('Enter');
}

test('a report started with its time, place and an offense lands in the editor, editing', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  // The hotkeys are the agency's: wait until they are known (the New button shows its key).
  await expect(page.getByRole('link', { name: /New incident/ }).locator('kbd')).toBeVisible();
  await page.keyboard.press('Alt+n');
  // New opens "What happened?" (roadmap 4.13, E7); the blank report is one press below the list.
  await expect(page.getByRole('heading', { level: 1, name: 'What happened?' })).toBeVisible();
  await page.getByRole('link', { name: 'Start with a blank report' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'New incident' })).toBeVisible();

  const description = `Started in the new interface ${Date.now()}`;
  await page.getByRole('textbox', { name: 'Description' }).fill(description);
  // A time no earlier run used: the same place at the same time is a possible duplicate, which asks before creating.
  const step = Math.floor(Date.now() / 1000);
  const when = new Date(Date.UTC(2020, 0, 1) + ((step * 7919) % (5 * 365 * 24 * 60)) * 60_000)
    .toISOString()
    .slice(0, 16);
  await fillDateTime(page, 'Occurred from', when);
  // A span (post-MVP item 2): it ended 45 minutes later. Reported on starts as now and is left as it is.
  const until = new Date(Date.parse(`${when}Z`) + 45 * 60_000).toISOString().slice(0, 16);
  await fillDateTime(page, 'Occurred to', until);
  await expect(page.getByLabel('Reported on, date', { exact: true })).not.toHaveValue('');
  await chooseFirst(page, 'Location', 'Ave');
  await expect(page.getByRole('button', { name: 'Clear the location' })).toBeVisible();
  // One charge only matches, so the test does not rely on the order of results (the search returns substring matches).
  await chooseFirst(page, 'Add an offense', 'theft of trade secrets');
  const offenses = page.getByRole('list', { name: 'Offenses' });
  await expect(offenses.getByRole('listitem')).toHaveCount(1);
  await expect(offenses).toContainText('THEFT OF TRADE SECRETS');
  await expect(offenses).toContainText('To be added');

  await page.keyboard.press('Alt+s');
  await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}$/);
  await expect(page.getByText('You are editing')).toBeVisible();
  // Nothing the form asks for is missing, so it is read as text, and each part opens to its fields (roadmap 4.13, D6).
  await expect(page.getByRole('region', { name: 'Description' })).toContainText(description);
  await expect(page.getByRole('textbox', { name: 'Description' })).toHaveCount(0);
  for (const part of ['Description', 'Report numbers', 'When and where']) await changePart(page, part);
  await expect(page.getByRole('textbox', { name: 'Description' })).toHaveValue(description);
  await expect(page.getByRole('textbox', { name: /Incident number/ })).not.toHaveValue('');
  await expect(page.getByLabel('Occurred from, date', { exact: true })).toHaveValue(when.slice(0, 10));
  await expect(page.getByLabel('Occurred to, date', { exact: true })).toHaveValue(until.slice(0, 10));
  await expect(page.getByRole('textbox', { name: 'Occurred to, time', exact: true })).toHaveValue(until.slice(11));
  await expect(page.getByLabel('Reported on, date', { exact: true })).not.toHaveValue('');
  await expect(page.getByRole('list', { name: 'Offenses' }).getByRole('listitem')).toHaveCount(1);
  await expect(page.getByRole('list', { name: 'Offenses' })).not.toContainText('To be added');
  noErrors();
});

test('a new location is created from the typed text when none matches', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/incidents/new');
  const street = `Playwright Way ${Date.now()}`;
  const box = page.getByRole('combobox', { name: 'Location' });
  await box.focus();
  await page.keyboard.type(`77 ${street}`);
  await page.getByRole('option', { name: /New location from/ }).click();

  const dialog = page.getByRole('dialog', { name: 'New location' });
  await expect(dialog.getByRole('textbox', { name: /^Street #/ })).toHaveValue('77');
  await expect(dialog.getByRole('textbox', { name: /^Street name/ })).toHaveValue(street);
  await dialog.getByRole('button', { name: 'Create location' }).click();
  await expect(dialog.getByText('Enter the city.').first()).toBeVisible();
  await dialog.getByRole('textbox', { name: /City/ }).fill('Plano');
  await dialog.getByRole('button', { name: 'Create location' }).click();
  await expect(dialog).toHaveCount(0);
  await expect(page.getByText(street)).toBeVisible();
  noErrors();
});

test('a location the picker did not find is offered from the index in the window, and used instead of entered twice', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/incidents/new');
  const box = page.getByRole('combobox', { name: 'Location' });
  await box.focus();
  await page.keyboard.type('1200 East Marlow Street');
  await page.getByRole('option', { name: /New location from/ }).click();

  const dialog = page.getByRole('dialog', { name: 'New location' });
  await dialog.getByRole('textbox', { name: /^City/ }).fill('Plano');
  await dialog.getByRole('textbox', { name: /^ZIP/ }).focus();
  await dialog
    .getByRole('button', { name: /^Use this one: 1200 E Marlow St/ })
    .first()
    .click();
  await expect(dialog).toHaveCount(0);
  await expect(page.getByText(/1200 E Marlow St/).first()).toBeVisible();
  noErrors();
});

test('in the editor an offense is added and removed with the save, and Escape in a picker keeps the lock', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await openEditableIncident(page);
  await pressModify(page);
  await expect(page.getByText('You are editing')).toBeVisible();

  // The section, not the list: a report with no offenses shows a sentence instead of an empty list.
  const offenses = page.getByRole('region', { name: 'Offenses', exact: true });
  await expect(offenses.getByText('Loading the offenses…')).toHaveCount(0);
  const before = await offenses.getByRole('listitem').count();
  await changePart(page, 'Offenses');
  const box = page.getByRole('combobox', { name: 'Add an offense' });
  await box.focus();
  await page.keyboard.type('assault');
  await expect(
    page
      .getByRole('option')
      .filter({ hasText: /assault/i })
      .first(),
  ).toBeVisible();
  await box.press('Escape');
  await box.press('Escape');
  await expect(page.getByText('You are editing')).toBeVisible();

  // A charge not on the report yet (earlier runs may have left one there).
  await box.clear();
  await page.keyboard.type('theft');
  await page.getByRole('option').filter({ hasText: /theft/i }).filter({ hasNotText: 'Already added' }).first().click();
  await expect(offenses.getByRole('listitem')).toHaveCount(before + 1);
  await page.getByRole('button', { name: /^Save/ }).click();
  await expect(page.getByText('Saved.')).toBeVisible();
  await expect(offenses.getByRole('listitem')).toHaveCount(before + 1);

  await pressModify(page);
  await changePart(page, 'Offenses');
  await offenses
    .getByRole('listitem')
    .last()
    .getByRole('button', { name: /Remove/ })
    .click();
  await expect(offenses).toContainText('To be removed');
  await page.getByRole('button', { name: /^Save/ }).click();
  await expect(page.getByText('Saved.')).toBeVisible();
  await expect(offenses.getByRole('listitem')).toHaveCount(before);
  noErrors();
});

// Evidence custody (roadmap 1.11 PR 9): an officer takes an item on their report into evidence from its Property card, into
// a drop locker; a second person (another demo visitor: a custodian may not accept what they submitted) accepts it at the
// scan station with the keyboard, scanning the bag's tag and the shelf's label; then checks it out to themselves and back
// in on the item's page. A visitor holds the demo Supervisor's evidence permissions, custody included (the owner's
// question 4). A visitor can never be named in an act (the agency's people leave demo visitors out), so a hand-off to
// another user and its receipt are covered by the screens' Vitest tests, not here.
import type { Browser, Locator, Page } from '@playwright/test';
import { expect, test } from './test';
import { createIncident, signInAsVisitor, watchForErrors } from './helpers';

/** Chooses an option of a React Aria select by the select's label and the option's name. */
async function choose(page: Page, label: RegExp | string, option: RegExp | string) {
  await page.getByRole('button', { name: label }).click();
  await page.getByRole('option', { name: option }).click();
}

async function antiforgery(page: Page) {
  const token = (await (await page.request.get('/api/v1/auth/antiforgery')).json()) as {
    headerName: string;
    requestToken: string;
  };
  return { [token.headerName]: token.requestToken };
}

/** A report of the test's own with a bicycle of its own on it, seized: the API sets it up, the screens do the rest. */
async function seizedBicycle(page: Page): Promise<{ incidentId: string; model: string }> {
  const incident = await createIncident(page, 'evidence', 'Evidence e2e');
  const headers = await antiforgery(page);
  const model = `Marlin ${Date.now().toString().slice(-7)}`;
  const item = await page.request.post('/api/v1/property', {
    headers,
    data: {
      details: {
        propertyDescriptionCode: '04',
        isIdentifiable: true,
        make: 'Trek',
        model,
        serialNumberState: 'Known',
        serialNumber: `EV${Date.now()}`,
      },
    },
  });
  expect(item.status(), await item.text()).toBe(201);
  const roles = (await (await page.request.get('/api/v1/picklists/PropertyInvolvementRole')).json()) as {
    id: string;
    value: string;
  }[];
  const seized = roles.find((r) => r.value === '6');
  expect(seized, 'the Seized role').toBeDefined();
  const link = await page.request.post(`/api/v1/incidents/${incident.id}/property`, {
    headers,
    data: { propertyItemId: ((await item.json()) as { id: string }).id, roleId: seized?.id },
  });
  expect(link.status(), await link.text()).toBe(201);
  return { incidentId: incident.id, model };
}

async function newVisitor(browser: Browser): Promise<Page> {
  const page = await (await browser.newContext()).newPage();
  await signInAsVisitor(page);
  return page;
}

/** Presses Tab until `target` has focus (at most 25 times), so a test proves the keyboard alone reaches it. */
async function tabTo(page: Page, target: Locator) {
  for (let i = 0; i < 25 && !(await target.evaluate((el) => el === document.activeElement)); i++)
    await page.keyboard.press('Tab');
  await expect(target).toBeFocused();
}
test('taken into evidence from the report, accepted at the scan station by a second person, checked out and in', async ({
  browser,
}) => {
  const officer = await newVisitor(browser);
  const officerErrors = watchForErrors(officer);
  const { incidentId, model } = await seizedBicycle(officer);

  // The officer: Take into evidence on the report's Property card, into the drop lockers.
  await officer.goto(`/app/incidents/${incidentId}`);
  const section = officer.getByRole('region', { name: 'Property', exact: true });
  const entry = section.getByRole('listitem', { name: new RegExp(`Item 1: Trek ${model}`) });
  await entry.getByRole('button', { name: /Take into evidence/ }).click();
  await expect(entry.getByRole('heading', { name: 'Take item 1 into evidence' })).toBeFocused();
  // The screen says first what is missing, and sends nothing.
  await entry.getByRole('button', { name: 'Take into evidence', exact: true }).click();
  await expect(entry.getByRole('alert').filter({ hasText: 'Choose the category.' })).toBeVisible();
  await choose(officer, /Held as/, 'Evidence');
  await choose(officer, /Category/, 'General evidence');
  await choose(officer, /Packaging/, 'Paper bag');
  await choose(officer, /Submit it into/, 'A drop locker');
  await choose(officer, /Drop locker/, /Drop lockers \(MAIN-DROP\)/);
  await entry.getByRole('button', { name: 'Take into evidence', exact: true }).click();
  const taken = section.getByText(/^Item 1 taken into evidence: tag (.+)\.$/);
  await expect(taken).toBeVisible();
  const tag = /tag (\S+)\.$/.exec((await taken.textContent()) ?? '')?.[1] ?? '';
  expect(tag).not.toBe('');
  await expect(entry.getByText(`tag ${tag}`)).toBeVisible();
  await expect(entry.getByRole('button', { name: /Take into evidence/ })).toHaveCount(0);

  // It waits in the officer's submissions.
  await officer.goto('/app/evidence/mine');
  await expect(
    officer.getByRole('grid', { name: 'Your submissions not yet accepted' }).getByText(tag, { exact: true }),
  ).toBeVisible();
  officerErrors();

  // A second person accepts it at the scan station, with the keyboard: the tag, then the shelf's label.
  const custodian = await newVisitor(browser);
  const custodianErrors = watchForErrors(custodian);
  await custodian.goto('/app/evidence/scan');
  const tagField = custodian.getByRole('textbox', { name: /Scan or type a tag/ });
  await expect(tagField).toBeFocused();
  await custodian.keyboard.type(tag.toLowerCase());
  await custodian.keyboard.press('Enter');
  await custodian.keyboard.type('LOC:MAIN-GEN');
  await custodian.keyboard.press('Enter');
  const scanned = custodian.getByRole('list', { name: 'Tags scanned' });
  await expect(scanned.getByText(/Drop lockers, waiting to be accepted/)).toBeVisible();
  await expect(custodian.getByRole('button', { name: /Storage location/ })).toContainText('General shelving');
  // Tab alone reaches the seal and the act's button, past the scanned tag's link and Remove.
  const seal = custodian.getByRole('button', { name: /\bSeal\b/ });
  await tabTo(custodian, seal);
  await custodian.keyboard.press('Enter');
  await expect(custodian.getByRole('option', { name: 'Intact' })).toBeFocused();
  await custodian.keyboard.press('Enter');
  await expect(seal).toContainText('Intact');
  await tabTo(custodian, custodian.getByRole('button', { name: 'Accept into storage', exact: true }));
  await custodian.keyboard.press('Enter');
  await expect(custodian.getByText(`Tag ${tag} accepted into storage: ${tag}.`)).toBeVisible();
  await expect(tagField).toBeFocused();

  // The item's page: in storage on the shelf, its chain of two events; checked out to the custodian, then back in.
  await custodian.goto(`/app/evidence/by-tag/${tag}`);
  await expect(custodian.getByRole('heading', { level: 1, name: `Tag ${tag}` })).toBeVisible();
  const chain = custodian.getByRole('list', { name: 'Chain of custody' });
  await expect(chain.getByRole('listitem')).toHaveCount(2);
  await expect(chain).toContainText('Accepted into storage');
  await choose(custodian, /\bAct\b/, 'Check out');
  await choose(custodian, /Goes to/, 'Me');
  await choose(custodian, /Purpose/, 'Photography');
  const due = new Date(Date.now() + 7 * 86_400_000).toISOString().slice(0, 10);
  await custodian.getByLabel('Due back').fill(due);
  await custodian.getByRole('button', { name: 'Check out', exact: true }).click();
  await expect(custodian.getByText(`Tag ${tag} checked out.`)).toBeVisible();
  await expect(custodian.getByText('Checked out to you')).toBeVisible();

  await choose(custodian, /\bAct\b/, 'Check in');
  await choose(custodian, /Storage location/, /General shelving \(MAIN-GEN\)/);
  await choose(custodian, /\bSeal\b/, 'Intact');
  await custodian.getByRole('button', { name: 'Check in', exact: true }).click();
  await expect(custodian.getByText(`Tag ${tag} checked in.`)).toBeVisible();
  await expect(chain.getByRole('listitem')).toHaveCount(4);
  custodianErrors();
});

test('an evidence item that does not exist, or a tag nobody may open, says so', async ({ page }) => {
  const noErrors = watchForErrors(page, [404]);
  await signInAsVisitor(page);
  await page.goto('/app/evidence/00000000-0000-4000-8000-000000000000');
  await expect(page.getByRole('heading', { level: 1, name: 'Evidence item not found' })).toBeVisible();
  await page.goto('/app/evidence/by-tag/NO-SUCH-TAG-1');
  await expect(page.getByText('No item you can open has the tag NO-SUCH-TAG-1.')).toBeVisible();
  noErrors();
});

test('the evidence list is reached from the navigation and opens an item', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.getByRole('navigation', { name: 'Primary' }).getByRole('link', { name: 'Evidence', exact: true }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Evidence' })).toBeVisible();
  const rows = page.locator('[role="row"][data-href]');
  await expect(rows.first()).toBeVisible();
  await rows.first().click();
  await expect(page.getByRole('heading', { level: 1, name: /^Tag / })).toBeVisible();
  await expect(page.getByRole('list', { name: 'Chain of custody' }).getByRole('listitem').first()).toBeVisible();
  // Reached in the app, the scan station still gives its tag field the focus, so a scanner types into it.
  await page.getByRole('link', { name: 'All evidence' }).click();
  await page.getByRole('link', { name: 'Scan station' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Scan station' })).toBeVisible();
  await expect(page.getByRole('textbox', { name: /Scan or type a tag/ })).toBeFocused();
  noErrors();
});

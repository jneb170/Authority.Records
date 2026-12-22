// The interface engine's screens (roadmap 1G.0 PR 6), as the agency's administrator: from Interfaces to the catalog, a
// practice connection set up, tested, turned on, paused, turned on again and retired, each step asked first where it
// matters; a dispatch connection that cannot be tested until its set-up is done, with its agreement recorded; and (PR 7) one
// whose fields and codes are matched from a sample, tested and put live. A demo
// visitor holds no interface.read, so the screens are not theirs to open. Each test makes its own connection and retires
// it, so a run leaves nothing on.
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { signInAsAdmin, signInAsVisitor, watchForErrors } from './helpers';

const card = (page: Page, name: string) =>
  page.getByRole('listitem').filter({ has: page.getByRole('heading', { level: 3, name }) });

/** Sets up a connection from the catalog under a name of its own, and waits for its page. */
async function setUp(page: Page, connector: string, name: string) {
  await page.goto('/app/admin/interfaces');
  await page.getByRole('link', { name: 'Add a connection' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Connector catalog' })).toBeVisible();
  await card(page, connector)
    .getByRole('button', { name: /^Set up/ })
    .click();
  const dialog = page.getByRole('dialog');
  await dialog.getByLabel('Name').fill(name);
  await dialog.getByRole('button', { name: 'Set up' }).click();
  await expect(page.getByRole('heading', { level: 1, name })).toBeVisible();
}

async function answer(page: Page, press: string, question: string) {
  await page.getByRole('button', { name: press, exact: true }).click();
  await page.getByRole('alertdialog', { name: question }).getByRole('button', { name: press, exact: true }).click();
}

async function retire(page: Page, name: string) {
  await answer(page, 'Retire', `Retire ${name} for good?`);
  await expect(page.getByText(`${name} is retired.`)).toBeVisible();
}

test('sets up a practice connection, tests it, turns it on, pauses it and retires it', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  const name = `Practice ${Date.now()}`;
  await setUp(page, 'Loopback (test bench)', name);

  const testMode = page.getByText('Nothing here reaches live records.');
  await expect(testMode).toBeVisible();
  await page.getByRole('button', { name: 'Start testing' }).click();
  await expect(page.getByText(`${name} is in test.`, { exact: false })).toBeVisible();
  await expect(testMode).toBeVisible();

  await answer(page, 'Turn on', `Turn on ${name}?`);
  await expect(page.getByText(`${name} is on.`)).toBeVisible();
  await expect(testMode).toHaveCount(0);

  await answer(page, 'Pause', `Pause ${name}?`);
  await expect(page.getByText(`${name} is paused.`)).toBeVisible();
  await answer(page, 'Turn on', `Turn on ${name}?`);
  await expect(page.getByText(`${name} is on.`)).toBeVisible();

  // The list says it is live, and its history has each step.
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Interfaces' }).click();
  const row = page.getByRole('row').filter({ hasText: name });
  await expect(row).toContainText('Live');
  await row.click();
  await expect(page.getByRole('heading', { level: 1, name })).toBeVisible();
  await expect(page.getByRole('region', { name: 'History' })).toContainText('Paused');

  await retire(page, name);
  await expect(page.getByRole('button', { name: 'Turn on' })).toHaveCount(0);
  await page.goto('/app/admin/interfaces');
  await expect(page.getByRole('heading', { level: 1, name: 'Interfaces' })).toBeVisible();
  await expect(page.getByRole('row').filter({ hasText: name })).toHaveCount(0);
  await page.getByRole('link', { name: 'Show retired connections' }).click();
  await expect(page.getByRole('row').filter({ hasText: name })).toContainText('Retired');
  noErrors();
});

test('says what a dispatch connection still needs, and records its agreement', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  const name = `Dispatch ${Date.now()}`;
  await setUp(page, 'Dispatch file import', name);

  const steps = page.getByRole('region', { name: 'Set-up' });
  await expect(steps).toContainText('not matched yet');
  await expect(page.getByRole('button', { name: 'Start testing' })).toHaveCount(0);

  await page.getByRole('button', { name: 'Record an agreement' }).click();
  const dialog = page.getByRole('dialog');
  await dialog.getByLabel('Other party', { exact: true }).fill('Example County dispatch');
  await dialog.getByRole('button', { name: /What the other party is in law/ }).click();
  await page.getByRole('option', { name: 'Another criminal justice agency' }).click();
  await dialog.getByLabel('Who confirmed that').fill('City attorney');
  await dialog.getByLabel('Date signed').fill('2026-01-05');
  await dialog.getByRole('button', { name: 'Save agreement' }).click();
  await expect(page.getByText('The agreement is recorded.')).toBeVisible();
  await expect(page.getByRole('region', { name: 'Agreement' })).toContainText('Example County dispatch');
  await expect(page.getByText(/In, from Example County dispatch into Authority Records/)).toBeVisible();

  await retire(page, name);
  noErrors();
});

const calls = [
  'CFS Number,Call Date,Nature,Pri,Address,City,Disposition',
  '26-1001,12/20/2026 14:05,THEFT,2,100 Main St,Plano,RPT',
  '26-1002,12/20/2026 15:10,JUV PROB,3,200 Oak Dr,Plano,NR',
].join('\n');

test('matches a dispatch file’s fields and codes with a sample, and puts the matching live', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  const name = `Matching ${Date.now()}`;
  await setUp(page, 'Dispatch file import', name);

  await page.getByRole('link', { name: 'Match fields' }).click();
  await page.getByRole('button', { name: 'Start matching' }).click();
  await expect(page.getByText('Version 1 is a draft.', { exact: false })).toBeVisible();
  await page
    .locator('input[type=file]')
    .setInputFiles({ name: 'calls.csv', mimeType: 'text/csv', buffer: Buffer.from(calls) });
  await page.getByRole('button', { name: 'Upload the sample' }).click();
  await page.getByRole('button', { name: /^Fill in \d+ suggested matches$/ }).click();
  await expect(page.getByRole('button', { name: /Their field for “Received”/ })).toContainText('Call Date');
  await expect(page.getByText('Written as 12/21/2026 14:30')).toBeVisible();

  // Every code of the sample is unanswered: each item would be held, and the codes are answered from the sample alone.
  await page.getByRole('button', { name: 'Save and test with the sample' }).click();
  await expect(page.getByText('2 items of 2 would be held for a person')).toBeVisible();
  await page.getByRole('link', { name: 'Match codes' }).click();
  for (const [code, choice] of [
    ['THEFT', 'Everyone who reads calls'],
    ['JUV PROB', 'About a child: only who sees juvenile records'],
    ['RPT', 'Report needed'],
    ['NR', 'No report'],
  ] as const) {
    await page.getByRole('button', { name: new RegExp(`Answer for “${code}”`) }).click();
    await page.getByRole('option', { name: choice }).click();
  }
  await page.getByRole('button', { name: 'Save answers' }).click();
  await expect(page.getByText('4 answers are saved.')).toBeVisible();

  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name }).click();
  await page.getByRole('link', { name: 'Test with the sample' }).click();
  await expect(page.getByText('All 2 items are read in full')).toBeVisible();
  await page.getByRole('button', { name: 'Put version 1 live' }).click();
  await page
    .getByRole('alertdialog', { name: 'Put version 1 live?' })
    .getByRole('button', { name: 'Put it live' })
    .click();
  await expect(page.getByText('Version 1 is live.', { exact: false })).toBeVisible();

  // The connection's own steps follow: matched, answered, ready to test.
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name }).click();
  await expect(page.getByRole('region', { name: 'Set-up' })).toContainText('version 1, live since');
  await page.getByRole('button', { name: 'Start testing' }).click();
  await expect(page.getByText(`${name} is in test.`, { exact: false })).toBeVisible();
  await retire(page, name);
  noErrors();
});

test('is not for a demo visitor, who holds no interface.read', async ({ page }) => {
  await signInAsVisitor(page);
  await page.goto('/app/admin/interfaces');
  await expect(page.getByRole('heading', { level: 1, name: 'Page not found' })).toBeVisible();
});

// The demo's dispatch interface (roadmap 1G.0 PR 10), against the simulated Northline CAD that runs inside the host: flow A,
// an administrator connects it from the catalog with a sample alone, and its calls arrive by themselves; flow B, a visitor
// opens the queue, corrects one field of what waits and accepts it. Flow A's connection is retired at the end, so a run
// leaves on only the one the demo is seeded with.
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { openWholeMenu, signInAsAdmin, signInAsVisitor, watchForErrors } from './helpers';
import { answer, makeKey, retire, setUp } from './interfaceHelpers';

/** What the demo script has a presenter upload: every field and code Northline sends, in made-up calls. */
const sample = path.join(
  path.dirname(fileURLToPath(import.meta.url)),
  '../../scripts/demo-assets/northline-cad-sample.json',
);

const natures = ['THEFT', 'BURG VEH', 'VANDALISM', 'FRAUD', 'HIT RUN', 'ASSAULT', 'ALARM', 'WELFARE CK', 'DISTURB'];
const answers: [string, RegExp][] = [
  ...natures.map((n): [string, RegExp] => [n, /^Everyone who reads calls/]),
  ['JUV PROB', /^About a child/],
  ['RPT', /^Report needed/],
  ['NR', /^No report/],
  ['GOA', /^No report/],
  ['214', /Ramirez/],
  ['231', /Chen/],
  ['108', /Thompson/],
];

const toConnection = (page: Page, name: string) =>
  page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name, exact: true }).click();

test('connects the simulated dispatch system from a sample, and its calls arrive', async ({ page }) => {
  test.setTimeout(240_000);
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  const name = `Northline ${String(Date.now()).slice(-8)}`;
  await setUp(page, 'Northline CAD (simulated)', name);

  // Its fields: every one is suggested from the sample's own names, and one suggestion is wrong (a call sign is not a unit
  // of the agency), so it is taken out.
  await page.getByRole('link', { name: 'Match fields' }).click();
  await page.getByRole('button', { name: 'Start matching' }).click();
  await page.locator('input[type=file]').setInputFiles(sample);
  await page.getByRole('button', { name: 'Upload the sample' }).click();
  await page.getByRole('button', { name: /^Fill in \d+ suggested matches$/ }).click();
  await expect(page.getByRole('button', { name: /Their field for “Call number”/ })).toContainText('EventNumber');
  await page.getByRole('button', { name: /Their field for “Our unit”/ }).click();
  await page.getByRole('option', { name: 'Not matched' }).click();
  await page.getByRole('button', { name: 'Save and test with the sample' }).click();
  await expect(page.getByText('10 items of 10 would be held for a person')).toBeVisible();

  // Its codes, each answered once.
  await page.getByRole('link', { name: 'Match codes' }).click();
  for (const [code, choice] of answers) {
    await page.getByRole('button', { name: new RegExp(`Answer for “${code}”`) }).click();
    await page.getByRole('option', { name: choice }).click();
  }
  await page.getByRole('button', { name: 'Save answers' }).click();
  await expect(page.getByText(`${answers.length} answers are saved.`)).toBeVisible();
  await toConnection(page, name);
  await page.getByRole('link', { name: 'Test with the sample' }).click();
  await expect(page.getByText('All 10 items are read in full')).toBeVisible();
  await page.getByRole('button', { name: 'Put version 1 live' }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Put it live' }).click();
  await expect(page.getByText('Version 1 is live.', { exact: false })).toBeVisible();

  // It calls in with a key, as any other system would, and the host hands it the one just made (PR 11).
  // In test it sends four calls at once, two of a type nobody has matched: the monitor says so, and no call is added.
  await toConnection(page, name);
  await page.getByRole('button', { name: 'Start testing' }).click();
  await expect(page.getByText(`${name} is in test.`, { exact: false })).toBeVisible();
  await makeKey(page, name, 'test');
  const row = page.getByRole('row').filter({ hasText: name });
  await expect(async () => {
    await page.goto('/app/admin/interfaces');
    await expect(row).toContainText('2 messages held', { timeout: 2_000 });
  }).toPass({ timeout: 60_000 });
  await expect(row).toContainText('4 test');
  await row.click();
  await page.getByRole('link', { name: 'Match codes' }).click();
  await page.getByRole('button', { name: /Answer for “DRONE CMPL”/ }).click();
  await page.getByRole('option', { name: /^Everyone who reads calls/ }).click();
  await page.getByRole('button', { name: 'Save answers' }).click();
  await expect(page.getByText('1 answer is saved.')).toBeVisible();

  // Turned on and given its live key, it sends the day's calls, and what needs a report waits in the queue.
  await toConnection(page, name);
  await answer(page, 'Turn on', `Turn on ${name}?`);
  await expect(page.getByText(`${name} is on.`)).toBeVisible();
  await makeKey(page, name, 'live');
  // It is in the queue once the worker has read it, which can be a moment after it was received.
  await expect(async () => {
    await page.goto('/app/incoming');
    // The longest waiting come first, so the last is this connection's: the seeded one's wait there too.
    await page
      .getByRole('link', { name: /^New report.*HIT RUN/ })
      .last()
      .click({ timeout: 5_000 });
    await expect(page.getByRole('heading', { level: 2, name: /^HIT RUN, call N\d+$/ })).toBeVisible({ timeout: 5_000 });
    await expect(page.getByText(`from ${name}.`, { exact: false })).toBeVisible({ timeout: 1_000 });
  }).toPass({ timeout: 60_000 });

  // All twelve came, and none of them is in trouble.
  await expect(async () => {
    await page.goto('/app/admin/interfaces');
    await expect(row.getByText('12', { exact: true })).toBeVisible({ timeout: 2_000 });
    await expect(row).toContainText('Nothing', { timeout: 2_000 });
  }).toPass({ timeout: 60_000 });
  await row.click();
  await retire(page, name);
  noErrors();
});

test('lets a visitor correct a call that waits and accept it as a report', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await (await openWholeMenu(page)).getByRole('link', { name: /^Incoming review/ }).click();
  const waiting = page.getByRole('link', { name: /^New report/ });
  // The simulated dispatch system keeps some waiting, whatever others have answered.
  await expect(async () => {
    await page.goto('/app/incoming');
    await expect(waiting.first()).toBeVisible({ timeout: 2_000 });
  }).toPass({ timeout: 60_000 });
  await waiting.first().click();
  const title = page.getByRole('heading', { level: 2, name: /, call N\d+$/ });
  await expect(title).toBeVisible();
  const call = (await title.innerText()).replace(/^.*, call /, '');

  await page.getByRole('radiogroup', { name: 'Call number' }).getByText('Another number').click();
  await page.getByRole('textbox', { name: 'Call number to save' }).fill(`${call}-A`);
  await page.getByRole('button', { name: /^Accept/ }).click();
  await expect(page.getByText(new RegExp(`call ${call}: a draft report was started`))).toBeVisible();

  // The report holds what they typed, and says where the rest came from.
  await page.getByRole('link', { name: 'Open incident', exact: false }).click();
  await expect(page.getByRole('region', { name: 'Report numbers' })).toContainText(`${call}-A`);
  const dispatch = page.getByRole('region', { name: 'Dispatch' });
  await expect(dispatch.getByRole('link', { name: `Call ${call}` })).toBeVisible();
  await expect(dispatch.getByText('Started from a message of Northline', { exact: false })).toBeVisible();
  noErrors();
});

// The interface engine's inbound side (roadmap 1G.0 PR 8), as the agency's administrator, over a dispatch file connection of
// the test's own: a file tried out while it is in test, a day's file imported once it is live, the review queue worked with
// the keys, a report accepted from a call, one started from a call by hand, a later change from dispatch compared, accepted
// and undone, and the calls list. The connection is retired at the end, so a run leaves nothing on.
//
// The crawl (scripts/demo-browser/a11y.js) reaches these screens only empty until the demo holds calls (PR 10), so the
// layout rules are checked here, with calls in them, on a touch screen of each size.
import { createRequire } from 'node:module';
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { signInAsAdmin, signInAsVisitor, watchForErrors } from './helpers';
import { answer, callColumns, matchDispatchFile, retire, setUp } from './interfaceHelpers';

test.use({ hasTouch: true });

interface LayoutChecks {
  PROFILES: { name: string; width: number; height: number; hasTouch: boolean }[];
  FLOOR: { name: string; width: number; height: number; hasTouch: boolean };
  rulesAt: (profile: string) => string[];
  measureInPage: (of: { rules: string[]; touch: boolean }) => { rule: string; target: string; detail: string }[];
}
const { PROFILES, FLOOR, rulesAt, measureInPage } = createRequire(import.meta.url)(
  '../../scripts/demo-browser/layout-checks.js',
) as LayoutChecks;

/**
 * The page as it stands keeps the layout rules R1 to R5 at every touch size (Documents/specs/1.23-field-usable-layout.md).
 * `of` narrows it to targets of ours on a page with debts of its own (the incident's: layout-baseline.json, 1.23 PR 7).
 */
const keepsLayoutRules = async (page: Page, state: string, of = /./s) => {
  const before = page.viewportSize();
  for (const { name, width, height } of [...PROFILES.filter((p) => p.hasTouch), FLOOR]) {
    await page.setViewportSize({ width, height });
    await page.evaluate(() => new Promise((r) => requestAnimationFrame(() => requestAnimationFrame(r))));
    const found = await page.evaluate(measureInPage, { rules: rulesAt(name), touch: true });
    expect(
      found.filter((f) => of.test(f.target)),
      `${state}, ${name}`,
    ).toEqual([]);
  }
  if (before) await page.setViewportSize(before);
};

/** What the incident's Dispatch part adds to a page. */
const ofDispatch = /Call |what was accepted/;

const upload = async (page: Page, press: string, lines: string[]) => {
  await page.locator('input[type=file]').setInputFiles({
    name: 'day.csv',
    mimeType: 'text/csv',
    buffer: Buffer.from([callColumns, ...lines].join('\n')),
  });
  await page.getByRole('button', { name: press }).click();
  // The inbound worker looks for new messages every few seconds.
  await expect(page.getByText('Every call in the file has been worked through.')).toBeVisible({ timeout: 40_000 });
};

test('imports a day’s calls, reviews what waits, and shows dispatch on the reports', async ({ page }) => {
  test.setTimeout(240_000);
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  const stamp = String(Date.now()).slice(-8);
  const name = `Day file ${stamp}`;
  const [first, second, third] = [1, 2, 3].map((n) => `T${stamp}-${n}`) as [string, string, string];
  await setUp(page, 'Dispatch file import', name);
  await matchDispatchFile(page, name);

  // In test: read and matched, and nothing added.
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name }).click();
  await page.getByRole('button', { name: 'Start testing' }).click();
  await page.getByRole('link', { name: 'Test with a file' }).click();
  await upload(page, 'Test the file', [`${first},12/20/2026 08:05,THEFT,2,101 Main St,Plano,RPT`]);
  await expect(page.getByText(/1 read and matched\. Nothing was added/)).toBeVisible();
  await keepsLayoutRules(page, 'a test file');
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name }).click();
  await answer(page, 'Turn on', `Turn on ${name}?`);
  await expect(page.getByText(`${name} is on.`)).toBeVisible();

  // Live: two calls want a report, one does not.
  const day = (received: string) => [
    `${first},12/20/2026 ${received},THEFT,2,101 Main St,Plano,RPT`,
    `${second},12/20/2026 09:10,THEFT,3,202 Oak Dr,Plano,RPT`,
    `${third},12/20/2026 10:15,THEFT,3,303 Elm St,Plano,NR`,
  ];
  await page.getByRole('link', { name: 'Import a file' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Import calls' })).toBeVisible();
  const importTo = async (lines: string[]) => {
    const choice = page.getByRole('button', { name: /^Choose which system it is from|Connection/ });
    await expect(page.getByRole('button', { name: 'Import the file' })).toBeVisible();
    if (await choice.isVisible()) {
      await choice.click();
      await page.getByRole('option', { name }).click();
    }
    await upload(page, 'Import the file', lines);
  };
  await importTo(day('08:05'));
  await expect(page.getByText(/2 stored, with something to review/)).toBeVisible();
  await keepsLayoutRules(page, 'an import');

  // The queue: the count in the menu, one accepted and one rejected with the keys.
  await page.getByRole('link', { name: 'See what waits for review' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Incoming review' })).toBeVisible();
  await expect(page.getByRole('link', { name: /^Incoming review.*\d+ waiting/ })).toBeVisible();
  const queue = page.getByRole('list').filter({ has: page.getByRole('link', { name: new RegExp(first) }) });
  await queue.getByRole('link', { name: new RegExp(first) }).click();
  await expect(page.getByRole('heading', { level: 2, name: `THEFT, call ${first}` })).toBeFocused();
  await keepsLayoutRules(page, 'a new report in the queue');
  await page.keyboard.press('a');
  await expect(page.getByText(`THEFT, call ${first}: a draft report was started`)).toBeVisible();
  await expect(page.getByRole('heading', { level: 2, name: `THEFT, call ${second}` })).toBeFocused();
  await page.keyboard.press('r');
  const reject = page.getByRole('dialog', { name: `Reject THEFT, call ${second}?` });
  await keepsLayoutRules(page, 'the rejection');
  await reject.getByText('No report is needed').click();
  await reject.getByRole('button', { name: 'Reject it' }).click();
  await expect(page.getByText(`THEFT, call ${second}: rejected`)).toBeVisible();

  // The calls list finds it by its number, which stays out of the URL, and the call names its report.
  await page.getByRole('link', { name: 'Calls', exact: true }).click();
  await page.getByRole('searchbox', { name: 'Call number or address' }).fill(third);
  await page.getByRole('button', { name: 'Search' }).click();
  await expect(page.getByRole('row').filter({ hasText: third })).toBeVisible();
  await expect(page.getByRole('row').filter({ hasText: first })).toHaveCount(0);
  expect(page.url()).not.toContain(third);
  await page.getByRole('row').filter({ hasText: third }).click();
  await expect(page.getByRole('heading', { level: 1, name: `Call ${third}` })).toBeVisible();
  await keepsLayoutRules(page, 'a call');

  // A report started from the call by hand, with the call beside it.
  await page.getByRole('link', { name: 'Start a report' }).click();
  await expect(page.getByRole('textbox', { name: 'CFS number' })).toHaveValue(third);
  await expect(page.getByRole('complementary', { name: `Call ${third}` })).toContainText('303 Elm St');
  await keepsLayoutRules(page, 'a report beside its call');
  await page.getByRole('button', { name: /Create report/ }).click();
  const dispatch = page.getByRole('region', { name: 'Dispatch' });
  await expect(dispatch.getByRole('link', { name: `Call ${third}` })).toBeVisible();
  await keepsLayoutRules(page, 'dispatch on a report', ofDispatch);

  // Dispatch corrects when it received the first call: compared with the report, accepted, and undone.
  await page.goto('/app/calls/import');
  await importTo(day('08:25'));
  await page.getByRole('link', { name: 'See what waits for review' }).click();
  await page.getByRole('link', { name: new RegExp(`^Change to a report.*${first}`) }).click();
  const time = page.getByRole('radiogroup', { name: 'Reported on' });
  await expect(time.getByRole('radio', { name: /When dispatch received it.*08:25/ })).toBeChecked();
  await expect(time.getByRole('radio', { name: /In the report now.*08:05/ })).toBeVisible();
  await keepsLayoutRules(page, 'a change in the queue');
  await page.getByRole('button', { name: /^Accept/ }).click();
  await expect(page.getByText(`THEFT, call ${first}: the report was changed`)).toBeVisible();
  await page.getByRole('link', { name: 'Open incident', exact: false }).click();
  await expect(dispatch.getByText('changed when it was reported.', { exact: false })).toBeVisible();
  await expect(dispatch.getByText(`Started from a message of ${name}.`)).toBeVisible();
  await expect(dispatch.getByRole('link', { name: 'See what was accepted, or undo it' }).first()).toBeVisible();
  await keepsLayoutRules(page, 'what was accepted on a report', ofDispatch);
  await dispatch.getByRole('link', { name: 'See what was accepted, or undo it' }).last().click();
  await page.getByRole('button', { name: 'Undo the accept…' }).click();
  await page.getByRole('alertdialog', { name: 'Undo the accept?' }).getByRole('button', { name: 'Undo it' }).click();
  await expect(page.getByText('The report has its earlier values back.', { exact: false })).toBeVisible();

  await page.goto('/app/admin/interfaces');
  await page.getByRole('row').filter({ hasText: name }).click();
  await retire(page, name);
  noErrors();
});

test('shows a demo visitor the queue and the calls, and takes no file from them', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.getByRole('link', { name: /^Incoming review/ }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Incoming review' })).toBeVisible();
  await page.getByRole('link', { name: 'Import a file' }).click();
  await expect(page.getByText('Visitors to the demo cannot import a file')).toBeVisible();
  await expect(page.locator('input[type=file]')).toHaveCount(0);
  await page.getByRole('link', { name: 'Calls', exact: true }).first().click();
  await expect(page.getByRole('grid', { name: 'Calls' })).toBeVisible();
  noErrors();
});

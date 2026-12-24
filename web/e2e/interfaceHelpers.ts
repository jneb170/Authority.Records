// What the interface engine's end-to-end tests do alike (interfaces.spec.ts, incoming.spec.ts,
// messages.spec.ts): set up a connection from the
// catalog, answer its questions, match a dispatch file's fields and codes from a sample, and retire it.
import { createRequire } from 'node:module';
import type { Page } from '@playwright/test';
import { expect } from './test';

const card = (page: Page, name: string) =>
  page.getByRole('listitem').filter({ has: page.getByRole('heading', { level: 3, name }) });

/** Sets up a connection from the catalog under a name of its own, and waits for its page. */
export async function setUp(page: Page, connector: string, name: string) {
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

/** Presses a button and says yes to its question, whose own button has the same words unless `confirm` gives others. */
export async function answer(page: Page, press: string, question: string, confirm = press) {
  await page.getByRole('button', { name: press, exact: true }).click();
  await page.getByRole('alertdialog', { name: question }).getByRole('button', { name: confirm, exact: true }).click();
}

export async function retire(page: Page, name: string) {
  await answer(page, 'Retire', `Retire ${name} for good?`);
  await expect(page.getByText(`${name} is retired.`)).toBeVisible();
}

/** The columns the sample has, which a day's file imported later must have too. */
export const callColumns = 'CFS Number,Call Date,Nature,Pri,Address,City,Disposition';

const sample = [
  callColumns,
  '26-1001,12/20/2026 14:05,THEFT,2,100 Main St,Plano,RPT',
  '26-1002,12/20/2026 15:10,JUV PROB,3,200 Oak Dr,Plano,NR',
].join('\n');

/** From a new connection's page: the fields and codes matched from the sample, tested, and the matching put live. */
export async function matchDispatchFile(page: Page, name: string) {
  await page.getByRole('link', { name: 'Match fields' }).click();
  await page.getByRole('button', { name: 'Start matching' }).click();
  await expect(page.getByText('Version 1 is a draft.', { exact: false })).toBeVisible();
  await page
    .locator('input[type=file]')
    .setInputFiles({ name: 'calls.csv', mimeType: 'text/csv', buffer: Buffer.from(sample) });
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
}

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
export const keepsLayoutRules = async (page: Page, state: string, of = /./s) => {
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

/** Uploads a day's calls on the screen open now, and waits for the inbound worker to have been through them. */
export const upload = async (page: Page, press: string, lines: string[]) => {
  await page.locator('input[type=file]').setInputFiles({
    name: 'day.csv',
    mimeType: 'text/csv',
    buffer: Buffer.from([callColumns, ...lines].join('\n')),
  });
  await page.getByRole('button', { name: press }).click();
  // The inbound worker looks for new messages every few seconds.
  await expect(page.getByText('Every call in the file has been worked through.')).toBeVisible({ timeout: 40_000 });
};

/** On a connection's page, makes a key its system calls in with, and comes back to that page. */
export async function makeKey(page: Page, name: string, kind: 'test' | 'live') {
  await page.getByRole('region', { name: 'Set-up' }).getByRole('link', { name: 'Manage its keys' }).click();
  await page.getByRole('button', { name: `Make a ${kind} key` }).click();
  await page.getByRole('button', { name: 'Make the key' }).click();
  const made = page.getByRole('region', { name: `The new ${kind} key` });
  await made.getByRole('button', { name: 'Done' }).click();
  await expect(made).toHaveCount(0);
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name, exact: true }).click();
}

// What the interface engine's end-to-end tests do alike (interfaces.spec.ts, incoming.spec.ts): set up a connection from the
// catalog, answer its questions, match a dispatch file's fields and codes from a sample, and retire it.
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

export async function answer(page: Page, press: string, question: string) {
  await page.getByRole('button', { name: press, exact: true }).click();
  await page.getByRole('alertdialog', { name: question }).getByRole('button', { name: press, exact: true }).click();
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

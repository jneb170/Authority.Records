// Counting the property room (roadmap 1.11 PR 10a, D19): a custodian counts one storage location with a scanner's keystrokes
// alone, finds one item that belongs elsewhere and leaves one unscanned, completes the count and downloads its discrepancy
// report; an item's label and chain of custody download from its page; and an officer names a body camera recording on their
// report. The vehicle lot is counted, where the demo keeps nothing, so no other test's items are in the way.
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { choose, locationId, newVisitor, post, seizedBicycle, storedBicycle, tabTo } from './evidenceHelpers';
import { fillDateTime, watchForErrors } from './helpers';

/** Cancels a count of the location a failed run left open: only one can be open there at a time. */
async function cancelOpenCounts(page: Page, code: string) {
  const id = await locationId(page, code);
  const open = (await (
    await page.request.get(`/api/v1/evidence-inventories?Status=Open&LocationId=${id}&PageSize=50`)
  ).json()) as { items: { id: string }[] };
  for (const count of open.items)
    await post(page, `/api/v1/evidence-inventories/${count.id}/cancel`, { reason: 'Left open by a test' }, 204);
}

/** Presses the button and gives the name of the file it downloads. */
async function downloads(page: Page, button: string): Promise<string> {
  const download = page.waitForEvent('download');
  await page.getByRole('button', { name: button }).click();
  return (await download).suggestedFilename();
}

test('a count by scanner finds what is missing and what does not belong, and prints its report', async ({
  browser,
}) => {
  const officer = await newVisitor(browser);
  const custodian = await newVisitor(browser);
  const missing = await storedBicycle(officer, custodian, 'LOT');
  const elsewhere = await storedBicycle(officer, custodian, 'MAIN-GEN');
  await cancelOpenCounts(custodian, 'LOT');
  const noErrors = watchForErrors(custodian);

  await custodian.goto('/app/evidence');
  await custodian.getByRole('link', { name: 'Inventories and audits' }).click();
  await custodian.getByRole('button', { name: 'Open a count' }).click();
  await choose(custodian, /Location to count/, 'Vehicle lot (LOT)');
  await custodian.getByRole('button', { name: 'Open the inventory' }).click();
  await expect(custodian.getByRole('heading', { level: 1, name: /^Inventory \d+/ })).toBeVisible();

  // The scanner types a tag and Enter; the page says what the count makes of it.
  const tagField = custodian.getByRole('textbox', { name: /Scan or type a tag/ });
  await expect(tagField).toBeFocused();
  await custodian.keyboard.type('LOC:LOT');
  await custodian.keyboard.press('Enter');
  await custodian.keyboard.type(elsewhere.tag.toLowerCase());
  await custodian.keyboard.press('Enter');
  const scanned = custodian.getByRole('list', { name: 'Scanned here, newest first' });
  await expect(scanned.getByRole('listitem').filter({ hasText: elsewhere.tag })).toContainText('Unexpected');
  await expect(tagField).toBeFocused();

  // Wherever the custodian was, the next scan lands in the tag field: after a shelf is chosen from the list, and after the
  // question that completes the count is put aside. A scan of a tag already read changes nothing.
  const recorded = custodian.getByRole('status').filter({ hasText: / recorded\./ });
  await choose(custodian, /Where you are/, /Vehicle lot \(LOT\)/);
  await expect(tagField).toBeFocused();
  await custodian.keyboard.type(elsewhere.tag);
  await custodian.keyboard.press('Enter');
  await expect(recorded).toContainText('2 recorded.');
  await custodian.getByRole('button', { name: 'Complete the inventory' }).click();
  await custodian.getByRole('button', { name: 'Keep counting' }).click();
  await expect(tagField).toBeFocused();
  await custodian.keyboard.type(elsewhere.tag);
  await custodian.keyboard.press('Enter');
  await expect(recorded).toContainText('3 recorded.');
  await custodian.getByRole('button', { name: 'Cancel the inventory' }).click();
  await custodian.getByRole('button', { name: 'Keep it open' }).click();
  await expect(tagField).toBeFocused();

  // Tab alone reaches the button that completes it.
  const complete = custodian.getByRole('button', { name: 'Complete the inventory' });
  await tabTo(custodian, complete);
  await custodian.keyboard.press('Enter');
  const ask = custodian.getByRole('alertdialog', { name: 'Complete the inventory?' });
  await expect(ask).toContainText('not scanned');
  await ask.getByRole('button', { name: 'Complete the inventory' }).click();
  await expect(custodian.getByText(/^The inventory is completed/)).toBeVisible();

  const lines = custodian.getByRole('grid', { name: 'Discrepancies' });
  await expect(lines.getByRole('row').filter({ hasText: missing.tag })).toContainText('Missing');
  await expect(lines.getByRole('row').filter({ hasText: elsewhere.tag })).toContainText('Unexpected');
  expect(await downloads(custodian, 'Print the discrepancy report')).toMatch(/\.pdf$/);

  // The count moved nothing; its papers come from the item's page.
  await custodian.goto(`/app/evidence/${missing.id}`);
  await expect(custodian.getByRole('heading', { level: 1, name: `Tag ${missing.tag}` })).toBeVisible();
  expect(await downloads(custodian, 'Print its label')).toMatch(/\.pdf$/);
  expect(await downloads(custodian, 'Print the chain of custody')).toMatch(/\.pdf$/);

  // An act put right: it was accepted into the lot, but it went to general shelving.
  await custodian.getByRole('button', { name: 'Correct event 2, accepted into storage' }).click();
  const form = custodian.getByRole('form', { name: /^Correct event 2/ });
  await form.getByRole('button', { name: /Storage location/ }).click();
  await custodian.getByRole('option', { name: /General shelving \(MAIN-GEN\)/ }).click();
  await form.getByRole('textbox', { name: /Reason/ }).fill('It was shelved, not parked');
  await form.getByRole('button', { name: 'Record the correction' }).click();
  const chain = custodian.getByRole('list', { name: 'Chain of custody' });
  await expect(chain.getByRole('listitem')).toHaveCount(3);
  await expect(chain).toContainText('Corrects event 2');
  await expect(custodian.getByRole('region', { name: 'Where it is' })).toContainText('General shelving');
  noErrors();
});

test('a body camera recording is named on the report, and withdrawn with a reason', async ({ browser }) => {
  const officer = await newVisitor(browser);
  const noErrors = watchForErrors(officer);
  const { incidentId } = await seizedBicycle(officer);
  await officer.goto(`/app/incidents/${incidentId}`);
  const card = officer.getByRole('region', { name: 'Digital evidence' });
  await card.getByRole('button', { name: 'Add a recording' }).click();
  const form = card.getByRole('form', { name: 'Add a recording' });
  await form.getByRole('button', { name: /System/ }).click();
  await officer.getByRole('option', { name: 'Body-worn camera', exact: true }).click();
  const externalId = `AX-${Date.now()}`;
  await form.getByRole('textbox', { name: /Id in that system/ }).fill(externalId);
  await form.getByRole('button', { name: /What it shows/ }).click();
  await officer.getByRole('option', { name: 'Arrest', exact: true }).click();
  await fillDateTime(form, 'When it was captured', '2026-01-10T09:15');
  await form.getByRole('button', { name: 'Add the recording' }).click();
  await expect(card.getByText('The recording is named on the report.')).toBeVisible();
  const entry = card.getByRole('listitem').filter({ hasText: externalId });
  await expect(entry).toBeVisible();

  await entry.getByRole('button', { name: /^Withdraw/ }).click();
  const dialog = officer.getByRole('dialog', { name: 'Withdraw the recording' });
  await dialog.getByRole('textbox', { name: /Reason/ }).fill('It shows another call');
  await dialog.getByRole('button', { name: 'Withdraw it' }).click();
  await expect(card.getByRole('listitem').filter({ hasText: externalId })).toHaveCount(0);
  noErrors();
});

// Ending the custody of evidence (roadmap 1.11 PR 10b, D14 to D17): a custodian asks to have an item destroyed and cannot approve that;
// a second person approves it; the custodian records the destruction, which waits for its witness. And a hold placed on an item's page,
// which stands in the way until it is lifted.
import { expect, test } from './test';
import { choose, closeReport, newVisitor, storedBicycle } from './evidenceHelpers';
import { watchForErrors } from './helpers';

test('a destruction is asked for, approved by someone else, recorded and left waiting for its witness', async ({
  browser,
}) => {
  test.setTimeout(120_000);
  const custodian = await newVisitor(browser);
  const approver = await newVisitor(browser);
  const officer = await newVisitor(browser);
  // Given up to be destroyed, on a report that is closed: nothing holds it and no time to keep it runs.
  const item = await storedBicycle(officer, custodian, 'MAIN-GEN', 'ForDestruction');
  await closeReport(officer, item.incidentId);
  const noErrors = [custodian, approver].map((p) => watchForErrors(p));

  // Asked for from the item's page.
  await custodian.goto(`/app/evidence/${item.id}`);
  await expect(custodian.getByText('Nothing holds it.')).toBeVisible();
  await custodian.getByRole('link', { name: 'Ask to dispose of it or keep it' }).click();
  await expect(custodian.getByRole('list', { name: 'Items named' })).toContainText(item.tag);
  await choose(custodian, /What should become of it/, 'Destroy');
  await choose(custodian, /How it is destroyed/, /Incinerat/);
  await custodian.getByRole('textbox', { name: /^Reason/ }).fill('The owner gave it up to be destroyed.');
  await custodian.getByRole('button', { name: 'Send the request' }).click();
  await expect(custodian.getByRole('heading', { level: 1, name: /^Disposition request \d+/ })).toBeVisible();
  const address = new URL(custodian.url()).pathname;

  // Whoever asked decides nothing, and is told so.
  await expect(custodian.getByText('You asked for this, so someone else approves or denies it.')).toBeVisible();
  await expect(custodian.getByRole('button', { name: 'Approve' })).toHaveCount(0);

  // The second person finds it in the queue.
  await approver.goto('/app/evidence/dispositions?tab=Requested');
  await approver.locator(`[role="row"][data-href="${address}"]`).click();
  await approver.getByRole('button', { name: 'Approve' }).click();
  await approver.getByRole('button', { name: 'Approve it' }).click();
  await expect(approver.locator(':focus')).toContainText('Approved for 1 item.');
  // Who approved it does not carry it out.
  await expect(approver.getByRole('button', { name: 'Record the destruction' })).toHaveCount(0);

  // The first carries it out, with who watched.
  await custodian.reload();
  await custodian.getByRole('button', { name: 'Record the destruction' }).click();
  // A person of the agency: the server takes no visitor of the demo as a witness, so nobody here can confirm it.
  const people = (await (await custodian.request.get('/api/v1/evidence/people')).json()) as { name: string }[];
  const witness = people[0]?.name ?? '';
  await choose(custodian, /Choose the witness/, witness);
  await custodian.getByRole('button', { name: 'Record the destruction' }).click();
  await expect(custodian.locator(':focus')).toContainText('It counts once the witness confirms it');
  await expect(custodian.getByText(`it counts once ${witness} confirms it as witness`)).toBeVisible();

  const download = custodian.waitForEvent('download');
  await custodian.getByRole('button', { name: 'Print the disposition record' }).click();
  expect((await download).suggestedFilename()).toMatch(/\.pdf$/);
  for (const check of noErrors) check();
});

test('a hold is placed on an item, stands on its page, and is lifted with the reason', async ({ browser }) => {
  const officer = await newVisitor(browser);
  const custodian = await newVisitor(browser);
  const item = await storedBicycle(officer, custodian, 'MAIN-GEN');
  const noErrors = watchForErrors(custodian);
  await custodian.goto(`/app/evidence/${item.id}`);
  const holds = custodian.getByRole('region', { name: 'Holds and how long it is kept' });
  // Its report is a draft, which holds it by itself.
  await expect(holds.getByRole('list', { name: 'Holds in force' })).toContainText('The report is still open');
  await holds.getByRole('button', { name: 'Place a hold on this item' }).click();
  await choose(custodian, /Why it is held/, 'Legal hold');
  await holds.getByRole('button', { name: 'Place the hold' }).click();
  await expect(custodian.locator(':focus')).toContainText('The hold is placed.');
  await holds.getByRole('button', { name: 'Lift the hold: Legal hold' }).click();
  await holds.getByRole('textbox', { name: /^Reason/ }).fill('The letter was withdrawn.');
  await holds.getByRole('button', { name: 'Lift the hold' }).click();
  await expect(custodian.locator(':focus')).toContainText('The hold is lifted.');
  await expect(holds.getByRole('button', { name: /^Lift the hold/ })).toHaveCount(0);
  noErrors();
});

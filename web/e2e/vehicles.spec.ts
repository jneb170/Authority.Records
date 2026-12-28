// The vehicle index (roadmap 1.9, PR 6): create with the VIN warnings and search before create, a plate recorded under
// the lock, the status history, the plate search without the plate reaching the address, and the vehicles on an
// incident. The demo seeds vehicles on its incidents (Modules.Records.UI/Demo/DemoVehicles.cs): the two cars in the
// collision on 26-004377, the Camry among them with its plate KPX2290. Each run adds a vehicle of its own, with a VIN
// and plate made up for it, so a run never meets the last one's duplicate check.
import { expect, test } from './test';
import { openRow, signInAsVisitor, watchForErrors } from './helpers';

/** A run's own 17-character VIN, whose check digit is wrong on purpose (no I, O or Q), and its own plate. */
function madeUp() {
  const chars = 'ABCDEFGHJKLMNPRSTUVWXYZ0123456789';
  const pick = (n: number) => Array.from({ length: n }, () => chars[Math.floor(Math.random() * chars.length)]).join('');
  const body = `${pick(8)}`;
  const tail = pick(8);
  // The 9th character is worked out, then replaced with one that is not the check digit.
  const weights = [8, 7, 6, 5, 4, 3, 2, 10, 0, 9, 8, 7, 6, 5, 4, 3, 2];
  const value = (c: string) =>
    /\d/.test(c)
      ? Number(c)
      : ['AJ', 'BKS', 'CLT', 'DMU', 'ENV', 'FW', 'GPX', 'HY', 'RZ'].findIndex((g) => g.includes(c)) + 1;
  const sum = [...`${body}0${tail}`].reduce((s, c, i) => s + value(c) * (weights[i] ?? 0), 0);
  const check = sum % 11 === 10 ? 'X' : String(sum % 11);
  const wrong = check === '1' ? '2' : '1';
  return { vin: `${body}${wrong}${tail}`, plate: `E2E${pick(4).replace(/[A-Z]/g, '7')}` };
}

test('a new vehicle: the VIN warning and its reason, then a plate under the lock and a status', async ({ page }) => {
  const noErrors = watchForErrors(page, [422]);
  const { vin, plate } = madeUp();
  await signInAsVisitor(page);
  await page.getByRole('navigation', { name: 'Primary' }).getByRole('link', { name: 'Vehicles', exact: true }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Vehicles' })).toBeVisible();
  await page.getByRole('link', { name: /New vehicle/ }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'New vehicle' })).toBeVisible();

  await page.getByRole('textbox', { name: /^VIN as read/ }).fill(vin);
  // The VIN fails the check digit: the screen says so and asks why it is right before it sends anything.
  await expect(page.getByText(/is not the check digit of the others/)).toBeVisible();
  await page.getByRole('textbox', { name: 'Model year' }).fill('1998');
  await page.getByRole('textbox', { name: 'Model', exact: true }).fill('Test hauler');
  await page.getByRole('button', { name: /^Add vehicle/ }).click();
  const summary = page.getByRole('alert').filter({ hasText: /needs? attention/ });
  await expect(summary).toBeFocused();
  await expect(summary).toContainText('Why the VIN is right');
  await page.getByRole('textbox', { name: /^Why the VIN is right/ }).fill('Read twice off the frame');
  await page.getByRole('button', { name: /^Add vehicle/ }).click();

  await expect(page.getByRole('heading', { level: 1, name: /^Vehicle No\. \d+ 1998 Test hauler$/ })).toBeVisible();
  await expect(page.getByText(/Vehicle No\. \d+ added\./)).toBeVisible();
  await expect(page.getByText(/Accepted by override/)).toBeVisible();
  // The VIN never reaches the address.
  expect(page.url()).not.toContain(vin);

  // A plate is part of the shared vehicle: recorded under its lock.
  await expect(page.getByText('Press Modify to record, end or remove a plate.')).toBeVisible();
  await page.getByRole('button', { name: /^Modify/ }).click();
  await page.getByRole('button', { name: 'Record a plate' }).click();
  const dialog = page.getByRole('dialog', { name: 'Record a plate' });
  await dialog.getByRole('textbox', { name: /^Plate number/ }).fill(plate);
  await dialog.getByText('State unknown').click();
  await dialog.getByRole('button', { name: 'Record plate' }).click();
  await expect(page.getByText(`Plate ${plate} recorded.`)).toBeVisible();
  await expect(page.getByRole('heading', { name: `${plate} (state unknown)` })).toBeVisible();
  await page.getByRole('button', { name: /^Release/ }).click();
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();

  // A status is the agency's own report fact: no lock.
  await page.getByRole('button', { name: 'Record a status' }).click();
  const status = page.getByRole('dialog', { name: 'Record a status' });
  await status.getByRole('button', { name: /Status/ }).click();
  await page.getByRole('option', { name: /Towed/ }).click();
  await status.getByRole('button', { name: 'Record status' }).click();
  await expect(page.getByText('Towed recorded.')).toBeVisible();
  await expect(page.getByRole('region', { name: 'Status' }).getByRole('heading', { name: 'Towed' })).toBeVisible();
  noErrors();
});

test('the plate search finds a vehicle by part of its plate without the plate reaching the address', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/vehicles');
  const search = page.getByRole('search', { name: 'Search by plate or VIN' });
  await search.getByRole('searchbox', { name: /^Plate/ }).fill('KPX22*');
  await search.getByRole('button', { name: 'Search', exact: true }).click();
  const found = page.getByRole('grid', { name: 'Vehicles found by plate or VIN' });
  await expect(found.getByText('KPX2290 (TX)')).toBeVisible();
  expect(page.url()).not.toMatch(/KPX/i);
  await found.getByRole('row').filter({ hasText: 'KPX2290' }).first().click();
  await expect(page.getByRole('heading', { level: 1, name: /Camry/ })).toBeVisible();
  // Its past plate is kept as history.
  await expect(page.getByRole('region', { name: 'Plates' }).getByText('Ended')).toBeVisible();
  noErrors();
});

test('the vehicles on an incident: numbered, with the plate seen and the report’s facts', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/incidents?q=26-004377');
  await page.getByRole('row').filter({ hasText: '26-004377' }).first().click();
  const panel = page.getByRole('region', { name: 'Vehicles', exact: true });
  await expect(panel.getByRole('heading', { name: /^Vehicle 1:/ })).toBeVisible();
  await expect(panel.getByRole('heading', { name: /^Vehicle 2:/ })).toBeVisible();
  // Read, each vehicle is a short row; opened, it holds the report's facts.
  await expect(panel.getByText('Plate seen')).toHaveCount(0);
  await openRow(panel.getByRole('listitem').filter({ has: page.getByRole('heading', { name: /^Vehicle 1:/ }) }));
  await expect(panel.getByText('Plate seen').first()).toBeVisible();
  noErrors();
});

// The Picklists screens (classic retirement B5): the classic addresses land on them, and an administrator finds a list,
// adds an item, changes it and switches it off. Visitors are Supervisors, who hold admin.picklists and picklist.read but
// not admin.code-tables, so the NCIC load is not offered to them. The item is the test's own and is left switched off.
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

test('the classic picklist addresses land on the React screens, where an item is added, changed and switched off', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);

  await page.goto('/admin/picklists?returnUrl=https://example.org');
  await expect(page).toHaveURL(/\/app\/admin\/picklists$/);
  await expect(page.getByRole('heading', { level: 1, name: 'Picklists' })).toBeVisible();
  await page.getByRole('searchbox', { name: /^Find a picklist/ }).fill('court');
  await page.getByRole('link', { name: 'Court', exact: true }).click();
  await expect(page).toHaveURL(/\/app\/admin\/picklists\/Court$/);
  await expect(page.getByRole('heading', { level: 1, name: 'Court' })).toBeVisible();

  const code = `E2E${Date.now()}`;
  await page.getByRole('button', { name: /^Add item/ }).click();
  const add = page.getByRole('dialog', { name: 'Add an item to Court' });
  await add.getByRole('textbox', { name: /^Code/ }).fill(code);
  await add.getByRole('textbox', { name: /^Label/ }).fill(`Court ${code}`);
  await add.getByRole('button', { name: 'Add' }).click();
  await expect(page.getByText(`“Court ${code}” is added to Court.`)).toBeVisible();

  await page.getByRole('button', { name: `Change Court ${code}` }).click();
  const change = page.getByRole('dialog', { name: `Change “Court ${code}”` });
  await change.getByRole('textbox', { name: /^Label/ }).fill(`Court ${code} north`);
  await change.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByText(`“Court ${code} north” is saved.`)).toBeVisible();

  await page.getByRole('button', { name: `Switch off Court ${code} north` }).click();
  await expect(page.getByText(`“Court ${code} north” is switched off`)).toBeVisible();
  await expect(page.getByRole('button', { name: `Switch on Court ${code} north` })).toBeVisible();

  // A list's classic address carries its type; one with an NCIC table shows it, without the load for a Supervisor.
  await page.goto('/admin/picklists/EyeColor');
  await expect(page).toHaveURL(/\/app\/admin\/picklists\/EyeColor$/);
  const ncic = page.getByRole('region', { name: 'NCIC code table' });
  await expect(ncic).toContainText('The NCIC EYE table');
  await expect(ncic.getByRole('button', { name: 'Load NCIC codes' })).toHaveCount(0);
  noErrors();
});

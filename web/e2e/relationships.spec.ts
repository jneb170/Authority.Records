// The Relationships screen (classic retirement B3): a record's related records, opened from the record's screen, each
// one opening its own record through its type's by-number route; the five classic addresses redirect to it
// (ClassicRedirects.cs). On the seeded demo data: incident and name 10000, location 20000 (the run-demo skill).
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

test('an incident opens its related records, and a related record opens its own screen', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/incidents/by-number/10000');
  await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}/);

  await page.getByRole('link', { name: 'Related records' }).click();
  await expect(page).toHaveURL(/\/app\/incidents\/by-number\/10000\/relationships$/);
  await expect(page.getByRole('heading', { level: 1, name: /^Records related to / })).toBeVisible();
  const groups = page.getByRole('region');
  await expect(groups.first()).toBeVisible();

  const related = groups.first().getByRole('listitem').first().getByRole('link');
  await related.click();
  // The by-number route replaces itself with the record's own address.
  await expect(page).toHaveURL(/\/app\/(arrests|citations|names|locations|incidents)\/[0-9a-f-]{36}/);
  await page.goBack();
  await expect(page).toHaveURL(/\/relationships$/);

  await page.getByRole('link', { name: /Back to the incident/ }).click();
  await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}/);
  noErrors();
});

for (const [address, target] of [
  ['/incidents/10000/relationships', '/app/incidents/by-number/10000/relationships'],
  ['/names/10000/relationships', '/app/names/by-number/10000/relationships'],
  ['/locations/20000/relationships', '/app/locations/by-number/20000/relationships'],
] as const) {
  test(`the classic address ${address} lands on the Relationships screen`, async ({ page }) => {
    const noErrors = watchForErrors(page);
    await signInAsVisitor(page);
    await page.goto(address);
    await expect(page).toHaveURL(new RegExp(`${target.replace(/\//g, '\\/')}$`));
    await expect(page.getByRole('heading', { level: 1, name: /^Records related to / })).toBeVisible();
    noErrors();
  });
}

test('a name and a location open by their record number', async ({ page }) => {
  const noErrors = watchForErrors(page, [404]);
  await signInAsVisitor(page);
  await page.goto('/app/names/by-number/10000');
  await expect(page).toHaveURL(/\/app\/names\/[0-9a-f-]{36}$/);
  await page.goto('/app/locations/by-number/20000');
  await expect(page).toHaveURL(/\/app\/locations\/[0-9a-f-]{36}$/);
  await page.goto('/app/locations/by-number/999999999');
  await expect(page.getByText(/not found|no location/i).first()).toBeVisible();
  noErrors();
});

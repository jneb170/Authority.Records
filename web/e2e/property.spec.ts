// The property index (roadmap 1.10, PR 5): create with search before create and the duplicate check, edit under the
// lock, search by serial without the number reaching the address, and property on an incident. The demo seeds five
// items on its incidents (Modules.Records.UI/Demo/DemoProperty.cs), the laptop (serial 7HXQ2T3) on 26-004583 among
// them. The pickup truck on 26-004595 names its vehicle record (1.9 D24) and so holds no serial of its own: the tests
// that find an item by its number add one of their own.
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

/** Chooses an option of a React Aria select by the select's label and the option's name. */
async function choose(page: Page, label: RegExp | string, option: RegExp | string) {
  await page.getByRole('button', { name: label }).click();
  await page.getByRole('option', { name: option }).click();
}

/**
 * Types into a picker as a user does, scrolled into view and focused first: fill() can scroll the page after the list
 * has opened, and React Aria closes a popover when the page under it scrolls. Then chooses the option.
 */
async function pick(page: Page, picker: ReturnType<Page['getByRole']>, text: string, option: RegExp) {
  await picker.scrollIntoViewIfNeeded();
  await picker.focus();
  await page.keyboard.type(text);
  await page.getByRole('option', { name: option }).first().click();
}

/** Adds an item through the API as the signed-in user, for the tests that start from one. */
async function addItem(page: Page, details: Record<string, unknown>): Promise<string> {
  const token = (await (await page.request.get('/api/v1/auth/antiforgery')).json()) as {
    headerName: string;
    requestToken: string;
  };
  const response = await page.request.post('/api/v1/property', {
    headers: { [token.headerName]: token.requestToken },
    data: { details },
  });
  expect(response.status(), await response.text()).toBe(201);
  return ((await response.json()) as { id: string }).id;
}

test('a new item: possible matches while typing, the duplicate check, then created past it', async ({ page }) => {
  const noErrors = watchForErrors(page, [409]);
  await signInAsVisitor(page);
  await page.getByRole('navigation', { name: 'Primary' }).getByRole('link', { name: 'Property', exact: true }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Property' })).toBeVisible();
  await page.getByRole('link', { name: /New item/ }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'New property item' })).toBeVisible();

  // The client checks first: a description and the identifiable answer are required, nothing defaults them.
  await page.getByRole('button', { name: /^Add item/ }).click();
  const summary = page.getByRole('alert').filter({ hasText: 'need attention' });
  await expect(summary).toBeFocused();
  await expect(summary).toContainText('Property description: Choose a property description.');
  await expect(summary).toContainText('Say whether the item can be told apart');

  await choose(page, /Property description/, /07 · Computer Hardware/);
  await choose(page, /Can it be told apart/, /^Yes/);
  await page.getByRole('textbox', { name: 'Make or brand' }).fill('Dell');
  await page.getByRole('textbox', { name: 'Model' }).fill('Latitude 5440');
  await page.getByRole('textbox', { name: /Serial number as marked/ }).fill('7HXQ-2T3');

  // Search before create: the seeded laptop with the same serial and make.
  const live = page.getByRole('region', { name: 'Possible matches already in the index' });
  await expect(live.getByText(/possible match/)).toBeVisible();
  await expect(live.getByRole('link', { name: /Latitude 5440/ }).first()).toBeVisible();
  await expect(live).toContainText('Same serial number and the same make');
  // The number never reaches the address.
  expect(page.url()).not.toMatch(/7HXQ/i);

  await page.getByRole('button', { name: /^Add item/ }).click();
  const review = page.getByRole('region', { name: 'Possible duplicate: check before adding' });
  await expect(review.getByRole('heading', { name: 'Possible duplicate: check before adding' })).toBeFocused();
  await review.getByRole('button', { name: 'Add as a new item anyway' }).click();
  await expect(review.getByText('Tick the box to confirm you have checked these items.')).toBeVisible();
  await review.getByText('I have checked these items and this is a different item').click();
  await review.getByRole('button', { name: 'Add as a new item anyway' }).click();

  await expect(page.getByRole('heading', { level: 1, name: /Dell Latitude 5440/ })).toBeVisible();
  await expect(page.getByText(/Property item No\. \d+ added\./)).toBeVisible();
  const crossReferences = page.getByRole('region', { name: 'Cross-references' });
  await expect(crossReferences.getByRole('link', { name: /Latitude 5440/ }).first()).toBeVisible();
  expect(page.url()).not.toMatch(/7HXQ/i);
  noErrors();
});

test('editing an item under its lock: a client error in the summary, then a save', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const id = await addItem(page, {
    propertyDescriptionCode: '04',
    isIdentifiable: true,
    make: 'Trek',
    model: 'FX 2',
    serialNumberState: 'Known',
    serialNumber: `WTU${Date.now()}`,
    color: 'BLU',
  });
  await page.goto(`/app/property/${id}`);
  await expect(page.getByRole('heading', { level: 1, name: /Trek FX 2/ })).toBeVisible();
  await expect(page.getByRole('textbox', { name: 'Colour' })).toHaveAttribute('readonly', '');

  await page.getByRole('button', { name: /^Modify/ }).click();
  await expect(page.getByText('You are editing')).toBeVisible();
  const serial = page.getByRole('textbox', { name: /Serial number as marked/ });
  await serial.fill('');
  await page.getByRole('button', { name: /^Save/ }).click();
  const summary = page.getByRole('alert').filter({ hasText: 'needs attention' });
  await expect(summary).toBeFocused();
  await expect(summary).toContainText('Enter the serial number');

  await choose(page, /Serial number/, /^Unknown/);
  await page.getByRole('textbox', { name: 'Colour' }).fill('RED');
  await page.getByRole('button', { name: /^Save/ }).click();
  await expect(page.getByText('Saved.')).toBeVisible();
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
  await expect(page.getByRole('textbox', { name: 'Colour' })).toHaveValue('RED');
  await expect(page.getByRole('textbox', { name: /Serial number as marked/ })).toHaveCount(0);
  noErrors();
});

test('search by part of a serial: the number stays out of the address', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/property');
  await expect(page.getByRole('heading', { level: 1, name: 'Property' })).toBeVisible();

  // Text shaped like a serial in a list filter is held back: the filters go into the address.
  await page.getByRole('searchbox', { name: 'Description contains' }).fill('1FTEW1E50KFA12345');
  await page.keyboard.press('Enter');
  await expect(page.getByText('That looks like a serial or owner-applied number.', { exact: false })).toBeVisible();
  expect(page.url()).not.toMatch(/1FTEW/i);
  await page.getByRole('searchbox', { name: 'Description contains' }).fill('');

  // An item of this run's own, found by part of its serial typed loosely.
  const digits = `${Date.now()}`;
  const model = `Marlin ${digits.slice(-6)}`;
  await addItem(page, {
    propertyDescriptionCode: '04',
    isIdentifiable: true,
    make: 'Trek',
    model,
    serialNumberState: 'Known',
    serialNumber: `KX${digits}`,
  });
  const part = digits.slice(0, 8);
  const inAddress = new RegExp(`kx|${part}`, 'i');
  const box = page.getByRole('searchbox', { name: /Serial or owner-applied number contains/ });
  await box.fill(`kx ${part}`);
  await page.keyboard.press('Enter');
  const results = page.getByRole('grid', { name: 'Items found by number' });
  await expect(results.getByRole('rowheader', { name: new RegExp(model) })).toBeVisible();
  expect(page.url()).not.toMatch(inAddress);

  await results.getByRole('row', { name: new RegExp(model) }).click();
  await expect(page.getByRole('heading', { level: 1, name: new RegExp(`Trek ${model}`) })).toBeVisible();
  expect(page.url()).not.toMatch(inAddress);
  await page.goBack();
  await expect(page.getByRole('heading', { level: 1, name: 'Property' })).toBeVisible();
  expect(page.url()).not.toMatch(inAddress);
  noErrors();
});

test('property on an incident: link an item in a role with its facts, edit the facts, link again, take it off', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const digits = `${Date.now()}`;
  const model = `Marlin ${digits.slice(-6)}`;
  const item = new RegExp(`Trek ${model}`);
  await addItem(page, {
    propertyDescriptionCode: '04',
    isIdentifiable: true,
    make: 'Trek',
    model,
    serialNumberState: 'Known',
    serialNumber: `KX${digits}`,
  });
  await page.goto('/app/incidents/new');
  await page.getByRole('textbox', { name: 'Description' }).fill(`Property ${Date.now()}`);
  await page.getByRole('button', { name: /Create report/ }).click();
  await expect(page.getByText('You are editing')).toBeVisible();

  const section = page.getByRole('region', { name: 'Property', exact: true });
  await expect(section.getByText('No property is listed on this report.')).toBeVisible();
  await section.getByRole('button', { name: 'Add property' }).click();
  const add = section.getByRole('region', { name: 'Add property to the report' });
  await expect(add.getByRole('heading', { name: 'Add property to the report' })).toBeFocused();

  // Found by part of the serial: a POST, never a query string.
  await pick(page, add.getByRole('combobox', { name: /Item in the property index/ }), `KX${digits.slice(0, 8)}`, item);
  await expect(add.getByText(new RegExp(`Item: Trek ${model}`))).toBeVisible();
  await choose(page, /Role on this report/, 'Stolen');
  await add.getByRole('textbox', { name: /Total value/ }).fill('31500');
  await add.getByRole('button', { name: 'Put on the report' }).click();

  await expect(section.getByText(new RegExp(`Trek ${model} .* put on the report\\.`))).toBeVisible();
  const entry = section.getByRole('listitem', { name: new RegExp(`Item 1: Trek ${model}`) });
  await expect(entry).toContainText('Stolen');
  await expect(entry).toContainText('$31,500');

  await entry.getByRole('button', { name: /Edit the facts/ }).click();
  const facts = entry.getByRole('form', { name: /The report’s facts about item 1/ });
  await facts.getByRole('textbox', { name: /Total value/ }).fill('29000');
  await facts.getByRole('textbox', { name: 'Remarks' }).fill('Value from the dealer invoice.');
  await facts.getByRole('button', { name: 'Save the facts' }).click();
  await expect(section.getByText("The report's facts about item 1 saved.")).toBeVisible();
  await expect(entry).toContainText('$29,000');
  await expect(entry).toContainText('Value from the dealer invoice.');

  // The same item in the same role again: the entry is there already, and the facts sent are not applied.
  await section.getByRole('button', { name: 'Add property' }).click();
  await pick(page, add.getByRole('combobox', { name: /Item in the property index/ }), `KX${digits.slice(0, 8)}`, item);
  await choose(page, /Role on this report/, 'Stolen');
  await add.getByRole('textbox', { name: /Total value/ }).fill('1');
  await add.getByRole('button', { name: 'Put on the report' }).click();
  await expect(section.getByText(/is already on this report in that role/)).toBeVisible();
  await expect(entry).toContainText('$29,000');

  await entry.getByRole('button', { name: /Take off the report/ }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Take it off' }).click();
  await expect(section.getByText('No property is listed on this report.')).toBeVisible();
  noErrors();
});

test('a property item that does not exist says so', async ({ page }) => {
  await signInAsVisitor(page);
  await page.goto('/app/property/00000000-0000-4000-8000-000000000000');
  await expect(page.getByRole('heading', { level: 1, name: 'Property item not found' })).toBeVisible();
  await page.goto('/app/property/not-an-id');
  await expect(page.getByRole('heading', { level: 1, name: 'Property item not found' })).toBeVisible();
});

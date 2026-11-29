import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

async function openLocations(page: Page) {
  await page.getByRole('navigation', { name: 'Primary' }).getByRole('link', { name: 'Locations' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Locations' })).toBeVisible();
}

/** Opens a location nobody has locked; `which` keeps tests that leave a lock behind apart. */
async function openFreeLocation(page: Page, which: number) {
  await page.locator('[role="row"][data-href]').filter({ hasText: 'Not locked' }).nth(which).click();
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
}

test('the list sorts and pages in the URL and keeps the typed address out of it, and Back restores both', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await openLocations(page);

  await page.getByRole('searchbox', { name: /Address or place/ }).fill('15th');
  await page.getByRole('button', { name: 'Search' }).click();
  const rows = page.locator('[role="row"][data-href]');
  await expect(rows.first()).toContainText('15th');
  // The address is in the history entry, never the address bar (#342).
  await expect(page).not.toHaveURL(/15th/);

  const city = page.getByRole('columnheader', { name: /City/ });
  await city.click();
  await expect(page).toHaveURL(/sort=city/);
  await expect(city).toHaveAttribute('aria-sort', /ascending|descending/);

  await page.goBack();
  await expect(page).not.toHaveURL(/sort=city/);
  await expect(page.getByRole('searchbox', { name: /Address or place/ })).toHaveValue('15th');
  await expect(rows.first()).toContainText('15th');
  await page.getByRole('button', { name: 'Clear' }).click();
  await expect(page.getByRole('searchbox', { name: /Address or place/ })).toHaveValue('');
  noErrors();
});

test('editing under the lock: a client error in the summary, then a save that is read back', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await openLocations(page);
  await openFreeLocation(page, 0);

  await page.keyboard.press('F2');
  await expect(page.getByText('You are editing')).toBeVisible();
  const street = page.getByRole('textbox', { name: /Street name/ });
  const original = await street.inputValue();
  await street.fill('   ');
  await page.keyboard.press('Alt+s');
  const summary = page.getByRole('alert').filter({ hasText: 'needs attention' });
  await expect(summary).toBeFocused();
  await summary.getByRole('link', { name: /Street name/ }).click();
  await expect(street).toBeFocused();

  await street.fill(original);
  const comment = `Gate code with dispatch ${Date.now()}`;
  await page.getByRole('textbox', { name: 'Comments' }).fill(comment);
  await page.getByRole('button', { name: /^Save/ }).click();
  await expect(page.getByText('Saved.')).toBeVisible();
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
  await page.reload();
  await expect(page.getByRole('textbox', { name: 'Comments' })).toHaveValue(comment);
  noErrors();
});

test('a newer read landing while editing keeps the edit, and the save over it is still refused', async ({ page }) => {
  // The record's read stays fresh for 15 s: a controlled clock lets the focus refetch bring the newer read on screen.
  await page.clock.install();
  const noErrors = watchForErrors(page, [409]);
  await signInAsVisitor(page);
  await openLocations(page);
  await openFreeLocation(page, 3);
  const id = new URL(page.url()).pathname.split('/').pop() ?? '';

  await page.getByRole('button', { name: /^Modify/ }).click();
  await expect(page.getByText('You are editing')).toBeVisible();
  const comments = page.getByRole('textbox', { name: 'Comments' });
  await comments.fill('Changed on screen, not saved yet.');

  // Another save moves the version and changes a field this user did not touch.
  const read = (await (await page.request.get(`/api/v1/locations/${id}`)).json()) as Record<string, unknown>;
  const token = (await (await page.request.get('/api/v1/auth/antiforgery')).json()) as {
    headerName: string;
    requestToken: string;
  };
  const place = `Saved elsewhere ${Date.now() % 100000}`;
  const fields = [
    'streetNumber',
    'preDirectionId',
    'streetAddress',
    'streetTypeId',
    'postDirectionId',
    'aptSuite',
    'city',
    'stateId',
    'zip',
    'countryId',
    'coordinates',
    'address',
    'comments',
  ];
  const elsewhere = await page.request.put(`/api/v1/locations/${id}`, {
    headers: { [token.headerName]: token.requestToken },
    data: {
      ...Object.fromEntries(fields.map((f) => [f, read[f] ?? null])),
      commonPlaceName: place,
      expectedVersion: read.version,
    },
  });
  expect(elsewhere.status(), await elsewhere.text()).toBeLessThan(300);

  // The newer read lands on screen: the untouched field follows it, the edit stays.
  await page.clock.fastForward('00:40');
  await page.evaluate(() => window.dispatchEvent(new Event('visibilitychange')));
  await expect(page.getByRole('textbox', { name: 'Common place name' })).toHaveValue(place);
  await expect(comments).toHaveValue('Changed on screen, not saved yet.');

  // The edit began from the version before that save: saving it is refused, not saved over the other change.
  await page.getByRole('button', { name: /^Save/ }).click();
  await expect(page.getByText(/Someone else saved this location after you started editing/)).toBeVisible();
  await expect(comments).toHaveValue('Changed on screen, not saved yet.');
  noErrors();
});

test('a location another user is editing is read only and says who when Modify is refused', async ({ browser }) => {
  const a = await (await browser.newContext()).newPage();
  const b = await (await browser.newContext()).newPage();
  await signInAsVisitor(a);
  await openLocations(a);
  await openFreeLocation(a, 1);
  const url = a.url();
  await a.getByRole('button', { name: /^Modify/ }).click();
  await expect(a.getByText('You are editing')).toBeVisible();

  await signInAsVisitor(b);
  await b.goto(url);
  await expect(b.getByText(/Read only while/)).toBeVisible();
  // Named, not "another user": the lock badge reads the holder's display name.
  await expect(b.getByText(/Locked · Demo Visitor/).first()).toBeVisible();
  // The server refuses a delete while another user holds the lock, so it is not offered.
  await expect(b.getByRole('button', { name: 'Delete location' })).toHaveCount(0);
  await expect(b.getByRole('textbox', { name: 'Comments' })).toHaveAttribute('readonly', '');
  // Modify asks the server, which refuses and names the holder (take-over: lock-takeover.spec.ts).
  await b.getByRole('button', { name: /^Modify/ }).click();
  await expect(b.getByRole('alert').filter({ hasText: /is editing this location/ })).toBeVisible();
  await expect(b.getByRole('textbox', { name: 'Comments' })).toHaveAttribute('readonly', '');

  await a.getByRole('button', { name: /^Release/ }).click();
  await expect(a.getByRole('button', { name: /^Modify/ })).toBeVisible();
  await a.context().close();
  await b.context().close();
});

test('releasing with unsaved changes asks first, and Cancel keeps them', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await openLocations(page);
  await openFreeLocation(page, 2);
  await page.getByRole('button', { name: /^Modify/ }).click();
  const place = page.getByRole('textbox', { name: /Common place name/ });
  await place.fill('A change I have not saved');
  await page.getByRole('button', { name: /^Release/ }).click();
  const dialog = page.getByRole('alertdialog', { name: 'Discard your changes?' });
  await expect(dialog.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await dialog.getByRole('button', { name: 'Cancel' }).click();
  await expect(place).toHaveValue('A change I have not saved');
  await page.getByRole('button', { name: /^Release/ }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Discard and release' }).click();
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
  noErrors();
});

test('an address that is not a location is said to be not found', async ({ page }) => {
  await signInAsVisitor(page);
  await page.goto('/app/locations/00000000-0000-4000-8000-000000000000');
  await expect(page.getByRole('heading', { level: 1, name: 'Location not found' })).toBeVisible();
  await page.goto('/app/locations/not-an-id');
  await expect(page.getByRole('heading', { level: 1, name: 'Location not found' })).toBeVisible();
});

test('a new location: the index is searched first, then Save and new keeps the city for the next one', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await openLocations(page);
  await page.keyboard.press('Alt+n');
  await expect(page.getByRole('heading', { level: 1, name: 'New location' })).toBeVisible();

  // The seeded index has 1200 E 15th St in Plano: typing it shows the existing records before anything is created.
  await page.getByRole('textbox', { name: /Street #/ }).fill('1200');
  await page.getByRole('textbox', { name: /Street name/ }).fill('E 15th Street');
  await page.getByRole('textbox', { name: /^City/ }).fill('Plano');
  await page.getByRole('textbox', { name: /^ZIP/ }).focus();
  const matches = page.getByRole('region', { name: 'Already in the index' });
  await expect(matches.getByRole('status')).toContainText('at number 1200');
  await expect(matches.getByRole('link', { name: /1200 E 15th St/ }).first()).toBeVisible();

  // A different unit at that address is still its own record.
  const unit = `Unit ${Date.now() % 100000}`;
  await page.getByRole('textbox', { name: /Apt \/ suite/ }).fill(unit);
  await page.getByRole('button', { name: /^Save and new/ }).click();
  await expect(page.getByText(/Location #\d+/).first()).toBeVisible();
  await expect(page.getByRole('textbox', { name: /^City/ })).toHaveValue('Plano');
  await expect(page.getByRole('textbox', { name: /Street name/ })).toHaveValue('');
  await expect(page.getByRole('textbox', { name: /Street #/ })).toBeFocused();

  // Only carried-over values on the form: leaving does not ask.
  await page.getByRole('link', { name: 'Locations', exact: true }).first().click();
  await expect(page.getByRole('heading', { level: 1, name: 'Locations' })).toBeVisible();
  noErrors();
});

test('a new location from the keyboard alone opens the record it created', async ({ page }) => {
  await signInAsVisitor(page);
  await page.goto('/app/locations/new');
  await expect(page.getByRole('heading', { level: 1, name: 'New location' })).toBeVisible();
  const street = `Keyboard ${Date.now() % 100000}`;
  await page.getByRole('textbox', { name: /Street name/ }).focus();
  await page.keyboard.type(street);
  await page.getByRole('textbox', { name: /^City/ }).focus();
  await page.keyboard.type('Plano');
  await page.keyboard.press('Alt+s');
  await expect(page.getByRole('heading', { level: 1, name: street })).toBeVisible();
  await expect(page.getByText(/Location #\d+ created\./)).toBeVisible();
});

test('leaving a new location with entered data asks first', async ({ page }) => {
  await signInAsVisitor(page);
  await page.goto('/app/locations/new');
  await page.getByRole('textbox', { name: /Street name/ }).fill('Half typed');
  await page.getByRole('button', { name: /^Cancel/ }).click();
  const dialog = page.getByRole('alertdialog', { name: 'Leave without saving?' });
  await expect(dialog.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await dialog.getByRole('button', { name: 'Cancel' }).click();
  await expect(page.getByRole('textbox', { name: /Street name/ })).toHaveValue('Half typed');
});

test('the same address typed again is found, whatever way it is typed or was stored', async ({ page }) => {
  await signInAsVisitor(page);
  await page.goto('/app/locations/new');
  const word = `Zebulon${Date.now() % 100000}`;
  const fill = async (street: string) => {
    await page.getByRole('textbox', { name: /Street #/ }).fill('4521');
    await page.getByRole('textbox', { name: /Street name/ }).fill(street);
    await page.getByRole('textbox', { name: /^City/ }).fill('Plano');
    await page.getByRole('textbox', { name: /^ZIP/ }).focus();
  };
  // Stored with the direction and type inside the street name, as typed; typed again the long way, with periods.
  await fill(`N ${word} Ave`);
  await page.getByRole('button', { name: /^Save and new/ }).click();
  await expect(page.getByText(/Location #\d+/).first()).toBeVisible();
  await fill(`North ${word} Avenue.`);
  const matches = page.getByRole('region', { name: 'Already in the index' });
  await expect(matches.getByRole('status')).toContainText('1 at number 4521');
  await expect(matches.getByRole('link', { name: new RegExp(word) })).toBeVisible();
});

test('deleting a location returns to the list, where Undo restores it', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/locations/new');
  const street = `Deleted ${Date.now() % 100000}`;
  await page.getByRole('textbox', { name: /Street name/ }).fill(street);
  await page.getByRole('textbox', { name: /^City/ }).fill('Plano');
  await page.keyboard.press('Alt+s');
  await expect(page.getByRole('heading', { level: 1, name: street })).toBeVisible();
  await expect(page.getByText('by you')).toBeVisible();

  // Deleted while editing: the lock is released first, so the restored record is not left locked.
  await page.keyboard.press('F2');
  await expect(page.getByText('You are editing')).toBeVisible();
  await page.getByRole('button', { name: 'Delete location' }).click();
  const dialog = page.getByRole('alertdialog', { name: /Delete location #\d+\?/ });
  await expect(dialog.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await dialog.getByRole('button', { name: 'Delete' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Locations' })).toBeVisible();
  await expect(page.getByText(/Location #\d+ deleted\./)).toBeVisible();

  await page.getByRole('button', { name: 'Undo' }).click();
  await expect(page.getByRole('heading', { level: 1, name: street })).toBeVisible();
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
  await expect(page.getByText('Locked by you')).toHaveCount(0);
  noErrors();
});

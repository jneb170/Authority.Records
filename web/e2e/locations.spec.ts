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

/** The optional fields, one line until they hold something. */
async function openAbout(page: Page) {
  const add = page.getByRole('button', { name: /^Add .*comments$/ });
  if (await add.isVisible()) await add.click();
  await expect(page.getByRole('textbox', { name: 'Comments' })).toBeVisible();
}

test('the list sorts and pages in the URL and keeps the typed address out of it, and Back restores both', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await openLocations(page);

  await page.getByRole('searchbox', { name: /Address or place/ }).fill('Marlow');
  await page.getByRole('button', { name: 'Search' }).click();
  const rows = page.locator('[role="row"][data-href]');
  await expect(rows.first()).toContainText('Marlow');
  // The address is in the history entry, never the address bar (#342).
  await expect(page).not.toHaveURL(/Marlow/);

  const city = page.getByRole('columnheader', { name: /City/ });
  await city.click();
  await expect(page).toHaveURL(/sort=city/);
  await expect(city).toHaveAttribute('aria-sort', /ascending|descending/);

  await page.goBack();
  await expect(page).not.toHaveURL(/sort=city/);
  await expect(page.getByRole('searchbox', { name: /Address or place/ })).toHaveValue('Marlow');
  await expect(rows.first()).toContainText('Marlow');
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
  await openAbout(page);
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
  await openAbout(page);
  const comments = page.getByRole('textbox', { name: 'Comments' });
  await comments.fill('Changed on screen, not saved yet.');

  // Another save moves the version and changes a field this user did not touch.
  const read = (await (await page.request.get(`/api/v1/locations/${id}`)).json()) as Record<string, unknown>;
  const token = (await (await page.request.get('/api/v1/auth/antiforgery')).json()) as {
    headerName: string;
    requestToken: string;
  };
  const place = `Saved elsewhere ${Date.now() % 100000}`;
  // Whole, as the form saves it.
  const fields = [
    'kind',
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
    'crossPreDirectionId',
    'crossStreetName',
    'crossStreetTypeId',
    'crossPostDirectionId',
    'latitude',
    'longitude',
    'coordinateSource',
    'address',
    'comments',
  ];
  const elsewhere = await page.request.put(`/api/v1/locations/${id}`, {
    headers: { [token.headerName]: token.requestToken },
    data: {
      ...Object.fromEntries(fields.map((f) => [f, read[f] ?? null])),
      placeNames: [place],
      expectedVersion: read.version,
    },
  });
  expect(elsewhere.status(), await elsewhere.text()).toBeLessThan(300);

  // The newer read lands on screen: the untouched field follows it, the edit stays.
  await page.clock.fastForward('00:40');
  await page.evaluate(() => window.dispatchEvent(new Event('visibilitychange')));
  await expect(page.getByRole('textbox', { name: 'Place name' })).toHaveValue(place);
  await expect(comments).toHaveValue('Changed on screen, not saved yet.');

  // The edit began from the version before that save: saving it is refused, not saved over the other change.
  await page.getByRole('button', { name: /^Save/ }).click();
  await expect(page.getByText(/Someone saved this location after you started editing/)).toBeVisible();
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
  await expect(b.getByRole('textbox', { name: /^City/ })).toHaveAttribute('readonly', '');
  // Modify asks the server, which refuses and names the holder (take-over: lock-takeover.spec.ts).
  await b.getByRole('button', { name: /^Modify/ }).click();
  await expect(b.getByRole('alert').filter({ hasText: /is editing this location/ })).toBeVisible();
  await expect(b.getByRole('textbox', { name: /^City/ })).toHaveAttribute('readonly', '');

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
  await expect(page.getByText('You are editing')).toBeVisible();
  await openAbout(page);
  const place = page.getByRole('textbox', { name: 'Place name' });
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

  // The seeded index has 1200 E Marlow St in Plano: typing it shows the existing records before anything is created.
  await page.getByRole('textbox', { name: /Street #/ }).fill('1200');
  await page.getByRole('textbox', { name: /Street name/ }).fill('E Marlow Street');
  await page.getByRole('textbox', { name: /^City/ }).fill('Plano');
  await page.getByRole('textbox', { name: /^ZIP/ }).focus();
  const matches = page.getByRole('region', { name: 'May already be in the index' });
  await expect(matches).toContainText('Same building, but not the same unit');
  await expect(matches.getByRole('link', { name: /1200 E Marlow St/ }).first()).toBeVisible();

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

test('an intersection typed as one street is recorded as two, found by either, and edited as an intersection', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/locations/new');
  const [first, second] = [`Quarry${Date.now() % 100000}`, `Depot${Date.now() % 100000}`];
  await page.getByRole('textbox', { name: /^Street name/ }).fill(`E ${first} St & ${second} Ave`);
  await page.getByRole('button', { name: 'Record both streets' }).click();
  await expect(page.getByRole('radio', { name: 'Intersection' })).toBeChecked();
  await expect(page.getByRole('textbox', { name: /^Cross street name/ })).toHaveValue(second);
  await expect(page.getByRole('textbox', { name: /Street #/ })).toHaveCount(0);
  await page.getByRole('textbox', { name: /^City/ }).fill('Plano');
  await page.getByRole('button', { name: 'Add coordinates' }).click();
  await expect(page.getByRole('textbox', { name: 'Latitude' })).toBeFocused();
  await page.getByRole('textbox', { name: 'Latitude' }).fill('33.0512, -96.7345');
  await expect(page.getByRole('textbox', { name: 'Longitude' })).toHaveValue('-96.7345');
  await page.keyboard.press('Alt+s');

  await expect(page.getByRole('heading', { level: 1, name: `E ${first} St & ${second} Ave` })).toBeVisible();
  await expect(page.getByText('Typed in.')).toBeVisible();
  await page.keyboard.press('F2');
  await expect(page.getByText('You are editing')).toBeVisible();
  await openAbout(page);
  await page.getByRole('textbox', { name: 'Comments' }).fill('Signal out');
  await page.getByRole('button', { name: /^Save/ }).click();
  await expect(page.getByText('Saved.')).toBeVisible();

  await openLocations(page);
  await page.getByRole('searchbox', { name: /Address or place/ }).fill(second);
  await page.getByRole('button', { name: 'Search' }).click();
  await expect(page.locator('[role="row"][data-href]').first()).toContainText(first);
  noErrors();
});

test('a place with no address is recorded by its name, its description or its point alone', async ({ page }) => {
  await signInAsVisitor(page);
  const at = Date.now() % 1000;
  for (const [kind, field, value] of [
    ['Named place', /^Place name/, `Trailhead ${at}`],
    ['Described place', /^Description of the place/, `Under the rail bridge ${at}`],
    ['Coordinates only', /^Latitude/, `33.${at + 1000}, -96.71`],
  ] as const) {
    await page.goto('/app/locations/new');
    await page.getByText(kind, { exact: true }).click();
    await page.getByRole('textbox', { name: field }).fill(value);
    if (kind !== 'Coordinates only') await page.getByRole('textbox', { name: /^City/ }).fill('Plano');
    await page.keyboard.press('Alt+s');
    await expect(page.getByText(/Location #\d+ created\./)).toBeVisible();
    await expect(page.getByRole('main').getByText(kind, { exact: true })).toBeVisible();
  }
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
  const matches = page.getByRole('region', { name: 'May already be in the index' });
  await expect(matches.getByRole('status')).toContainText('1 location looks like this one');
  await expect(matches.getByRole('link', { name: new RegExp(word) })).toBeVisible();

  // The save asks, and makes the second one only once the user has said it is another place.
  await page.getByRole('button', { name: 'Save', exact: true }).click();
  const review = page.getByRole('region', { name: 'Is it one of these?' });
  await expect(review.getByRole('heading')).toBeFocused();
  await expect(review).toContainText('Nothing was created.');
  await review.getByRole('checkbox', { name: /I have checked/ }).press('Space');
  await review.getByRole('button', { name: 'Create anyway' }).click();
  await expect(page.getByText(/Location #\d+ created\./)).toBeVisible();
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

/** A location of this test's own, made over the API. */
async function newLocation(page: Page, over: Record<string, unknown> = {}) {
  const token = (await (await page.request.get('/api/v1/auth/antiforgery')).json()) as {
    headerName: string;
    requestToken: string;
  };
  const street = `Heron ${Date.now() % 1000000}`;
  const created = await page.request.post('/api/v1/locations', {
    headers: { [token.headerName]: token.requestToken },
    data: { streetNumber: '1420', streetAddress: street, city: 'Plano', ...over },
  });
  expect(created.status(), await created.text()).toBe(201);
  return { street: String(over.streetAddress ?? street), id: ((await created.json()) as { id: string }).id };
}

test('a hazard note is written, changed and removed, and stays among the past notes', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const { id } = await newLocation(page);
  await page.goto(`/app/locations/${id}`);
  const notes = page.getByRole('region', { name: 'Hazard notes' });
  await expect(notes).toContainText('None on this place.');

  await notes.getByRole('button', { name: 'Add a hazard note' }).click();
  const dialog = page.getByRole('dialog', { name: 'Add a hazard note' });
  await dialog.getByRole('button', { name: /Kind of hazard/ }).click();
  await page.getByRole('option', { name: /dog/i }).click();
  await dialog.getByRole('textbox', { name: /What to know/ }).fill('Large dog loose in the back yard.');
  await dialog.getByRole('button', { name: 'Add note' }).click();
  await expect(dialog).toHaveCount(0);
  await expect(notes).toContainText('Large dog loose in the back yard.');
  // Not due: nothing asks whether it still holds.
  await expect(notes.getByRole('button', { name: /^Still true/ })).toHaveCount(0);

  await notes.getByRole('button', { name: /^Change the/ }).click();
  const change = page.getByRole('dialog', { name: /^Change the/ });
  await change.getByRole('textbox', { name: /What to know/ }).fill('Large dog, now chained.');
  await change.getByRole('button', { name: /^Save/ }).click();
  await expect(notes).toContainText('Large dog, now chained.');

  await notes.getByRole('button', { name: /^Remove the/ }).click();
  const remove = page.getByRole('dialog', { name: /^Remove the/ });
  await remove.getByRole('textbox').fill('Dog moved out.');
  await remove.getByRole('button', { name: 'Remove note' }).click();
  await expect(notes).not.toContainText('Large dog, now chained.');
  await notes.getByRole('button', { name: 'Show past notes' }).click();
  await expect(notes).toContainText('Dog moved out.');
  noErrors();
});

test('a location is verified without opening it for editing, and changing where it is takes that back', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const { id } = await newLocation(page);
  await page.goto(`/app/locations/${id}`);
  await expect(page.getByText('Not verified')).toBeVisible();
  await page.getByRole('button', { name: 'Verify', exact: true }).click();
  await expect(page.getByRole('button', { name: 'Verify again' })).toBeVisible();
  // The lock it took is let go.
  await page.reload();
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
  await expect(page.getByText('Locked by you')).toHaveCount(0);
  await expect(page.getByText('Not verified')).toHaveCount(0);

  await page.getByRole('button', { name: /^Modify/ }).click();
  await expect(page.getByText('You are editing')).toBeVisible();
  await expect(page.getByRole('button', { name: /^Verify/ })).toHaveCount(0);
  await page.getByRole('textbox', { name: /Street #/ }).fill('1422');
  await page.getByRole('button', { name: /^Save/ }).click();
  await expect(page.getByText('Saved.')).toBeVisible();
  await expect(page.getByText('Not verified')).toBeVisible();
  noErrors();
});

test('the review queue says why a location is there, and a verified one leaves it', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  // Two streets typed as one: listed whether or not a report uses it.
  const { street } = await newLocation(page, {
    streetNumber: null,
    streetAddress: `Heron ${Date.now() % 1000000} & K Ave`,
  });
  await page.getByRole('navigation', { name: 'Primary' }).getByRole('link', { name: 'Location review' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Location review' })).toBeVisible();
  await page.getByRole('tab', { name: 'Address or point' }).click();
  await expect(page).toHaveURL(/show=address/);
  const row = page.getByRole('row').filter({ hasText: street });
  await expect(row).toContainText('May be two streets typed as one');
  await row.getByRole('button', { name: /^Verify/ }).click();
  await expect(page.getByText(`${street} verified.`)).toBeVisible();
  await expect(row).toHaveCount(0);
  noErrors();
});

test('the list narrows to an area by its address and to a point by what is typed, nearest first', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  // A spot of this run's own, far from every seeded one.
  const latitude = 31 + (Date.now() % 100000) / 100000;
  const { street } = await newLocation(page, { latitude, longitude: -99.61, coordinateSource: 'Typed' });
  await openLocations(page);
  await page.getByRole('button', { name: 'More filters' }).click();
  await page.getByRole('textbox', { name: 'Near a point' }).fill(`${latitude}, -99.61`);
  await page.getByRole('button', { name: 'Search' }).click();
  const rows = page.locator('[role="row"][data-href]');
  await expect(rows.first()).toContainText(street);
  // A point is somebody's place: typed, so never in the address bar (#342).
  await expect(page).not.toHaveURL(/99\.61/);

  await page.getByRole('button', { name: 'Clear' }).click();
  await page
    .getByRole('button', { name: /^Area/ })
    .or(page.getByRole('button', { name: /Area$/ }))
    .first()
    .click();
  await page.getByRole('option', { name: /^Beat/ }).first().click();
  await page.getByRole('button', { name: 'Search' }).click();
  await expect(page).toHaveURL(/layer=.*area=/);
  await expect(rows.first()).toBeVisible();
  await page.reload();
  await expect(page.getByRole('button', { name: /Beat .*Area|Area.*Beat/ })).toBeVisible();
  noErrors();
});

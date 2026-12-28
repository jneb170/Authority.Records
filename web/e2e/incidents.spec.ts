import { expect, test } from './test';
import { changePart, openFreeIncident, pressModify, signInAsVisitor, watchForErrors } from './helpers';

test('the list sorts and pages in the URL, so Back restores it', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const header = page.getByRole('columnheader', { name: /Incident #/ });
  await header.click();
  await expect(page).toHaveURL(/sort=incident/);
  await expect(header).toHaveAttribute('aria-sort', /ascending|descending/);
  await page.reload();
  await expect(page.getByRole('columnheader', { name: /Incident #/ })).toHaveAttribute(
    'aria-sort',
    /ascending|descending/,
  );
  await page.goBack();
  await expect(page).not.toHaveURL(/sort=incident/);
  await expect(page.getByRole('columnheader', { name: /Created/ })).toHaveAttribute('aria-sort', 'descending');
  noErrors();
});

test('editing under the lock: keyboard shortcuts, a client error in the summary, then a save', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await openFreeIncident(page, 0);

  await page.keyboard.press('F2');
  await expect(page.getByText('You are editing')).toBeVisible();

  // Modify moves nothing: each part of the form is opened by itself, and a draft opens what it lacks (roadmap 4.13, D6).
  for (const part of ['Offenses', 'When and where', 'Report numbers', 'Officers'])
    await expect(page.getByRole('button', { name: new RegExp(`^(Change|Close) ${part}$`) })).toBeVisible();
  await expect(page.getByRole('textbox', { name: 'Description' })).toHaveCount(0);
  await changePart(page, 'Report numbers');

  // The incident number is set when the report is created and read only after (owner, 14 December).
  const incidentNumber = page.getByRole('textbox', { name: /Incident number/ });
  await expect(incidentNumber).toHaveAttribute('readonly', '');
  const originalNumber = await incidentNumber.inputValue();
  const number = page.getByRole('textbox', { name: /CFS number/ });
  const original = await number.inputValue();
  // fill() honours maxlength, so lift it to type a value the schema refuses.
  await number.evaluate((el) => el.removeAttribute('maxlength'));
  await number.fill('x'.repeat(60));
  await page.keyboard.press('Alt+s');
  const summary = page.getByRole('alert').filter({ hasText: 'needs attention' });
  await expect(summary).toBeFocused();
  await summary.getByRole('link', { name: /CFS number/ }).click();
  await expect(number).toBeFocused();

  await number.fill(original);
  const edited = `Edited in the new interface ${Date.now()}`;
  await (await changePart(page, 'Description')).getByRole('textbox', { name: 'Description' }).fill(edited);
  // Not saved yet, so it stays in view: the part says so, and offers no button that would hide it.
  await expect(page.getByRole('region', { name: 'Description' }).getByText('Not saved')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Close Description' })).toHaveCount(0);
  await page.getByRole('button', { name: /^Save/ }).click();
  await expect(page.getByText('Saved.')).toBeVisible();
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
  // The edit reached the server and the untouched number went back as it was: read the record again.
  // A report that is not being edited reads as text (roadmap 4.13): the description in the column, the numbers beside it.
  await page.reload();
  await expect(page.getByRole('region', { name: 'Description' })).toContainText(edited);
  const numbers = page.getByRole('region', { name: 'Report numbers' });
  await expect(numbers).toContainText(originalNumber);
  if (original) await expect(numbers).toContainText(original);
  else await expect(numbers.getByText('CFS number')).toHaveCount(0);
  noErrors();
});

test('a record another user is editing is read only and says who when Modify is refused', async ({ browser }) => {
  const a = await (await browser.newContext()).newPage();
  const b = await (await browser.newContext()).newPage();
  await signInAsVisitor(a);
  await openFreeIncident(a, 1);
  const url = a.url();
  await pressModify(a);
  await expect(a.getByText('You are editing')).toBeVisible();

  await signInAsVisitor(b);
  await b.goto(url);
  await expect(b.getByText(/Read only while/)).toBeVisible();
  // Read, not edited: the report is text, with no field of its form to type in (roadmap 4.13).
  await expect(b.getByRole('region', { name: 'Description' })).toBeVisible();
  await expect(b.getByRole('textbox', { name: 'Description' })).toHaveCount(0);
  // Modify asks the server, which refuses and names the holder (take-over: lock-takeover.spec.ts).
  await pressModify(b);
  await expect(b.getByRole('alert').filter({ hasText: /is editing this incident/ })).toBeVisible();
  await expect(b.getByRole('textbox', { name: 'Description' })).toHaveCount(0);

  await a.getByRole('button', { name: /^Release/ }).click();
  await expect(a.getByRole('button', { name: /^Modify/ })).toBeVisible();
});

test('releasing with unsaved changes asks first, and Cancel keeps them', async ({ page }) => {
  await signInAsVisitor(page);
  await openFreeIncident(page, 2);
  await pressModify(page);
  await changePart(page, 'Description');
  const description = page.getByRole('textbox', { name: 'Description' });
  await description.fill('A change I have not saved');
  await page.getByRole('button', { name: /^Release/ }).click();
  const dialog = page.getByRole('alertdialog', { name: 'Discard your changes?' });
  await expect(dialog).toBeVisible();
  await expect(dialog.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await dialog.getByRole('button', { name: 'Cancel' }).click();
  await expect(description).toHaveValue('A change I have not saved');
  await page.getByRole('button', { name: /^Release/ }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Discard and release' }).click();
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
});

test('a save over a version saved meanwhile is refused, and the newest version can be shown', async ({ page }) => {
  // A draft saves without the lock, so a write through the API moves its version under the edit on screen.
  const noErrors = watchForErrors(page, [409]);
  await signInAsVisitor(page);
  await page.goto('/app/incidents/new');
  await page.getByRole('textbox', { name: 'Description' }).fill(`Version check ${Date.now()}`);
  await page.getByRole('button', { name: /Create report/ }).click();
  await expect(page.getByText('You are editing')).toBeVisible();
  const id = new URL(page.url()).pathname.split('/').pop() ?? '';

  await changePart(page, 'Description');
  const description = page.getByRole('textbox', { name: 'Description' });
  await description.fill('Changed on screen, not saved yet.');

  const read = (await (await page.request.get(`/api/v1/incidents/${id}`)).json()) as {
    version: string;
    details: { incidentNum: string; cfsNum?: string | null; localNum?: string | null; description?: string | null };
    locationId?: string | null;
    occurredOn?: string | null;
    occurredOnTimeZoneId?: string | null;
  };
  const token = (await (await page.request.get('/api/v1/auth/antiforgery')).json()) as {
    headerName: string;
    requestToken: string;
  };
  const elsewhere = await page.request.put(`/api/v1/incidents/${id}`, {
    headers: { [token.headerName]: token.requestToken },
    data: {
      incidentNum: read.details.incidentNum,
      expectedVersion: read.version,
      cfsNum: read.details.cfsNum,
      localNum: read.details.localNum,
      description: 'Saved elsewhere meanwhile.',
      locationId: read.locationId,
      occurredOn: read.occurredOn,
      occurredOnTimeZoneId: read.occurredOnTimeZoneId,
      chargeIdsToAdd: [],
      chargeIdsToRemove: [],
    },
  });
  expect(elsewhere.status(), await elsewhere.text()).toBeLessThan(300);

  await page.getByRole('button', { name: /^Save/ }).click();
  await expect(page.getByText('Someone saved this record meanwhile')).toBeVisible();
  await expect(description).toHaveValue('Changed on screen, not saved yet.');
  await page.getByRole('button', { name: 'Discard my changes and show the newest version' }).click();
  await expect(description).toHaveValue('Saved elsewhere meanwhile.');
  noErrors();
});

test('a newer read landing while editing keeps the edit, and the save over it is still refused', async ({ page }) => {
  // The record's read stays fresh for 30 s: a controlled clock lets the focus refetch bring the newer read on screen.
  await page.clock.install();
  const noErrors = watchForErrors(page, [409]);
  await signInAsVisitor(page);
  await page.goto('/app/incidents/new');
  await page.getByRole('textbox', { name: 'Description' }).fill(`Newer read ${Date.now()}`);
  await page.getByRole('button', { name: /Create report/ }).click();
  await expect(page.getByText('You are editing')).toBeVisible();
  const id = new URL(page.url()).pathname.split('/').pop() ?? '';

  await changePart(page, 'Description');
  const description = page.getByRole('textbox', { name: 'Description' });
  await description.fill('Changed on screen, not saved yet.');

  // Another save moves the version and changes a field this user did not touch.
  const read = (await (await page.request.get(`/api/v1/incidents/${id}`)).json()) as {
    version: string;
    details: { incidentNum: string; localNum?: string | null; description?: string | null };
    locationId?: string | null;
    occurredOn?: string | null;
    occurredOnTimeZoneId?: string | null;
  };
  const token = (await (await page.request.get('/api/v1/auth/antiforgery')).json()) as {
    headerName: string;
    requestToken: string;
  };
  const cfs = `CFS-${Date.now() % 100000}`;
  const elsewhere = await page.request.put(`/api/v1/incidents/${id}`, {
    headers: { [token.headerName]: token.requestToken },
    data: {
      incidentNum: read.details.incidentNum,
      expectedVersion: read.version,
      cfsNum: cfs,
      localNum: read.details.localNum,
      description: read.details.description,
      locationId: read.locationId,
      occurredOn: read.occurredOn,
      occurredOnTimeZoneId: read.occurredOnTimeZoneId,
      chargeIdsToAdd: [],
      chargeIdsToRemove: [],
    },
  });
  expect(elsewhere.status(), await elsewhere.text()).toBeLessThan(300);

  // The newer read lands on screen: the untouched field follows it, the edit stays.
  await page.clock.fastForward('00:40');
  await page.evaluate(() => window.dispatchEvent(new Event('visibilitychange')));
  await expect(page.getByRole('textbox', { name: 'CFS number' })).toHaveValue(cfs);
  await expect(description).toHaveValue('Changed on screen, not saved yet.');

  // The edit began from the version before that save: saving it is refused, not saved over the other change.
  await page.getByRole('button', { name: /^Save/ }).click();
  await expect(page.getByText('Someone saved this record meanwhile')).toBeVisible();
  noErrors();
});

test('Save cannot be pressed again while the save is still refreshing the report', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/incidents/new');
  await page.getByRole('textbox', { name: 'Description' }).fill(`One save ${Date.now()}`);
  await page.getByRole('button', { name: /Create report/ }).click();
  await expect(page.getByText('You are editing')).toBeVisible();
  const id = new URL(page.url()).pathname.split('/').pop() ?? '';

  // Hold the reads that follow the save, so the save stays in flight after its answer is in the cache.
  const puts: string[] = [];
  page.on('request', (r) => {
    if (r.method() === 'PUT' && r.url().endsWith(`/api/v1/incidents/${id}`)) puts.push(r.url());
  });
  let release: () => void = () => undefined;
  const held = new Promise<void>((resolve) => (release = resolve));
  // Resolved when the first read after the save is held: the save's answer is in the cache by then.
  let holding: () => void = () => undefined;
  const isHolding = new Promise<void>((resolve) => (holding = resolve));
  await page.route(`**/api/v1/incidents/${id}`, async (route) => {
    if (route.request().method() === 'GET' && puts.length > 0) {
      holding();
      await held;
    }
    await route.continue();
  });

  await (await changePart(page, 'Description')).getByRole('textbox', { name: 'Description' }).fill('Saved once.');
  await page.keyboard.press('Alt+s');
  await isHolding;
  // The save's answer is in the cache and its re-read is held: the hotkey, and Enter in a one-line field, do nothing.
  await page.keyboard.press('Alt+s');
  await page.getByRole('textbox', { name: 'CFS number' }).press('Enter');
  release();
  await expect(page.getByText('Saved.')).toBeVisible();
  expect(puts).toHaveLength(1);
  await expect(page.getByText('Someone saved this record meanwhile')).toHaveCount(0);
  noErrors();
});

test('a list too tall for a short window scrolls inside its popover, and the click that opens it chooses nothing', async ({
  page,
}) => {
  const check = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/incidents');
  const trigger = page.getByRole('button', { name: /Status$/ });
  await expect(trigger).toContainText('All statuses');
  // A window too short for the six statuses above or below the field: 300 pixels, the field about 120 from the top.
  await page.setViewportSize({ width: 1280, height: 300 });
  await trigger.evaluate((el) => window.scrollBy(0, el.getBoundingClientRect().top - 120));
  const placed = await trigger.boundingBox();
  if (!placed) throw new Error('The Status field has no box.');
  expect(Math.abs(placed.y - 120)).toBeLessThan(5);

  // An ordinary mouse click: down, a human pause, up, all over the field.
  await page.mouse.move(placed.x + placed.width / 2, placed.y + placed.height / 2);
  await page.mouse.down();
  await page.waitForTimeout(120);
  await page.mouse.up();

  const list = page.getByRole('listbox');
  await expect(list).toBeVisible();
  // The popover keeps inside the height it was given and scrolls: no option is painted, or can be clicked, outside
  // it, so the list never spreads over its own field or the page.
  const popover = page.locator('[data-trigger="Select"]', { has: list });
  const fits = await popover.evaluate((el) => {
    const box = el.getBoundingClientRect();
    const options = el.querySelectorAll('[role="option"]');
    const last = options[options.length - 1]?.getBoundingClientRect();
    if (!last) throw new Error('The list has no options.');
    // Just below the popover, where the rest of the list lies when it is not clipped.
    const spilled = last.bottom > box.bottom + 2;
    if (spilled && box.bottom + 2 >= innerHeight) throw new Error('No room below the popover to look.');
    const under = spilled ? document.elementFromPoint(last.left + last.width / 2, box.bottom + 2) : null;
    el.scrollTop = el.scrollHeight;
    return {
      withinWindow: box.top >= -1 && box.bottom <= innerHeight + 1,
      tallerThanItsBox: el.scrollHeight > el.clientHeight,
      nothingClickableOutside: !spilled || !el.contains(under),
      scrolls: el.scrollTop > 0,
    };
  });
  expect(fits).toEqual({ withinWindow: true, tallerThanItsBox: true, nothingClickableOutside: true, scrolls: true });
  const field = await trigger.boundingBox();
  const pop = await popover.boundingBox();
  if (!field || !pop) throw new Error('No boxes to compare.');
  expect(pop.y >= field.y + field.height - 1 || pop.y + pop.height <= field.y + 1).toBe(true);

  // Nothing was chosen: Escape closes the list and the filter is unchanged.
  await page.keyboard.press('Escape');
  await expect(list).toBeHidden();
  await expect(trigger).toContainText('All statuses');
  await expect(page).not.toHaveURL(/status=/);
  check();
});

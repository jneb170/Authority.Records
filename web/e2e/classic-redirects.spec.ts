// The classic addresses of the removed incident, arrest and citation lists and create forms (classic retirement A1,
// Modules.Records.UI/Endpoints/ClassicRedirects.cs) land on their React screens, signed in or after signing in. The
// classic record pages that stay reach the React forms by every kind of navigation: a clicked link, the New hotkey, the
// unsaved-changes prompt's Save & New, and the return after a delete (the plan's attack notes, finding 3). bUnit does
// not route, so only a browser shows these.
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

async function antiforgery(page: Page): Promise<Record<string, string>> {
  const anti = (await (await page.request.get('/api/v1/auth/antiforgery')).json()) as {
    headerName: string;
    requestToken: string;
  };
  return { [anti.headerName]: anti.requestToken };
}

/** A Draft incident of the test's own, which nobody holds. */
async function newIncident(page: Page): Promise<{ id: string; recordNumber: number }> {
  const response = await page.request.post('/api/v1/incidents', {
    headers: await antiforgery(page),
    data: { description: `Classic redirect e2e ${Date.now()}` },
  });
  expect(response.status(), await response.text()).toBe(201);
  return (await response.json()) as { id: string; recordNumber: number };
}

/** A person of the test's own, named in letters only so no other name matches it. */
async function newName(page: Page): Promise<{ recordNumber: number }> {
  const last = `Redirect${`${Date.now()}`.replace(/\d/g, (d) => 'abcdefghij'[Number(d)] ?? 'z')}`;
  const response = await page.request.post('/api/v1/names', {
    headers: await antiforgery(page),
    data: { nameType: 'Person', lastOrBusinessName: last, firstName: 'Casey' },
  });
  expect(response.status(), await response.text()).toBe(201);
  return (await response.json()) as { recordNumber: number };
}

/** A Draft arrest of the test's own, on no incident. */
async function newArrest(page: Page): Promise<{ id: string; recordNumber: number }> {
  const names = (await (await page.request.get('/api/v1/names?NameType=Person&PageSize=1')).json()) as {
    items: { id: string }[];
  };
  const response = await page.request.post('/api/v1/arrests', {
    headers: await antiforgery(page),
    data: { nameId: names.items[0]?.id, arrestedAt: '2026-11-20T14:30:00' },
  });
  expect(response.status(), await response.text()).toBe(201);
  return (await response.json()) as { id: string; recordNumber: number };
}

/**
 * Opens a classic record page and presses its Modify. A click during the server's prerender, before the page's circuit
 * is live, does nothing, so Modify is pressed again until the page says it is in Modify mode.
 */
async function openClassicInModify(page: Page, address: string) {
  await page.goto(address);
  // By its text: the button's icon is not hidden from the accessibility tree, so its glyph is part of the name.
  const modify = page.locator('button', { hasText: /^\s*Modify\s*$/ });
  const banner = page.getByText('Modify mode', { exact: true });
  await expect(async () => {
    if (await modify.isVisible()) await modify.click();
    await expect(banner).toBeVisible({ timeout: 2000 });
  }).toPass({ timeout: 20_000 });
}

/**
 * Fails on the browser's own "Leave site?" question: a full load from a classic page starts only once the page's leave
 * prompt is off (LeaveAfterRender), so the user is asked once, by the page, never again by the browser.
 */
function noBrowserLeavePrompt(page: Page): () => void {
  const asked: string[] = [];
  page.on('dialog', (dialog) => {
    asked.push(dialog.type());
    void dialog.accept();
  });
  return () => expect(asked, 'the browser asked before leaving').toEqual([]);
}

test('a signed-in visitor opening a classic list lands on its React screen, with the filter it carried', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);

  await page.goto('/incidents');
  await expect(page).toHaveURL(/\/app\/incidents$/);
  await expect(page.getByRole('heading', { level: 1, name: 'Incidents' })).toBeVisible();

  await page.goto('/citations?issued=correction&returnUrl=https://example.org');
  await expect(page.getByRole('heading', { level: 1, name: 'Citations' })).toBeVisible();
  const landed = new URL(page.url());
  expect(landed.pathname).toBe('/app/citations');
  expect(landed.searchParams.get('returnUrl')).toBeNull();
  expect(landed.searchParams.get('issued')?.replace(/"/g, '')).toBe('correction');

  await page.goto('/arrests/create');
  await expect(page).toHaveURL(/\/app\/arrests\/new$/);
  noErrors();
});

test('a signed-out visit to a classic list signs in on the server page and lands on the React screen', async ({
  page,
}) => {
  await page.goto('/arrests');
  await expect(page).toHaveURL(/\/account\/login\?ReturnUrl=%2Farrests$/i);

  await page
    .getByRole('button', { name: /Explore the live demo/ })
    .first()
    .click();

  await expect(page).toHaveURL(/\/app\/arrests$/);
  await expect(page.getByRole('heading', { level: 1, name: 'Arrests' })).toBeVisible();
});

test('from a classic incident, Add Arrest, Add Citation and the New hotkey open the React forms', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const incident = await newIncident(page);
  // Leaving a React create form that holds the incident asks first (its own guard); the test leaves on purpose.
  page.on('dialog', (dialog) => void dialog.accept());

  // A clicked link, from the incident in Modify: the new arrest starts from this incident. The link leaves Modify first,
  // so the incident's lock is not held while the React form is open (it goes back to the React incident, never here).
  await openClassicInModify(page, `/incidents/${incident.recordNumber}`);
  await page.getByRole('link', { name: '+ Add Arrest' }).click();
  await expect(page).toHaveURL(new RegExp(`/app/arrests/new\\?incident=${incident.id}$`));
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible();

  await openClassicInModify(page, `/incidents/${incident.recordNumber}`);
  await page.getByRole('link', { name: '+ Add Citation' }).click();
  await expect(page).toHaveURL(new RegExp(`/app/citations/new\\?incident=${incident.id}$`));
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
  const lock = (await (await page.request.get(`/api/v1/incidents/${incident.id}`)).json()) as { isLocked: boolean };
  expect(lock.isLocked, 'the incident is released before the React form opens').toBe(false);

  // The New hotkey (Alt+N) with no edit pending: a navigation in code, loaded from the server.
  await page.goto(`/incidents/${incident.recordNumber}`);
  await expect(async () => {
    await page.keyboard.press('Alt+n');
    await expect(page).toHaveURL(/\/app\/incidents\/new$/, { timeout: 2000 });
  }).toPass({ timeout: 20_000 });
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
  noErrors();
});

test('Save & New and Discard & New from the unsaved-changes prompt open the React form, asked once', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const asked = noBrowserLeavePrompt(page);

  const incident = await newIncident(page);
  await openClassicInModify(page, `/incidents/${incident.recordNumber}`);
  // Blazor binds the field on change: Tab commits the edit, so the hotkey meets the unsaved-changes prompt.
  await page.locator('#inc-local').fill(`L${Date.now() % 100000}`);
  await page.keyboard.press('Tab');
  await page.keyboard.press('Alt+n');
  await page.getByRole('button', { name: 'Save & New' }).click();
  await expect(page).toHaveURL(/\/app\/incidents\/new$/);
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible();

  const arrest = await newArrest(page);
  await openClassicInModify(page, `/arrests/${arrest.recordNumber}`);
  await page.locator('#arrest-details-arrest-number').fill(`E2E-${Date.now() % 100000}`);
  await page.keyboard.press('Tab');
  await page.keyboard.press('Alt+n');
  await page.getByRole('button', { name: 'Discard & New' }).click();
  await expect(page).toHaveURL(/\/app\/arrests\/new$/);
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
  asked();
  noErrors();
});

test('deleting a classic arrest that has no incident lands on the React arrests list', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const arrest = await newArrest(page);

  await openClassicInModify(page, `/arrests/${arrest.recordNumber}`);
  await page.getByRole('button', { name: 'Delete' }).click();
  await page.locator('.modal').getByRole('button', { name: 'Confirm' }).click();

  await expect(page).toHaveURL(/\/app\/arrests$/);
  await expect(page.getByRole('heading', { level: 1, name: 'Arrests' })).toBeVisible();
  noErrors();
});

test('the unsaved-changes prompt on a classic name page goes on to the React list the menu links to', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const asked = noBrowserLeavePrompt(page);
  const name = await newName(page);

  await openClassicInModify(page, `/names/${name.recordNumber}`);
  await page.locator('#name-first').fill('Cassidy');
  await page.keyboard.press('Tab');
  // The menu's Incidents entry, a plain link to the React list: the page stops it and asks first.
  await page.locator('a[href="/app/incidents"]').first().click();
  await page.getByRole('button', { name: 'Discard', exact: true }).click();

  await expect(page).toHaveURL(/\/app\/incidents$/);
  await expect(page.getByRole('heading', { level: 1, name: 'Incidents' })).toBeVisible();
  asked();
  noErrors();
});

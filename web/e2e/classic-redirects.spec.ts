// The classic addresses of the removed home page and incident, arrest and citation lists and create forms (classic
// retirement A1, Modules.Records.UI/Endpoints/ClassicRedirects.cs), of the location list and create form, the case
// list and the name create form (A2), of the case page (B17), of the location page (A4), of the incident page (B4), of the citation and print pages (B6) and of the
// name list and name page (B8) and the name print page (B10), land on their React screens, signed in or after signing in. The classic record pages that stay reach the React forms by every kind of navigation: a clicked link, the
// New hotkey, the unsaved-changes prompt's Save & New, and the return after a delete (the plan's attack notes, finding
// 3). A sign-in lands on the site's root, which sends a Super user to the Super pages and every other role into the
// React app, an Auditor too (finding 9); the React app's home and sign-in send a Super user there too, and its shell asks
// nothing of an agency for them. bUnit does not route, so only a browser shows these.
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import {
  createUserOnUsersScreen,
  signInAsAdmin,
  signInAsSuper,
  signInAsVisitor,
  signInWithPassword,
  superAccount,
  twoStepCodeOf,
  watchForErrors,
} from './helpers';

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
async function newName(
  page: Page,
): Promise<{ recordNumber: number; name: { id: string; lastOrBusinessName: string } }> {
  const last = `Redirect${`${Date.now()}`.replace(/\d/g, (d) => 'abcdefghij'[Number(d)] ?? 'z')}`;
  const response = await page.request.post('/api/v1/names', {
    headers: await antiforgery(page),
    data: { nameType: 'Person', lastOrBusinessName: last, firstName: 'Casey' },
  });
  expect(response.status(), await response.text()).toBe(201);
  return (await response.json()) as { recordNumber: number; name: { id: string; lastOrBusinessName: string } };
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

  await page.goto('/');
  await expect(page).toHaveURL(/\/app\/$/);
  await expect(page.getByRole('heading', { level: 1, name: 'Home' })).toBeVisible();
  noErrors();
});

test('a signed-out visit to the site root signs in and lands on the React home; the classic menu goes there too', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await page.goto('/');
  await expect(page).toHaveURL(/\/account\/login\?ReturnUrl=%2F$/i);
  await page
    .getByRole('button', { name: /Explore the live demo/ })
    .first()
    .click();
  await expect(page).toHaveURL(/\/app\/$/);
  await expect(page.getByRole('heading', { level: 1, name: 'Home' })).toBeVisible();

  // From a classic page that stays: the menu's Home, and the brand, a link to the root, which Blazor's router has no page
  // for and so loads from the server (the redirect). Clicked once the circuit is live (Modify answered), as a user would;
  // nothing is edited, so the page lets the user go.
  const arrest = await newArrest(page);
  for (const link of ['a.nav-link[title="Home"]', 'a.sidebar-brand']) {
    await openClassicInModify(page, `/arrests/${arrest.recordNumber}`);
    await page.locator(link).first().click();
    await expect(page).toHaveURL(/\/app\/$/);
    await expect(page.getByRole('heading', { level: 1, name: 'Home' })).toBeVisible();
  }
  noErrors();
});

test('a Super user lands on the jurisdictions page from either sign-in and from /app/, and the app asks nothing of an agency', async ({
  page,
  browser,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsSuper(page);

  await expect(page).toHaveURL(/\/super\/jurisdictions$/);
  await expect(page.getByRole('heading', { name: 'Jurisdictions' })).toBeVisible();

  // The site's root sends them back there.
  await page.goto('/');
  await expect(page).toHaveURL(/\/super\/jurisdictions$/);

  // From here, every refusal is recorded: a Super user works in no agency, so the shell asks for neither of the agency's
  // reads the server refuses it (its settings and maintenance notice, 403 under classic B0 D10), and nothing else is
  // refused.
  const refused: string[] = [];
  page.on('response', (r) => {
    if (r.status() >= 400) refused.push(`${r.status()} ${new URL(r.url()).pathname}`);
  });

  // The React app's home, typed in, has no screen for them: it sends them on to the Super pages too, in place of /app/.
  await page.goto('/app/');
  await expect(page).toHaveURL(/\/super\/jurisdictions$/);
  await expect(page.getByRole('heading', { name: 'Jurisdictions' })).toBeVisible();

  // A screen of the app they cannot read: "Page not found" in the shell, pointing at the menu, whose Super entries open
  // the classic pages. No agency banner (the classic layout never showed one to a Super user) and no link to the root.
  await page.goto('/app/incidents');
  await expect(page.getByRole('heading', { level: 1, name: 'Page not found' })).toBeVisible();
  await expect(page.getByText('Open the area you need from the menu.')).toBeVisible();
  const nav = page.getByRole('navigation', { name: 'Primary' });
  await expect(nav.getByRole('link', { name: /^Jurisdictions/ })).toHaveAttribute('href', '/super/jurisdictions');
  await expect(page.getByTestId('no-agency-banner')).toHaveCount(0);
  await expect(page.locator('a[href="/"]')).toHaveCount(0);
  expect(refused).toEqual([]);
  noErrors();

  // Signing in on the React app's own sign-in screen lands where the server's does, not on the app's menu pointer.
  const context = await browser.newContext();
  const fresh = await context.newPage();
  const noFreshErrors = watchForErrors(fresh);
  await fresh.goto('/app/sign-in');
  await fresh.getByRole('textbox', { name: /Email/ }).fill(superAccount.email);
  await fresh.getByLabel(/Password/).fill(superAccount.password);
  await fresh.getByRole('button', { name: 'Sign in', exact: true }).click();
  await fresh.getByRole('textbox', { name: /Authentication code/ }).fill(twoStepCodeOf(superAccount.email));
  await fresh.getByRole('button', { name: 'Continue' }).click();
  await expect(fresh).toHaveURL(/\/super\/jurisdictions$/);
  await expect(fresh.getByRole('heading', { name: 'Jurisdictions' })).toBeVisible();
  noFreshErrors();
  await context.close();
});

test('an Auditor signs in to the React app and reaches the logs from its menu', async ({ page, browser }) => {
  // An Auditor of the demo agency, made by its administrator on the React Users screen (classic B1b), with the temporary
  // password the screen shows once (roadmap 1.5, D14); the Auditor's first sign-in sets their own.
  await signInAsAdmin(page);
  const email = `auditor-${Date.now()}@e2e.authorityrecords.dev`;
  const password = 'Juniper-Canyon-Ledger-8';
  const temporaryPassword = await createUserOnUsersScreen(page, {
    firstName: 'Avery',
    lastName: 'Auditor',
    email,
    role: 'Auditor',
  });

  const auditorContext = await browser.newContext();
  const auditor = await auditorContext.newPage();
  const noErrors = watchForErrors(auditor);
  await signInWithPassword(auditor, email, temporaryPassword, undefined, password);

  // The root sent them into the React app, to the first screen they can read there: My shortcuts (config.read; the
  // plan's finding 9), the menu's first entry an Auditor holds.
  await expect(auditor).toHaveURL(/\/app\/settings\/shortcuts$/);
  await expect(auditor.getByRole('heading', { level: 1, name: 'My shortcuts' })).toBeVisible();
  await auditor.getByRole('navigation', { name: 'Primary' }).getByRole('link', { name: /^Logs/ }).click();
  await expect(auditor).toHaveURL(/\/admin\/logs$/);
  await expect(auditor.getByRole('heading', { name: 'Admin Logs' })).toBeVisible();
  noErrors();
  await auditorContext.close();
});

test("a signed-in administrator's classic Users address lands on the React Users screen", async ({ page }) => {
  // Classic retirement B1: the page is removed and its address redirects, its admin.users policy kept; nothing the address
  // carried is passed on.
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  await page.goto('/admin/users?returnUrl=https://example.org');
  await expect(page.getByRole('heading', { level: 1, name: 'Users' })).toBeVisible();
  const landed = new URL(page.url());
  expect(landed.pathname).toBe('/app/admin/users');
  expect(landed.searchParams.get('returnUrl')).toBeNull();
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

test("the classic incident page's address lands on the React incident, editing when it asked for Modify", async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const incident = await newIncident(page);

  // The page's own address opens the React incident to read, by its number, at the incident's own address.
  await page.goto(`/incidents/${incident.recordNumber}?returnUrl=https://example.org`);
  await expect(page).toHaveURL(new RegExp(`/app/incidents/${incident.id}$`));
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
  await expect(page.getByText('You are editing')).toHaveCount(0);

  // Its ?autoModify=true opened it in Modify: the redirect writes ?edit=1, the editor takes the lock on arrival and then
  // drops the parameter, so Back and reload do not take it again.
  await page.goto(`/incidents/${incident.recordNumber}?autoModify=true`);
  await expect(page.getByText('You are editing')).toBeVisible();
  await expect(page).toHaveURL(new RegExp(`/app/incidents/${incident.id}$`));
  const lock = (await (await page.request.get(`/api/v1/incidents/${incident.id}`)).json()) as { isLocked: boolean };
  expect(lock.isLocked, 'the incident is held by the visitor').toBe(true);

  // On the seeded approved burglary it asks why first, as the page's Modify did, and takes nothing until told.
  await page.goto('/incidents/10000?autoModify=true');
  const why = page.getByRole('dialog');
  await expect(why.getByRole('button', { name: 'Change the report' })).toBeVisible();
  await why.getByRole('button', { name: 'Cancel' }).click();
  await expect(why).toHaveCount(0);
  await expect(page.getByText('You are editing')).toHaveCount(0);
  noErrors();
});

test("the classic citation and print pages' addresses land on the React citation, read only", async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const citation = /\/app\/citations\/[0-9a-f-]{36}$/;

  // The page's own address, under an incident or not, opens the seeded citation by its number, at its own address;
  // ?autoModify=true is not carried (the React citation has no such switch), so it opens to read.
  for (const address of [
    '/citations/10000?autoModify=true&returnUrl=https://example.org',
    '/incidents/10000/citations/10000',
    '/citations/10000/texas-print?size=4',
  ]) {
    await page.goto(address);
    await expect(page).toHaveURL(citation);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(/Citation/);
    await expect(page.getByText('You are editing')).toHaveCount(0);
  }
  noErrors();
});

test('Discard & New from the unsaved-changes prompt opens the React form, asked once', async ({ page }) => {
  // Save & New is below; the incident and name pages that also offered them are gone (B4, B8).
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const asked = noBrowserLeavePrompt(page);

  const arrest = await newArrest(page);
  await openClassicInModify(page, `/arrests/${arrest.recordNumber}`);
  // Blazor binds the field on change: Tab commits the edit, so the hotkey meets the unsaved-changes prompt.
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

test('the unsaved-changes prompt on a classic arrest page goes on to the React list the menu links to', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const asked = noBrowserLeavePrompt(page);
  const arrest = await newArrest(page);

  await openClassicInModify(page, `/arrests/${arrest.recordNumber}`);
  await page.locator('#arrest-details-arrest-number').fill(`E2E-${Date.now() % 100000}`);
  await page.keyboard.press('Tab');
  // The menu's Incidents entry, a plain link to the React list: the page stops it and asks first.
  await page.locator('a[href="/app/incidents"]').first().click();
  await page.getByRole('button', { name: 'Discard', exact: true }).click();

  await expect(page).toHaveURL(/\/app\/incidents$/);
  await expect(page.getByRole('heading', { level: 1, name: 'Incidents' })).toBeVisible();
  asked();
  noErrors();
});

/** A location of the test's own, which nobody holds. */
async function newLocation(page: Page): Promise<{ id: string; recordNumber: number; streetAddress: string }> {
  const response = await page.request.post('/api/v1/locations', {
    headers: await antiforgery(page),
    data: { streetAddress: `Redirect Way ${Date.now()}`, city: 'Plano' },
  });
  expect(response.status(), await response.text()).toBe(201);
  return (await response.json()) as { id: string; recordNumber: number; streetAddress: string };
}

test('the classic location, case and name addresses land on their React screens, the case tab carried', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);

  await page.goto('/locations');
  await expect(page).toHaveURL(/\/app\/locations$/);
  await expect(page.getByRole('heading', { level: 1, name: 'Locations' })).toBeVisible();

  await page.goto('/locations/create');
  await expect(page).toHaveURL(/\/app\/locations\/new$/);
  await expect(page.getByRole('heading', { level: 1, name: 'New location' })).toBeVisible();

  // The location page's address (A4) opens the location by its number, and the React screen replaces it with the
  // location's own address. Its ?autoModify=true, which only the removed create form sent, is left behind.
  const location = await newLocation(page);
  await page.goto(`/locations/${location.recordNumber}?autoModify=true`);
  await expect(page).toHaveURL(new RegExp(`/app/locations/${location.id}$`));
  await expect(page.getByRole('heading', { level: 1, name: location.streetAddress })).toBeVisible();

  // The classic tab's name, any case, as the classic list read it; anything else the address carried is left behind.
  await page.goto('/cases?queue=Tasks&returnUrl=https://example.org');
  await expect(page.getByRole('heading', { level: 1, name: 'Cases' })).toBeVisible();
  const landed = new URL(page.url());
  expect(landed.pathname).toBe('/app/cases');
  expect(landed.searchParams.get('returnUrl')).toBeNull();
  await expect(page.getByRole('tab', { selected: true })).toHaveText(/^My tasks/);

  await page.goto('/names/create');
  await expect(page).toHaveURL(/\/app\/names\/new$/);
  await expect(page.getByRole('heading', { level: 1, name: 'New name' })).toBeVisible();

  // The name list's and the name page's addresses (B8): the list read nothing from its address, and the page's
  // ?autoModify=true, which only the removed create form sent, is left behind. The React name replaces the by-number
  // address with its own.
  await page.goto('/names?returnUrl=https://example.org');
  await expect(page).toHaveURL(/\/app\/names$/);
  await expect(page.getByRole('heading', { level: 1, name: 'Names' })).toBeVisible();
  const name = await newName(page);
  await page.goto(`/names/${name.recordNumber}?autoModify=true`);
  await expect(page).toHaveURL(new RegExp(`/app/names/${name.name.id}$`));
  await expect(
    page.getByRole('heading', { level: 1, name: new RegExp(`^${name.name.lastOrBusinessName}`) }),
  ).toBeVisible();
  // Read, not editing: Modify is offered.
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
  // The name print page's address (B10) lands on the same React name, which prints when asked: arriving prints nothing.
  await page.goto(`/names/${name.recordNumber}/print`);
  await expect(page).toHaveURL(new RegExp(`/app/names/${name.name.id}$`));
  await expect(page.getByRole('button', { name: 'Print report' })).toBeVisible();
  noErrors();
});

test('the classic case page address lands on the React case of the incident it numbers', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);

  // The seeded burglary 10000 has a case (pending prosecution): the address finds it by the incident's number, and the
  // React route replaces itself with the case's own address. Anything else the address carried is left behind.
  await page.goto('/incidents/10000/case?returnUrl=https://example.org');
  await expect(page).toHaveURL(/\/app\/cases\/[0-9a-f-]{36}$/);
  await expect(page.getByRole('heading', { level: 1, name: /^Case / })).toBeVisible();
  noErrors();
});

test('the New hotkey and Save & New on a classic arrest open the React form', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const asked = noBrowserLeavePrompt(page);

  const arrest = await newArrest(page);
  const address = `/arrests/${arrest.recordNumber}`;
  // The New hotkey (Alt+N) with no edit pending: a navigation in code, loaded from the server.
  await page.goto(address);
  await expect(async () => {
    await page.keyboard.press('Alt+n');
    await expect(page).toHaveURL(/\/app\/arrests\/new$/, { timeout: 2000 });
  }).toPass({ timeout: 20_000 });
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible();

  // With an edit pending: the page's prompt, then Save & New.
  await openClassicInModify(page, address);
  // Blazor binds the field on change: Tab commits the edit, so the hotkey meets the unsaved-changes prompt.
  await page.locator('#arrest-details-arrest-number').fill(`E2E-${Date.now() % 100000}`);
  await page.keyboard.press('Tab');
  await page.keyboard.press('Alt+n');
  await page.getByRole('button', { name: 'Save & New' }).click();
  await expect(page).toHaveURL(/\/app\/arrests\/new$/);
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
  asked();
  noErrors();
});

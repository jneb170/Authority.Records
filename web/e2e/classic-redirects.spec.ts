// The classic addresses of the removed home page and incident, arrest and citation lists and create forms (classic
// retirement A1, Modules.Records.UI/Endpoints/ClassicRedirects.cs), of the location list and create form, the case
// list and the name create form (A2), of the case page (B17), of the location page (A4), of the incident page (B4), of
// the citation and print pages (B6), of the name list and name page (B8), the name print page (B10) and the arrest page
// (B11), land on their React screens, signed in or after signing in. The administration pages that stay classic reach
// the React app from their menu. A sign-in lands on the site's root, which sends a Super user to the Super pages and
// every other role into the React app, an Auditor too (finding 9); the React app's home and sign-in send a Super user
// there too, and its shell asks nothing of an agency for them. bUnit does not route, so only a browser shows these.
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

test('a signed-out visit to the site root signs in and lands on the React home', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await page.goto('/');
  await expect(page).toHaveURL(/\/account\/login\?ReturnUrl=%2F$/i);
  await page
    .getByRole('button', { name: /Explore the live demo/ })
    .first()
    .click();
  await expect(page).toHaveURL(/\/app\/$/);
  await expect(page.getByRole('heading', { level: 1, name: 'Home' })).toBeVisible();
  noErrors();
});

test('an administration page the host serves shows the same menu, whose links open the React screens', async ({
  page,
}) => {
  // The administration pages are the last classic pages (the arrest page, the last record page, went in B11b). They draw
  // the app's own menu (Shared/menu.json): the same entries in the same order, with the page's own in view. Clicked once the circuit
  // is live (the filter card folds), as a user would.
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  const menu = page.getByRole('navigation', { name: 'Primary' });
  const entries = () => menu.getByRole('link').evaluateAll((links) => links.map((a) => a.getAttribute('href')));
  await page.goto('/app/admin/roles');
  await expect(menu.getByRole('link', { name: 'Roles', exact: true })).toHaveAttribute('aria-current', 'page');
  // Administration starts folded, with the page's own entry alone; once opened it stays so, on the host's pages too.
  const administration = menu.getByRole('button', { name: /^Administration/ });
  await expect(administration).toHaveAttribute('aria-expanded', 'false');
  await expect(menu.getByRole('link', { name: 'Logs', exact: true })).toHaveCount(0);
  await administration.click();
  // The one entry that waits for an answer: whether this is a demo.
  await expect(menu.getByRole('link', { name: 'Added fields', exact: true })).toBeVisible();
  const ofTheApp = await entries();
  const logs = menu.getByRole('link', { name: 'Logs', exact: true });
  await expect(logs).not.toBeInViewport();

  await logs.click();
  await expect(page.getByRole('heading', { name: 'Admin Logs' })).toBeVisible();
  await expect(logs).toHaveAttribute('aria-current', 'page');
  // Asked again until it holds: the circuit draws the menu afresh once it starts.
  await expect.poll(entries).toEqual(ofTheApp);
  await expect(logs).toBeInViewport({ ratio: 1 });

  // Folded there, it keeps the page's own entry, and stays folded after the page is loaded again.
  await administration.click();
  await expect(administration).toHaveAttribute('aria-expanded', 'false');
  await expect(menu.getByRole('link', { name: 'Roles', exact: true })).toBeHidden();
  await page.reload();
  await expect(administration).toHaveAttribute('aria-expanded', 'false');
  await expect(logs).toBeVisible();

  for (const name of ['Home', 'Incidents']) {
    await page.goto('/admin/logs');
    await expect(async () => {
      await page.locator('.list-filter-card-header').click();
      await expect(page.getByRole('button', { name: 'Search', exact: true })).toBeHidden({ timeout: 2000 });
    }).toPass({ timeout: 20000 });
    await menu.getByRole('link', { name, exact: true }).click();
    await expect(page).toHaveURL(name === 'Incidents' ? /\/app\/incidents$/ : /\/app\/$/);
    await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
  }
  noErrors();
});

test('at phone width the menu of a page the host serves is a drawer, closed by Escape, its button or a link', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto('/admin/name-index-settings');
  const open = page.getByRole('button', { name: 'Menu', exact: true });
  const drawer = page.getByRole('dialog', { name: 'Menu' });
  const close = drawer.getByRole('button', { name: 'Close menu' });
  await expect(async () => {
    await open.click({ timeout: 1000 });
    await expect(close).toBeFocused({ timeout: 1000 });
  }).toPass({ timeout: 20000 });
  // The page behind is out of reach until it is closed.
  await expect(page.locator('.content-shell')).toHaveAttribute('inert', '');
  await expect(page.locator('.skip-link')).toHaveAttribute('inert', '');
  await drawer.getByRole('button', { name: /^Administration/ }).click();
  // A tap on a heading keeps the focus inside, so Escape still closes it.
  await drawer.getByRole('heading', { name: 'People and access' }).click();
  await page.keyboard.press('Escape');
  await expect(drawer).toBeHidden();
  await expect(open).toBeFocused();

  // The header keeps the agency's name readable: the user's own password and second factor are in the drawer.
  await expect(page.getByRole('link', { name: 'Two-step sign-in' })).toBeHidden();
  await open.click();
  await expect(drawer.getByRole('link', { name: 'Two-step sign-in' })).toBeVisible();
  await close.click();
  await expect(open).toBeFocused();

  // Made wider with the drawer open, the page has its menu beside it and can be used.
  await open.click();
  await expect(close).toBeVisible();
  await page.setViewportSize({ width: 1280, height: 800 });
  await expect(page.locator('.content-shell')).not.toHaveAttribute('inert');
  await page.setViewportSize({ width: 390, height: 844 });

  await open.click();
  await drawer.getByRole('link', { name: 'Nicknames', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Nicknames' })).toBeVisible();
  await expect(drawer).toBeHidden();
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
  await fresh.getByRole('textbox', { name: /Authentication code/ }).fill(await twoStepCodeOf(superAccount.email));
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

  // The root sent them into the React app, to the first screen they can read there: the evidence list (evidence.read,
  // for the evidence audits of roadmap 1.11), the menu's first entry an Auditor holds.
  await expect(auditor).toHaveURL(/\/app\/evidence$/);
  await expect(auditor.getByRole('heading', { level: 1, name: 'Evidence' })).toBeVisible();
  const auditorMenu = auditor.getByRole('navigation', { name: 'Primary' });
  await auditorMenu.getByRole('button', { name: /^Administration/ }).click();
  await auditorMenu.getByRole('link', { name: /^Logs/ }).click();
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

test("the classic arrest page's addresses land on the React arrest, in Modify when it asked for it", async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const arrest = await newArrest(page);
  const own = new RegExp(`/app/arrests/${arrest.id}(\\?modify=1)?$`);

  // The page's own address, under an incident or not, opens the React arrest to read, by its number, at the arrest's own
  // address; nothing else the address carried is passed on.
  for (const address of [
    `/arrests/${arrest.recordNumber}?returnUrl=https://example.org`,
    `/incidents/10000/arrests/${arrest.recordNumber}`,
  ]) {
    await page.goto(address);
    await expect(page).toHaveURL(new RegExp(`/app/arrests/${arrest.id}$`));
    await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
    await expect(page.getByText('You are editing')).toHaveCount(0);
  }

  // Its ?autoModify=true opened it in Modify: the redirect writes ?modify=1, and the arrest goes through Modify on arrival.
  await page.goto(`/arrests/${arrest.recordNumber}?autoModify=true`);
  await expect(page).toHaveURL(own);
  await expect(page.getByText('You are editing')).toBeVisible();
  const lock = (await (await page.request.get(`/api/v1/arrests/${arrest.id}`)).json()) as { isLocked: boolean };
  expect(lock.isLocked, 'the arrest is held by the visitor').toBe(true);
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
    page.getByRole('heading', {
      level: 1,
      name: new RegExp(`^(Person|Organization) No\\. \\d+ ${name.name.lastOrBusinessName}`),
    }),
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

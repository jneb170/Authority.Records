import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

test('a signed-out visit goes to sign-in, on to the first page for the demo, and comes back to the page asked for', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await page.goto('/app/incidents?sort=incident&desc=false');
  await expect(page).toHaveURL(/\/app\/sign-in\?returnTo=/);
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in' })).toBeFocused();
  await page.getByRole('link', { name: 'Explore the live demo' }).click();
  await expect(page).toHaveURL(/\/account\/login\?returnUrl=/);
  await page.getByRole('group', { name: 'Choose your role' }).getByText('Patrol officer', { exact: true }).click();
  await page.getByRole('button', { name: 'Explore the live demo' }).click();
  await expect(page).toHaveURL(/\/app\/incidents\?.*sort=incident/);
  await expect(page.getByRole('columnheader', { name: /Incident #/ })).toHaveAttribute('aria-sort', 'ascending');
  noErrors();
});

test('the public About page is reached from the first page without a session', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await page.goto('/account/login');
  await page.getByRole('link', { name: 'About this demo' }).click();
  await expect(page).toHaveURL(/\/app\/about$/);
  await expect(page.getByRole('heading', { level: 1, name: 'About this demo' })).toBeVisible();
  await page.getByRole('link', { name: 'Go to the first page' }).click();
  await expect(page).toHaveURL(/\/account\/login$/);
  // A direct load works too, and asks the server for nothing but the demo switch.
  const apiCalls: string[] = [];
  page.on('request', (r) => {
    const path = new URL(r.url()).pathname;
    if (path.startsWith('/api/') && path !== '/api/v1/auth/options') apiCalls.push(path);
  });
  await page.goto('/app/about');
  await expect(page.getByRole('heading', { level: 1, name: 'About this demo' })).toBeVisible();
  expect(apiCalls).toEqual([]);
  noErrors();
});

test('the public features page is reached from the first page, and a record it names comes after the demo sign-in', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await page.goto('/account/login');
  await page.getByRole('link', { name: 'Features' }).click();
  await expect(page).toHaveURL(/\/app\/features$/);
  await expect(page.getByRole('heading', { level: 1, name: 'One app, desk to street' })).toBeVisible();
  // Every picture is there: the ones further down load as the page is scrolled to them.
  for (const image of await page.getByRole('img').all()) {
    await image.scrollIntoViewIfNeeded();
    const size = [await image.getAttribute('width'), await image.getAttribute('height')].join('x');
    await expect.poll(() => image.evaluate((i: HTMLImageElement) => `${i.naturalWidth}x${i.naturalHeight}`)).toBe(size);
  }
  await page.getByRole('link', { name: 'Open the demo' }).first().click();
  await expect(page.getByRole('button', { name: 'Explore the live demo' })).toBeVisible();
  await page.goBack();
  await page.getByRole('link', { name: 'Arrest 10001', exact: true }).last().click();
  await expect(page).toHaveURL(/\/app\/sign-in\?returnTo=/);
  await page.getByRole('link', { name: 'Explore the live demo' }).click();
  await page.getByRole('button', { name: 'Explore the live demo' }).click();
  await expect(page).toHaveURL(/\/app\/arrests\//);
  await page.goto('/app/');
  await page.getByRole('link', { name: 'See what the app does, with pictures' }).click();
  await expect(page).toHaveURL(/\/app\/features$/);
  noErrors();
});

test('a wrong password stays on the form with one message for every failure', async ({ page }) => {
  await page.goto('/app/sign-in');
  await page.getByRole('textbox', { name: /Email/ }).fill(`nobody-${Date.now()}@example.invalid`);
  await page.getByLabel(/Password/).fill('not-the-password');
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByRole('alert')).toContainText(/Sign-in failed/);
  await expect(page).toHaveURL(/\/app\/sign-in/);
});

test('an account that must enrol a second factor is sent to set it up, with no session', async ({ page }) => {
  // The local admin has no authenticator on a fresh database (scripts/run-local-demo.sh --fresh).
  await page.goto('/app/sign-in');
  await page.getByRole('textbox', { name: /Email/ }).fill('admin@demo.authorityrecords.dev');
  await page.getByLabel(/Password/).fill(process.env.DEMO_ADMIN_PASSWORD ?? 'Orchard-Signal-Basalt-3');
  await page.getByRole('button', { name: 'Sign in' }).click();
  const setUp = page.getByRole('link', { name: 'Set up two-step sign-in' });
  // An admin who already enrolled (a reused database) gets the code step instead; both are correct.
  await expect(setUp.or(page.getByRole('heading', { name: 'Two-step sign-in', exact: true }))).toBeVisible();
  if (await setUp.isVisible()) {
    await expect(setUp).toHaveAttribute('href', '/account/login?returnUrl=%2Fapp%2Fstart');
    expect((await page.request.get('/api/v1/auth/me')).status()).toBe(401);
  }
});

test('the demo visitor signs in, and signing out in one tab signs out the other', async ({ page, context }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const other = await context.newPage();
  await other.goto('/app/incidents');
  await expect(other.getByRole('heading', { level: 1, name: 'Incidents' })).toBeVisible();

  await page.getByRole('button', { name: 'Sign out' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in' })).toBeVisible();
  await expect(other.getByRole('heading', { level: 1, name: 'Sign in' })).toBeVisible();
  await expect(other.getByRole('grid')).toHaveCount(0);
  noErrors();
});

test('another user signing in from another tab starts the first tab afresh, asking nothing about its unsaved text', async ({
  page,
  context,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.getByRole('link', { name: /New incident/ }).click();
  await page.getByRole('link', { name: 'Start with a blank report' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'New incident' })).toBeVisible();
  const description = page.getByRole('textbox', { name: 'Description' });
  await description.fill('Typed by the first user, never saved.');
  // Nobody is at this tab to answer a "Leave site?": one would keep its page on show for the next user.
  const dialogs: string[] = [];
  page.on('dialog', (dialog) => {
    dialogs.push(dialog.type());
    void dialog.dismiss();
  });

  // Someone else signs in from another tab: the shared demo account (Demo/DemoUserDefaults.cs), not this visitor.
  const other = await context.newPage();
  await other.goto('/app/sign-in');
  await other.getByRole('textbox', { name: /Email/ }).fill('demo@authorityrecords.dev');
  await other.getByLabel(/Password/).fill('Demo@1234');
  await other.getByRole('button', { name: 'Sign in' }).click();
  await expect(other.getByRole('heading', { level: 1, name: 'Home' })).toBeVisible();

  // The first tab loads the app afresh for the new user, with nothing of the first user's page left on show.
  await expect(page.getByRole('heading', { level: 1, name: 'Home' })).toBeVisible();
  await expect(page).toHaveURL(/\/app\/$/);
  await expect(description).toHaveCount(0);
  expect(await page.evaluate(() => document.documentElement.style.visibility)).toBe('');
  expect(dialogs).toEqual([]);
  noErrors();
});

test("Sign out with a form's input unsaved asks first: Cancel keeps it signed in, and Leave lands on sign-in", async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.getByRole('link', { name: /New incident/ }).click();
  await page.getByRole('link', { name: 'Start with a blank report' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'New incident' })).toBeVisible();
  const description = page.getByRole('textbox', { name: 'Description' });
  await description.fill('Typed, never saved.');

  // The screen asks in its own words while the session is still open.
  const signOut = page.getByRole('button', { name: 'Sign out' });
  await signOut.click();
  const prompt = page.getByRole('alertdialog', { name: 'Leave without creating the report?' });
  await expect(prompt.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await prompt.getByRole('button', { name: 'Cancel' }).click();
  await expect(prompt).toBeHidden();
  await expect(description).toHaveValue('Typed, never saved.');
  expect((await page.request.get('/api/v1/auth/me')).status()).toBe(200);

  await signOut.click();
  await prompt.getByRole('button', { name: 'Leave' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in' })).toBeVisible();
  // With no way back to the page: whoever signs in next starts on their own starting screen (roadmap 3.11 PR 11).
  await expect(page).toHaveURL(/\/app\/sign-in$/);
  await expect(page.getByRole('alertdialog')).toHaveCount(0);
  expect((await page.request.get('/api/v1/auth/me')).status()).toBe(401);
  noErrors();
});

test('an ended session returns to sign-in on the next request, keeping where the user was', async ({
  page,
  context,
}) => {
  await signInAsVisitor(page);
  await context.clearCookies();
  await page.getByRole('columnheader', { name: /Incident #/ }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in' })).toBeVisible();
  await expect(page).toHaveURL(/returnTo=%2Fapp%2Fincidents/);
});

test("a code page's form is sent once when its button is pressed twice", async ({ page }) => {
  // A code works once (roadmap 1.5 PR 5a). The script /account/login-mfa, /account/mfa and /account/unlock load, on a page
  // of its own whose answer waits until the button was pressed twice.
  let sent = 0;
  let pressedTwice = () => {};
  const pressed = new Promise<void>((resolve) => (pressedTwice = resolve));
  await page.route('**/submit-once-test', async (route) => {
    if (route.request().method() !== 'POST') {
      return route.fulfill({
        contentType: 'text/html',
        body: '<form method="post" data-submit-once><button>Send</button></form><script src="/js/submitOnce.js"></script>',
      });
    }
    sent++;
    await pressed;
    return route.fulfill({ contentType: 'text/html', body: '<p>Received</p>' });
  });
  await page.goto('/submit-once-test');
  const send = page.getByRole('button', { name: 'Send' });
  await send.click({ clickCount: 2, delay: 20, noWaitAfter: true });
  pressedTwice();
  await expect(page.getByText('Received')).toBeVisible();
  expect(sent).toBe(1);
});

test('the sign-in screen stands beside its notice on a computer and under it on a phone', async ({ page }) => {
  const notice = page.getByRole('region', { name: 'Notice before you sign in' });
  const email = page.getByRole('textbox', { name: /Email/ });
  const button = page.getByRole('button', { name: 'Sign in' });
  const boxOf = async (what: typeof email) => {
    const box = await what.boundingBox();
    if (!box) throw new Error('Not on the page.');
    return box;
  };

  await page.setViewportSize({ width: 1280, height: 720 });
  await page.goto('/app/sign-in');
  await expect(button).toBeInViewport({ ratio: 1 });
  await expect(page.getByRole('link', { name: 'Explore the live demo' })).toBeInViewport({ ratio: 1 });
  const [beside, field] = [await boxOf(notice), await boxOf(email)];
  expect(beside.x + beside.width).toBeLessThan(field.x);
  expect(beside.y).toBeLessThan(field.y + field.height);

  await page.setViewportSize({ width: 390, height: 844 });
  const [above, under] = [await boxOf(notice), await boxOf(email)];
  expect(above.y + above.height).toBeLessThan(under.y);
  await expect(button).toBeInViewport({ ratio: 1 });
});

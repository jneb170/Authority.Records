// The shell's landing and "Page not found" (layout/areas.ts): /app is the home page for a role the menu offers it to
// (records.read), and otherwise lands on the first screen the user can read; an address that is no screen says so,
// with one main landmark and a link to that landing.
import { expect, test } from './test';
import { setModule, signInAsAdmin, signInAsVisitor, watchForErrors } from './helpers';

test('/app is the home page for a role with records.read', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/');
  await expect(page.getByRole('heading', { level: 1, name: 'Home' })).toBeVisible();
  await expect(page).toHaveURL(/\/app\/$/);
  noErrors();
});

test('an address that is no screen says so, with one main landmark and a link to the landing screen', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/no-such-screen');
  await expect(page.getByRole('heading', { name: 'Page not found' })).toBeVisible();
  await expect(page.getByRole('main')).toHaveCount(1);
  await page.getByRole('link', { name: 'Go to home' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Home' })).toBeVisible();
  noErrors();
});

test('an address that starts like a screen but is none shows the layout once, with one main landmark', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/incidents/00000000-0000-0000-0000-000000000001/no-such-tab');
  await expect(page.getByRole('heading', { name: 'Page not found' })).toBeVisible();
  await expect(page.getByRole('main')).toHaveCount(1);
  await expect(page.getByRole('navigation', { name: 'Primary' })).toHaveCount(1);
  await expect(page).toHaveTitle('Page not found — Authority Records');
  noErrors();
});

test('a module the agency switched off says so on its screens, and the menu leaves it out', async ({ browser }) => {
  const page = await browser.newPage();
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/incidents');
  const arrestsEntry = page.getByRole('navigation', { name: 'Primary' }).getByRole('link', { name: /^Arrests/ });
  await expect(arrestsEntry).toHaveCount(1);
  const admin = await browser.newPage();
  // Undefined until the module is switched off, so the finally restores only what this test changed.
  let wasOn: boolean | undefined;
  try {
    await signInAsAdmin(admin);
    wasOn = await setModule(admin, 'arrests', false);
    // The API refuses its requests with 403 module-switched-off; the screen asks for none.
    for (const width of [1280, 390]) {
      await page.setViewportSize({ width, height: 800 });
      await page.goto('/app/arrests');
      await expect(page.getByRole('heading', { name: 'Arrests is switched off', level: 1 })).toBeVisible();
      await expect(page.getByText('Arrests is switched off for this agency.')).toBeVisible();
      await expect(page.getByRole('heading', { name: 'Page not found' })).toHaveCount(0);
      await expect(page.getByRole('main')).toHaveCount(1);
      await expect(page).toHaveTitle('Arrests is switched off — Authority Records');
    }
    await page.setViewportSize({ width: 1280, height: 800 });
    await expect(arrestsEntry).toHaveCount(0);
    // Nor does the home page show it: no card, no figure. A supervisor's three figures are violent and property offenses
    // and arrests (home/layout.ts), so the offenses showing says that the figures have come.
    await page.goto('/app/');
    await expect(page.getByRole('heading', { level: 3, name: 'Violent offenses' })).toBeVisible();
    await expect(page.getByRole('heading', { level: 3, name: 'Arrests' })).toHaveCount(0);
    // An address that is no screen is still "Page not found".
    await page.goto('/app/no-such-screen');
    await expect(page.getByRole('heading', { name: 'Page not found' })).toBeVisible();
    noErrors();
  } finally {
    // The module is put back and both pages close even if the restore itself fails.
    try {
      if (wasOn !== undefined) await setModule(admin, 'arrests', wasOn);
    } finally {
      await admin.close();
      await page.close();
    }
  }
});

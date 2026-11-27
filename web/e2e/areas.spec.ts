// The shell's landing and "Page not found" (layout/areas.ts): /app lands on the first screen the user can read, and
// an address that is no screen says so, with one main landmark and a link to that landing.
import { expect, test } from '@playwright/test';
import { signInAsVisitor, watchForErrors } from './helpers';

test('/app lands on the first screen the user can read', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/');
  await expect(page).toHaveURL(/\/app\/incidents/);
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
  await page.getByRole('link', { name: 'Go to incidents' }).click();
  await expect(page).toHaveURL(/\/app\/incidents/);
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

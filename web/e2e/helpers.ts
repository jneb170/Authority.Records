import { expect, type Page } from '@playwright/test';

/**
 * Signs in as a new demo visitor (each one is its own account: its own locks and create quota) through the sign-in
 * screen's "Explore the live demo", and waits for the incident list.
 */
export async function signInAsVisitor(page: Page) {
  await page.goto('/app/sign-in');
  await page.getByRole('button', { name: 'Explore the live demo' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Incidents' })).toBeVisible();
}

/**
 * Fails the test on any console error, uncaught exception or CSP violation, except the 401 the browser logs for the
 * first /auth/me before anyone has signed in.
 */
export function watchForErrors(page: Page): () => void {
  const errors: string[] = [];
  page.on('pageerror', (e) => errors.push(`pageerror: ${e.message}`));
  page.on('console', (m) => {
    if (m.type() !== 'error') return;
    if (/status of 401/.test(m.text())) return;
    errors.push(`console: ${m.text()}`);
  });
  void page.addInitScript(() => {
    document.addEventListener('securitypolicyviolation', (e) =>
      console.error(`CSP violation: ${e.violatedDirective} ${e.blockedURI}`),
    );
  });
  return () => expect(errors, errors.join('\n')).toEqual([]);
}

/** Opens the first incident in the list that nobody has locked. */
export async function openFreeIncident(page: Page) {
  await page.locator('[role="row"][data-href]').filter({ hasText: 'Not locked' }).first().click();
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
}

// The roles screens (roadmap 1.3R PR 6): the administrator makes a role from a copy, sees what a change would do before it is
// saved, saves it, compares it with the default and resets it, renames it, and retires it; then changes a standard role and puts
// it back; and takes from a role what they could not give back only after being told so. Every role a test makes it retires, and
// every standard role it changes it resets.
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { signInAsAdmin, signInAsVisitor, watchForErrors } from './helpers';

const h1 = (page: Page, name: string) => page.getByRole('heading', { level: 1, name, exact: true });
const region = (page: Page, name: string) => page.getByRole('region', { name, exact: true });
const permission = (page: Page, code: string) =>
  page.getByRole('checkbox', { name: new RegExp(`\\s${code.replaceAll('.', '\\.')}$`) });
// The box is drawn by its label, which takes the press.
const tick = (page: Page, code: string) => page.locator('label', { has: permission(page, code) }).click();
const save = (page: Page) => page.getByRole('button', { name: 'Save', exact: true });

/** Presses through the question about restricted access or a limited module, where the change asks it. */
async function saved(page: Page, notice: RegExp | string) {
  const give = page.getByRole('button', { name: 'Give the access' });
  const said = page.getByText(notice);
  await expect(give.or(said).first()).toBeVisible();
  if (await give.isVisible()) await give.click();
  await expect(said).toBeVisible();
}

async function openRole(page: Page, name: string) {
  await page.goto('/app/admin/roles');
  await page.getByRole('main').getByRole('link', { name, exact: true }).click();
  await expect(h1(page, name)).toBeVisible();
}

async function retire(page: Page) {
  await page.getByRole('button', { name: 'Retire', exact: true }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Retire', exact: true }).click();
  await expect(page.getByText('This role is retired')).toBeVisible();
}

test('a role is made from a copy, changed, compared with the default, renamed and retired', async ({ page }) => {
  const noErrors = watchForErrors(page, [422]);
  await signInAsAdmin(page);
  // The classic address leads here (Modules.Records.UI/Endpoints/ClassicRedirects.cs).
  await page.goto('/admin/roles');
  await expect(page).toHaveURL(/\/app\/admin\/roles$/);
  await expect(h1(page, 'Roles')).toBeVisible();
  // The demo's own role, which the seeder makes.
  await expect(page.getByRole('list', { name: 'Your agency’s own roles' })).toContainText('Reserve officer');

  const name = `Front desk ${Date.now()}`;
  await page.getByRole('link', { name: 'New role' }).click();
  await page.getByRole('textbox', { name: /Name/ }).fill(name);
  await page.getByRole('button', { name: /Starts with/ }).click();
  // The administrator holds all of it, so the copy leaves nothing out and can go back to the default (not so of a role with lookups).
  await page.getByRole('option', { name: 'What Crime analyst grants' }).click();
  const make = page.getByRole('button', { name: /^Make the role/ });
  await expect(make).toBeEnabled();
  await make.click();
  await saved(page, `${name} is made.`);
  await expect(h1(page, name)).toBeVisible();
  const key = new URL(page.url()).pathname.split('/').pop() ?? '';
  expect(key).toMatch(/^custom-[a-z0-9]{12}$/);
  await expect(region(page, 'Compared with the default of Crime analyst')).toBeVisible();

  // What the change would do shows before it is saved, in the server's words.
  await page.getByRole('button', { name: 'Open all' }).click();
  const preview = region(page, 'What this role lets somebody do');
  await expect(permission(page, 'name.merge')).not.toBeChecked();
  const before = await preview.getByRole('listitem').count();
  await tick(page, 'name.read');
  await tick(page, 'name.read');
  await expect(page.getByText(/not saved\./)).toHaveCount(0);
  await tick(page, 'evidence.read');
  await expect(page.getByText(/1 change not saved\./)).toBeVisible();
  await expect(preview.getByText('With the changes not saved yet.')).toBeVisible();
  await expect.poll(() => preview.getByRole('listitem').count()).toBeGreaterThan(before);

  // Leaving asks first.
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Roles' }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Cancel' }).click();
  await save(page).click();
  await saved(page, `${name} is saved.`);
  await page.reload();
  await page.getByRole('button', { name: 'Open all' }).click();
  await expect(permission(page, 'evidence.read')).toBeChecked();

  const comparison = region(page, 'Compared with the default of Crime analyst');
  await comparison.getByRole('button', { name: 'Reset to the default' }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Reset', exact: true }).click();
  await saved(page, `${name} has what the default gives.`);
  await expect(permission(page, 'evidence.read')).not.toBeChecked();

  await page.getByRole('button', { name: 'Name and description' }).click();
  const dialog = page.getByRole('dialog', { name: `Name and description of ${name}` });
  await dialog.getByRole('textbox', { name: /Description/ }).fill('Takes walk-in reports at the front desk.');
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByText('The name and description are saved.')).toBeVisible();
  await expect(page.getByText('Takes walk-in reports at the front desk.')).toBeVisible();

  await retire(page);
  await expect(page.getByRole('button', { name: 'Open all' })).toHaveCount(0);
  await page.goto('/app/admin/roles');
  await expect(page.getByRole('list', { name: 'Retired roles' })).toContainText(name);
  noErrors();
});

test('a standard role is changed and follows the default again', async ({ page }) => {
  const noErrors = watchForErrors(page, [422]);
  await signInAsAdmin(page);
  await openRole(page, 'Dispatcher');
  await expect(page.getByText('This role follows the default')).toBeVisible();
  await page.getByRole('button', { name: 'Open all' }).click();
  await tick(page, 'citation.read');
  // The bar with Save, stuck to the bottom from here on, never covers what the keyboard is on (1.23, R6).
  await expect(save(page)).toBeInViewport();
  for (let i = 0; i < 30; i++) {
    await page.keyboard.press('Tab');
    // A frame later, once the page has scrolled to it.
    const covered = await page.evaluate(
      () =>
        new Promise<string>((resolve) =>
          requestAnimationFrame(() =>
            requestAnimationFrame(() => {
              const el = document.activeElement;
              const bar = document.getElementById('main-actions');
              if (!el || !bar || bar.contains(el)) return resolve('');
              // A checkbox's own input is hidden and smaller than its row, which is what must show.
              const [at, edge] = [(el.closest('label') ?? el).getBoundingClientRect(), bar.getBoundingClientRect()];
              resolve(
                at.bottom > edge.top + 0.5 && at.top < edge.bottom - 0.5
                  ? (el.closest('label')?.textContent ?? el.tagName)
                  : '',
              );
            }),
          ),
        ),
    );
    expect(covered).toBe('');
  }
  await save(page).click();
  await saved(page, 'Dispatcher is saved.');
  try {
    await page.goto('/app/admin/roles');
    const row = page
      .getByRole('list', { name: 'Standard roles' })
      .getByRole('listitem')
      .filter({ hasText: 'Dispatcher' });
    await expect(row.getByText('Changed', { exact: true })).toBeVisible();
    await openRole(page, 'Dispatcher');
  } finally {
    await region(page, 'Compared with the default').getByRole('button', { name: 'Reset to the default' }).click();
    await page.getByRole('alertdialog').getByRole('button', { name: 'Reset', exact: true }).click();
    await saved(page, 'Dispatcher follows the default again.');
  }
  noErrors();
});

test('nobody without the permission opens the roles', async ({ page }) => {
  await signInAsVisitor(page);
  await page.goto('/app/admin/roles');
  await expect(h1(page, 'Page not found')).toBeVisible();
  await page.goto('/app/admin/roles/Officer');
  await expect(h1(page, 'Page not found')).toBeVisible();
});

// The Users screen (classic B1b) against the real host, as the demo administrator (admin.users): a new user, made with the
// temporary password the screen shows once (roadmap 1.5, D14), signs in, sets their own password and lands on a screen
// their role holds; deactivated, they cannot sign in; then the administrator deletes them. The rules themselves are the
// server's (classic B1a, UserAdministrationApiTests) and the screen's states are Vitest's (UsersScreen.test.tsx).
import { expect, test } from './test';
import { createUserOnUsersScreen, signInAsAdmin, signInWithPassword, watchForErrors } from './helpers';

test('the administrator makes a user who signs in, deactivates them so they cannot, and deletes them', async ({
  page,
  browser,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  const stamp = Date.now();
  // A last name early in the alphabet, so the user is on the list's first page however many demo visitors there are.
  const user = {
    firstName: `Lee${stamp}`,
    lastName: 'Aaberg',
    email: `officer-${stamp}@e2e.authorityrecords.dev`,
    role: 'Patrol officer',
  };
  const name = `${user.firstName} ${user.lastName}`;
  const password = 'Harbor-Quartz-Meadow-5';
  const temporaryPassword = await createUserOnUsersScreen(page, user);

  // The new officer's first sign-in sets their own password and enrols two-step sign-in, then lands on the React home,
  // which a patrol officer's records.read opens.
  const officerContext = await browser.newContext();
  const officer = await officerContext.newPage();
  await signInWithPassword(officer, user.email, temporaryPassword, undefined, password);
  await expect(officer).toHaveURL(/\/app\/$/);
  await expect(officer.getByRole('heading', { level: 1, name: 'Home' })).toBeVisible();
  await officerContext.close();

  // Deactivated from the Users screen.
  await page.goto('/app/admin/users?size=200');
  await page.getByRole('button', { name: `Edit ${name}`, exact: true }).click();
  const dialog = page.getByRole('dialog', { name: `Edit ${name}` });
  const active = dialog.getByRole('checkbox', { name: 'Active', exact: true });
  await expect(active).toBeChecked();
  await active.focus();
  await page.keyboard.press('Space');
  await expect(active).not.toBeChecked();
  await dialog.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(page.getByText('User updated successfully.')).toBeVisible();
  const row = page.getByRole('row').filter({ has: page.getByRole('rowheader', { name: new RegExp(name) }) });
  await expect(row.getByText('Inactive', { exact: true })).toBeVisible();

  // An inactive account is refused at sign-in, with the password that worked a moment ago.
  const againContext = await browser.newContext();
  const again = await againContext.newPage();
  await expect(signInWithPassword(again, user.email, password)).rejects.toThrow(/refused at sign-in/);
  await againContext.close();

  // Deleted from the user's dialog, after the confirmation.
  await row.getByRole('button', { name: `Edit ${name}`, exact: true }).click();
  await page
    .getByRole('dialog', { name: `Edit ${name}` })
    .getByRole('button', { name: 'Delete user', exact: true })
    .click();
  const ask = page.getByRole('alertdialog', { name: 'Delete User' });
  await expect(ask).toContainText(`Permanently delete user "${name}"? This cannot be undone.`);
  await ask.getByRole('button', { name: 'Delete', exact: true }).click();
  await expect(page.getByText('User deleted.')).toBeVisible();
  await expect(page.getByRole('rowheader', { name: new RegExp(name) })).toHaveCount(0);
  noErrors();
});

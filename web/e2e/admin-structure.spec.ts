// The structure screens (roadmap 1.3R, PR 2) against the real host, as the demo administrator: demo visitors are
// Supervisors, who do not hold admin.org or admin.roles (owner, 7 December 2026, Q9). Units are deactivated, never
// deleted, so each test adds its own, named with a stamp, and puts the structure back by deactivating them. The unit's
// default restriction needs record.restrict as well, which the default Admin role does not hold: Vitest covers it
// (UnitsScreen.test.tsx). PR 2b's test assigns a user it makes itself (nobody changes their own assignments, and a seeded
// account's place stays as it was), then deletes them; the module it limits is put back in a `finally`.
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { createUserOnUsersScreen, signInAsAdmin, watchForErrors } from './helpers';

const tree = (page: Page) => page.getByRole('list', { name: 'Units' });
/** The tree's top level: the list items directly in the tree's own list. */
const topLevel = (page: Page) => tree(page).locator(':scope > li');

async function addUnit(page: Page, name: string) {
  await page.getByRole('button', { name: 'New unit' }).click();
  const dialog = page.getByRole('dialog', { name: 'New unit' });
  await dialog.getByRole('textbox', { name: /^Name/ }).fill(name);
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByText(`${name} is added.`)).toBeVisible();
  // The new unit is selected: its panel is open.
  await expect(page.getByRole('heading', { level: 2, name })).toBeVisible();
}

async function moveUnder(page: Page, name: string, under: string) {
  await page.getByRole('button', { name: 'Move', exact: true }).click();
  const dialog = page.getByRole('dialog', { name: `Move "${name}"` });
  await dialog.getByRole('button', { name: /Under/ }).click();
  await page.getByRole('option', { name: under, exact: true }).click();
  await dialog.getByRole('button', { name: 'Move', exact: true }).click();
  await expect(page.getByText(`${name} is moved, with the units beneath it.`)).toBeVisible();
}

async function deactivate(page: Page, name: string) {
  await tree(page).getByRole('link', { name, exact: true }).click();
  await expect(page.getByRole('heading', { level: 2, name })).toBeVisible();
  await page.getByRole('button', { name: 'Deactivate' }).click();
  await expect(page.getByText(`${name} is deactivated`)).toBeVisible();
}

test('the administrator adds a unit under another, moves it, and deactivates both again', async ({ page }) => {
  // 422: the refusal to deactivate a unit with an active unit beneath it, provoked on purpose.
  const noErrors = watchForErrors(page, [422]);
  await signInAsAdmin(page);
  const stamp = Date.now();
  const force = `Task force ${stamp}`;
  const squad = `Squad ${stamp}`;

  await page.goto('/app/admin/units');
  await expect(page.getByRole('heading', { level: 1, name: 'Units' })).toBeVisible();
  await expect(page.getByRole('region', { name: 'Access by unit' })).toBeVisible();

  // A unit at the top, then one under it: the selected unit is the new one's parent.
  await addUnit(page, force);
  await addUnit(page, squad);
  const forceItem = topLevel(page).filter({ has: page.getByRole('link', { name: force, exact: true }) });
  await expect(forceItem.getByRole('list').getByRole('link', { name: squad, exact: true })).toBeVisible();
  await expect(page.getByRole('link', { name: squad, exact: true })).toHaveAttribute('aria-current', 'page');

  // Moved to the top, then back under the task force.
  await moveUnder(page, squad, 'The top of the structure');
  await expect(topLevel(page).filter({ has: page.getByRole('link', { name: squad, exact: true }) })).toHaveCount(1);
  await moveUnder(page, squad, force);
  await expect(forceItem.getByRole('list').getByRole('link', { name: squad, exact: true })).toBeVisible();

  // Members on the agency's date: nobody is assigned to a new unit.
  await expect(page.getByText(new RegExp(`^Nobody is assigned to ${squad} on `))).toBeVisible();

  // A unit with an active unit beneath it is not deactivated: the server says why.
  await tree(page).getByRole('link', { name: force, exact: true }).click();
  await page.getByRole('button', { name: 'Deactivate' }).click();
  await expect(page.getByText('Deactivate or move the units beneath it first.')).toBeVisible();

  // Put back: the squad, then the task force, both inactive and still in the tree.
  await deactivate(page, squad);
  await deactivate(page, force);
  // The task force's own row, not the squad's nested beneath it.
  await expect(forceItem.locator(':scope > div')).toContainText('Inactive');
  noErrors();
});

test('the administrator adds a shift crossing midnight, changes it, and deactivates it again', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  const name = `Overnight ${Date.now()}`;

  await page.goto('/app/admin/shifts');
  await expect(page.getByRole('heading', { level: 1, name: 'Shifts' })).toBeVisible();
  await page.getByRole('button', { name: 'New shift' }).click();
  let dialog = page.getByRole('dialog', { name: 'New shift' });
  await dialog.getByRole('textbox', { name: /^Name/ }).fill(name);
  await dialog.getByRole('textbox', { name: /^Starts at/ }).fill('22:00');
  await dialog.getByRole('textbox', { name: /^Ends at/ }).fill('06:00');
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByText(`${name} is saved.`)).toBeVisible();
  const card = page
    .getByRole('list', { name: 'Shifts' })
    .getByRole('listitem')
    .filter({ has: page.getByRole('heading', { name }) });
  await expect(card).toContainText('Active · 22:00 to 06:00 the next day');

  await card.getByRole('button', { name: `Change ${name}` }).click();
  dialog = page.getByRole('dialog', { name: `Change "${name}"` });
  await dialog.getByRole('textbox', { name: /^Ends at/ }).fill('07:00');
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(card).toContainText('22:00 to 07:00 the next day');

  await card.getByRole('button', { name: `Deactivate ${name}` }).click();
  await expect(card).toContainText('Inactive');
  noErrors();
});

/** A calendar date `days` before today's UTC date: in the past in every agency's time zone. */
function daysAgo(days: number): string {
  return new Date(Date.now() - days * 86_400_000).toISOString().slice(0, 10);
}

const months = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
/** "Dec 6, 2026", as the screens write a date. */
const shown = (date: string) =>
  `${months[Number(date.slice(5, 7)) - 1]} ${Number(date.slice(8, 10))}, ${date.slice(0, 4)}`;

/** Who uses the module: everyone its roles allow, or only the members of one unit. */
async function chooseWhoUses(page: Page, module: string, unit: string | undefined) {
  await page.getByRole('button', { name: `Who uses it (${module})`, exact: true }).click();
  const dialog = page.getByRole('dialog', { name: `Who uses ${module}` });
  await dialog.getByRole('button', { name: /Who uses it/ }).click();
  await page
    .getByRole('option', { name: unit ? 'Only members of the units chosen' : 'Everyone its roles allow', exact: true })
    .click();
  if (unit) {
    const box = dialog.getByRole('group', { name: 'Units' }).getByRole('checkbox', { name: unit, exact: true });
    // A React Aria checkbox: Space on the box, as from the keyboard.
    await box.focus();
    await page.keyboard.press('Space');
    await expect(box).toBeChecked();
  }
  await dialog.getByRole('button', { name: 'Save', exact: true }).click();
  const saved = page.getByText(
    unit ? `${module} is limited to one unit.` : `${module} is used by everyone its roles allow.`,
  );
  // Lifting a limit gives the module back to everyone, so it is asked first (R10); one that was not there asks nothing.
  const ask = page.getByRole('alertdialog', { name: 'Give this access?' });
  await expect(saved.or(ask)).toBeVisible();
  if (await ask.isVisible()) await ask.getByRole('button', { name: 'Give the access', exact: true }).click();
  await expect(saved).toBeVisible();
}

test('the administrator assigns a person to a new unit, ends and cancels assignments, and limits a module to the unit', async ({
  page,
}) => {
  // 422: what opens a limited module is refused until it is confirmed (R10).
  const noErrors = watchForErrors(page, [422]);
  await signInAsAdmin(page);
  const stamp = Date.now();
  const unitName = `Detail ${stamp}`;
  const user = {
    firstName: `Rae${stamp}`,
    lastName: 'Aalto',
    email: `assignee-${stamp}@e2e.authorityrecords.dev`,
    role: 'Patrol officer',
  };
  const name = `${user.firstName} ${user.lastName}`;
  await createUserOnUsersScreen(page, user);

  await page.goto('/app/admin/units');
  await expect(page.getByRole('heading', { level: 1, name: 'Units' })).toBeVisible();
  await addUnit(page, unitName);

  // The new user is listed with no primary unit today, and opens their person screen.
  await page.goto('/app/admin/personnel');
  await expect(page.getByRole('heading', { level: 1, name: 'Personnel' })).toBeVisible();
  const row = page.getByRole('row').filter({ has: page.getByRole('rowheader', { name, exact: true }) });
  await expect(row).toContainText('No primary unit');
  await row.click();
  await expect(page.getByRole('heading', { level: 1, name })).toBeVisible();
  await expect(page.getByText(`${name} has never been assigned to a unit.`)).toBeVisible();

  // A primary assignment from a week ago, then ended on its first day: in the past, so it is over and the unit has no
  // current or future member when it is deactivated at the end.
  const start = daysAgo(7);
  await page.getByRole('button', { name: 'Add an assignment' }).click();
  let dialog = page.getByRole('dialog', { name: `Assign ${name} to a unit` });
  await dialog.getByRole('button', { name: /Unit/ }).click();
  await page.getByRole('option', { name: unitName, exact: true }).click();
  await dialog.getByLabel(/^Starts on/).fill(start);
  await dialog.getByRole('button', { name: 'Assign', exact: true }).click();
  await expect(page.getByText(`${name} is assigned to ${unitName} from ${shown(start)}.`)).toBeVisible();
  const assignments = page.getByRole('list', { name: `Unit assignments of ${name}` });
  await expect(assignments.getByRole('listitem')).toHaveCount(1);
  await expect(assignments).toContainText(`Current · From ${shown(start)}`);
  await expect(page.getByText(`Primary unit today: ${unitName}`)).toBeVisible();

  await assignments.getByRole('button', { name: /^End/ }).click();
  dialog = page.getByRole('dialog', { name: `End the assignment to ${unitName}` });
  await dialog.getByLabel(/^Last day/).fill(start);
  await dialog.getByRole('button', { name: 'End the assignment', exact: true }).click();
  await expect(page.getByText(`The assignment to ${unitName} ends on ${shown(start)}, its last day.`)).toBeVisible();
  await expect(assignments).toContainText(`Ended · ${shown(start)} to ${shown(start)}`);
  await expect(page.getByText('No primary unit today')).toBeVisible();

  // One from today, cancelled the same day: it stays in the history as cancelled.
  await page.getByRole('button', { name: 'Add an assignment' }).click();
  dialog = page.getByRole('dialog', { name: `Assign ${name} to a unit` });
  await dialog.getByRole('button', { name: /Unit/ }).click();
  await page.getByRole('option', { name: unitName, exact: true }).click();
  await dialog.getByRole('button', { name: 'Assign', exact: true }).click();
  await expect(assignments.getByRole('listitem')).toHaveCount(2);
  await assignments.getByRole('button', { name: /^Cancel the assignment/ }).click();
  const ask = page.getByRole('alertdialog', { name: `Cancel the assignment to ${unitName}?` });
  await ask.getByRole('button', { name: 'Cancel the assignment', exact: true }).click();
  await expect(page.getByText(new RegExp(`^The assignment to ${unitName} from .* is cancelled\\.$`))).toBeVisible();
  await expect(assignments.getByRole('listitem').first()).toContainText('Cancelled');

  // Warrants limited to the new unit, then the limit lifted, whatever happens between.
  await page.goto('/app/admin/modules');
  await expect(page.getByRole('heading', { level: 1, name: 'Modules' })).toBeVisible();
  const warrants = page
    .getByRole('list', { name: 'Modules' })
    .getByRole('listitem')
    .filter({ has: page.getByRole('heading', { name: 'Warrants' }) });
  try {
    await chooseWhoUses(page, 'Warrants', unitName);
    await expect(warrants).toContainText(`Only members of ${unitName}, and of the units beneath it`);

    // The person assigned to it would use Warrants: the server asks first, and Cancel assigns nobody.
    await page.goto('/app/admin/personnel');
    await page
      .getByRole('row')
      .filter({ has: page.getByRole('rowheader', { name, exact: true }) })
      .click();
    await expect(assignments.getByRole('listitem')).toHaveCount(2);
    await page.getByRole('button', { name: 'Add an assignment' }).click();
    dialog = page.getByRole('dialog', { name: `Assign ${name} to a unit` });
    await dialog.getByRole('button', { name: /Unit/ }).click();
    await page.getByRole('option', { name: unitName, exact: true }).click();
    await dialog.getByRole('button', { name: 'Assign', exact: true }).click();
    const opens = page.getByRole('alertdialog', { name: 'Give this access?' });
    await expect(opens.getByRole('listitem').first()).toContainText('Warrants: ');
    await opens.getByRole('button', { name: 'Cancel', exact: true }).click();
    await expect(opens).toBeHidden();
    await dialog.getByRole('button', { name: 'Cancel', exact: true }).click();
    await expect(assignments.getByRole('listitem')).toHaveCount(2);
  } finally {
    // From the page afresh, so a dialog left open by a failed step does not stand in the way of putting it back.
    await page.goto('/app/admin/modules');
    await chooseWhoUses(page, 'Warrants', undefined);
  }
  await expect(warrants).toContainText('Everyone its roles allow');

  // Put back: the unit deactivated, the user deleted.
  await page.goto('/app/admin/units');
  await deactivate(page, unitName);
  await page.goto('/app/admin/users?size=200');
  await page.getByRole('button', { name: `Edit ${name}`, exact: true }).click();
  await page
    .getByRole('dialog', { name: `Edit ${name}` })
    .getByRole('button', { name: 'Delete user', exact: true })
    .click();
  await page
    .getByRole('alertdialog', { name: 'Delete User' })
    .getByRole('button', { name: 'Delete', exact: true })
    .click();
  await expect(page.getByText('User deleted.')).toBeVisible();
  noErrors();
});

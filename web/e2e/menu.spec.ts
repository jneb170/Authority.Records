// The side menu opens with the places of the person's own job, and everything else is one press away
// (Documents/specs/frontend-shell.md, "Layout and navigation"; web/src/layout/dailyWork.ts).
import { expect, test } from './test';
import { signInAsAdmin, signInAsVisitor, watchForErrors } from './helpers';

test('a patrol officer’s menu fits a laptop’s screen, and the keyboard reaches the rest in one more step', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await page.setViewportSize({ width: 1366, height: 768 });
  await signInAsVisitor(page, 'Patrol officer');
  const menu = page.getByRole('navigation', { name: 'Primary' });
  const links = () => menu.getByRole('link').allInnerTexts();
  const daily = ['Home', 'Search', 'Incidents', 'Arrests', 'Citations', 'Field contacts', 'Calls', 'Names', 'Vehicles'];
  expect(await links()).toEqual([...daily, 'My settings', 'Help']);
  // From the top of the menu to its last line, with no scrolling.
  await expect(menu.getByRole('link', { name: 'Home', exact: true })).toBeInViewport({ ratio: 1 });
  await expect(menu.getByRole('button', { name: 'Display' })).toBeInViewport({ ratio: 1 });

  // Tab goes from the last daily place to the first folded group, Enter opens it, and Tab goes on into it.
  await menu.getByRole('link', { name: 'Vehicles' }).focus();
  await page.keyboard.press('Tab');
  const indexes = menu.getByRole('button', { name: 'Indexes' });
  await expect(indexes).toBeFocused();
  await expect(indexes).toHaveAttribute('aria-expanded', 'false');
  await page.keyboard.press('Enter');
  await expect(indexes).toHaveAttribute('aria-expanded', 'true');
  await page.keyboard.press('Tab');
  await expect(menu.getByRole('link', { name: 'Organizations' })).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('heading', { level: 1, name: 'Organizations' })).toBeVisible();
  noErrors();
});

test('an administrator’s menu opens with the same places on a page the host serves', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  const menu = page.getByRole('navigation', { name: 'Primary' });
  const shown = () =>
    menu
      .getByRole('link')
      .filter({ visible: true })
      .evaluateAll((a) => a.map((l) => l.textContent.trim()));
  await page.goto('/app/admin/users');
  await expect(menu.getByRole('link', { name: 'Users', exact: true })).toHaveAttribute('aria-current', 'page');
  const inTheApp = await shown();
  expect(inTheApp.slice(0, 4)).toEqual(['Home', 'Search', 'Users', 'Roles']);

  await menu.getByRole('link', { name: 'Logs', exact: true }).click();
  await expect(page).toHaveURL(/\/admin\/logs$/);
  // Asked again until it holds: the circuit draws the menu afresh once it starts.
  await expect.poll(shown).toEqual(inTheApp);
  await expect(menu.getByRole('group', { name: 'Display' })).toBeHidden();
  await expect(async () => {
    const display = menu.getByRole('button', { name: 'Display', exact: true });
    if ((await display.getAttribute('aria-expanded')) === 'false') await display.click();
    await expect(menu.getByRole('group', { name: 'Display' })).toBeVisible({ timeout: 1000 });
  }).toPass();
  noErrors();
});

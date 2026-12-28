import type { Page } from '@playwright/test';
import { openWholeMenu, signInAsVisitor, watchForErrors } from './helpers';
import { expect, test } from './test';

// The demo's three roles (Documents/specs/frontend-shell.md, "As built: the demo's role"): what a visitor sees as each, and the
// change of role from the banner, which keeps what they started and takes their other tabs along.

const menu = (page: Page) => page.getByRole('navigation', { name: 'Primary' });
const banner = (page: Page) => page.getByRole('status').filter({ hasText: 'Demo: you are a' });

async function switchTo(page: Page, role: string) {
  await page.getByRole('button', { name: 'Switch role' }).click();
  const dialog = page.getByRole('dialog', { name: 'Switch role' });
  await dialog.getByText(role, { exact: true }).click();
  await dialog.getByRole('button', { name: 'Switch role' }).click();
  await expect(banner(page)).toContainText(`Demo: you are a ${role.toLowerCase()}`);
}

test('a visitor enters as a patrol officer, changes to a records clerk on the same page, and back to the same account', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page, 'Patrol officer');
  await expect(banner(page)).toContainText('Demo: you are a patrol officer at a fictional agency.');
  await expect((await openWholeMenu(page)).getByRole('link', { name: 'NIBRS work queue' })).toHaveCount(0);
  const officer = await signedInAs(page);

  await page.goto('/app/names?type=Person');
  await switchTo(page, 'Records clerk');
  // The page both roles have, with the clerk's menu beside it.
  await expect(page).toHaveURL(/\/app\/names\?type=Person$/);
  await expect(menu(page).getByRole('link', { name: 'NIBRS work queue' })).toBeVisible();
  expect((await signedInAs(page)).userId).not.toBe(officer.userId);

  // From a page the officer's menu lacks, the officer starts on their own starting screen.
  await page.goto('/app/nibrs/queue');
  await switchTo(page, 'Patrol officer');
  await expect(page).toHaveURL(/\/app\/$/);
  expect((await signedInAs(page)).userId).toBe(officer.userId);
  noErrors();
});

test("a visitor's other tab starts again in the role just chosen", async ({ page, context }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await expect(banner(page)).toContainText('Demo: you are a supervisor');
  const other = await context.newPage();
  await other.goto('/app/incidents');
  await expect(banner(other)).toContainText('Demo: you are a supervisor');

  await switchTo(page, 'Patrol officer');
  await expect(banner(other)).toContainText('Demo: you are a patrol officer');
  noErrors();
});

test('a role the demo does not offer is refused, on the way in and inside', async ({ page }) => {
  await page.goto('/account/login');
  await page.locator('input[name="DemoRole"][value="patrol"]').evaluate((radio: HTMLInputElement) => {
    radio.value = 'Admin';
    radio.checked = true;
  });
  await page.getByRole('button', { name: /Explore the live demo/ }).click();
  await expect(page.getByRole('alert')).toContainText('role');
  expect((await page.request.get('/api/v1/auth/me')).status()).toBe(401);

  await signInAsVisitor(page);
  const { headerName, requestToken } = (await (await page.request.get('/api/v1/auth/antiforgery')).json()) as {
    headerName: string;
    requestToken: string;
  };
  for (const role of ['Admin', 'Officer', 'admin', '']) {
    const refused = await page.request.put('/api/v1/auth/demo-role', {
      data: { role },
      headers: { [headerName]: requestToken },
    });
    expect(refused.status()).toBe(400);
  }
  expect((await signedInAs(page)).demoRole).toBe('supervisor');
});

test.describe('on a phone', () => {
  test.use({ viewport: { width: 390, height: 844 }, hasTouch: true });

  test('a tap anywhere on a role chooses that one, and the button stays on the first screen', async ({ page }) => {
    await page.goto('/account/login');
    const roles = page.getByRole('group', { name: 'Choose your role' }).getByRole('radio');
    await expect(roles).toHaveCount(3);
    for (const role of [1, 2, 0]) {
      const box = await roles.nth(role).boundingBox();
      if (!box) throw new Error('The role has no place on the page.');
      expect(box.height).toBeGreaterThanOrEqual(44);
      await page.touchscreen.tap(box.x + 2, box.y + 2);
      await expect(roles.nth(role)).toBeChecked();
    }
    await expect(page.getByRole('button', { name: /Explore the live demo/ })).toBeInViewport({ ratio: 1 });
  });
});

async function signedInAs(page: Page): Promise<{ userId: string; demoRole: string }> {
  return (await (await page.request.get('/api/v1/auth/me')).json()) as { userId: string; demoRole: string };
}

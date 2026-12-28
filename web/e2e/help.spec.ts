// The Help page (roadmap 1.6, control SA-5): in the menu for anybody signed in, with the officer guide.
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

test('the menu opens Help, and its contents lead to a task', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.getByRole('navigation', { name: 'Primary' }).getByRole('link', { name: 'Help' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Help' })).toBeVisible();
  await expect(page.getByRole('heading', { level: 2, name: 'Officer guide' })).toBeVisible();

  await page
    .getByRole('navigation', { name: 'Officer guide contents' })
    .getByRole('link', { name: 'Write a citation' })
    .click();
  const task = page.getByRole('heading', { level: 3, name: 'Write a citation' });
  await expect(task).toBeFocused();
  await expect(task).toBeInViewport();
  noErrors();
});

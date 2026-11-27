// The home page (features/home): the classic home's dashboard over the routes the API has, with links to the classic
// page for what it has no route for yet.
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

test('the home page welcomes the user, counts, offers each area, and links to the classic page for the rest', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.getByRole('navigation', { name: 'Primary' }).getByRole('link', { name: 'Home' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Home' })).toBeVisible();
  await expect(page.getByText(/Welcome back,/)).toBeVisible();

  // The open incidents: the incident list's own total for its Open filter, and a link to that list.
  const open = page.getByRole('link', { name: /Open in total/ });
  await expect(open).toBeVisible();
  await open.click();
  await expect(page.getByRole('heading', { level: 1, name: 'Incidents' })).toBeVisible();
  await page.goBack();

  for (const area of ['Incidents', 'Arrests', 'Citations', 'Names'])
    await expect(page.getByRole('heading', { level: 3, name: area })).toBeVisible();
  await page.getByRole('link', { name: 'View all names' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Names' })).toBeVisible();
  await page.goBack();

  // What the API has no route for yet is on the classic home page.
  for (const title of ['Recent activity', 'Activity map'])
    await expect(page.getByRole('heading', { level: 2, name: title })).toBeVisible();
  for (const link of await page.getByRole('link', { name: /classic home page/ }).all())
    await expect(link).toHaveAttribute('href', '/');
  noErrors();
});

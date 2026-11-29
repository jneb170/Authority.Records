// The home page (features/home): the classic home's dashboard over the routes the API has, with links to the classic
// page for what it has no route for yet.
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

test('the home page welcomes the user, offers each area, and links to the classic page for the rest', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const lists: string[] = [];
  page.on('request', (r) => {
    const path = new URL(r.url()).pathname;
    if (/^\/api\/v1\/(incidents|arrests|citations|names)(\/search)?$/.test(path)) lists.push(`${r.method()} ${path}`);
  });
  const nav = page.getByRole('navigation', { name: 'Primary' });
  const homeNavLink = nav.getByRole('link', { name: 'Home' });
  await homeNavLink.click();
  await expect(page.getByRole('heading', { level: 1, name: 'Home' })).toBeVisible();
  await expect(homeNavLink).toHaveAttribute('aria-current', 'page');
  await expect(page.getByRole('heading', { level: 2, name: 'Recent activity' })).toBeVisible();
  // No record list is read: a list read is audited as naming the records on its page.
  expect(lists).toEqual([]);
  await expect(page.getByText(/Welcome back,/)).toBeVisible();

  for (const area of ['Incidents', 'Arrests', 'Citations', 'Names'])
    await expect(page.getByRole('heading', { level: 3, name: area })).toBeVisible();
  await page.getByRole('link', { name: 'View all names' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Names' })).toBeVisible();
  // Home uses exact matching, so another screen does not keep Home marked current.
  await expect(nav.getByRole('link', { name: 'Names', exact: true })).toHaveAttribute('aria-current', 'page');
  await expect(homeNavLink).not.toHaveAttribute('aria-current', 'page');
  await page.goBack();
  await expect(homeNavLink).toHaveAttribute('aria-current', 'page');

  // What the API has no route for yet is on the classic home page.
  for (const title of ['Current records', 'Recent activity', 'Activity map'])
    await expect(page.getByRole('heading', { level: 2, name: title })).toBeVisible();
  const classicLinks = page.getByRole('link', { name: /classic home page/ });
  await expect(classicLinks).toHaveCount(3);
  for (const link of await classicLinks.all()) await expect(link).toHaveAttribute('href', '/');
  noErrors();
});

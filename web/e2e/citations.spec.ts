import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

/** Every request URL the page makes, to show typed text never reaches an address. */
function recordUrls(page: Page): string[] {
  const urls: string[] = [];
  page.on('request', (r) => urls.push(r.url()));
  return urls;
}

test('the description search stays out of every URL, and Back restores it with the sort', async ({ page }) => {
  const noErrors = watchForErrors(page);
  const urls = recordUrls(page);
  await signInAsVisitor(page);
  await page.goto('/app/citations');
  await expect(page.getByRole('heading', { level: 1, name: 'Citations' })).toBeVisible();

  // A seeded citation's description (DemoDataset.cs, "bennett-mip").
  const description = page.getByRole('searchbox', { name: 'Description contains' });
  await description.fill('Haggard');
  const rows = page.locator('[role="row"][data-href]');
  await expect(rows.first()).toContainText('Haggard');
  await expect(rows).toHaveCount(1);
  await expect(page).not.toHaveURL(/Haggard/i);

  const issueDate = page.getByRole('columnheader', { name: /Issue date/ });
  await issueDate.click();
  await expect(page).toHaveURL(/sort=issuedate/);
  await expect(issueDate).toHaveAttribute('aria-sort', /ascending|descending/);

  await page.goBack();
  await expect(page).not.toHaveURL(/sort=issuedate/);
  await expect(description).toHaveValue('Haggard');
  await expect(rows).toHaveCount(1);

  // Back once more is the list before the search: the box empties and every citation is listed again.
  await page.goBack();
  await expect(description).toHaveValue('');
  await expect(rows.nth(1)).toBeVisible();
  // Forward restores the search, and Clear removes it.
  await page.goForward();
  await expect(description).toHaveValue('Haggard');
  await expect(rows).toHaveCount(1);

  await page.getByRole('button', { name: 'Clear' }).click();
  await expect(description).toHaveValue('');
  await expect(rows.nth(1)).toBeVisible();
  expect(urls.filter((u) => /haggard/i.test(u))).toEqual([]);
  noErrors();
});

test('a record by its number: the sections, the issue checklist and the way back to the list', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const answer = await page.request.get('/api/v1/citations/by-number/10000');
  expect(answer.status()).toBe(200);
  const { id } = (await answer.json()) as { id: string };

  await page.goto('/app/citations/by-number/10000');
  await expect(page).toHaveURL(new RegExp(`/app/citations/${id}$`));
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(/Citation/);
  for (const section of ['Citation', 'Defendant at the time of the citation', 'Vehicle', 'Violation', 'Court appearance'])
    await expect(page.getByRole('region', { name: section, exact: true })).toBeVisible();
  // The checklist is the server's: a pending citation lists what it needs or says it is ready; an issued one says
  // nothing unless it lacks an element.
  const check = (await (await page.request.get(`/api/v1/citations/${id}/issue-check`)).json()) as {
    problems: { message: string }[];
  };
  const citation = (await (await page.request.get(`/api/v1/citations/${id}`)).json()) as { isIssued: boolean };
  if (!citation.isIssued && check.problems.length === 0) await expect(page.getByText('Ready to issue.')).toBeVisible();
  for (const p of check.problems) await expect(page.getByText(p.message, { exact: true })).toBeVisible();

  await expect(page.getByRole('link', { name: 'Open in the classic view' })).toHaveAttribute('href', '/citations/10000');
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Citations' }).click();
  await expect(page).toHaveURL(/\/app\/citations$/);
  noErrors();
});

test('an unknown citation number is "Citation not found"', async ({ page }) => {
  const noErrors = watchForErrors(page, [404]);
  await signInAsVisitor(page);
  await page.goto('/app/citations/by-number/999999');
  await expect(page.getByRole('heading', { level: 1, name: 'Citation not found' })).toBeVisible();
  noErrors();
});

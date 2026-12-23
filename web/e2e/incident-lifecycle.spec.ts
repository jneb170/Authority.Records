// Lifecycle and readiness on the incident editor (Documents/specs/web-incidents.md, PR 3).
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

/** Starts a draft with only a description, and lands editing it. */
async function newDraft(page: Page, description: string) {
  await page.goto('/app/incidents/new');
  await page.getByRole('textbox', { name: 'Description' }).fill(description);
  await page.getByRole('button', { name: /Create report/ }).click();
  await expect(page.getByText('You are editing')).toBeVisible();
}

test('the readiness list names what is missing and takes the focus to the field', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await newDraft(page, `Readiness check ${Date.now()}`);
  // The demo agency routes reports for approval, so the list is what submitting for review needs; Open is the
  // reviewer's (approval), not offered here. The new draft lands in edit mode, so the next step is to save and release
  // it, then submit it (the review gates, #285).
  const readiness = page.getByRole('region', {
    name: 'Before you save and release this report, then submit it for review, add:',
  });
  await expect(readiness).toBeVisible();
  await readiness.getByRole('link', { name: 'the occurred date and time' }).click();
  await expect(page.getByLabel('Occurred from, date', { exact: true })).toBeFocused();
  noErrors();
});

test('a draft is deleted and restored', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await newDraft(page, `Delete and restore ${Date.now()}`);
  await page.getByRole('button', { name: 'Delete draft' }).click();
  const dialog = page.getByRole('alertdialog', { name: 'Delete this draft?' });
  await expect(dialog.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await dialog.getByRole('button', { name: 'Delete draft' }).click();
  // The message that says what happened takes the focus.
  await expect(page.locator(':focus')).toContainText('Draft deleted.');
  await expect(page.getByText('Deleted report')).toBeVisible();
  await expect(page.getByRole('button', { name: /^Modify/ })).toHaveCount(0);

  await page.getByRole('button', { name: 'Restore' }).click();
  await expect(page.getByText('Report restored.')).toBeVisible();
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
  noErrors();
});

test('a closed report is reopened and voided, each with a reason', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page
    .locator('[role="row"][data-href]')
    .filter({ hasText: 'Not locked' })
    .filter({ has: page.getByText(/^Closed$/) })
    .last()
    .click();
  await page.getByRole('button', { name: 'Reopen' }).click();
  const reopen = page.getByRole('alertdialog', { name: 'Reopen this report?' });
  await reopen.getByRole('button', { name: 'Reopen' }).click();
  await expect(reopen.getByText('Enter the reason.')).toBeVisible();
  await reopen.getByRole('textbox', { name: /Reason/ }).fill('A witness statement came in late.');
  await reopen.getByRole('button', { name: 'Reopen' }).click();
  await expect(page.getByText('Report reopened.')).toBeVisible();
  await expect(page.getByText('Reason: A witness statement came in late.')).toBeVisible();

  await page.getByRole('button', { name: 'Void' }).click();
  const voiding = page.getByRole('alertdialog', { name: 'Void this report?' });
  await voiding.getByRole('textbox', { name: /Reason/ }).fill('Entered against the wrong call.');
  await voiding.getByRole('button', { name: 'Void report' }).click();
  await expect(page.getByText('Report voided.')).toBeVisible();
  await expect(page.getByText(/Reason: Entered against the wrong call\./)).toBeVisible();
  await expect(page.getByRole('button', { name: 'Void', exact: true })).toHaveCount(0);
  // The report's holds are read again: a voided report keeps its evidence until someone releases it.
  await expect(page.getByRole('button', { name: 'Release the voided report’s evidence' })).toBeVisible();
  noErrors();
});

test('the deleted list is in the URL, and a record number opens its report', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.getByRole('link', { name: 'Show deleted reports' }).click();
  await expect(page).toHaveURL(/deleted=true/);
  await expect(page.getByRole('link', { name: 'Show current reports' })).toBeVisible();

  await page.goto('/app/incidents/by-number/10000');
  await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}$/);
  await expect(page.getByText('ID 10000')).toBeVisible();
  noErrors();
});

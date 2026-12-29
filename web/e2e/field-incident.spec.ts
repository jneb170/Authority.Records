// The first field test (roadmap 1.23 D6, D21), on the phone and the upright tablet: an incident report written with taps
// alone, saved from the bar stuck to the bottom of the screen, through a lost connection. Nothing is stored or sent
// again by itself: what was typed stays on screen until Save is tapped once more.
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

/** Goes to a section by the Sections menu; its heading takes the focus and stands clear of the header and the bar. */
async function goToSection(page: Page, name: string) {
  await page.getByRole('button', { name: 'Sections' }).tap();
  await page.getByRole('menuitem', { name, exact: true }).tap();
  const heading = page.getByRole('heading', { level: 2, name, exact: true });
  await expect(heading).toBeFocused();
  await expect(heading).toBeInViewport({ ratio: 1 });
}

test('a report is written and saved with taps alone, through a lost connection', async ({ page, context }) => {
  const noErrors = watchForErrors(page, [], { cutsConnection: true });
  await signInAsVisitor(page);
  await page.getByRole('link', { name: /New incident/ }).tap();
  await page.getByRole('link', { name: 'Start with a blank report' }).tap();
  await expect(page.getByRole('heading', { level: 1, name: 'New incident' })).toBeVisible();
  const started = `Started in the field ${Date.now()}`;
  await page.getByRole('textbox', { name: 'Description' }).fill(started);
  await page.getByRole('button', { name: /Create report/ }).tap();
  const editing = page.getByRole('group', { name: 'Editing' });
  await expect(editing).toBeVisible();
  const address = page.url();

  await goToSection(page, 'Narratives');
  const narratives = page.getByRole('region', { name: 'Narratives' });
  await narratives.getByRole('textbox', { name: /^Title/ }).fill('First on scene');
  await narratives.getByRole('textbox', { name: /^Narrative/ }).fill('Spoke with the caller at the door.');
  await narratives.getByRole('button', { name: /Add narrative/ }).tap();
  await expect(narratives.getByRole('article', { name: 'First on scene' })).toBeVisible();

  await goToSection(page, 'Description');
  const description = page.getByRole('textbox', { name: 'Description' });
  const finished = `${started}, finished without a signal`;
  await description.fill(finished);
  const save = editing.getByRole('button', { name: /^Save/ });
  await expect(save).toBeInViewport({ ratio: 1 });

  await context.setOffline(true);
  await save.tap();
  await expect(page.getByText(/Could not save the incident/)).toBeVisible();
  await expect(description).toHaveValue(finished);
  await expect(editing).toBeVisible();

  await context.setOffline(false);
  await save.tap();
  await expect(page.getByText('Saved.')).toBeVisible();
  await expect(page.getByRole('group', { name: 'Viewing' })).toBeVisible();

  // Read back as the report shows it while nobody edits it: text, not a field (roadmap 4.13).
  await page.goto(address);
  await expect(page.getByRole('region', { name: 'Description' })).toContainText(finished);
  await goToSection(page, 'Narratives');
  await expect(narratives).toContainText('Spoke with the caller at the door.');
  noErrors();
});

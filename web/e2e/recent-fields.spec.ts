// A record from the Recent panel put into a form (roadmap 5.1, PR 2) at a desk: dragged with the mouse, dragged with the
// keyboard, and with the row's "Use". The panel and its fields in a component test: features/recent/recordFields.test.tsx. On
// a phone and a tablet: field-recent.spec.ts.
import type { Locator, Page } from '@playwright/test';
import { expect, test } from './test';
import { createArrest, createIncident, signInAsVisitor, standsStill, watchForErrors } from './helpers';

const openPanel = async (page: Page) => {
  await page.getByRole('button', { name: 'Recent', exact: true }).click();
  const panel = page.getByRole('complementary', { name: 'Recent' });
  await expect(panel.locator('[data-recent-link]').first()).toBeVisible();
  await standsStill(panel);
  return panel;
};
const centre = async (part: Locator) => {
  const box = (await part.boundingBox()) ?? { x: 0, y: 0, width: 0, height: 0 };
  return { x: box.x + box.width / 2, y: box.y + box.height / 2 };
};
/** Takes hold of the row and moves far enough for the browser to begin a drag; the mouse is still down after it. */
const takeHoldOf = async (page: Page, row: Locator) => {
  const from = await centre(row);
  await page.mouse.move(from.x, from.y);
  await page.mouse.down();
  await page.mouse.move(from.x - 12, from.y + 4, { steps: 4 });
};
const letGoOn = async (page: Page, field: Locator) => {
  await field.scrollIntoViewIfNeeded();
  const to = await centre(field);
  await page.mouse.move(to.x, to.y, { steps: 6 });
  await page.mouse.up();
};
const startEditing = async (page: Page) => {
  await page.getByRole('button', { name: /^Modify/ }).click();
  await expect(page.getByText('You are editing')).toBeVisible();
};

test('a person and a place are dragged from the Recent panel onto a report, saved and read back', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 768 });
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const report = await createIncident(page, 'recentdrag', 'Dragged from Recent');
  await page.goto(`/app/incidents/${report.id}`);
  const panel = await openPanel(page);
  const carter = panel.getByRole('link', { name: /Carter, Marcus/ });
  // While the report is read, the rows are links and nothing more.
  await expect(panel.getByRole('button', { name: /^Use / })).toHaveCount(0);

  await startEditing(page);
  await expect(panel.getByRole('button', { name: 'Use Carter, Marcus' })).toBeVisible();
  await takeHoldOf(page, carter);
  const people = page.getByRole('group', { name: 'People' });
  await expect(people).toBeVisible();
  // Nothing on the page is lit but what a person goes in.
  await expect(page.getByRole('group', { name: 'Location' })).toHaveCount(0);
  await letGoOn(page, people);
  const form = page.getByRole('form', { name: 'Add a person' });
  await expect(form).toContainText('Carter, Marcus');
  await expect(form.getByRole('button', { name: /Role/ })).toBeFocused();
  // The list does not open before the agency's roles have arrived, so Enter waits for them.
  await expect(form.locator('option', { hasText: 'Witness' })).toHaveCount(1);
  await page.keyboard.press('Enter');
  await page.getByRole('option', { name: 'Witness' }).click();
  await form.getByRole('button', { name: 'Add to the report' }).click();
  await expect(page.getByRole('heading', { name: /^Witness 1: Carter, Marcus/ })).toBeVisible();

  const place = panel.getByRole('link').filter({ hasText: 'Place ·' }).first();
  await takeHoldOf(page, place);
  await letGoOn(page, page.getByRole('group', { name: 'Location' }));
  await expect(page.getByText(/^Location set to/).first()).toBeVisible();
  await expect(page.getByRole('button', { name: 'Undo', exact: true })).toBeVisible();
  // The panel stayed where it was, and the place leads it.
  await expect(panel).toBeVisible();
  await page.getByRole('button', { name: /^Save/ }).first().click();
  await expect(page.getByText('Saved.')).toBeVisible();
  const saved = (await (await page.request.get(`/api/v1/incidents/${report.id}`)).json()) as {
    locationId: string | null;
  };
  expect(saved.locationId).toMatch(/^[0-9a-f-]{36}$/);
  noErrors();
});

test('a place let go on a person’s field changes nothing and says where it goes', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 768 });
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/arrests/new');
  const panel = await openPanel(page);
  await takeHoldOf(page, panel.getByRole('link').filter({ hasText: 'Place ·' }).first());
  const arrestee = page.getByRole('region', { name: /^Arrestee/ });
  await letGoOn(page, arrestee);
  await expect(arrestee).toContainText("A place can't go in Arrestee. Drop it on Location.");
  await expect(arrestee).not.toContainText('Details are copied');
  noErrors();
});

test('a person is dragged with the keyboard alone onto an arrest, past what does not take one, and Undo takes them off', async ({
  page,
}) => {
  await page.setViewportSize({ width: 1366, height: 768 });
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const arrest = await createArrest(page);
  await page.goto(`/app/arrests/${arrest.id}`);
  await startEditing(page);
  const panel = await openPanel(page);
  const grip = panel.getByRole('button', { name: 'Drag Carter, Marcus' });
  await grip.focus();
  await page.keyboard.press('Enter');
  const arrestee = page.getByRole('group', { name: 'Arrestee' });
  await expect(arrestee).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(arrestee).toHaveCount(0);
  await expect(grip).toBeFocused();

  await page.keyboard.press('Enter');
  await expect(arrestee).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(page.getByText(/Will be copied from Carter, Marcus/)).toBeVisible();
  await page.getByRole('button', { name: 'Undo the change of arrestee' }).click();
  await expect(page.getByText(/Will be copied from/)).toHaveCount(0);
  noErrors();
});

test('over the page the panel lets a drag through to the form, and "Use" on a citation asks which field', async ({
  page,
}) => {
  // Between a tablet's width and a laptop's the panel lies over the page.
  await page.setViewportSize({ width: 1100, height: 768 });
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/citations/new');
  let panel = await openPanel(page);
  await takeHoldOf(page, panel.getByRole('link', { name: /Carter, Marcus/ }));
  const defendant = page.getByRole('region', { name: /^Defendant/ });
  await letGoOn(page, defendant);
  await expect(defendant).toContainText('Carter, Marcus James is the defendant.');
  await expect(panel).toHaveCount(0);

  await page.getByRole('button', { name: /^Create the citation/ }).click();
  await expect(page).toHaveURL(/\/app\/citations\/[0-9a-f-]{36}/);
  await startEditing(page);
  panel = await openPanel(page);
  await panel.getByRole('button', { name: /^Use / }).last().click();
  await expect(page.getByRole('menuitem').first()).toBeVisible();
  noErrors();
});

// Roadmap 1.23 rules R6 and R7 (Documents/specs/1.23-field-usable-layout.md, "The rules"), at the laptop profile
// (playwright.config.ts): the incident editor by keyboard alone, with the mode bar stuck to the bottom of the screen
// (PR 6a) and the header stuck to the top. R7's Ctrl+K to a section comes with the Sections menu (PR 6b).
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { openFreeIncident, signInAsVisitor, watchForErrors } from './helpers';

/** Modify by its hotkey, answering the approved report's reason dialog if the screen asks (as pressModify does). */
async function modifyByKey(page: Page) {
  const dialog = page.getByRole('dialog', { name: 'Change an approved report?' });
  const editing = page.getByRole('group', { name: 'Editing' });
  await page.keyboard.press('F2');
  await expect(dialog.or(editing).first()).toBeVisible();
  if (await dialog.isVisible()) {
    await dialog.getByRole('textbox', { name: /Why are you changing it/ }).fill('Checking the keyboard paths.');
    await dialog.getByRole('button', { name: 'Change the report' }).click();
  }
  await expect(editing).toBeVisible();
}

/**
 * What has focus, and whether the sticky header or the action slot covers any of it: R6 holds when it is itself in one
 * of them or intersects neither. `key` names the element for the sequence the test checks.
 */
async function focused(page: Page) {
  return page.evaluate(() => {
    const el = document.activeElement as HTMLElement | null;
    if (!el || el === document.body) return { key: 'body', covered: '', inForm: false, inSlot: false, text: '' };
    const header = [...document.querySelectorAll('header')].find((h) => !h.closest('main'));
    const slot = document.getElementById('main-actions');
    const r = el.getBoundingClientRect();
    const overlaps = (box: Element | null | undefined) => {
      if (!box) return false;
      const b = box.getBoundingClientRect();
      return b.height > 0 && r.bottom > b.top + 0.5 && r.top < b.bottom - 0.5 && r.right > b.left && r.left < b.right;
    };
    const inHeader = !!header?.contains(el);
    const inSlot = !!slot?.contains(el);
    const covered =
      inHeader || inSlot || r.width <= 1 || r.height <= 1
        ? ''
        : overlaps(header)
          ? 'the header'
          : overlaps(slot)
            ? 'the action slot'
            : '';
    const form = (el as HTMLInputElement).form?.id ?? el.closest('form')?.id;
    const key =
      el.id || `${el.tagName.toLowerCase()}:${el.getAttribute('aria-label') ?? el.textContent?.trim().slice(0, 40)}`;
    return { key, covered, inForm: form === 'incident' && !inSlot, inSlot, text: el.textContent?.trim() ?? '' };
  });
}

test('New, Modify, Save and Release by their hotkeys (R7)', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await openFreeIncident(page, 0);
  await expect(page.getByRole('group', { name: 'Viewing' })).toBeVisible();

  await modifyByKey(page);
  const description = page.getByRole('textbox', { name: 'Description' });
  const words = `Read back by keyboard ${Date.now() % 100_000}`;
  await description.fill(words);
  await page.keyboard.press('Alt+s');
  await expect(page.getByRole('group', { name: 'Viewing' })).toBeVisible();
  await expect(description).toHaveValue(words);

  await modifyByKey(page);
  await page.getByRole('heading', { level: 1 }).focus(); // Escape in a picker is the picker's: from outside the form
  await page.keyboard.press('Escape');
  await expect(page.getByRole('group', { name: 'Viewing' })).toBeVisible();
  await expect(page.getByRole('group', { name: 'Editing' })).toHaveCount(0);

  await page.keyboard.press('Alt+n');
  await expect(page).toHaveURL(/\/app\/incidents\/new$/);
  noErrors();
});

test('Tab from the first field visits the form in order, then Release and Save, never under the header or the bar (R6, R7)', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await openFreeIncident(page, 1);
  await modifyByKey(page);

  // The form's fields as the document orders them: what Tab must visit, in this order.
  const fields = await page.evaluate(() =>
    [
      ...document.querySelectorAll<HTMLElement>(
        '#incident input, #incident textarea, #incident select, #incident button',
      ),
    ]
      .filter((el) => el.tabIndex >= 0 && !(el as HTMLInputElement).disabled && el.getClientRects().length > 0)
      .filter((el) => el.getBoundingClientRect().width > 1 && el.getBoundingClientRect().height > 1)
      .map(
        (el) =>
          el.id ||
          `${el.tagName.toLowerCase()}:${el.getAttribute('aria-label') ?? el.textContent?.trim().slice(0, 40)}`,
      ),
  );
  expect(fields.length).toBeGreaterThan(3);

  await page.locator('#incident').locator('input, textarea').first().focus();
  const visited: string[] = [];
  const covered: string[] = [];
  let first = await focused(page);
  visited.push(first.key);
  let reachedSave = false;
  let slotStops: string[] = [];
  for (let i = 0; i < 400 && !reachedSave; i++) {
    await page.keyboard.press('Tab');
    const now = await focused(page);
    if (now.covered) covered.push(`${now.key} under ${now.covered}`);
    // A date and time field takes Tab through its own segments: one stop in the order.
    if (now.inForm && visited[visited.length - 1] !== now.key) visited.push(now.key);
    if (now.inSlot) slotStops.push(now.text);
    reachedSave = now.inSlot && /^Save/.test(now.text);
  }
  expect(covered, 'R6: a focused control under the header or the bar').toEqual([]);
  expect(reachedSave, 'Tab reaches the bar’s Save').toBe(true);
  expect(visited).toEqual(fields);
  expect(slotStops.map((t) => t.replace(/\s+/g, ' ').replace(/(Release|Save).*/, '$1'))).toEqual(['Release', 'Save']);

  // And back: Shift+Tab from Save to the first field, nothing focused under the header or the bar.
  first = await focused(page);
  slotStops = [];
  let reachedFirst = false;
  for (let i = 0; i < 400 && !reachedFirst; i++) {
    await page.keyboard.press('Shift+Tab');
    const now = await focused(page);
    if (now.covered) covered.push(`${now.key} under ${now.covered} (Shift+Tab)`);
    reachedFirst = now.key === fields[0];
  }
  expect(covered, 'R6: a focused control under the header or the bar').toEqual([]);
  expect(reachedFirst, 'Shift+Tab gets back to the first field').toBe(true);

  await page
    .getByRole('group', { name: 'Editing' })
    .getByRole('button', { name: /^Release/ })
    .click();
  await expect(page.getByRole('group', { name: 'Viewing' })).toBeVisible();
  noErrors();
});

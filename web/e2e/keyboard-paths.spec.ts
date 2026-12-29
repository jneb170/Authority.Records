// Roadmap 1.23 rules R6 and R7 (Documents/specs/1.23-field-usable-layout.md, "The rules"), at the laptop profile
// (playwright.config.ts): the incident editor by keyboard alone, with the mode bar stuck to the bottom of the screen
// (PR 6a) and the header stuck to the top, and Ctrl+K to a screen and to a section of the report (PR 6b).
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { changePart, openFreeIncident, signInAsVisitor, watchForErrors } from './helpers';

/** The parts of the report's own form (components/FormPart.tsx), in the page's order, and their sections. */
const formParts = ['Description', 'Offenses', 'When and where', 'Report numbers', 'Officers'];
const partsSelector = ['desc', 'offenses', 'when', 'numbers', 'officers']
  .map((part) => `section[aria-labelledby="sec-${part}"]`)
  .join(', ');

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
async function focused(page: Page, formSelector = partsSelector) {
  return page.evaluate((parts) => {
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
    const key =
      el.id || `${el.tagName.toLowerCase()}:${el.getAttribute('aria-label') ?? el.textContent?.trim().slice(0, 40)}`;
    return { key, covered, inForm: el.closest(parts) !== null && !inSlot, inSlot, text: el.textContent?.trim() ?? '' };
  }, formSelector);
}

/** The controls of a form as the document orders them: what Tab must visit, in this order. */
async function controlsOf(page: Page, formSelector: string) {
  return page.evaluate(
    (parts) =>
      [...document.querySelectorAll<HTMLElement>(parts)]
        .flatMap((part) => [...part.querySelectorAll<HTMLElement>('input, textarea, select, button')])
        .filter((el) => el.tabIndex >= 0 && !(el as HTMLInputElement).disabled && el.getClientRects().length > 0)
        .filter((el) => el.getBoundingClientRect().width > 1 && el.getBoundingClientRect().height > 1)
        .map(
          (el) =>
            el.id ||
            `${el.tagName.toLowerCase()}:${el.getAttribute('aria-label') ?? el.textContent?.trim().slice(0, 40)}`,
        ),
    formSelector,
  );
}

/**
 * R6 for the section just gone to: its heading has the focus and nothing covers it. Asked until true, not once: while
 * the report above is still loading, a question between a part arriving and the next frame finds the section moved,
 * though no frame shows it there, since the app puts it back before painting (layout/screenSections.ts).
 */
async function expectUncovered(page: Page, message?: string) {
  await expect
    .poll(
      async () => {
        const { key, covered } = await focused(page);
        return key === 'body' ? 'nothing focused' : covered;
      },
      { message },
    )
    .toBe('');
}

test('New, Modify, Save and Release by their hotkeys (R7)', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await openFreeIncident(page, 0);
  await expect(page.getByRole('group', { name: 'Viewing' })).toBeVisible();

  await modifyByKey(page);
  await page.getByRole('button', { name: 'Change Description' }).press('Enter');
  const description = page.getByRole('textbox', { name: 'Description' });
  const words = `Read back by keyboard ${Date.now() % 100_000}`;
  await description.fill(words);
  await page.keyboard.press('Alt+s');
  await expect(page.getByRole('group', { name: 'Viewing' })).toBeVisible();
  // Saved, the report reads as text (roadmap 4.13).
  await expect(page.getByRole('region', { name: 'Description' })).toContainText(words);
  // The field left the page with its form: the focus is on the part that now says what was typed in it.
  await expect(page.getByRole('heading', { level: 2, name: 'Description' })).toBeFocused();

  await modifyByKey(page);
  await page.getByRole('heading', { level: 1 }).focus(); // Escape in a picker is the picker's: from outside the form
  await page.keyboard.press('Escape');
  await expect(page.getByRole('group', { name: 'Viewing' })).toBeVisible();
  await expect(page.getByRole('group', { name: 'Editing' })).toHaveCount(0);

  await page.keyboard.press('Alt+n');
  await expect(page).toHaveURL(/\/app\/incidents\/start$/);
  noErrors();
});

test('Ctrl+K goes to a section of the report and to a screen, and the Sections menu works by keyboard (R7, D18)', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const palette = page.getByRole('combobox', { name: /Go to a screen/ });
  const here = page.getByRole('group', { name: 'On this screen' });

  // Off a record there is nothing to go to on the screen.
  await page.keyboard.press('Control+K');
  await expect(palette).toBeFocused();
  await expect(here).toHaveCount(0);
  await page.keyboard.press('Escape');

  await openFreeIncident(page, 0);
  await page.keyboard.press('Control+K');
  await palette.fill('attach');
  await expect(here.getByRole('option')).toHaveText(['Attachments']);
  await page.keyboard.press('Enter');
  await expect(page.getByRole('heading', { level: 2, name: 'Attachments' })).toBeFocused();
  await expectUncovered(page);

  // The menu: it opens on the bar's button, lists the page's sections in order, each with a heading it can focus, and
  // Escape closes it without letting go of the record.
  await modifyByKey(page);
  const button = page.getByRole('button', { name: 'Sections' });
  await button.focus();
  await page.keyboard.press('Enter');
  const menu = page.getByRole('menu', { name: 'Sections' });
  await expect(menu).toBeVisible();
  const labels = await menu.getByRole('menuitem').allTextContents();
  expect(labels.length).toBeGreaterThan(10);
  await page.keyboard.press('Escape');
  await expect(menu).toHaveCount(0);
  await expect(button).toBeFocused();
  await expect(page.getByRole('group', { name: 'Editing' })).toBeVisible();
  for (const label of labels) {
    await button.focus();
    await page.keyboard.press('Enter');
    await expect(menu.getByRole('menuitem').first()).toBeFocused();
    // Where it stands now: a folded part that has been gone to is in its own place since.
    const down = (await menu.getByRole('menuitem').allTextContents()).indexOf(label);
    for (let i = 0; i < down; i++) await page.keyboard.press('ArrowDown');
    await expect(menu.getByRole('menuitem', { name: label, exact: true })).toBeFocused();
    await page.keyboard.press('Enter');
    await expect(menu).toHaveCount(0);
    const heading = page.locator(':is(h2, h3):focus');
    await expect(heading).toContainText(label);
    await expectUncovered(page, label);
  }
  // Going to a part that was folded into "Not on this report" (roadmap 4.13) opened it in its place, so the menu now
  // lists every section where it stands. The last ones, from "When and where" on, are the side column, which stands beside
  // the first section at this width; the rest run down the page.
  await button.focus();
  await page.keyboard.press('Enter');
  const now = await menu.getByRole('menuitem').allTextContents();
  await page.keyboard.press('Escape');
  await expect(menu).toHaveCount(0);
  expect(now).not.toContain('Not on this report');
  expect(now.toSorted()).toEqual(labels.filter((l) => l !== 'Not on this report').toSorted());
  const side = now.indexOf('When and where');
  expect(now.slice(side)).toEqual(['When and where', 'Record', 'Report numbers', 'Officers', 'Evidence holds']);
  const tops: number[] = [];
  for (const label of now)
    tops.push(
      await page
        .getByRole('main')
        .locator('h2, h3')
        .filter({ hasText: new RegExp(`^${label}`) })
        .first()
        .evaluate((h) => h.getBoundingClientRect().top + window.scrollY),
    );
  const runDown = tops.slice(0, side);
  expect(runDown).toEqual([...runDown].sort((a, b) => a - b));
  expect(tops.slice(side)).toEqual([...tops.slice(side)].sort((a, b) => a - b));

  await page.keyboard.press('Control+K');
  await palette.fill('locations');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('heading', { level: 1, name: 'Locations' })).toBeFocused();
  noErrors();
});

test('Tab from the first field visits the form in order, then Release and Save, never under the header or the bar (R6, R7)', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await openFreeIncident(page, 1);
  await modifyByKey(page);
  for (const name of formParts) await changePart(page, name);

  const fields = await controlsOf(page, partsSelector);
  expect(fields.length).toBeGreaterThan(10);

  await page.locator(partsSelector).first().getByRole('button').first().focus();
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
  expect(slotStops.map((t) => t.replace(/\s+/g, ' ').replace(/(Release|Open all|Save).*/, '$1'))).toEqual([
    'Sections',
    'Release',
    'Open all',
    'Save',
  ]);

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

// The editors of the indexes (PR 8): one name and one vehicle, each a form longer than the window.
for (const [record, list, form] of [
  ['name', '/app/names', 'form[aria-label="Name details"]'],
  ['vehicle', '/app/vehicles', 'form#vehicle'],
] as const) {
  test(`Tab through the ${record} editor to Save and back, never under the header or the bar (R6, R7)`, async ({
    page,
  }) => {
    const noErrors = watchForErrors(page);
    await signInAsVisitor(page);
    await page.goto(list);
    await page.locator('[role="row"][data-href]').filter({ hasText: 'Not locked' }).last().click();
    await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
    await modifyByKey(page);
    const fields = await controlsOf(page, form);
    expect(fields.length).toBeGreaterThan(8);

    await page.evaluate(
      ([selector, first]) =>
        [...document.querySelectorAll<HTMLElement>(`${selector} :is(input, textarea, select, button)`)]
          .find((el) => el.id === first)
          ?.focus(),
      [form, fields[0]],
    );
    const visited = [(await focused(page, form)).key];
    const covered: string[] = [];
    let reachedSave = false;
    for (let i = 0; i < 400 && !reachedSave; i++) {
      await page.keyboard.press('Tab');
      const now = await focused(page, form);
      if (now.covered) covered.push(`${now.key} under ${now.covered}`);
      if (now.inForm && visited[visited.length - 1] !== now.key) visited.push(now.key);
      reachedSave = now.inSlot && /^Save/.test(now.text);
    }
    expect(reachedSave, 'Tab reaches the bar’s Save').toBe(true);
    expect(visited).toEqual(fields);

    let reachedFirst = false;
    for (let i = 0; i < 400 && !reachedFirst; i++) {
      await page.keyboard.press('Shift+Tab');
      const now = await focused(page, form);
      if (now.covered) covered.push(`${now.key} under ${now.covered} (Shift+Tab)`);
      reachedFirst = now.key === fields[0];
    }
    expect(reachedFirst, 'Shift+Tab gets back to the first field').toBe(true);
    expect(covered, 'R6: a focused control under the header or the bar').toEqual([]);

    await page
      .getByRole('group', { name: 'Editing' })
      .getByRole('button', { name: /^Release/ })
      .click();
    await expect(page.getByRole('group', { name: 'Viewing' })).toBeVisible();
    noErrors();
  });
}

test('a section gone to stays in place while the report above it is still loading (R6)', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  // Everything that fills the report's parts is held back until the section has been gone to.
  let release = () => {};
  const held = new Promise<void>((resolve) => (release = resolve));
  await page.route(/\/api\/v1\/(?!incidents\/(search|[0-9a-f-]{36}($|\/lock)))/, async (route) => {
    if (route.request().method() === 'GET' && !route.request().url().includes('/auth/')) await held;
    await route.continue();
  });
  await openFreeIncident(page, 0);
  await page.keyboard.press('Control+K');
  await page.getByRole('combobox', { name: /Go to a screen/ }).fill('people');
  await page.keyboard.press('Enter');
  const heading = page.getByRole('heading', { level: 2, name: 'People', exact: true });
  await expect(heading).toBeFocused();
  release();
  await page.waitForLoadState('networkidle');
  // Where scrolling to its card puts it: the card's top at the page's scroll padding, under the header. People has
  // enough below it on any report to get there, even one with nothing filled in.
  await expect
    .poll(() =>
      heading.evaluate((h) => {
        const card = h.closest(`[aria-labelledby~="${h.id}"]`) ?? h;
        const padding = parseFloat(getComputedStyle(document.documentElement).scrollPaddingTop);
        return Math.abs(card.getBoundingClientRect().top - padding);
      }),
    )
    .toBeLessThan(2);
  noErrors();
});

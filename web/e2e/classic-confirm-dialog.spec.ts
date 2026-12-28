// The confirmation window of the pages Blazor still serves (Modules.Records.UI/Components/ConfirmDialog.razor) and the
// page's Release shortcut, which is Escape unless an agency has changed it (wwwroot/js/shortcuts.js). The shortcut takes
// its key before the page sees it, so it has to leave Escape to an open window. bUnit runs no script, so only a browser
// shows this.
import { expect, test } from './test';
import { signInAsSuper, watchForErrors } from './helpers';

test('Escape closes the delete window, and is the Release shortcut again once it has closed', async ({ page }) => {
  await signInAsSuper(page);
  const noErrors = watchForErrors(page);
  await page.goto('/super/jurisdictions');
  await expect(page.getByRole('heading', { name: 'Jurisdictions' })).toBeVisible();

  // Counts the Escape presses that get past the shortcuts to the page: the shortcut stops the ones it takes.
  await page.evaluate(() => {
    const w = window as unknown as { escapes: number };
    w.escapes = 0;
    window.addEventListener('keydown', (e) => {
      if (e.key === 'Escape') w.escapes += 1;
    });
  });
  const escapes = () => page.evaluate(() => (window as unknown as { escapes: number }).escapes);
  const shortcutTakesEscape = async () => {
    const before = await escapes();
    await page.keyboard.press('Escape');
    return (await escapes()) === before;
  };

  // With no window open the shortcut takes Escape. It is registered just after the page first renders, so ask until then.
  await expect.poll(shortcutTakesEscape).toBe(true);

  const rows = page.getByRole('row');
  // The list loads after the heading: a row below the header row.
  await expect(rows.nth(1)).toBeVisible();
  const count = await rows.count();
  const window_ = page.getByRole('dialog', { name: 'Delete Jurisdiction' });
  // Both buttons (the window opens with the focus on Confirm), and the focus gone from the window, as Tab can take it.
  for (const focused of ['Confirm', 'Cancel', null]) {
    await rows.nth(1).getByRole('button', { name: '🗑' }).click();
    await expect(window_.getByRole('button', { name: 'Confirm' })).toBeFocused();
    if (focused) await window_.getByRole('button', { name: focused }).focus();
    else await window_.getByRole('button', { name: 'Confirm' }).blur();
    await page.keyboard.press('Escape');
    await expect(window_).toHaveCount(0);
    await expect(rows).toHaveCount(count);
  }

  // Nothing was confirmed. A delete of the demo's jurisdiction is refused, as it has agencies, so the row would stay
  // either way: the refusal is what would show. It comes after the window closes, so look once the server has answered
  // another click.
  await rows.nth(1).getByRole('button', { name: '🗑' }).click();
  await expect(window_).toBeVisible();
  await expect(page.locator('.alert-danger')).toHaveCount(0);
  await window_.getByRole('button', { name: 'Cancel' }).click();
  await expect(window_).toHaveCount(0);

  expect(await shortcutTakesEscape()).toBe(true);
  noErrors();
});

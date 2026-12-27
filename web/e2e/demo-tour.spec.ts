// The demo's guided tour (web/src/features/tour): from "Start here" on Home, one burglary of the seeded records,
// 26-004512, from a dispatch call to the prosecutor's filing packet, on the real screens. A visitor walks it,
// leaves it and picks it up again, at a desk and on a phone.
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

/** Each stop: its name on the bar, the page it opens, and the part of that page it outlines. */
const stops = [
  { title: 'The call', page: 'Incoming review' },
  { title: 'The report', page: /Incident 26-004512/ },
  { title: 'The approval', page: /Incident 26-004512/, part: /^Supervisor review: Approved/ },
  { title: 'The investigation', page: /Case 26-004512/, part: 'Activity log' },
  { title: 'The arrest', page: /Arrest #10000/ },
  { title: 'The evidence', page: /^Tag EV-/, part: 'Chain of custody' },
  { title: 'The filing packet', page: /Case 26-004512/, part: 'Prosecutor filing' },
  { title: 'The record of it all', page: /Case 26-004512/ },
] as const;

const bar = (page: Page) => page.getByRole('region', { name: /^Tour \d of \d/ });

async function home(page: Page) {
  await signInAsVisitor(page);
  await page.goto('/app/');
  await expect(page.getByRole('heading', { level: 1, name: 'Home' })).toBeVisible();
}

async function atStop(page: Page, n: number) {
  const stop = stops[n - 1];
  if (!stop) throw new Error(`The tour has no stop ${n}`);
  const heading = bar(page).getByRole('heading', { name: `Tour ${n} of ${stops.length} ${stop.title}` });
  await expect(heading).toBeVisible();
  await expect(page.getByRole('heading', { level: 1, name: stop.page })).toBeVisible();
  // The bar's heading has the focus, so the stop's name and words are read out and the tour's buttons come next.
  await expect(heading).toBeFocused();
  await expect(heading).toHaveAccessibleDescription(/\w/);
  if ('part' in stop) {
    const part = page.locator('[data-tour-stop]');
    await expect(part).toHaveCount(1);
    await expect(part.getByRole('heading', { name: stop.part }).first()).toBeInViewport();
  } else {
    await expect(page.locator('[data-tour-stop]')).toHaveCount(0);
  }
}

/** The share of the screen's height the header and the action slot cover (roadmap 1.23, rule R5). */
const stuckShare = (page: Page) =>
  page.evaluate(() => {
    const header = [...document.querySelectorAll('header')].find((h) => !h.closest('main'));
    const slot = document.getElementById('main-actions');
    const height = (el?: Element | null) => el?.getBoundingClientRect().height ?? 0;
    return (height(header) + height(slot)) / window.innerHeight;
  });

test('a visitor walks the burglary from the call to the filing packet', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await home(page);
  await expect(page.getByRole('heading', { name: 'Start here' })).toBeVisible();
  await page.getByRole('button', { name: 'Start the tour' }).click();

  for (let n = 1; n <= stops.length; n++) {
    await atStop(page, n);
    // One line in the action slot: with a record's own lock bar, still within the quarter of the screen allowed.
    expect(await stuckShare(page)).toBeLessThanOrEqual(0.25);
    await bar(page)
      .getByRole('button', { name: n === stops.length ? 'Finish' : 'Next' })
      .click();
  }

  await expect(page.getByRole('heading', { level: 1, name: 'Home' })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'You finished the guided tour.' })).toBeVisible();
  await expect(bar(page)).toHaveCount(0);
  noErrors();
});

test('a visitor leaves the tour and picks it up again, as a new visitor in the same browser', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await home(page);
  await page.getByRole('button', { name: 'Start the tour' }).click();
  await atStop(page, 1);
  await bar(page).getByRole('button', { name: 'Next' }).click();
  await atStop(page, 2);

  // Off to another record: the bar stays, and offers the way back.
  await page
    .getByRole('link', { name: /Carter, Marcus James/ })
    .first()
    .click();
  await expect(page.getByRole('heading', { level: 1, name: /Carter, Marcus James/ })).toBeVisible();
  await bar(page).getByRole('button', { name: 'Show this stop' }).click();
  await expect(page.getByRole('heading', { level: 1, name: /Incident 26-004512/ })).toBeVisible();
  await expect(bar(page).getByRole('button', { name: 'Show this stop' })).toHaveCount(0);

  await bar(page).getByRole('button', { name: 'Next' }).click();
  await atStop(page, 3);
  await bar(page).getByRole('button', { name: 'Leave the tour' }).click();
  await expect(bar(page)).toHaveCount(0);
  await expect(page.getByRole('heading', { level: 1 })).toBeFocused();

  // Each "Explore the live demo" is a new account: the place is the browser's, so it is still there.
  await page.context().clearCookies();
  await home(page);
  await expect(page.getByText('You are at stop 3 of 8: The approval')).toBeVisible();
  await page.getByRole('button', { name: 'Continue the tour' }).click();
  await atStop(page, 3);

  // A reload on the stop's screen: the bar is there, and knows its screen.
  await page.reload();
  await expect(bar(page).getByRole('heading', { name: 'Tour 3 of 8 The approval' })).toBeVisible();
  await expect(page.getByRole('heading', { level: 1, name: /Incident 26-004512/ })).toBeVisible();
  await expect(bar(page).getByRole('button', { name: 'Show this stop' })).toHaveCount(0);
  noErrors();
});

test.describe('on a phone', () => {
  test.use({ viewport: { width: 390, height: 844 }, hasTouch: true });

  /** Nothing scrolls sideways, every button of the bar is on the screen and a finger's size, and none lies on its name. */
  async function fits(page: Page) {
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);
    const name = await bar(page).getByRole('heading').boundingBox();
    expect(name?.width ?? 0).toBeGreaterThan(40);
    for (const button of await bar(page).getByRole('button').all()) {
      await expect(button).toBeInViewport({ ratio: 1 });
      const box = await button.boundingBox();
      if (!box || !name) throw new Error('The bar is not drawn');
      expect(Math.min(box.width, box.height)).toBeGreaterThanOrEqual(44);
      const apart = box.x >= name.x + name.width || box.y >= name.y + name.height || box.y + box.height <= name.y;
      expect(apart || (await button.innerText()) === 'Got it').toBe(true);
    }
  }

  test('the tour fits the screen, and its words are put away with one tap', async ({ page }) => {
    const noErrors = watchForErrors(page);
    await home(page);
    await page.getByRole('button', { name: 'Start the tour' }).click();
    for (let n = 1; n <= stops.length; n++) {
      await atStop(page, n);
      await expect(page.locator('#demo-tour-words')).toBeInViewport({ ratio: 1 });
      await fits(page);
      // The one place the frame's quarter of the screen (R5) is passed: the bar under a record's own lock bar.
      expect(await stuckShare(page)).toBeLessThanOrEqual(0.28);
      await bar(page).getByRole('button', { name: 'Got it' }).click();
      await fits(page);
      if (n < stops.length) await bar(page).getByRole('button', { name: 'Next' }).click();
    }
    await bar(page).getByRole('button', { name: 'What am I looking at?' }).click();
    await expect(page.locator('#demo-tour-words')).toBeVisible();
    noErrors();
  });

  for (const width of [390, 320])
    test(`the way back to the stop fits the screen too, ${width} px wide`, async ({ page }) => {
      const noErrors = watchForErrors(page);
      await page.setViewportSize({ width, height: 844 });
      await home(page);
      await page.getByRole('button', { name: 'Start the tour' }).click();
      await atStop(page, 1);
      await fits(page);
      await bar(page).getByRole('button', { name: 'Next' }).click();
      await atStop(page, 2);
      await fits(page);
      // Another report, with the Sections button and the lock's bar beside the tour's.
      await page.goto('/app/incidents/by-number/10003');
      await expect(page.getByRole('button', { name: 'Sections' })).toBeVisible();
      await expect(bar(page).getByRole('button', { name: 'Show this stop' })).toBeVisible();
      await fits(page);
      noErrors();
    });
});

test('a form with typing in it is asked about first, and keeping it keeps the tour', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await home(page);
  await page.getByRole('button', { name: 'Start the tour' }).click();
  await atStop(page, 1);
  // The words are out of the way of a call chosen from the queue, which is the stop's screen still.
  await page.locator('main a[href*="item="]').first().click();
  await expect(page).toHaveURL(/item=/);
  await expect(bar(page).getByRole('button', { name: 'Show this stop' })).toHaveCount(0);

  await page.goto('/app/names/new');
  await page
    .getByLabel(/Last name/)
    .first()
    .fill('Whitlock');
  await bar(page).getByRole('button', { name: 'Next' }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Cancel' }).click();
  await expect(page).toHaveURL(/names\/new/);
  await expect(bar(page).getByRole('heading', { name: 'Tour 1 of 8 The call' })).toBeVisible();

  await bar(page).getByRole('button', { name: 'Next' }).click();
  await page
    .getByRole('alertdialog')
    .getByRole('button', { name: /^Leave/ })
    .click();
  await atStop(page, 2);
  noErrors();
});

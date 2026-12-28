// Lock take-over (issue #127) in the shared LockBanner, between real signed-in users: the holder, a user the agency
// lets take over (demo visitors are Supervisors, and the default LockTakeoverRoles is Supervisor,Admin), and a user
// it does not (the same visitors once the agency lets only administrators take over).
import type { Browser, Page } from '@playwright/test';
import { expect, test } from './test';
import {
  agencySetting,
  changePart,
  displayNameOf,
  openFreeIncident,
  pressModify,
  restoreAgencySetting,
  setAgencySetting,
  signInAsAdmin,
  signInAsVisitor,
  type AgencySetting,
  watchForErrors,
} from './helpers';

async function visitor(browser: Browser): Promise<Page> {
  const page = await (await browser.newContext()).newPage();
  await signInAsVisitor(page);
  return page;
}

/** The holder opens a free incident and starts editing it; returns its address and the holder's name. */
async function holdAnIncident(holder: Page, which: number) {
  await openFreeIncident(holder, which);
  await pressModify(holder);
  await expect(holder.getByText('You are editing')).toBeVisible();
  return { url: holder.url(), holderName: await displayNameOf(holder) };
}

test('a supervisor takes over the lock; the former holder is told who, when and why, and keeps what they typed', async ({
  browser,
}) => {
  const holder = await visitor(browser);
  const holderErrors = watchForErrors(holder, [409]);
  const { url, holderName } = await holdAnIncident(holder, 3);
  const description = holder.getByRole('textbox', { name: 'Description' });

  const taker = await visitor(browser);
  const takerErrors = watchForErrors(taker, [409]);
  const takerName = await displayNameOf(taker);
  await taker.goto(url);
  await expect(taker.getByText(/Read only while/)).toBeVisible();

  // Modify asks the server, whose refusal names the holder and offers the take-over.
  await pressModify(taker);
  await expect(taker.getByRole('alert').filter({ hasText: `${holderName} is editing` })).toBeVisible();
  await expect(taker.getByText(`Read only while ${holderName} edits it.`)).toBeVisible();

  // Meanwhile the holder saves, locks again and types more: the taker's screen has not read that save.
  const savedByHolder = `Holder's saved words ${Date.now()}`;
  await changePart(holder, 'Description');
  await description.fill(savedByHolder);
  await holder.getByRole('button', { name: /^Save/ }).click();
  await expect(holder.getByText('Saved.')).toBeVisible();
  await pressModify(holder);
  await expect(holder.getByText('You are editing')).toBeVisible();
  const unsaved = `Holder's words, never saved ${Date.now()}`;
  await changePart(holder, 'Description');
  await description.fill(unsaved);

  // Keyboard first: focus the offer, open the dialog, type the reason, Enter.
  await taker.getByRole('button', { name: /Take over the lock/ }).focus();
  await taker.keyboard.press('Enter');
  const dialog = taker.getByRole('dialog', { name: `Take over ${holderName}’s lock?` });
  await expect(dialog).toBeVisible();
  const reason = dialog.getByRole('textbox', { name: /Reason/ });
  await expect(reason).toBeFocused();
  await taker.keyboard.press('Enter'); // no reason yet: refused on the field, nothing sent
  await expect(reason).toHaveAttribute('aria-invalid', 'true');
  await expect(reason).toBeFocused();
  await taker.keyboard.type('Officer went off shift with the report open');
  await taker.keyboard.press('Enter');

  // The taker holds the lock and edits the newest read.
  await expect(taker.getByText('You are editing')).toBeVisible();
  await expect(taker.getByRole('status').filter({ hasText: `You took over ${holderName}’s lock` })).toBeVisible();
  // No part is open yet, so the focus goes to the bar that says the report is being edited.
  await expect(taker.getByRole('button', { name: /^Release/ })).toBeFocused();
  await changePart(taker, 'Description');
  const takerDescription = taker.getByRole('textbox', { name: 'Description' });
  await expect(takerDescription).toHaveValue(savedByHolder); // read again after the take-over
  const newest = `Supervisor's edit ${Date.now()}`;
  await takerDescription.fill(newest);
  await taker.getByRole('button', { name: /^Save/ }).click();
  await expect(taker.getByText('Saved.')).toBeVisible(); // and the lock is released

  // The former holder's next save is not sent over the newer one: they are told who, when and why.
  await holder.getByRole('button', { name: /^Save/ }).click();
  const notice = holder.getByRole('alert').filter({ hasText: `${takerName} took over your lock` });
  await expect(notice).toBeVisible();
  await expect(notice).toContainText('Their reason: “Officer went off shift with the report open”');
  await expect(notice).toContainText(/took over your lock on this record on \w{3} \d{1,2}, \d{4}/);
  await expect(description).toHaveValue(unsaved);
  await expect(description).toHaveAttribute('readonly', '');
  await expect(holder.getByRole('button', { name: /^Save/ })).toHaveCount(0);
  await expect(holder.getByRole('button', { name: /Modify/ })).toHaveCount(0);

  // Only when they choose does the newest version replace what they typed.
  await notice.getByRole('button', { name: 'Show the newest version' }).click();
  const discard = holder.getByRole('alertdialog', { name: 'Discard your changes?' });
  await expect(discard.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await discard.getByRole('button', { name: 'Discard and show the newest version' }).click();
  // Nothing typed is left to keep, so the report reads as text again (roadmap 4.13).
  await expect(holder.getByRole('region', { name: 'Description' })).toContainText(newest);
  await expect(description).toHaveCount(0);
  await expect(notice).toHaveCount(0);
  await expect(holder.getByRole('button', { name: /^Modify/ })).toBeVisible();

  holderErrors();
  takerErrors();
});

test('the former holder hears of the take-over on Release too', async ({ browser }) => {
  const holder = await visitor(browser);
  const holderErrors = watchForErrors(holder, [409]);
  const { url, holderName } = await holdAnIncident(holder, 5);

  const taker = await visitor(browser);
  const takerErrors = watchForErrors(taker, [409]);
  const takerName = await displayNameOf(taker);
  await taker.goto(url);
  await pressModify(taker);
  await taker.getByRole('button', { name: /Take over the lock/ }).click();
  const dialog = taker.getByRole('dialog', { name: `Take over ${holderName}’s lock?` });
  await dialog.getByRole('textbox', { name: /Reason/ }).fill('Records review');
  await dialog.getByRole('button', { name: 'Take over and edit' }).click();
  await expect(taker.getByText('You are editing')).toBeVisible();

  // Nothing unsaved: Release goes straight to the server, which refuses it and says who took the lock.
  await holder.getByRole('button', { name: /^Release/ }).click();
  const notice = holder.getByRole('alert').filter({ hasText: `${takerName} took over your lock` });
  await expect(notice).toContainText('Their reason: “Records review”');
  await expect(holder.getByRole('button', { name: /Modify/ })).toHaveCount(0);
  await notice.getByRole('button', { name: 'Show the newest version' }).click();
  await expect(holder.getByText(/Read only while/)).toBeVisible();

  await taker.getByRole('button', { name: /^Release/ }).click();
  await expect(taker.getByRole('button', { name: /^Modify/ })).toBeVisible();
  holderErrors();
  takerErrors();
});

test.describe('where the agency lets only administrators take over', () => {
  let admin: Page;
  let before: AgencySetting | undefined;

  test.beforeAll(async ({ browser }) => {
    admin = await (await browser.newContext()).newPage();
    await signInAsAdmin(admin);
    // Read before changing, so afterAll restores it even if the change itself fails half way. A run that was killed
    // before afterAll left 'Admin' stored: put back the default (LockTakeoverRoles.DefaultValue) instead.
    const current = await agencySetting(admin, 'LockTakeoverRoles');
    before = current.storedValue === 'Admin' ? { ...current, storedValue: null } : current;
    await setAgencySetting(admin, 'LockTakeoverRoles', 'Admin');
  });

  test.afterAll(async () => {
    if (before !== undefined) await restoreAgencySetting(admin, before);
    await admin.context().close();
  });

  test('a supervisor is told who holds the lock and is offered no take-over, and the server refuses one', async ({
    browser,
  }) => {
    const holder = await visitor(browser);
    const { url, holderName } = await holdAnIncident(holder, 4);

    const other = await visitor(browser);
    const otherErrors = watchForErrors(other, [409, 403]);
    await other.goto(url);
    await pressModify(other);
    await expect(other.getByRole('alert').filter({ hasText: `${holderName} is editing` })).toBeVisible();
    await expect(other.getByRole('button', { name: /Take over/ })).toHaveCount(0);
    await expect(other.getByRole('link', { name: /classic view to take over/ })).toHaveCount(0);
    // Read, not edited: the report is text, with no field of its form to type in (roadmap 4.13).
    await expect(other.getByRole('region', { name: 'Description' })).toBeVisible();
    await expect(other.getByRole('textbox', { name: 'Description' })).toHaveCount(0);

    // Hiding the button is advice: the take-over itself is refused for this user's role.
    const id = new URL(url).pathname.split('/').pop();
    const token = (await (await other.request.get('/api/v1/auth/antiforgery')).json()) as {
      headerName: string;
      requestToken: string;
    };
    const refused = await other.request.post(`/api/v1/incidents/${id}/lock/take-over`, {
      headers: { [token.headerName]: token.requestToken },
      data: { reason: 'Trying anyway' },
    });
    expect(refused.status()).toBe(403);
    expect(((await refused.json()) as { code: string }).code).toBe('forbidden');

    await holder.getByRole('button', { name: /^Release/ }).click();
    await expect(holder.getByRole('button', { name: /^Modify/ })).toBeVisible();
    otherErrors();
  });
});

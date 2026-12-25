// The name profile's photos, merge history and linked records (classic retirement B8c), on people of the test's own, so
// no seeded record another test reads is changed.
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { focusInView, signInAsVisitor, watchForErrors } from './helpers';

/** A 1x1 PNG: the server reads the kind from the bytes. */
const png = Buffer.from(
  'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==',
  'base64',
);

/** Letters only, so no other name matches it and it never looks like an identifier. */
const unique = (prefix: string) =>
  `${prefix}${`${Date.now()}${Math.floor(Math.random() * 1000)}`.replace(/\d/g, (d) => 'abcdefghij'[Number(d)] ?? 'z')}`;

async function api(page: Page) {
  const anti = (await (await page.request.get('/api/v1/auth/antiforgery')).json()) as {
    headerName: string;
    requestToken: string;
  };
  const headers = { [anti.headerName]: anti.requestToken };
  return async (path: string, data?: unknown) => {
    const response = await page.request.post(path, { headers, data });
    expect(response.ok(), `${path}: ${response.status()} ${await response.text()}`).toBe(true);
    return response.status() === 204 ? undefined : ((await response.json()) as Record<string, unknown>);
  };
}

async function newPerson(post: Awaited<ReturnType<typeof api>>, last: string, first: string) {
  const created = (await post('/api/v1/names', { nameType: 'Person', lastOrBusinessName: last, firstName: first })) as {
    name: { id: string; recordNumber: number } | null;
  };
  expect(created.name?.id, 'The new name is read back.').toBeTruthy();
  return { id: created.name?.id ?? '', recordNumber: created.name?.recordNumber ?? 0 };
}

test('photos: added, made primary and removed while editing the name, which then saves, and shown after', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const post = await api(page);
  const last = unique('Photo');
  const person = await newPerson(post, last, 'Pat');
  await page.goto(`/app/names/${person.id}`);
  await expect(
    page.getByRole('heading', { level: 1, name: new RegExp(`^Person No\\. \\d+ ${last}, Pat`) }),
  ).toBeVisible();

  const photos = page.getByRole('region', { name: 'Photos' });
  await expect(photos.getByText('No photos on this record.')).toBeVisible();
  await expect(photos.getByText('Press Modify to add, change or remove photos.')).toBeVisible();
  await expect(photos.getByRole('button')).toHaveCount(0);
  await page.getByRole('button', { name: /^Modify/ }).click();
  await expect(page.getByText('You are editing')).toBeVisible();
  // An edit of the name's own fields under way: the photo changes below must not get its save refused as stale.
  const phone = page.getByRole('textbox', { name: 'Primary phone' });
  await phone.fill('972-555-0177');

  // The first photo is the primary one.
  await photos.getByRole('button', { name: 'Add a photo' }).click();
  let dialog = page.getByRole('dialog', { name: 'Add a photo' });
  await expect(dialog.getByText('The first photo on a name is its primary photo.')).toBeVisible();
  await dialog.locator('input[type="file"]').setInputFiles({ name: 'front.png', mimeType: 'image/png', buffer: png });
  await expect(dialog.getByText(/front\.png/)).toBeVisible();
  await dialog.getByRole('button', { name: 'Add the photo' }).click();
  await expect(photos.getByText('Photo added as the primary photo.')).toBeVisible();
  await expect(dialog).toBeHidden();

  // A second, not the primary one; then made primary.
  await photos.getByRole('button', { name: 'Add a photo' }).click();
  dialog = page.getByRole('dialog', { name: 'Add a photo' });
  await dialog.locator('input[type="file"]').setInputFiles({ name: 'side.png', mimeType: 'image/png', buffer: png });
  await dialog.getByRole('button', { name: 'Add the photo' }).click();
  await expect(photos.getByText('Photo added.', { exact: true })).toBeVisible();
  const list = photos.getByRole('list', { name: 'Photos of this name' });
  await expect(list.getByRole('listitem')).toHaveCount(2);
  await expect(list.getByRole('listitem').first()).toContainText('front.png');
  await list.getByRole('button', { name: /Make primary: .*side\.png/ }).click();
  await expect(photos.getByText(/is now the primary photo\./)).toBeVisible();
  await expect(list.getByRole('listitem').first()).toContainText('side.png');
  await expect(page.getByRole('heading', { name: 'Photos' })).toBeFocused();

  // The other removed, after the question.
  await list.getByRole('button', { name: /Remove .*front\.png/ }).click();
  await page
    .getByRole('alertdialog', { name: 'Remove this photo?' })
    .getByRole('button', { name: 'Remove the photo' })
    .click();
  await expect(photos.getByText('Photo removed.', { exact: true })).toBeVisible();
  await expect(list.getByRole('listitem')).toHaveCount(1);

  // Saved, as the photo changes left the name's version alone: the photo shows large, and nothing is offered.
  await expect(phone).toHaveValue('972-555-0177');
  await page.getByRole('button', { name: /^Save/ }).click();
  await expect(page.getByText('Saved.')).toBeVisible();
  await expect(page.getByText('972-555-0177')).toBeVisible();
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
  const shown = photos.getByRole('img', { name: new RegExp(`^Mugshot of ${last}, Pat, taken .*\\(side\\.png\\)$`) });
  await expect(shown).toBeVisible();
  await expect.poll(() => shown.evaluate((img: HTMLImageElement) => img.naturalWidth)).toBeGreaterThan(0);
  await expect(photos.getByRole('button', { name: /Add a photo|Make primary|Remove/ })).toHaveCount(0);
  noErrors();
});

test('linked records: an arrest moved to another name with a reason; then a merge undone from the merged-away name', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const post = await api(page);
  const wrongLast = unique('Wrongperson');
  const rightLast = unique('Rightperson');
  const wrong = await newPerson(post, wrongLast, 'Joe');
  const right = await newPerson(post, rightLast, 'Joe');
  const arrest = (await post('/api/v1/arrests', { nameId: wrong.id, arrestedAt: '2026-11-20T14:30:00' })) as {
    id: string;
  };
  expect(arrest.id, 'the new arrest').toBeTruthy();

  await page.goto(`/app/names/${wrong.id}`);
  const links = page.getByRole('region', { name: 'Linked records' });
  const entry = links.getByRole('listitem').filter({ hasText: /^Arrest / });
  await expect(entry).toHaveCount(1);
  await expect(entry).toContainText('11/20/2026');
  const description = (await entry.getByRole('link').textContent()) ?? '';
  await entry.getByRole('button', { name: /^Move to another name: Arrest / }).click();
  const form = page.getByRole('form', { name: /^Move Arrest .* to another name$/ });
  // The form is below the fold: the page scrolling once the list is open would close it.
  await focusInView(form.getByRole('combobox', { name: /Move to/ }));
  await page.keyboard.type(rightLast);
  await page.getByRole('option', { name: new RegExp(rightLast) }).click();
  await expect(form.getByText(`Move to: ${rightLast}, Joe`)).toBeVisible();
  await form.getByRole('textbox', { name: /Reason/ }).fill('Wrong Joe chosen in an end-to-end test.');
  await form.getByRole('button', { name: 'Move', exact: true }).click();
  await expect(links.getByText(`${description} now points at name No. ${right.recordNumber}.`)).toBeVisible();
  await expect(links.getByText('None of your agency’s records that you may read point at this name.')).toBeVisible();

  await page.goto(`/app/names/${right.id}`);
  await expect(
    page.getByRole('region', { name: 'Linked records' }).getByRole('link', { name: description }),
  ).toBeVisible();

  // Merged through the API (the merge screen has its own test, name-duplicates.spec.ts), then undone from the retired
  // name's profile.
  await post('/api/v1/names/merge', {
    survivorNameId: right.id,
    retiredNameId: wrong.id,
    fieldsFromRetired: [],
    reason: 'Same Joe, merged in an end-to-end test.',
  });
  await page.goto(`/app/names/${wrong.id}`);
  await expect(page.getByText('This record was merged away', { exact: true })).toBeVisible();
  await expect(page.getByRole('region', { name: 'Linked records' })).toHaveCount(0);
  const history = page.getByRole('region', { name: 'Merge history' });
  await expect(history).toContainText(`No. ${wrong.recordNumber} merged into No. ${right.recordNumber}`);
  await expect(history).toContainText('Same Joe, merged in an end-to-end test.');
  await history.getByRole('button', { name: /^Undo merge of/ }).click();
  const dialog = page.getByRole('dialog', { name: 'Undo this merge?' });
  await expect(dialog.getByRole('textbox', { name: /Reason for undoing the merge/ })).toBeFocused();
  await dialog.getByRole('textbox', { name: /Reason for undoing the merge/ }).fill('Two different Joes after all.');
  await dialog.getByRole('button', { name: 'Undo merge' }).click();
  await expect(
    history.getByText(new RegExp(`^Merge undone\\. No\\. ${wrong.recordNumber} is back in the index;`)),
  ).toBeVisible();
  await expect(history).toContainText('Undone');
  // The name is back: no longer merged away, and editable.
  await expect(page.getByText('This record was merged away', { exact: true })).toHaveCount(0);
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
  noErrors();
});

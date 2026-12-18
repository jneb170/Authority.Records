// The possible duplicate names queue and the merge screen (classic retirement B9), on two people of the test's own who
// look alike, so no seeded record another test reads is changed.
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

/** Letters only, so no other name matches it and it never looks like an identifier. */
const unique = (prefix: string) =>
  `${prefix}${`${Date.now()}${Math.floor(Math.random() * 1000)}`.replace(/\d/g, (d) => 'abcdefghij'[Number(d)] ?? 'z')}`;

async function antiforgery(page: Page) {
  const anti = (await (await page.request.get('/api/v1/auth/antiforgery')).json()) as {
    headerName: string;
    requestToken: string;
  };
  return { [anti.headerName]: anti.requestToken };
}

/**
 * A person with the same name and date of birth as the test's others, created as the name screen does once the
 * reviewer has looked at the match the server reports (409 with the matches, then again with them reviewed).
 */
async function lookalike(
  page: Page,
  headers: Record<string, string>,
  person: { last: string; first: string; born: string; placeOfBirth: string },
) {
  const body: Record<string, unknown> = {
    nameType: 'Person',
    lastOrBusinessName: person.last,
    firstName: person.first,
    dateOfBirth: person.born,
    placeOfBirth: person.placeOfBirth,
  };
  let response = await page.request.post('/api/v1/names', { headers, data: body });
  if (response.status() === 409) {
    const conflict = (await response.json()) as { matches: { candidate: { nameId: string } }[] };
    body.reviewedMatchNameIds = conflict.matches.map((m) => m.candidate.nameId);
    body.notDuplicateReason = 'Entered twice for an end-to-end test.';
    response = await page.request.post('/api/v1/names', { headers, data: body });
  }
  expect(response.status(), await response.text()).toBe(201);
  const created = (await response.json()) as { name: { id: string; recordNumber: number } };
  return created.name;
}

test('a possible duplicate pair: set aside, put back, then compared and merged with a field from the retired record', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const headers = await antiforgery(page);
  const last = unique('Twin');
  // Each test its own first name and date of birth, so the two tests' people never pair up with each other.
  const person = { last, first: 'Jordan', born: '1990-03-14' };
  const first = await lookalike(page, headers, { ...person, placeOfBirth: 'Dallas, TX' });
  const second = await lookalike(page, headers, { ...person, placeOfBirth: 'Plano, TX' });
  // The scheduled scan runs hourly; the reviewer's "Scan now" finds the pair at once.
  await page.goto('/app/names/duplicates');
  await expect(page.getByRole('heading', { level: 1, name: 'Possible duplicate names' })).toBeVisible();
  // The scheduled scan may be running: "Scan now" then says so, and is pressed again.
  await expect(async () => {
    await page.getByRole('button', { name: 'Scan now' }).click();
    await expect(page.getByText(/^Scan finished: /)).toBeVisible({ timeout: 5_000 });
  }).toPass({ timeout: 60_000 });

  const title = new RegExp(
    `^No\\. (${first.recordNumber} and No\\. ${second.recordNumber}|${second.recordNumber} and No\\. ${first.recordNumber})$`,
  );
  const queue = page.getByRole('list', { name: 'Possible duplicates: To review' });
  const pair = queue.getByRole('listitem').filter({ has: page.getByRole('heading', { level: 2, name: title }) });
  await expect(pair).toHaveCount(1);
  await expect(pair).toContainText(`${last}, Jordan`);

  // Not the same: off the queue, onto the "Not the same" tab, and back.
  await pair.getByRole('button', { name: /^Not the same: / }).click();
  await expect(page.getByText('Marked as not the same. Later scans will leave this pair alone.')).toBeVisible();
  await expect(pair).toHaveCount(0);
  await page.getByRole('tab', { name: /^Not the same/ }).click();
  await expect(page).toHaveURL(/\/app\/names\/duplicates\?status=dismissed$/);
  const dismissed = page
    .getByRole('list', { name: 'Possible duplicates: Not the same' })
    .getByRole('listitem')
    .filter({ has: page.getByRole('heading', { level: 2, name: title }) });
  await expect(dismissed).toContainText('reviewed');
  await dismissed.getByRole('button', { name: /^Put back on the queue: / }).click();
  await expect(page.getByText('Put back on the queue.', { exact: true })).toBeVisible();
  await expect(dismissed).toHaveCount(0);
  await page.getByRole('tab', { name: /^To review/ }).click();
  await expect(pair).toHaveCount(1);

  // Compare and merge: the lower number survives unless the reviewer chooses otherwise.
  await pair.getByRole('link', { name: /^Compare and merge / }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Merge names' })).toBeVisible();
  const survivors = page.getByRole('radiogroup', { name: 'Which record survives?' });
  await expect(survivors.getByRole('radio', { name: new RegExp(`^Keep No\\. ${first.recordNumber}`) })).toBeChecked();
  const place = page.getByRole('radiogroup', { name: 'Place of birth' });
  await expect(place.getByRole('radio', { name: /Dallas, TX/ })).toBeChecked();
  await place.getByText('Plano, TX').click();
  await expect(place.getByRole('radio', { name: /Plano, TX/ })).toBeChecked();

  // No reason, no merge.
  const merge = page.getByRole('button', { name: `Merge No. ${second.recordNumber} into No. ${first.recordNumber}` });
  await merge.click();
  await expect(page.getByText('Give a reason for merging the names.')).toBeVisible();
  await expect(page.getByRole('textbox', { name: /Reason for merging/ })).toBeFocused();
  await page
    .getByRole('textbox', { name: /Reason for merging/ })
    .fill('Same person entered twice, merged in an end-to-end test.');
  await merge.click();
  const dialog = page.getByRole('alertdialog', { name: 'Merge names?' });
  await dialog.getByRole('button', { name: 'Merge', exact: true }).click();
  await expect(page.getByText('Names merged.')).toBeVisible();

  // The survivor took the retired record's place of birth; the retired record leads to it, and the pair is merged.
  const survivor = (await (await page.request.get(`/api/v1/names/${first.id}`)).json()) as { placeOfBirth: string };
  expect(survivor.placeOfBirth).toBe('Plano, TX');
  await page.getByRole('link', { name: 'Back to possible duplicates' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Possible duplicate names' })).toBeVisible();
  await expect(pair).toHaveCount(0);
  await page.getByRole('tab', { name: /^Merged/ }).click();
  await expect(
    page.getByRole('list', { name: 'Possible duplicates: Merged' }).getByRole('heading', { level: 2, name: title }),
  ).toBeVisible();
  await page.goto(`/app/names/${second.id}`);
  await expect(page.getByText('This record was merged away', { exact: true })).toBeVisible();
  noErrors();
});

test('the name screen offers Merge, which opens the merge screen with that record filled in', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const headers = await antiforgery(page);
  // Two people who do not look alike, so no scan queues them as a pair (a later run's queue stays as it was).
  const one = await lookalike(page, headers, {
    last: unique('Pair'),
    first: 'Morgan',
    born: '1985-07-02',
    placeOfBirth: 'Frisco, TX',
  });
  const other = await lookalike(page, headers, {
    last: unique('Other'),
    first: 'Riley',
    born: '1971-11-23',
    placeOfBirth: 'Frisco, TX',
  });
  await page.goto(`/app/names/${one.id}`);
  await page.getByRole('link', { name: /^Merge with another name/ }).click();
  await expect(page).toHaveURL(new RegExp(`/app/names/merge\\?first=${one.recordNumber}$`));
  const compare = page.getByRole('form', { name: 'Names to compare' });
  await expect(compare.getByRole('textbox', { name: /Name record number/ })).toHaveValue(String(one.recordNumber));
  await compare.getByRole('textbox', { name: /Other record number/ }).fill(String(other.recordNumber));
  await compare.getByRole('button', { name: 'Compare', exact: true }).click();
  await expect(page).toHaveURL(
    new RegExp(`/app/names/merge\\?first=${one.recordNumber}&second=${other.recordNumber}$`),
  );
  await expect(page.getByRole('radiogroup', { name: 'Last or business name' })).toBeVisible();
  await expect(page.getByRole('radiogroup', { name: 'Place of birth' })).toHaveCount(0);
  // Leaving with a reason typed asks first.
  await page.getByRole('textbox', { name: /Reason for merging/ }).fill('Typed, then left.');
  await page.getByRole('link', { name: 'Possible duplicates' }).click();
  const leave = page.getByRole('alertdialog', { name: 'Leave without merging?' });
  await expect(leave).toBeVisible();
  await leave.getByRole('button', { name: 'Leave' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Possible duplicate names' })).toBeVisible();
  noErrors();
});

// A record's restrictions (roadmap 1.3R PR 10, R30) on the real host: a visitor, a supervisor, marks an incident Sensitive
// from the line in its header, puts a unit on its list, and lifts the mark. The incidents are the demo's, shared by every
// test, so whatever happens the mark is lifted at the end.
import { expect, test } from './test';
import { openFreeIncident, signInAsVisitor, watchForErrors } from './helpers';

test('marks an incident Sensitive, changes who else can open it, and lifts the mark', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await openFreeIncident(page, 3);
  const id = new URL(page.url()).pathname.split('/').pop() as string;
  const restrictions = `/api/v1/records/incidents/${id}/restrictions`;
  // Told apart from what an earlier run left among the marks lifted before.
  const run = Date.now();
  const why = `Names a confidential informant (${run}).`;
  const whyLifted = `The informant is no longer named (${run}).`;
  const reads: string[] = [];
  page.on('request', (r) => {
    if (r.method() === 'GET' && r.url().endsWith(restrictions)) reads.push(r.url());
  });

  try {
    // The page says nothing of restrictions but that this user may put one on, and has not read the rest, a logged view.
    const header = page.getByRole('main');
    await expect(header.getByRole('button', { name: 'Restrict', exact: true })).toBeVisible();
    expect(reads).toEqual([]);

    await header.getByRole('button', { name: 'Restrict', exact: true }).click();
    const marking = page.getByRole('dialog', { name: 'Restrict this incident' });
    await expect(marking.getByRole('radio', { name: 'Sensitive' })).toBeFocused();
    await marking.getByRole('button', { name: 'Mark it', exact: true }).click();
    await expect(marking.getByText('Give the reason.')).toBeVisible();
    await marking.locator('label', { hasText: 'Internal' }).click();
    await expect(marking.getByText(/Your role does not open Internal records/)).toBeVisible();
    await marking.locator('label', { hasText: 'Sensitive' }).click();
    await marking.getByRole('textbox', { name: /Why\?/ }).fill(why);
    await marking.getByRole('button', { name: 'Mark it Sensitive' }).click();

    const dialog = page.getByRole('dialog', { name: 'Who can open this incident' });
    await expect(dialog.getByText('Marked Sensitive.')).toBeVisible();
    await expect(dialog.getByText(why)).toBeVisible();

    await dialog.getByRole('button', { name: 'Change the list' }).click();
    const list = page.getByRole('dialog', { name: 'Who else can open this incident' });
    // The dialog's heading takes the focus a frame after it opens: letters typed before that are lost.
    await expect(list.getByRole('heading', { name: 'Who else can open this incident' })).toBeFocused();
    await expect(list.getByRole('listitem')).toHaveCount(1); // whoever marks a record goes on its list
    await list.getByRole('combobox', { name: 'Add a person or unit' }).pressSequentially('whitf');
    await page.getByRole('option', { name: 'Dana Whitfield' }).click();
    await expect(list.getByRole('listitem')).toHaveCount(2);
    await list.getByRole('button', { name: 'Save the list' }).click();
    await expect(dialog.getByText('The list is saved.')).toBeVisible();
    await expect(dialog.getByRole('list', { name: 'On the list' }).getByRole('listitem')).toHaveCount(2);

    // The mark stays on the page, and after a reload.
    await dialog.getByRole('button', { name: 'Close' }).click();
    await page.reload();
    await expect(header.getByText('Sensitive', { exact: true })).toBeVisible();

    await header.getByRole('button', { name: 'Who can open this' }).click();
    await dialog.getByRole('button', { name: 'Lift Sensitive' }).click();
    const lifting = page.getByRole('dialog', { name: 'Lift Sensitive' });
    await lifting.getByRole('textbox', { name: /Why is it lifted/ }).fill(whyLifted);
    await lifting.getByRole('button', { name: 'Lift Sensitive' }).click();
    await expect(dialog.getByText('Sensitive is lifted.')).toBeVisible();
    await dialog.getByText(/^Earlier marks \(/).click();
    await expect(dialog.getByText(`Lifted: ${whyLifted}`)).toBeVisible();
    await dialog.getByRole('button', { name: 'Close' }).click();
    await expect(header.getByRole('button', { name: 'Restrict', exact: true })).toBeVisible();
    noErrors();
  } finally {
    // Already lifted where the test passed: refused then (422), which nobody reads.
    const { headerName, requestToken } = (await (await page.request.get('/api/v1/auth/antiforgery')).json()) as {
      headerName: string;
      requestToken: string;
    };
    await page.request.post(`${restrictions}/Sensitive/lift`, {
      headers: { [headerName]: requestToken },
      data: { reason: 'End of the end-to-end test.' },
    });
  }
});

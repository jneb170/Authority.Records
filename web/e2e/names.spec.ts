import { expect, test } from './test';
import { displayNameOf, signInAsVisitor, watchForErrors } from './helpers';

test('search by part of a name, refine, and open the profile; Back restores the search', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.getByRole('navigation', { name: 'Primary' }).getByRole('link', { name: 'Names', exact: true }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Names' })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Recently added' })).toBeVisible();

  // An identifier is refused before it reaches the address.
  await page.getByRole('searchbox', { name: /Part of a name/ }).fill('123-45-6789');
  await page.keyboard.press('Enter');
  await expect(page.getByText('That looks like an SSN or a license number', { exact: false })).toBeVisible();
  await expect(page).not.toHaveURL(/q=/);

  await page.getByRole('searchbox', { name: /Part of a name/ }).fill('Carter');
  await page.getByRole('button', { name: 'Refine' }).click();
  await expect(page.getByRole('group', { name: 'Refine by what you know' })).toBeVisible();
  await page.getByRole('textbox', { name: 'Age from' }).fill('18');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('heading', { name: 'Results' })).toBeVisible();
  // What is typed stays out of the address (#342): the history entry holds it.
  await expect(page).not.toHaveURL(/Carter|ageMin/);

  const row = page.locator('[role="row"][data-href]').filter({ hasText: 'Carter' }).first();
  await row.click();
  await expect(page.getByRole('heading', { level: 1, name: /^Person No\. \d+ Carter, / })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Physical description' })).toBeVisible();
  // The classic name pages went in classic retirement B8 and B10: nothing links them, and the name prints as a PDF here.
  await expect(page.getByRole('link', { name: /Open in the classic view|The full record|^Print$/ })).toHaveCount(0);
  const download = page.waitForEvent('download');
  await page.getByRole('button', { name: 'Print report' }).click();
  expect((await download).suggestedFilename()).toMatch(/^Name-.+\.pdf$/);

  await page.goBack();
  await expect(page.getByRole('searchbox', { name: /Part of a name/ })).toHaveValue('Carter');

  // The breadcrumb returns to the same search too.
  await page.goForward();
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Names' }).click();
  await expect(page.getByRole('searchbox', { name: /Part of a name/ })).toHaveValue('Carter');
  await expect(page).not.toHaveURL(/Carter/);
  noErrors();
});

test('an old address that carries a name is replaced by the list without it, and nothing is searched from it', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  const bodies: string[] = [];
  page.on('request', (r) => {
    if (new URL(r.url()).pathname === '/api/v1/names/search') bodies.push(r.postData() ?? '');
  });
  await signInAsVisitor(page);
  await page.goto('/app/names?q=Carter&ageMin=18');
  await expect(page.getByRole('heading', { name: 'Recently added' })).toBeVisible();
  await expect(page).not.toHaveURL(/Carter|ageMin/);
  await expect(page.getByRole('searchbox', { name: /Part of a name/ })).toHaveValue('');
  expect(bodies.filter((b) => b.includes('Carter'))).toEqual([]);
  noErrors();
});

test('the results sort in the URL', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/names');
  const header = page.getByRole('columnheader', { name: /Last or business name/ });
  await header.click();
  await expect(page).toHaveURL(/sort=lastname/);
  await expect(header).toHaveAttribute('aria-sort', /ascending|descending/);
  noErrors();
});

test('a name that does not exist says so', async ({ page }) => {
  await signInAsVisitor(page);
  await page.goto('/app/names/00000000-0000-4000-8000-000000000000');
  await expect(page.getByRole('heading', { level: 1, name: 'Name not found' })).toBeVisible();
  await page.goto('/app/names/not-an-id');
  await expect(page.getByRole('heading', { level: 1, name: 'Name not found' })).toBeVisible();
});

/** Opens a name nobody has locked; `which` picks a different one per test so locks do not meet. */
async function openFreeName(page: import('@playwright/test').Page, which: number) {
  await page.goto('/app/names');
  await page.locator('[role="row"][data-href]').filter({ hasText: 'Not locked' }).nth(which).click();
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
}

test('editing a name under the lock: name case, a client error in the summary, then a save', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await openFreeName(page, 3);
  await page.getByRole('button', { name: /^Modify/ }).click();
  await expect(page.getByText('You are editing')).toBeVisible();

  const middle = page.getByRole('textbox', { name: 'Middle name' });
  await middle.fill('mcneil');
  await middle.blur();
  await expect(middle).toHaveValue('McNeil');

  const weight = page.getByRole('textbox', { name: 'Weight (lb)' });
  await weight.fill('5000');
  await page.getByRole('button', { name: /^Save/ }).click();
  const summary = page.getByRole('alert').filter({ hasText: 'needs attention' });
  await expect(summary).toBeFocused();
  await weight.fill('180');

  const phone = page.getByRole('textbox', { name: 'Primary phone' });
  await phone.fill('972-555-0142');
  await page.getByRole('button', { name: /^Save/ }).click();
  await expect(page.getByText('Saved.')).toBeVisible();
  await expect(page.getByText('972-555-0142')).toBeVisible();
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
  noErrors();
});

test('a name another user is editing is read only and says so', async ({ browser }) => {
  const a = await (await browser.newContext()).newPage();
  const b = await (await browser.newContext()).newPage();
  await signInAsVisitor(a);
  await openFreeName(a, 4);
  const url = a.url();
  await a.getByRole('button', { name: /^Modify/ }).click();
  await expect(a.getByText('You are editing')).toBeVisible();

  await signInAsVisitor(b);
  await b.goto(url);
  await expect(b.getByText(/Read only while/)).toBeVisible();
  // Modify asks the server, which refuses and names the holder (take-over: lock-takeover.spec.ts).
  await b.getByRole('button', { name: /^Modify/ }).click();
  await expect(b.getByRole('alert').filter({ hasText: /is editing this name/ })).toBeVisible();
  await expect(b.getByText('You are editing')).toHaveCount(0);

  await a.getByRole('button', { name: /^Release/ }).click();
  await expect(a.getByRole('button', { name: /^Modify/ })).toBeVisible();
});

test('a supervisor takes over the lock on a name; the former holder is told and keeps what they typed', async ({
  browser,
}) => {
  const holder = await (await browser.newContext()).newPage();
  const taker = await (await browser.newContext()).newPage();
  await signInAsVisitor(holder);
  await openFreeName(holder, 6);
  const url = holder.url();
  const holderName = await displayNameOf(holder);
  await holder.getByRole('button', { name: /^Modify/ }).click();
  await expect(holder.getByText('You are editing')).toBeVisible();
  // The taker opens the name now, before the holder's save, so what the holder saves reaches the taker only through a
  // later read (the refused Modify's or the take-over's).
  await signInAsVisitor(taker);
  const takerName = await displayNameOf(taker);
  await taker.goto(url);
  // The holder saves one field, then locks again and types more.
  const savedByHolder = `Saved${Date.now().toString(36)}`;
  await holder.getByRole('textbox', { name: 'Middle name' }).fill(savedByHolder);
  await holder.getByRole('button', { name: /^Save/ }).click();
  await expect(holder.getByText('Saved.')).toBeVisible();
  await holder.getByRole('button', { name: /^Modify/ }).click();
  await expect(holder.getByText('You are editing')).toBeVisible();
  const unsaved = `Holder ${Date.now().toString(36)}`;
  await holder.getByRole('textbox', { name: 'Place of birth' }).fill(unsaved);

  await taker.getByRole('button', { name: /^Modify/ }).click();
  await taker.getByRole('button', { name: /Take over the lock/ }).click();
  const dialog = taker.getByRole('dialog', { name: `Take over ${holderName}’s lock?` });
  await dialog.getByRole('textbox', { name: /Reason/ }).fill('Officer off shift');
  await taker.keyboard.press('Enter');
  await expect(taker.getByText('You are editing')).toBeVisible();
  const newest = `Taker ${Date.now().toString(36)}`;
  await taker.getByRole('textbox', { name: 'Place of birth' }).fill(newest);
  await taker.getByRole('button', { name: /^Save/ }).click();
  await expect(taker.getByText('Saved.')).toBeVisible();
  // The field the taker left alone keeps what the holder saved after the taker's first load: the save sent it as the
  // newest read had it, not as the page first loaded it.
  await expect(taker.getByText(new RegExp(`^${savedByHolder}$`, 'i'))).toBeVisible();

  // The former holder's save is not sent over the newer one; what they typed stays, read only, until they choose.
  await holder.getByRole('button', { name: /^Save/ }).click();
  const notice = holder.getByRole('alert').filter({ hasText: `${takerName} took over your lock` });
  await expect(notice).toContainText('Officer off shift');
  const place = holder.getByRole('textbox', { name: 'Place of birth' });
  // Name case applies on leaving the field.
  await expect(place).toHaveValue(new RegExp(`^${unsaved}$`, 'i'));
  await expect(place).toHaveAttribute('readonly', '');
  await notice.getByRole('button', { name: 'Show the newest version' }).click();
  await holder
    .getByRole('alertdialog', { name: 'Discard your changes?' })
    .getByRole('button', { name: 'Discard and show the newest version' })
    .click();
  await expect(holder.getByText(new RegExp(`^${newest}$`, 'i'))).toBeVisible();
});

test('a save that makes the name match another shows the possible duplicates and saves nothing', async ({ page }) => {
  await signInAsVisitor(page);
  await openFreeName(page, 5);
  await page.getByRole('button', { name: /^Modify/ }).click();
  // Make this person look like the seeded Marcus James Carter, born 03/12/1994.
  await page.getByRole('textbox', { name: 'Last name' }).fill('Carter');
  await page.getByRole('textbox', { name: 'First name' }).fill('Marcus');
  await page.getByRole('textbox', { name: 'Middle name' }).fill('James');
  await page.getByLabel('Date of birth').fill('1994-03-12');
  await page.getByRole('button', { name: /^Save/ }).click();
  const review = page.getByRole('heading', { name: /Possible duplicate|already in the index/ });
  await expect(review).toBeFocused();
  await expect(page.getByRole('link', { name: /Carter, Marcus/ }).first()).toBeVisible();
  await expect(page.getByRole('button', { name: 'Save anyway' })).toBeVisible();
  // Leave the seeded names as they were: discard rather than save the look-alike.
  await page.getByRole('button', { name: /^Release/ }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Discard and release' }).click();
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
});

test('searches by driver’s license on its own, never putting the number in the address or the history entry', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/names');
  await page.getByRole('button', { name: 'Search by driver’s license' }).click();
  const form = page.getByRole('search', { name: 'Search names by driver’s license' });
  // A seeded Texas licence (DemoDataset).
  await form.getByRole('textbox', { name: /Driver’s license number/ }).fill('41872256');
  await form.getByRole('button', { name: 'Search', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Driver’s license results' })).toBeVisible();
  await expect(page.locator('[role="row"][data-href]').filter({ hasText: 'Carter' }).first()).toBeVisible();
  await expect(page).not.toHaveURL(/41872256/);
  expect(JSON.stringify(await page.evaluate(() => window.history.state as unknown))).not.toContain('41872256');

  await form.getByRole('button', { name: 'Clear' }).click();
  await expect(page.getByRole('heading', { name: 'Recently added' })).toBeVisible();
  await expect(form.getByRole('textbox', { name: /Driver’s license number/ })).toBeFocused();
  noErrors();
});

test('a new name starts from the search, shows the possible matches while typing, and opens once created', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/names');
  // The search is kept in the history entry, never the address (#342), and a new name starts from it.
  await page.getByRole('searchbox', { name: /Part of a name/ }).fill('Carter');
  await page.getByRole('search', { name: 'Search names' }).getByRole('button', { name: 'Search', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Results' })).toBeVisible();
  await expect(page).not.toHaveURL(/Carter/);
  await page.getByRole('link', { name: /New name/ }).click();
  await expect(page).not.toHaveURL(/Carter/);
  await expect(page.getByRole('heading', { level: 1, name: 'New name' })).toBeVisible();
  await expect(page.getByRole('textbox', { name: /Last name/ })).toHaveValue('Carter');

  await page.getByRole('textbox', { name: 'First name' }).fill('Marcus');
  const panel = page.getByRole('region', { name: 'Possible matches already in the index' });
  await expect(panel.getByRole('link', { name: /Carter, Marcus/ }).first()).toBeVisible();
  await expect(panel.getByRole('status')).toHaveText(/possible match/);

  // A name nobody else has, so the server creates it.
  const unique = `Zyx${Date.now().toString(36)}`;
  await page.getByRole('textbox', { name: /Last name/ }).fill(unique);
  await page.getByRole('textbox', { name: 'First name' }).fill('Quinn');
  await page.getByRole('button', { name: /Create name/ }).click();
  await expect(
    page.getByRole('heading', { level: 1, name: new RegExp(`^Person No\\. \\d+ ${unique}, Quinn`) }),
  ).toBeVisible();
  await expect(page.getByText('Created.')).toBeVisible();
  // Said once: a reload does not say it again.
  await page.reload();
  await expect(
    page.getByRole('heading', { level: 1, name: new RegExp(`^Person No\\. \\d+ ${unique}, Quinn`) }),
  ).toBeVisible();
  await expect(page.getByText('Created.')).toHaveCount(0);
  noErrors();
});

test('the name index detail: add, correct and remove entries while editing, and record a description', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  // A name of the test's own, so no other test sees its entries.
  const unique = `Zyp${Date.now().toString(36)}`;
  await page.goto('/app/names/new');
  await page.getByRole('textbox', { name: /Last name/ }).fill(unique);
  await page.getByRole('textbox', { name: 'First name' }).fill('Lee');
  await page.getByRole('button', { name: /Create name/ }).click();
  await expect(
    page.getByRole('heading', { level: 1, name: new RegExp(`^Person No\\. \\d+ ${unique}, Lee`) }),
  ).toBeVisible();

  const detail = page.getByRole('region', { name: 'Name index detail' });
  await expect(detail.getByText('Press Modify to add, correct or remove these details.')).toBeVisible();
  await expect(detail.getByRole('button', { name: 'Add alias' })).toHaveCount(0);
  await page.getByRole('button', { name: /^Modify/ }).click();
  await expect(page.getByText('You are editing')).toBeVisible();

  await detail.getByRole('button', { name: 'Add alias' }).click();
  const aliasDialog = page.getByRole('dialog', { name: 'Add an alias' });
  await aliasDialog.getByRole('textbox', { name: /Last name/ }).fill('Lefty');
  await aliasDialog.getByRole('button', { name: 'Add alias' }).click();
  await expect(detail.getByText('Alias added.')).toBeVisible();
  const aliases = detail.getByRole('region', { name: /Aliases and other names/ });
  await expect(aliases.getByText('Lefty', { exact: true })).toBeVisible();

  await aliases.getByRole('button', { name: 'Correct alias Lefty' }).click();
  const correct = page.getByRole('dialog', { name: 'Correct the alias' });
  await correct.getByRole('textbox', { name: /Last name/ }).fill('Lefty Lou');
  await correct.getByRole('button', { name: 'Save correction' }).click();
  await expect(aliases.getByText('Lefty Lou', { exact: true })).toBeVisible();

  await detail.getByRole('button', { name: 'Record a description' }).click();
  const description = page.getByRole('dialog', { name: 'Record a description' });
  // Typed the NCIC way: 509 is 5 feet 9 inches.
  await description.getByRole('textbox', { name: 'Height' }).fill('509');
  await description.getByRole('button', { name: 'Record description' }).click();
  await expect(detail.getByText('Description recorded.')).toBeVisible();
  await expect(detail.getByRole('region', { name: 'Description history' }).getByText('5′ 9″')).toBeVisible();

  await aliases.getByRole('button', { name: 'Remove alias Lefty Lou' }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Remove' }).click();
  await expect(detail.getByText('Alias Lefty Lou removed.')).toBeVisible();
  await expect(aliases.getByText('None recorded.')).toBeVisible();

  // The name's own save still goes through after the description changed the record, and keeps its new height
  // (the edit's base version after a description, with the form already changed, is NameEditor.test.tsx's).
  await page.getByRole('textbox', { name: 'Middle name' }).fill('Ray');
  await page.getByRole('button', { name: /^Save/ }).click();
  await expect(page.getByText('Saved.')).toBeVisible();
  await expect(page.getByText('5′ 9″').first()).toBeVisible();
  noErrors();
});

test('deleting a name leaves for the list, where the notice says so and keeps focus', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  // A name of the test's own, so no other test's name is deleted.
  const unique = `Zyd${Date.now().toString(36)}`;
  await page.goto('/app/names/new');
  await page.getByRole('textbox', { name: /Last name/ }).fill(unique);
  await page.getByRole('textbox', { name: 'First name' }).fill('Dana');
  await page.getByRole('button', { name: /Create name/ }).click();
  await expect(
    page.getByRole('heading', { level: 1, name: new RegExp(`^Person No\\. \\d+ ${unique}, Dana`) }),
  ).toBeVisible();

  await page.getByRole('button', { name: /^Modify/ }).click();
  await page.getByRole('button', { name: 'Delete name' }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Delete' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Names' })).toBeVisible();
  const notice = page.getByText(/Name No\. \d+ deleted\./);
  await expect(notice).toBeVisible();
  // The notice keeps focus once the page has settled: the shell's focus-on-navigate does not take it back to the
  // heading for the replace navigation that clears the notice from history.
  const wrapper = notice.locator('xpath=ancestor::div[@tabindex="-1"][1]');
  await expect(wrapper).toBeFocused();
  await page.waitForTimeout(500);
  await expect(wrapper).toBeFocused();
  noErrors();
});

test('creating a look-alike asks for the review, and Create anyway creates it', async ({ page }) => {
  await signInAsVisitor(page);
  await page.goto('/app/names/new');
  await page.getByRole('textbox', { name: /Last name/ }).fill('Carter');
  await page.getByRole('textbox', { name: 'First name' }).fill('Marcus');
  await page.getByLabel('Date of birth').fill('1994-03-12');
  await page.getByRole('button', { name: /Create name/ }).click();
  // The seeded Marcus Carter matches on name and date of birth (no identifier), so the review offers the override.
  await expect(page.getByRole('heading', { name: 'Possible duplicate: check before creating' })).toBeFocused();
  // Unticked, it says why and goes to the box.
  await page.getByRole('button', { name: 'Create new record anyway' }).click();
  await expect(page.getByRole('alert').filter({ hasText: 'Tick the box' })).toBeVisible();
  await page.getByText('I have checked these records').click();
  await page.getByRole('textbox', { name: /Why it is a different one/ }).fill('Different person: checked the ID.');
  await page.getByRole('button', { name: 'Create new record anyway' }).click();
  await expect(page.getByRole('heading', { level: 1, name: /^Person No\. \d+ Carter, Marcus/ })).toBeVisible();
  // The notice takes focus once the page is there, so it is read out.
  await expect(page.getByRole('status').filter({ hasText: /Created\.|already in the index/ })).toBeVisible();
});

test('leaving a new name with something typed asks first', async ({ page }) => {
  await signInAsVisitor(page);
  await page.goto('/app/names/new');
  await page.getByRole('textbox', { name: /Last name/ }).fill('Unsaved');
  await page.getByRole('link', { name: 'Names', exact: true }).first().click();
  const dialog = page.getByRole('alertdialog', { name: 'Leave without creating?' });
  await expect(dialog).toBeVisible();
  await expect(dialog.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await dialog.getByRole('button', { name: 'Cancel' }).click();
  await expect(page.getByRole('textbox', { name: /Last name/ })).toHaveValue('Unsaved');
});

// An invented Texas licence (no real person), as a wedge scanner types it; the same card the API tests use.
const lf = '\n';
const card = (number: string) =>
  `@${lf}\u001e\rANSI 636015100001DL00310240DLDAQ${number}${lf}DCSSAMPLE${lf}DACJOHN${lf}DADQUINCY${lf}` +
  `DBB01311990${lf}DBA04152030${lf}DBD04152022${lf}DBC1${lf}DAYBRO${lf}DAZBLK${lf}DAU070 IN${lf}` +
  `DAG123 MAIN ST${lf}DAIAUSTIN${lf}DAJTX${lf}DAK787011234  ${lf}DCGUSA${lf}DDEN${lf}DDFN${lf}DDGN\r`;

test('scanning a licence fills the new-name form, says why an unreadable card failed, and the name is created', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/names/new');
  await expect(page.getByRole('heading', { level: 1, name: 'New name' })).toBeVisible();
  const box = page.getByRole('textbox', { name: /Scanned barcode/ });

  // An unreadable card: the server's reason, and nothing filled.
  await box.fill('not a barcode');
  await page.getByRole('button', { name: 'Read scan' }).click();
  await expect(page.getByRole('alert').filter({ hasText: /barcode|licen[cs]e|card|read/i })).toBeVisible();
  await expect(page.getByRole('textbox', { name: /Last name/ })).toHaveValue('');

  await box.fill(card(String(Math.floor(10_000_000 + Math.random() * 89_999_999))));
  await page.getByRole('button', { name: 'Read scan' }).click();
  await expect(page.getByTestId('licence-scan-review')).toBeVisible();
  await expect(box).toHaveValue('');
  await expect(page.getByRole('textbox', { name: /Last name/ })).toHaveValue('Sample');
  await expect(page.getByRole('textbox', { name: 'First name' })).toHaveValue('John');
  await expect(page.getByLabel(/Date of birth/)).toHaveValue('1990-01-31');

  // A last name of the test's own, so no other test's name is touched.
  const unique = `Zyl${Date.now().toString(36)}`;
  await page.getByRole('textbox', { name: /Last name/ }).fill(unique);
  await page.getByRole('button', { name: /Create name/ }).click();
  await expect(
    page.getByRole('heading', { level: 1, name: new RegExp(`^Person No\\. \\d+ ${unique}, John`) }),
  ).toBeVisible();
  noErrors();
});

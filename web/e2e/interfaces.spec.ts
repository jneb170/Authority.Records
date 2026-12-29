// The interface engine's screens (roadmap 1G.0 PR 6), as the agency's administrator: from Interfaces to the catalog, a
// practice connection set up, tested, turned on, paused, turned on again and retired, each step asked first where it
// matters; a dispatch connection that cannot be tested until its set-up is done, with its agreement recorded; and (PR 7) one
// whose fields and codes are matched from a sample, tested and put live, and (PR 22) a kind of incoming data turned on and off; and (PR 11) a key made for a practice connection, which
// a program calls in with until it is revoked; and (PR 13) a simulated jail given a signing secret and (PR 14) a rule for what
// it is sent, which an arrest's page then tells, and an arrest it was sent, in the list of what was sent. A demo visitor reads the interfaces and what was sent: they look
// and change nothing. Each test makes its own connection and retires it, so a run leaves on only the ones the demo is seeded with.
import { randomBytes } from 'node:crypto';
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { antiforgery } from './evidenceHelpers';
import { answer, keepsLayoutRules, matchDispatchFile, retire, setUp } from './interfaceHelpers';
import { createArrest, signInAsAdmin, signInAsVisitor, watchForErrors } from './helpers';

test('sets up a practice connection, tests it, turns it on, pauses it and retires it', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  const name = `Practice ${Date.now()}`;
  await setUp(page, 'Loopback (test bench)', name);

  const testMode = page.getByText('Nothing here reaches live records.');
  await expect(testMode).toBeVisible();
  await page.getByRole('button', { name: 'Start testing' }).click();
  await expect(page.getByText(`${name} is in test.`, { exact: false })).toBeVisible();
  await expect(testMode).toBeVisible();

  await answer(page, 'Turn on', `Turn on ${name}?`);
  await expect(page.getByText(`${name} is on.`)).toBeVisible();
  await expect(testMode).toHaveCount(0);

  await answer(page, 'Pause', `Pause ${name}?`);
  await expect(page.getByText(`${name} is paused.`)).toBeVisible();
  await answer(page, 'Turn on', `Turn on ${name}?`);
  await expect(page.getByText(`${name} is on.`)).toBeVisible();

  // The list says it is live, and its history has each step.
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Interfaces' }).click();
  const row = page.getByRole('row').filter({ hasText: name });
  await expect(row).toContainText('Live');
  await row.click();
  await expect(page.getByRole('heading', { level: 1, name })).toBeVisible();
  await expect(page.getByRole('region', { name: 'History' })).toContainText('Paused');

  await retire(page, name);
  await expect(page.getByRole('button', { name: 'Turn on' })).toHaveCount(0);
  await page.goto('/app/admin/interfaces');
  await expect(page.getByRole('heading', { level: 1, name: 'Interfaces' })).toBeVisible();
  await expect(page.getByRole('row').filter({ hasText: name })).toHaveCount(0);
  await page.getByRole('link', { name: 'Show retired connections' }).click();
  await expect(page.getByRole('row').filter({ hasText: name })).toContainText('Retired');
  noErrors();
});

test('says what a dispatch connection still needs, and records its agreement', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  const name = `Dispatch ${Date.now()}`;
  await setUp(page, 'Dispatch file import', name);

  const steps = page.getByRole('region', { name: 'Set-up' });
  await expect(steps).toContainText('not matched yet');
  await expect(page.getByRole('button', { name: 'Start testing' })).toHaveCount(0);

  await page.getByRole('button', { name: 'Record an agreement' }).click();
  const dialog = page.getByRole('dialog');
  await dialog.getByLabel('Other party', { exact: true }).fill('Example County dispatch');
  await dialog.getByRole('button', { name: /What the other party is in law/ }).click();
  await page.getByRole('option', { name: 'Another criminal justice agency' }).click();
  await dialog.getByLabel('Who confirmed that').fill('City attorney');
  await dialog.getByLabel('Date signed').fill('2026-01-05');
  await dialog.getByRole('button', { name: 'Save agreement' }).click();
  await expect(page.getByText('The agreement is recorded.')).toBeVisible();
  await expect(page.getByRole('region', { name: 'Agreement' })).toContainText('Example County dispatch');
  await expect(page.getByText(/In, from Example County dispatch into Authority Records/)).toBeVisible();

  await retire(page, name);
  noErrors();
});

test('matches a dispatch file’s fields and codes with a sample, and puts the matching live', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  const name = `Matching ${Date.now()}`;
  await setUp(page, 'Dispatch file import', name);

  await matchDispatchFile(page, name);

  // The connection's own steps follow: matched, answered, ready to test.
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name }).click();
  await expect(page.getByRole('region', { name: 'Set-up' })).toContainText('version 1, live since');
  await page.getByRole('button', { name: 'Start testing' }).click();
  await expect(page.getByText(`${name} is in test.`, { exact: false })).toBeVisible();
  await retire(page, name);
  noErrors();
});

test.describe('on a touch screen', () => {
  test.use({ hasTouch: true });

  test('turns a kind of incoming data on after asking, and off without', async ({ page }) => {
    const noErrors = watchForErrors(page);
    await signInAsAdmin(page);
    const name = `Dispatch ${Date.now()}`;
    await setUp(page, 'Dispatch file import', name);

    // Roadmap 1G.0 PR 22: a rule per kind in place of the checkbox. Nothing is accepted until someone says so.
    const incoming = page.getByRole('region', { name: 'Incoming data' });
    await expect(incoming).toContainText('Nothing is accepted automatically');
    await expect(incoming.getByText('Off: a person decides each one')).toHaveCount(2);
    await keepsLayoutRules(page, 'incoming data, both kinds off');

    const drafts = 'Draft reports from calls';
    await incoming.getByRole('button', { name: `Turn on ${drafts}` }).click();
    const question = page.getByRole('alertdialog', {
      name: `Accept draft reports from calls from ${name} automatically?`,
    });
    await expect(question).toContainText('No report is approved by this.');
    await question.getByRole('button', { name: 'Keep a person checking' }).click();
    await expect(incoming.getByText('Off: a person decides each one')).toHaveCount(2);

    await incoming.getByRole('button', { name: `Turn on ${drafts}` }).click();
    await question.getByRole('button', { name: 'Accept automatically' }).click();
    await expect(page.getByText(`${drafts} is on.`)).toBeVisible();
    await expect(incoming.getByText('On: clean ones are accepted automatically')).toBeVisible();
    await expect(page.getByRole('region', { name: 'History' })).toContainText(
      `${drafts}: set to accept clean ones automatically`,
    );
    await keepsLayoutRules(page, 'incoming data, one kind on');

    // How far a corrected time may move the report's, within the kind's bounds.
    const hours = incoming.getByRole('textbox', { name: 'Largest change of a time (hours)' });
    await hours.fill('100');
    await expect(incoming.getByText('Enter a whole number from 1 to 72.')).toBeVisible();
    await hours.fill('36');
    await incoming.getByRole('button', { name: 'Save', exact: true }).click();
    await expect(
      page
        .getByText('Dispatch’s corrections to reports: saved.')
        .or(page.getByText("Dispatch's corrections to reports: saved.")),
    ).toBeVisible();
    await expect(incoming.getByRole('textbox', { name: 'Largest change of a time (hours)' })).toHaveValue('36');

    // Back to a person takes no question.
    await incoming.getByRole('button', { name: `Turn off ${drafts}` }).click();
    await expect(page.getByText(`${drafts} is off.`)).toBeVisible();
    await expect(page.getByRole('alertdialog')).toHaveCount(0);
    await expect(incoming).toContainText('Nothing is accepted automatically');

    await retire(page, name);
    await expect(page.getByRole('region', { name: 'Incoming data' })).toHaveCount(0);
    noErrors();
  });

  test('gives an outside system a key that lets its messages in, and stops it', async ({
    page,
    playwright,
    baseURL,
  }) => {
    const noErrors = watchForErrors(page);
    await signInAsAdmin(page);
    const name = `Calls in ${Date.now()}`;
    await setUp(page, 'Loopback (test bench)', name);
    await page.getByRole('button', { name: 'Start testing' }).click();
    await expect(page.getByText(`${name} is in test.`, { exact: false })).toBeVisible();

    const steps = page.getByRole('region', { name: 'Set-up' });
    await expect(steps).toContainText('No test key yet');
    await steps.getByRole('link', { name: 'Manage its keys' }).click();
    await expect(page.getByRole('heading', { level: 1, name: 'Keys' })).toBeVisible();
    await keepsLayoutRules(page, 'keys, none yet');
    await page.getByRole('button', { name: 'Make a test key' }).click();
    await page.getByRole('button', { name: 'Make the key' }).click();
    const made = page.getByRole('region', { name: 'The new test key' });
    const key = await made.getByRole('group', { name: 'The new key' }).innerText();
    expect(key).toMatch(/^ar_test_[0-9a-f]{16}_[0-9a-f]{64}$/);
    await keepsLayoutRules(page, 'a new key');
    await made.getByRole('button', { name: 'Done' }).click();
    await expect(page.getByText(key)).toHaveCount(0);

    // The other system: a program with the key and nothing else, no session among it.
    const system = await playwright.request.newContext({
      baseURL: baseURL ?? '',
      storageState: { cookies: [], origins: [] },
      extraHTTPHeaders: { Authorization: `Bearer ${key}` },
    });
    const send = () =>
      system.post('/api/v1/systems/messages/loopback-test-in', {
        headers: { 'Idempotency-Key': 'e2e-1', 'Content-Type': 'application/json' },
        data: '{"note":"hello"}',
      });
    const first = await send();
    expect(first.status()).toBe(202);
    const { id } = (await first.json()) as { id: string };
    // Sent again because the answer was lost, it is the same message.
    const again = await send();
    expect(again.status()).toBe(200);
    expect(await again.json()).toMatchObject({ id, alreadyReceived: true });
    // Read, and held: nothing in the app applies a test bench's message. The sender is told not to send it again.
    await expect(async () => {
      const status = await system.get(`/api/v1/systems/messages/${id}`);
      expect(await status.json()).toMatchObject({ status: 'Held', problem: 'AgencySetup', sendAgain: false });
    }).toPass({ timeout: 40_000 });

    // The agency finds it by the same id, and sees who handed it in.
    await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name }).click();
    await page.getByRole('link', { name: 'See its messages' }).click();
    await page.getByRole('grid').getByRole('link').click();
    await expect(page.getByRole('dialog')).toContainText(id);
    await page.keyboard.press('Escape');

    await page.goto('/app/admin/interfaces');
    await page.getByRole('row').filter({ hasText: name }).click();
    await page.getByRole('link', { name: 'Manage its keys' }).click();
    await page.getByRole('button', { name: /^Revoke/ }).click();
    await page.getByRole('alertdialog').getByRole('button', { name: 'Revoke' }).click();
    await expect(page.getByText(/^The test key ending .{4} is stopped\.$/)).toBeVisible();
    const refused = await send();
    expect(refused.status()).toBe(401);
    expect(await refused.json()).toMatchObject({ code: 'key-invalid' });
    await system.dispose();

    await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name }).click();
    await retire(page, name);
    noErrors();
  });

  test('gives a simulated jail its signing secret, checks that it answers, and only then turns it on', async ({
    page,
  }) => {
    // An arrest is sent once nobody has changed it for half a minute, and the test waits for one.
    test.setTimeout(150_000);
    const noErrors = watchForErrors(page);
    await signInAsAdmin(page);
    const name = `Jail ${Date.now()}`;
    await setUp(page, 'County Jail (simulated)', name);
    const connectionId = new URL(page.url()).pathname.split('/').at(-1);
    const sending = page.getByRole('region', { name: 'How records are sent' });
    await expect(sending).toContainText('It cannot be checked now.');
    await page.getByRole('button', { name: 'Start testing' }).click();
    await expect(page.getByText(`${name} is in test.`, { exact: false })).toBeVisible();
    await expect(page.getByRole('button', { name: 'Turn on', exact: true })).toHaveCount(0);

    // One the jail would give, of this run alone. It is never shown again.
    const secret = randomBytes(24).toString('hex');
    await sending.getByRole('button', { name: 'Store the secret' }).click();
    const dialog = page.getByRole('dialog', { name: 'Store the signing secret' });
    await dialog.getByLabel('Signing secret').fill(secret);
    await keepsLayoutRules(page, 'the signing secret');
    await dialog.getByRole('button', { name: 'Store the secret' }).click();
    await expect(sending).toContainText('The signing secret is stored.');
    expect(await page.content()).not.toContain(secret);

    // Signed with it, and checked by the jail with code of its own.
    await sending.getByRole('button', { name: 'Check the connection' }).click();
    await expect(sending).toContainText('It answered, and takes our signature');
    await keepsLayoutRules(page, 'how records are sent');

    // The rule that says what it is sent: a draft, tried on past arrests, then live (1G.0 PR 14).
    const main = page.getByRole('region', { name: 'Set-up' });
    await expect(main).toContainText('Nothing is sent until a rule is live');
    await main.getByRole('link', { name: 'Choose what is sent' }).click();
    await expect(page.getByRole('heading', { level: 1, name: 'What is sent' })).toBeVisible();
    await expect(page.getByText('Never sent, whatever the rule says')).toBeVisible();
    await page.getByText(/^All \d+ fields go/).click();
    await page.getByText('Weight in pounds', { exact: true }).click();
    await expect(page.getByRole('checkbox', { name: 'Weight in pounds' })).not.toBeChecked();
    await keepsLayoutRules(page, 'what is sent, a new rule');
    await page.getByRole('button', { name: 'Save the draft' }).click();
    await expect(page.getByText('Version 1 is saved as a draft.', { exact: false })).toBeVisible();
    await page.getByRole('button', { name: 'Try it' }).click();
    await expect(page.getByText(/this rule would have sent|no arrest is one this rule is for/)).toBeVisible();
    await answer(page, 'Put version 1 live', 'Put version 1 live?', 'Put it live');
    await expect(page.getByText('It sends nothing until the connection is turned on.', { exact: false })).toBeVisible();
    await expect(page.getByRole('region', { name: 'What is sent now' })).toContainText('Weight');
    await keepsLayoutRules(page, 'what is sent, live');
    await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name }).click();

    await answer(page, 'Turn on', `Turn on ${name}?`);
    await expect(page.getByText(`${name} is on.`)).toBeVisible();
    await expect(sending).not.toContainText('Nothing can be sent now');
    const sent = await createBookedArrest(page);

    // It has no key and lacks nothing: one is only for what the jail sends back.
    const steps = page.getByRole('region', { name: 'Set-up' });
    await expect(steps.getByRole('listitem').filter({ hasText: 'Optional' })).toContainText(
      'Only so that they can send back: booking number and custody status.',
    );
    await steps.getByRole('link', { name: 'Manage its keys' }).click();
    await expect(page.getByText('It has no live key, and works without one')).toBeVisible();
    await keepsLayoutRules(page, 'keys, of a jail that needs none');

    // An arrest of the agency says that it goes there, once it has what the jail needs.
    const arrest = await createArrest(page);
    await page.goto(`/app/arrests/${arrest.id}`);
    const card = page.getByRole('region', { name: 'Sent to other systems' });
    await expect(card.getByRole('listitem').filter({ hasText: name })).toContainText(
      `Goes to ${name} once it has a charge and the custody record says that the person was taken to jail.`,
    );
    await card.getByText('Why?').click();
    // The arrest's own links to a name or an incident are a known debt (layout-baseline.json), and the card has no link.
    await keepsLayoutRules(page, 'where an arrest is sent', /^(?!a ")/);

    // The one that was booked is in the list of what was sent, with the fields that left and not the one left out.
    await page.goto('/app/admin/interfaces');
    await page.getByRole('link', { name: 'What was sent' }).click();
    await expect(page.getByRole('heading', { level: 1, name: 'What was sent' })).toBeVisible();
    await page.goto(`/app/admin/interfaces/ledger?connection=${connectionId}`);
    const line = page.getByRole('row').filter({ hasText: sent.arrestNum });
    await expect(async () => {
      await page.reload();
      await expect(line).toBeVisible({ timeout: 3_000 });
    }).toPass({ timeout: 70_000 });
    await expect(line).toContainText('Sent');
    await expect(page.getByText('Lines about court orders are left out here', { exact: false })).toBeVisible();
    await keepsLayoutRules(page, 'what was sent');
    await line.getByRole('rowheader').getByRole('link').click();
    const opened = page.getByRole('dialog');
    await expect(opened).toContainText('These fields:');
    await expect(opened).not.toContainText('Weight');
    // The demo's administrator may not know of court orders, so no named record is theirs to send again.
    await expect(opened.getByRole('button', { name: 'Send again' })).toHaveCount(0);
    await opened.getByRole('button', { name: 'Show what it said' }).click();
    await expect(opened.getByRole('button', { name: 'Hide what it said' })).toBeVisible();
    await expect(opened.getByRole('term').filter({ hasText: 'Last name' })).toBeVisible();
    await keepsLayoutRules(page, 'what a message said');
    await opened.getByRole('button', { name: 'Close the line' }).click();

    await page.getByRole('button', { name: 'Print the list' }).click();
    const print = page.getByRole('dialog', { name: 'Print the list' });
    await print.getByLabel('Copy for').fill('City auditor');
    await keepsLayoutRules(page, 'the print of what was sent');
    const download = page.waitForEvent('download');
    await print.getByRole('button', { name: 'Print (PDF)' }).click();
    expect((await download).suggestedFilename()).toMatch(/^Interface-ledger-P-.*\.pdf$/);
    await print.getByRole('button', { name: 'Close' }).click();

    await page.goto(`/app/admin/interfaces/connections/${connectionId}`);
    await retire(page, name);
    noErrors();
  });
});

/** An arrest with a charge, of a person who was taken to the county's jail: one the rule is for. */
async function createBookedArrest(page: Page): Promise<{ id: string; arrestNum: string }> {
  const charges = (await (await page.request.get('/api/v1/charges')).json()) as { id: string }[];
  const jails = (await (await page.request.get('/api/v1/picklists/BookingFacility')).json()) as { id: string }[];
  const arrest = await createArrest(page, { chargeIds: [charges[0]?.id] });
  const saved = await page.request.put(`/api/v1/arrests/${arrest.id}/custody`, {
    headers: await antiforgery(page),
    data: { answer: 'Jail', facilityId: jails[0]?.id },
  });
  expect(saved.ok(), await saved.text()).toBe(true);
  const read = (await (await page.request.get(`/api/v1/arrests/${arrest.id}`)).json()) as { arrestNum: string };
  return { id: arrest.id, arrestNum: read.arrestNum };
}

test('shows a demo visitor how the connections do, and lets them change nothing', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/admin/interfaces');
  await expect(page.getByRole('row').filter({ hasText: 'Northline CAD (simulated)' }).first()).toBeVisible();
  await expect(page.getByRole('link', { name: 'Add a connection' })).toHaveCount(0);
  await page.getByRole('row').filter({ hasText: 'Northline CAD upgrade' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Northline CAD upgrade' })).toBeVisible();
  for (const act of ['Turn on', 'Pause', 'Retire', 'Rename']) {
    await expect(page.getByRole('button', { name: act })).toHaveCount(0);
  }
  // They see what was sent, as an auditor does.
  await page.goto('/app/admin/interfaces/ledger');
  await expect(page.getByRole('grid', { name: /^What was sent and held back/ })).toBeVisible();
  noErrors();
});

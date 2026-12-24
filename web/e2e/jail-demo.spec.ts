// The demo's jail interface (roadmap 1G.0 PR 15), against the simulated county jail that runs inside the host: flow D, a visitor finds
// the arrest that was sent, what the jail said of it since, and the one held back with its reason; flow C, the jail stops
// answering, the connection says so and keeps what waits, and it goes once the jail is back. Flow C has a connection of its own,
// retired at the end, so a run leaves the seeded one as it was.
import { randomBytes } from 'node:crypto';
import { expect, test } from './test';
import { antiforgery } from './evidenceHelpers';
import { createArrest, signInAsAdmin, signInAsVisitor, watchForErrors } from './helpers';
import { answer, retire, setUp } from './interfaceHelpers';

const seeded = 'County Jail';

/** Flow C's own connection until it is retired. One left behind by a failure would stay live and in trouble for every test after it. */
let leftLive: string | undefined;
test.afterEach(async ({ page }) => {
  if (!leftLive) return;
  const path = `/api/v1/interfaces/connections/${leftLive}`;
  leftLive = undefined;
  const { version } = (await (await page.request.get(path)).json()) as { version: number };
  await page.request.post(`${path}/retire`, {
    headers: await antiforgery(page),
    data: { expectedVersion: version },
  });
});

test('shows a visitor the arrest the jail was sent and booked, and the one held back with its reason', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  // The seeded arrests are sent half a minute after the start, and the jail books the person some seconds later.
  await page.goto('/app/admin/interfaces/ledger');
  const list = page.getByRole('grid', { name: /^What was sent and held back/ });
  const heldBack = list.getByRole('row').filter({ hasText: 'No date of birth' }).last();
  await expect(async () => {
    await page.reload();
    await expect(heldBack).toBeVisible({ timeout: 3_000 });
  }).toPass({ timeout: 60_000 });
  await expect(page.getByText('Lines about court orders are left out here', { exact: false })).toBeVisible();

  await heldBack.getByRole('rowheader').getByRole('link').click();
  const line = page.getByRole('dialog');
  await expect(line).toContainText('it cannot be said that the person is an adult');
  await line.getByRole('button', { name: 'Close the line' }).click();

  // The one that went: the arrest says where it goes, and what the jail told us of it, by whose word.
  await page.goto('/app/arrests');
  await page.getByRole('searchbox').or(page.getByLabel('Suspect')).first().fill('Crane');
  await page.locator('[role="row"][data-href]').filter({ hasText: 'Crane' }).first().click();
  await expect(page.getByRole('heading', { level: 1 })).toContainText('Crane');
  const sent = page.getByRole('region', { name: 'Sent to other systems' });
  await expect(sent.getByRole('listitem').filter({ hasText: seeded }).first()).toContainText(`Goes to ${seeded}`);
  await expect(async () => {
    await page.reload();
    await expect(page.getByText('In custody', { exact: true })).toBeVisible({ timeout: 3_000 });
  }).toPass({ timeout: 60_000 });
  await expect(page.getByText(/^BK-\d{8}$/).first()).toBeVisible();
  noErrors();
});

test('says that the jail stopped answering, keeps what waits, and sends it once the jail is back', async ({ page }) => {
  // An arrest is sent once nobody has changed it for half a minute, and a failed one is tried again after a minute.
  test.setTimeout(240_000);
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  const name = `Jail down ${Date.now()}`;
  await setUp(page, 'County Jail (simulated)', name);
  const connection = page.url();
  const connectionId = new URL(connection).pathname.split('/').at(-1) ?? '';
  leftLive = connectionId;
  await page.getByRole('button', { name: 'Start testing' }).click();
  await expect(page.getByText(`${name} is in test.`, { exact: false })).toBeVisible();
  const sending = page.getByRole('region', { name: 'How records are sent' });
  const store = async (button: string, secret: string) => {
    await sending.getByRole('button', { name: button }).click();
    const dialog = page.getByRole('dialog');
    await dialog.getByLabel('Signing secret').fill(secret);
    await dialog.getByRole('button', { name: button }).click();
    await expect(dialog).toHaveCount(0);
  };
  await store('Store the secret', randomBytes(24).toString('hex'));
  const jails = (await (await page.request.get('/api/v1/picklists/BookingFacility')).json()) as {
    id: string;
    label: string;
  }[];

  await page.getByRole('region', { name: 'Set-up' }).getByRole('link', { name: 'Choose what is sent' }).click();
  await page.getByRole('button', { name: 'Save the draft' }).click();
  await expect(page.getByText('Version 1 is saved as a draft.', { exact: false })).toBeVisible();
  await answer(page, 'Put version 1 live', 'Put version 1 live?', 'Put it live');
  // Leaving the page before it is said would take the request along, and nothing would ever be sent.
  await expect(page.getByText('Version 1 is live.', { exact: false })).toBeVisible();
  await page.goto(connection);
  await answer(page, 'Turn on', `Turn on ${name}?`);
  await expect(page.getByText(`${name} is on.`)).toBeVisible();

  // The jail goes down, as the secret stored for it asks. A person's check says so.
  await store('Replace the secret', `no-answer-${randomBytes(16).toString('hex')}`);
  await sending.getByRole('button', { name: 'Check the connection' }).click();
  await expect(sending).toContainText(/did not answer|could not be reached|no answer/i);

  // Three arrests of people taken to the city's jail, which the seeded rule is not for. None arrives, and three failures in
  // a row are told once, as the jail's trouble: nothing says that anything was sent.
  const charges = (await (await page.request.get('/api/v1/charges')).json()) as { id: string }[];
  const city = jails.find((j) => j.label === 'Plano City Jail');
  const arrestNums: string[] = [];
  for (let i = 0; i < 3; i++) {
    const arrest = await createArrest(page, { chargeIds: [charges[0]?.id] });
    const saved = await page.request.put(`/api/v1/arrests/${arrest.id}/custody`, {
      headers: await antiforgery(page),
      data: { answer: 'Jail', facilityId: city?.id },
    });
    expect(saved.ok(), await saved.text()).toBe(true);
    const read = (await (await page.request.get(`/api/v1/arrests/${arrest.id}`)).json()) as { arrestNum: string };
    arrestNums.push(read.arrestNum);
  }
  // A line of a try that nobody answered says "Not confirmed": the jail may have it.
  const sentLine = (arrestNum: string) =>
    page
      .getByRole('row')
      .filter({ hasText: arrestNum })
      .filter({ has: page.getByText('Sent', { exact: true }) });
  await expect(async () => {
    await page.goto(`/app/admin/interfaces/messages?connection=${connectionId}`);
    await expect(page.getByText('The other system is not answering', { exact: false })).toHaveCount(1, {
      timeout: 3_000,
    });
  }).toPass({ timeout: 90_000 });
  await page.goto(`/app/admin/interfaces/ledger?connection=${connectionId}`);
  await expect(page.getByRole('heading', { level: 1, name: 'What was sent' })).toBeVisible();
  // The lines are there before it is said that none of them is "Sent".
  await expect(page.getByRole('row').filter({ hasText: 'Not confirmed' }).first()).toBeVisible();
  for (const arrestNum of arrestNums) {
    await expect(sentLine(arrestNum)).toHaveCount(0);
  }

  // The jail is back: what waited goes by itself.
  await page.goto(connection);
  await store('Replace the secret', randomBytes(24).toString('hex'));
  await sending.getByRole('button', { name: 'Check the connection' }).click();
  await expect(sending).toContainText('It answered, and takes our signature');
  await expect(async () => {
    await page.goto(`/app/admin/interfaces/ledger?connection=${connectionId}`);
    for (const arrestNum of arrestNums) {
      await expect(sentLine(arrestNum)).toBeVisible({ timeout: 3_000 });
    }
  }).toPass({ timeout: 100_000 });

  await page.goto(connection);
  await retire(page, name);
  leftLive = undefined;
  noErrors();
});

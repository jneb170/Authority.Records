// What the evidence tests share: an item of the test's own, made through the API, and the evidence forms' selects.
import type { Browser, Locator, Page } from '@playwright/test';
import { expect } from './test';
import { createIncident, signInAsVisitor } from './helpers';

/**
 * Chooses from a list. A section of the page that loads while the list opens moves the page, and a list closes when its page moves: it
 * is then opened again.
 */
export async function choose(page: Page, label: RegExp | string, option: RegExp | string, exact = false) {
  const wanted = page.getByRole('option', { name: option, exact });
  await expect(async () => {
    if (!(await wanted.isVisible())) await page.getByRole('button', { name: label }).click({ timeout: 2_000 });
    await wanted.click({ timeout: 2_000 });
  }).toPass({ timeout: 20_000 });
}

export async function antiforgery(page: Page) {
  const token = (await (await page.request.get('/api/v1/auth/antiforgery')).json()) as {
    headerName: string;
    requestToken: string;
  };
  return { [token.headerName]: token.requestToken };
}

/** A report of the test's own with a bicycle of its own on it, seized: the API sets it up, the screens do the rest. */
export async function seizedBicycle(page: Page): Promise<{ incidentId: string; entryId: string; model: string }> {
  const incident = await createIncident(page, 'evidence', 'Evidence e2e');
  const headers = await antiforgery(page);
  const model = `Marlin ${Date.now().toString().slice(-7)}`;
  const item = await page.request.post('/api/v1/property', {
    headers,
    data: {
      details: {
        propertyDescriptionCode: '04',
        isIdentifiable: true,
        make: 'Trek',
        model,
        serialNumberState: 'Known',
        serialNumber: `EV${Date.now()}`,
      },
    },
  });
  expect(item.status(), await item.text()).toBe(201);
  const roles = (await (await page.request.get('/api/v1/picklists/PropertyInvolvementRole')).json()) as {
    id: string;
    value: string;
  }[];
  const seized = roles.find((r) => r.value === '6');
  expect(seized, 'the Seized role').toBeDefined();
  const link = await page.request.post(`/api/v1/incidents/${incident.id}/property`, {
    headers,
    data: { propertyItemId: ((await item.json()) as { id: string }).id, roleId: seized?.id },
  });
  expect(link.status(), await link.text()).toBe(201);
  return { incidentId: incident.id, entryId: ((await link.json()) as { involvementId: string }).involvementId, model };
}

export async function newVisitor(browser: Browser): Promise<Page> {
  const page = await (await browser.newContext()).newPage();
  await signInAsVisitor(page);
  return page;
}

/** Presses Tab until `target` has focus (at most 25 times), so a test proves the keyboard alone reaches it. */
export async function tabTo(page: Page, target: Locator) {
  for (let i = 0; i < 25 && !(await target.evaluate((el) => el === document.activeElement)); i++)
    await page.keyboard.press('Tab');
  await expect(target).toBeFocused();
}

/** Posts to the API as the page's user, and gives the answer's body. */
export async function post<T>(page: Page, path: string, data: object, expected: number): Promise<T> {
  const response = await page.request.post(path, { headers: await antiforgery(page), data });
  expect(response.status(), await response.text()).toBe(expected);
  return ((await response.text()) ? await response.json() : undefined) as T;
}

/** The id of the storage location with this code. */
export async function locationId(page: Page, code: string): Promise<string> {
  const all = (await (await page.request.get('/api/v1/evidence-locations')).json()) as { id: string; code: string }[];
  const found = all.find((l) => l.code === code);
  expect(found, `the location ${code}`).toBeDefined();
  return found?.id ?? '';
}

/**
 * Fills in what a review asks of the page's own report, approves it (the demo agency lets authors do so), closes it and declines the
 * case it opened: an open report or case holds its evidence.
 */
export async function closeReport(page: Page, incidentId: string) {
  const headers = await antiforgery(page);
  const read = async () =>
    (await (await page.request.get(`/api/v1/incidents/${incidentId}`)).json()) as {
      version: string;
      status: string;
      recordNumber: number;
      details: { incidentNum: string };
    };
  const incident = await read();
  const location = await post<{ id: string }>(
    page,
    '/api/v1/locations',
    { streetAddress: `${Date.now()} Evidence Way`, city: 'Plano' },
    201,
  );
  await post(page, `/api/v1/incidents/${incidentId}/lock`, {}, 204);
  const saved = await page.request.put(`/api/v1/incidents/${incidentId}`, {
    headers,
    data: {
      incidentNum: incident.details.incidentNum,
      expectedVersion: incident.version,
      description: 'A bicycle its owner gave up to be destroyed.',
      locationId: location.id,
      occurredOn: new Date(Date.now() - 60 * 60 * 1000).toISOString(),
    },
  });
  expect(saved.ok(), await saved.text()).toBe(true);
  await post(page, `/api/v1/incidents/${incidentId}/narratives`, { title: 'Initial', content: 'Given up.' }, 201);
  await page.request.delete(`/api/v1/incidents/${incidentId}/lock`, { headers });
  await post(page, `/api/v1/incidents/${incidentId}/review/submit`, { approveNow: true }, 200);
  for (const step of ['open', 'close']) {
    const { version, status } = await read();
    if (step === 'open' && status !== 'Draft') continue;
    const moved = await page.request.post(`/api/v1/incidents/${incidentId}/${step}`, {
      headers,
      data: { expectedVersion: version },
    });
    expect(moved.ok(), `${step}: ${await moved.text()}`).toBe(true);
  }
  let caseId = '';
  await expect
    .poll(async () => {
      const found = await page.request.get(`/api/v1/incidents/by-number/${incident.recordNumber}/case`);
      if (found.status() === 200) caseId = ((await found.json()) as { summary: { id: string } }).summary.id;
      return caseId;
    })
    .not.toBe('');
  await post(
    page,
    `/api/v1/cases/${caseId}/screen-out`,
    { declineReason: 'NonCriminal', explanation: 'Nothing to investigate.', victimNotifiedBy: null },
    200,
  );
}

/**
 * A bicycle taken into evidence by `officer` and accepted by `custodian` (never the same person) into the location `code`: held as
 * evidence, or for the reason given.
 */
export async function storedBicycle(
  officer: Page,
  custodian: Page,
  code: string,
  custodyReason = 'Evidence',
): Promise<{ id: string; tag: string; incidentId: string }> {
  const { incidentId, entryId } = await seizedBicycle(officer);
  const taken = await post<{ id: string; tagNumber: string }>(
    officer,
    '/api/v1/evidence',
    {
      ownerType: 'Incident',
      ownerId: incidentId,
      entryId,
      custodyReason,
      categoryCode: 'GeneralEvidence',
      values: { quantity: 1, packagingCode: 'PaperBag' },
      dropOffLocationId: await locationId(officer, 'MAIN-DROP'),
    },
    201,
  );
  await post(
    custodian,
    '/api/v1/evidence/custody-events',
    {
      kind: 'Accepted',
      itemIds: [taken.id],
      locationId: await locationId(custodian, code),
      sealIntact: true,
    },
    200,
  );
  return { id: taken.id, tag: taken.tagNumber, incidentId };
}

// What the evidence tests share: an item of the test's own, made through the API, and the evidence forms' selects.
import type { Browser, Locator, Page } from '@playwright/test';
import { expect } from './test';
import { createIncident, signInAsVisitor } from './helpers';

/** Chooses an option of a React Aria select by the select's label and the option's name. */
export async function choose(page: Page, label: RegExp | string, option: RegExp | string) {
  await page.getByRole('button', { name: label }).click();
  await page.getByRole('option', { name: option }).click();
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

/** A bicycle taken into evidence by `officer` and accepted by `custodian` (never the same person) into the location `code`. */
export async function storedBicycle(
  officer: Page,
  custodian: Page,
  code: string,
): Promise<{ id: string; tag: string }> {
  const { incidentId, entryId } = await seizedBicycle(officer);
  const taken = await post<{ id: string; tagNumber: string }>(
    officer,
    '/api/v1/evidence',
    {
      ownerType: 'Incident',
      ownerId: incidentId,
      entryId,
      custodyReason: 'Evidence',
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
  return { id: taken.id, tag: taken.tagNumber };
}

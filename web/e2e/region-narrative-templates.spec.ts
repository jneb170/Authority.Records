// The region's narrative templates (roadmap 3.11, PR 13b, D32). As in region-picklists.spec.ts, the demo has no region
// administrator, so the walk-through gives a visitor's session the jurisdiction-level permission and answers the region's routes in
// the browser, from the fixture the accessibility crawl uses. The server's own rules are tested against the real host and database
// in Modules.Records.UI.Tests/Api and Infrastructure.IntegrationTests.
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { openAdministration, signInAsAdmin, signInAsVisitor, watchForErrors } from './helpers';

interface Template {
  id: string;
  name: string;
  offenseCodes: string[];
  text: string;
  isActive: boolean;
  lastChangedUtc: string;
  edition: number;
  hiddenBy: string[];
}
type Body = Pick<Template, 'name' | 'offenseCodes' | 'text'> & { edition?: number; kind: string | null };
const fixture = JSON.parse(
  readFileSync(resolve(import.meta.dirname, '../../scripts/demo-browser/region-narrative-templates.json'), 'utf8'),
) as [Template, ...Template[]];

/** Gives the signed-in visitor the region's permission and templates that keep what is saved; returns what was sent. */
async function asRegionAdmin(page: Page) {
  const sent: [string, unknown][] = [];
  let templates: Template[] = fixture;
  await page.route('**/api/v1/auth/me', async (route) => {
    const response = await route.fetch();
    const me = (await response.json()) as { permissions: string[] };
    await route.fulfill({ response, json: { ...me, permissions: [...me.permissions, 'jurisdiction.settings'] } });
  });
  await page.route('**/api/v1/region/narrative-templates', async (route) => {
    if (route.request().method() !== 'POST') return route.fulfill({ json: templates });
    const body = route.request().postDataJSON() as Body;
    sent.push(['POST', body]);
    const made = {
      ...body,
      id: 'new',
      isActive: true,
      lastChangedUtc: '2026-12-12T10:00:00',
      edition: 1,
      hiddenBy: [],
    };
    templates = [...templates, made];
    return route.fulfill({ status: 201, json: made });
  });
  await page.route('**/api/v1/region/narrative-templates/*', async (route) => {
    const id = route.request().url().split('/').pop();
    const body = route.request().postDataJSON() as Body;
    sent.push(['PUT', body]);
    templates = templates.map((t) => (t.id === id ? { ...t, ...body, edition: t.edition + 1 } : t));
    await route.fulfill({ json: templates.find((t) => t.id === id) });
  });
  await page.route('**/api/v1/region/narrative-templates/*/active', async (route) => {
    const id = route.request().url().split('/').at(-2);
    const { isActive } = route.request().postDataJSON() as { isActive: boolean };
    sent.push(['active', isActive]);
    templates = templates.map((t) => (t.id === id ? { ...t, isActive } : t));
    await route.fulfill({ json: templates.find((t) => t.id === id) });
  });
  return sent;
}

test("an agency's administrator has no region narrative templates", async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  await page.goto('/app/region/narrative-templates');
  await expect(page.getByRole('heading', { name: 'Page not found' })).toBeVisible();
  await openAdministration(page);
  await expect(page.getByRole('link', { name: 'Region narrative templates' })).toHaveCount(0);
  noErrors();
});

test('a region administrator adds, changes and switches off a template, asked each time first', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const sent = await asRegionAdmin(page);
  await page.reload();
  await openAdministration(page);
  await page.getByRole('link', { name: 'Region narrative templates' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Region narrative templates' })).toBeVisible();
  await expect(page).toHaveTitle('Region narrative templates — Authority Records');
  const familyViolence = page.getByRole('listitem').filter({ hasText: 'Family violence' });
  await expect(familyViolence).toContainText('Hidden by: Allen Police Department');

  await page.getByRole('button', { name: 'New template' }).click();
  const dialog = page.getByRole('dialog');
  await expect(dialog.getByRole('textbox', { name: /^Name/ })).toBeFocused();
  await dialog.getByRole('textbox', { name: /^Name/ }).fill('Welfare check');
  await dialog.getByRole('textbox', { name: /^Text/ }).fill('Reason for the check: [why]');
  await dialog.getByRole('button', { name: 'Save' }).click();
  const ask = page.getByRole('alertdialog');
  await expect(ask).toContainText('Every agency offers "Welfare check" to its writers at once');
  expect(sent).toEqual([]);
  await ask.getByRole('button', { name: 'Add to every agency' }).click();
  await expect(page.getByText('"Welfare check" is saved.')).toBeVisible();

  await page.getByRole('button', { name: 'Change Family violence' }).click();
  await dialog.getByRole('textbox', { name: /^Text/ }).fill('Relationship: [how they know each other]');
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(ask).toContainText('These agencies hide it and stay as they are: Allen Police Department.');
  await ask.getByRole('button', { name: 'Change in every agency' }).click();
  await expect(page.getByText('"Family violence" is saved.')).toBeVisible();

  await page.getByRole('button', { name: 'Switch off Family violence' }).click();
  await ask.getByRole('button', { name: 'Switch off' }).click();
  await expect(familyViolence).toContainText('Off');
  expect(sent).toEqual([
    // A save always says the template's kind: none here, since neither names one (post-MVP 12).
    ['POST', { name: 'Welfare check', offenseCodes: [], kind: null, text: 'Reason for the check: [why]' }],
    [
      'PUT',
      {
        name: 'Family violence',
        offenseCodes: ['13A', '13B'],
        kind: null,
        text: 'Relationship: [how they know each other]',
        edition: 3,
      },
    ],
    ['active', false],
  ]);
  noErrors();
});

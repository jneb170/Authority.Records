// The agency setup wizard (roadmap 1.26): only a jurisdiction admin may set up an agency, and the demo has none, so
// the walk-through below gives a visitor's session the jurisdiction-level permission and answers the two setup routes
// in the browser. Everything else (the shell, the layout, the CSP, the other API calls) is the real published host.
// The server's own refusal of the setup routes to an agency's users is tested against the real host in
// Modules.Records.UI.Tests/Api/AgencySetupApiTests.cs.
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { openAdministration, signInAsAdmin, signInAsVisitor, watchForErrors } from './helpers';

const defaults = {
  fields: [
    {
      field: 'state',
      key: 'AgencyState',
      title: 'State',
      description: '',
      kind: 'StateCode',
      required: true,
      defaultValue: 'TX',
      allowedValues: [
        { code: 'OK', label: 'Oklahoma' },
        { code: 'TX', label: 'Texas' },
      ],
      suggestions: [],
    },
    {
      field: 'timeZoneId',
      key: 'TimeZoneId',
      title: 'Time zone',
      description: '',
      kind: 'TimeZone',
      required: true,
      defaultValue: 'America/Chicago',
      allowedValues: [],
      suggestions: ['America/New_York', 'America/Chicago', 'America/Denver'],
    },
    {
      field: 'timeDisplayFormat',
      key: 'TimeDisplayFormat',
      title: 'Clock',
      description: '',
      kind: 'Choice',
      required: false,
      defaultValue: '24h',
      allowedValues: [
        { code: '24h', label: '24-hour (14:05)' },
        { code: '12h', label: '12-hour (2:05 PM)' },
      ],
      suggestions: [],
    },
    ...[
      ['incidentFormat', 'IncidentFormat', 'Incident number format', 'yyyy-xxxxxx'],
      ['arrestFormat', 'ArrestFormat', 'Arrest number format', 'AR-yyyy-xxxxxx'],
      ['citationFormat', 'CitationFormat', 'Citation number format', 'CT-yyyy-xxxxxx'],
    ].map(([field, key, title, defaultValue]) => ({
      field,
      key,
      title,
      description: '',
      kind: 'NumberFormat',
      required: false,
      defaultValue,
      allowedValues: [],
      suggestions: [],
    })),
  ],
  fromRegion: [
    {
      key: 'MustCloseAllArrests',
      title: 'Arrests closed before the incident',
      value: 'Off',
      lock: 'Fixed',
      regionOnly: false,
    },
    { key: 'SessionAbsoluteLimitHours', title: 'Session limit (hours)', value: '10', lock: 'None', regionOnly: false },
  ],
  applies: ['The state and time zone, and any clock or number format you chose that is not the default.'],
  stillToAdd: ["The agency's first administrator: add them on the Users page.", 'Its rosters and beats.'],
  administratorStillToAdd: "The agency's first administrator: add them on the Users page.",
  administratorRoles: [
    { name: 'Admin', displayName: 'Administrator' },
    { name: 'RecordsClerk', displayName: 'Records Clerk' },
  ],
};

/** Gives the signed-in visitor the setup permission and answers the setup routes; returns the bodies it was sent. */
async function asJurisdictionAdmin(page: Page): Promise<unknown[]> {
  const sent: unknown[] = [];
  await page.route('**/api/v1/auth/me', async (route) => {
    const response = await route.fetch();
    const me = (await response.json()) as { permissions: string[] };
    await route.fulfill({ response, json: { ...me, permissions: [...me.permissions, 'jurisdiction.agency-setup'] } });
  });
  await page.route('**/api/v1/agencies/setup-defaults', (route) => route.fulfill({ json: defaults }));
  await page.route('**/api/v1/agencies', async (route) => {
    if (route.request().method() !== 'POST') return route.fallback();
    sent.push(route.request().postDataJSON());
    await route.fulfill({
      status: 201,
      json: {
        agencyId: '11111111-1111-4111-8111-111111111111',
        name: 'North Plano PD',
        code: 'NPD',
        defaults: {
          agencyId: '11111111-1111-4111-8111-111111111111',
          settingsWritten: ['AgencyState', 'TimeZoneId', 'TimeDisplayFormat'],
          picklistsSeeded: ['Race', 'Sex', 'EyeColor'],
        },
        administrator: { id: '22222222-2222-4222-8222-222222222222', temporaryPassword: 'Kestrel-49-Harbor' },
        administratorNotCreated: null,
      },
    });
  });
  return sent;
}

test("an agency's administrator is not offered setup, and its address is not found", async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  await page.goto('/app/');
  await expect(page.getByRole('navigation', { name: 'Primary' })).toBeVisible();
  await openAdministration(page);
  await expect(page.getByRole('link', { name: 'Set up an agency' })).toHaveCount(0);
  await page.goto('/app/agencies/setup');
  await expect(page.getByRole('heading', { name: 'Page not found' })).toBeVisible();
  noErrors();
});

test('a jurisdiction admin walks through setup with previews, and gets what to do next', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const sent = await asJurisdictionAdmin(page);
  await page.reload();
  await openAdministration(page);
  await page.getByRole('link', { name: 'Set up an agency' }).click();

  await expect(page.getByRole('heading', { level: 1, name: 'Set up an agency' })).toBeVisible();
  await expect(page).toHaveTitle('Set up an agency — Authority Records');
  await expect(page.getByRole('heading', { name: 'Step 1 of 4: Agency' })).toBeVisible();

  // Next checks the step first.
  await page.getByRole('button', { name: 'Next' }).click();
  await expect(page.getByRole('alert')).toContainText('Agency name: Give the agency a name.');

  await page.getByRole('textbox', { name: /Agency name/ }).fill('North Plano PD');
  await page.getByRole('textbox', { name: /Agency code/ }).fill('npd');
  await page.getByRole('button', { name: 'Next' }).click();
  await expect(page.getByRole('heading', { name: 'Step 2 of 4: Time and numbering' })).toBeFocused();

  // The previews follow what is chosen and typed.
  await page.getByRole('button', { name: /Clock/ }).click();
  await page.getByRole('option', { name: '12-hour (2:05 PM)' }).click();
  await expect(page.getByText(/Now in this zone: .*(AM|PM) (CST|CDT)/)).toBeVisible();
  await page.getByRole('textbox', { name: /Incident number format/ }).fill('INC-yyyy-xxxx');
  const year = new Date().getUTCFullYear();
  await expect(page.getByText(`The first number this year: INC-${year}-0001`)).toBeVisible();

  await page.getByRole('button', { name: 'Next' }).click();
  await expect(page.getByRole('heading', { name: 'Step 3 of 4: First administrator' })).toBeFocused();
  await page.getByRole('textbox', { name: /First name/ }).fill('Dana');
  await page.getByRole('textbox', { name: /Last name/ }).fill('Reyes');
  await page.getByRole('textbox', { name: /E-mail address/ }).fill('dana@example.gov');
  await page.getByText('Give other roles too').click();
  await page.getByText('Records Clerk').click();

  // A double click on Next shows the review; its second click does not set the agency up.
  // (The second click's press leaves the focus on the button, so the heading is only checked as shown here.)
  await page.getByRole('button', { name: 'Next' }).dblclick();
  await expect(page.getByRole('heading', { name: 'Step 4 of 4: Review and set up' })).toBeVisible();
  expect(sent).toEqual([]);
  await expect(page.getByText('INC-yyyy-xxxx')).toBeVisible();
  const fromRegion = page.getByRole('region', { name: 'What it has from the region' });
  await expect(fromRegion).toContainText(
    'Arrests closed before the incident: Off (locked: the agency can’t choose its own)',
  );

  // Leaving now asks first.
  await page.getByRole('link', { name: 'Names' }).first().click();
  const leave = page.getByRole('alertdialog', { name: 'Leave without setting up the agency?' });
  await expect(leave.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await leave.getByRole('button', { name: 'Cancel' }).click();

  await page.getByRole('button', { name: 'Set up the agency' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'North Plano PD (NPD) is set up' })).toBeFocused();
  await expect(page.getByText('Settings: State, Time zone, Clock.', { exact: false })).toBeVisible();
  const password = page.getByRole('region', { name: 'Temporary password for Dana Reyes' });
  await expect(password).toContainText('Kestrel-49-Harbor');
  await expect(password).toContainText('The user must change it at first sign-in, within 7 days.');
  await expect(page.getByRole('link', { name: 'Go to the Users page' })).toBeVisible();
  expect(sent).toEqual([
    {
      name: 'North Plano PD',
      code: 'npd',
      state: 'TX',
      timeZoneId: 'America/Chicago',
      timeDisplayFormat: '12h',
      incidentFormat: 'INC-yyyy-xxxx',
      arrestFormat: 'AR-yyyy-xxxxxx',
      citationFormat: 'CT-yyyy-xxxxxx',
      administrator: {
        firstName: 'Dana',
        lastName: 'Reyes',
        email: 'dana@example.gov',
        roles: ['Admin', 'RecordsClerk'],
      },
    },
  ]);
  noErrors();
});

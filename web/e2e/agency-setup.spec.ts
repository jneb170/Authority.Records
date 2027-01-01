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
  stillToAdd: [
    "The agency's first administrator: add them on the Users page.",
    'Its units, on the Units page.',
    'Its rosters and beats.',
  ],
  administratorStillToAdd: "The agency's first administrator: add them on the Users page.",
  administratorRoles: [
    { name: 'Admin', displayName: 'Agency administrator' },
    { name: 'Officer', displayName: 'Patrol officer' },
    { name: 'Dispatcher', displayName: 'Dispatcher' },
    { name: 'Records', displayName: 'Records clerk' },
  ],
  roles: [
    {
      role: 'Admin',
      name: 'Agency administrator',
      description: 'Agency administrator: users, roles and settings.',
      notRetired: "The Admin role can't be retired.",
    },
    {
      role: 'Officer',
      name: 'Patrol officer',
      description: 'Patrol officer: create reports, arrests and citations.',
      notRetired: null,
    },
    { role: 'Dispatcher', name: 'Dispatcher', description: 'Dispatcher: looks up names.', notRetired: null },
    { role: 'Records', name: 'Records clerk', description: 'Records clerk: maintain records.', notRetired: null },
  ],
  defaultUnits: [
    { name: 'Property Crimes', code: 'PropertyCrimes' },
    { name: 'Narcotics', code: 'Narcotics' },
  ],
  unitsStillToAdd: 'Its units, on the Units page.',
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
        structure: { rolesRenamed: ['Officer'], rolesRetired: ['Dispatcher'], unitsCreated: 3 },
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
  await expect(page.getByRole('heading', { name: 'Step 1 of 6: Agency' })).toBeVisible();

  // Next checks the step first.
  await page.getByRole('button', { name: 'Next' }).click();
  await expect(page.getByRole('alert')).toContainText('Agency name: Give the agency a name.');

  await page.getByRole('textbox', { name: /Agency name/ }).fill('North Plano PD');
  await page.getByRole('textbox', { name: /Agency code/ }).fill('npd');
  await page.getByRole('button', { name: 'Next' }).click();
  await expect(page.getByRole('heading', { name: 'Step 2 of 6: Time and numbering' })).toBeFocused();

  // The previews follow what is chosen and typed.
  await page.getByRole('button', { name: /Clock/ }).click();
  await page.getByRole('option', { name: '12-hour (2:05 PM)' }).click();
  await expect(page.getByText(/Now in this zone: .*(AM|PM) (CST|CDT)/)).toBeVisible();
  await page.getByRole('textbox', { name: /Incident number format/ }).fill('INC-yyyy-xxxx');
  // The year in the chosen zone, not in UTC: they differ for some hours around new year.
  const year = new Intl.DateTimeFormat('en-US', { timeZone: 'America/Chicago', year: 'numeric' }).format(new Date());
  await expect(page.getByText(`The first number this year: INC-${year}-0001`)).toBeVisible();

  await page.getByRole('button', { name: 'Next' }).click();
  await expect(page.getByRole('heading', { name: 'Step 3 of 6: Roles' })).toBeFocused();

  // The roles: one is not used here, and one has another name.
  await expect(page.getByRole('checkbox', { name: 'Agency administrator' })).toBeChecked();
  await page.locator('label', { hasText: /^Dispatcher$/ }).click();
  await expect(page.getByRole('button', { name: 'Rename Dispatcher' })).toHaveCount(0);
  await page.getByRole('button', { name: 'Rename Patrol officer' }).click();
  await expect(page.getByRole('textbox', { name: 'Name for Patrol officer' })).toBeFocused();
  await page.keyboard.type('Records clerk');
  await page.getByRole('button', { name: 'Next' }).click();
  await expect(page.getByRole('alert')).toContainText('“Records clerk” is the name of another standard role.');
  await page.getByRole('link', { name: /^Name for Patrol officer/ }).click();
  await page.keyboard.press('ControlOrMeta+a');
  await page.keyboard.type('Deputy');
  await page.getByRole('button', { name: 'Next' }).click();
  await expect(page.getByRole('heading', { name: 'Step 4 of 6: Units' })).toBeFocused();

  // The units: the usual ones, one of them changed, and one more from the keyboard. Enter in the empty row is Next.
  await page.getByRole('button', { name: 'Start with the usual investigative units' }).click();
  await expect(page.getByRole('button', { name: 'Add a unit' })).toBeFocused();
  await page.getByRole('listitem', { name: 'Unit 2' }).getByRole('textbox', { name: /^Name/ }).fill('Drug squad');
  await page.getByRole('listitem', { name: 'Unit 2' }).getByRole('textbox', { name: /^Code/ }).fill('');
  await page.getByRole('button', { name: 'Add a unit' }).click();
  await page.keyboard.type('Patrol');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('listitem', { name: 'Unit 4' }).getByRole('textbox', { name: /^Name/ })).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('heading', { name: 'Step 5 of 6: First administrator' })).toBeFocused();
  await page.getByRole('textbox', { name: /First name/ }).fill('Dana');
  await page.getByRole('textbox', { name: /Last name/ }).fill('Reyes');
  await page.getByRole('textbox', { name: /E-mail address/ }).fill('dana@example.gov');
  await page.getByText('Give other roles too').click();
  // By the agency's names, without the role it starts without.
  await expect(page.getByRole('checkbox', { name: 'Deputy' })).toBeVisible();
  await expect(page.getByRole('checkbox', { name: 'Dispatcher' })).toHaveCount(0);
  await page.getByText('Records clerk').click();

  // A double click on Next shows the review; its second click does not set the agency up.
  // (The second click's press leaves the focus on the button, so the heading is only checked as shown here.)
  await page.getByRole('button', { name: 'Next' }).dblclick();
  await expect(page.getByRole('heading', { name: 'Step 6 of 6: Review and set up' })).toBeVisible();
  expect(sent).toEqual([]);
  await expect(page.getByText('INC-yyyy-xxxx')).toBeVisible();
  await expect(page.getByText('3 of the 4 standard roles')).toBeVisible();
  await expect(page.getByText('Property Crimes, Drug squad, Patrol')).toBeVisible();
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
  await expect(page.getByText('Roles renamed: Deputy (Patrol officer).')).toBeVisible();
  await expect(page.getByText('3 units were added.')).toBeVisible();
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
      roles: [
        { role: 'Officer', name: 'Deputy', retire: false },
        { role: 'Dispatcher', retire: true },
      ],
      units: [{ name: 'Property Crimes', code: 'PropertyCrimes' }, { name: 'Drug squad' }, { name: 'Patrol' }],
      administrator: {
        firstName: 'Dana',
        lastName: 'Reyes',
        email: 'dana@example.gov',
        roles: ['Admin', 'Records'],
      },
    },
  ]);
  noErrors();
});

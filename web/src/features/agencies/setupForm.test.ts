import {
  administratorRoleNames,
  initialValues,
  numberFormatProblem,
  otherAdministratorRoles,
  previewNumber,
  serverFieldFor,
  setupSchema,
  stepOf,
  stillToAdd,
  toSetUpRequest,
  unitText,
  withoutTitle,
  type SetupValues,
} from './setupForm';
import type { SetupDefaults } from './api';

const defaults = {
  fields: [
    { field: 'state', key: 'AgencyState' },
    { field: 'timeZoneId', key: 'TimeZoneId' },
    { field: 'incidentFormat', key: 'IncidentFormat' },
  ],
  applies: [],
  stillToAdd: ['The first administrator.', 'Its units.', 'Its rosters.'],
  administratorStillToAdd: 'The first administrator.',
  unitsStillToAdd: 'Its units.',
  administratorRoles: [
    { name: 'Admin', displayName: 'Administrator' },
    { name: 'Officer', displayName: 'Patrol officer' },
    { name: 'Dispatcher', displayName: 'Dispatcher' },
    { name: 'RecordsClerk', displayName: 'Records Clerk' },
  ],
  roles: [
    { role: 'Admin', name: 'Administrator', description: '', notRetired: 'Never.' },
    { role: 'Officer', name: 'Patrol officer', description: '', notRetired: null },
    { role: 'Dispatcher', name: 'Dispatcher', description: '', notRetired: null },
    { role: 'RecordsClerk', name: 'Records Clerk', description: '', notRetired: null },
  ],
  defaultUnits: [],
} as unknown as SetupDefaults;

/** The roles as they start, with changes to some of them by key. */
const rolesWith = (changes: Record<string, { name?: string; retired?: boolean }>) =>
  initialValues(defaults).agencyRoles.map((row) => ({ ...row, ...changes[row.role] }));

const values: SetupValues = {
  name: ' North Plano PD ',
  code: ' npd ',
  state: 'TX',
  timeZoneId: ' America/Chicago ',
  timeDisplayFormat: '24h',
  incidentFormat: 'yyyy-xxxxxx ',
  arrestFormat: 'AR-yyyy-xxxxxx',
  citationFormat: 'CT-yyyy-xxxxxx',
  agencyRoles: initialValues(defaults).agencyRoles,
  units: [],
  addAdministrator: false,
  firstName: ' Dana ',
  lastName: ' Reyes ',
  email: ' dana@example.gov ',
  roles: ['RecordsClerk'],
};

describe('the setup form', () => {
  it('previews the first number of the year as the server writes it', () => {
    const at = new Date(Date.UTC(2026, 2, 7, 18));
    expect(previewNumber('yyyy-xxxxxx', at, 'America/Chicago')).toBe('2026-000001');
    expect(previewNumber('INC-yy-mmdd-xxx', at, 'America/Chicago')).toBe('INC-26-0307-001');
    expect(previewNumber('AR-yyyy-X', at, 'America/Chicago')).toBe('AR-2026-1');
    // The evening of 31 December in Texas, already the new year in UTC.
    const evening = new Date(Date.UTC(2031, 0, 1, 3));
    expect(previewNumber('yyyy-mmdd-xxx', evening, 'America/Chicago')).toBe('2030-1231-001');
    expect(previewNumber('yyyy-mmdd-xxx', evening, 'no zone yet')).toBe('2031-0101-001');
  });

  it('refuses the formats the server refuses (IncidentNumFormatter.Problem)', () => {
    expect(numberFormatProblem('yyyy-xxxxxx')).toBeUndefined();
    expect(numberFormatProblem('')).toMatch(/Enter a format/);
    expect(numberFormatProblem('yyyy-0001')).toMatch(/run of x/);
    expect(numberFormatProblem('TX-yyyy-xxxx')).toMatch(/only one run of x/);
    expect(numberFormatProblem('INC-xxxxxx')).toMatch(/needs the year/);
    expect(numberFormatProblem(`yyyy-${'x'.repeat(46)}`)).toMatch(/at most 50/);
  });

  it('maps a refusal under the request field or the setting key to its field', () => {
    const fieldFor = serverFieldFor(defaults, values);
    expect(fieldFor('Code')).toBe('code');
    expect(fieldFor('AgencyState')).toBe('state');
    expect(fieldFor('State')).toBe('state');
    expect(fieldFor('IncidentFormat')).toBe('incidentFormat');
    expect(fieldFor('Administrator.Email')).toBe('email');
    expect(fieldFor('Administrator.FirstName')).toBe('firstName');
    expect(fieldFor('Administrator.Roles')).toBe('roles');
    expect(fieldFor('SomethingElse')).toBeUndefined();
  });

  it('maps a refused role or unit to the row its entry was sent from', () => {
    const fieldFor = serverFieldFor(defaults, {
      ...values,
      // Two of the four roles are sent, and the second and fourth unit.
      agencyRoles: rolesWith({ Officer: { name: 'Deputy' }, RecordsClerk: { retired: true } }),
      units: [
        { name: ' ', code: '' },
        { name: 'Patrol', code: '' },
        { name: '', code: '' },
        { name: 'K9', code: 'K' },
      ],
    });
    expect(fieldFor('Roles[0].Name')).toBe('agencyRoles.1.name');
    expect(fieldFor('Roles[1].Retire')).toBe('agencyRoles.3.retired');
    expect(fieldFor('Roles[1].Role')).toBe('agencyRoles.3.retired');
    expect(fieldFor('Units[0].Name')).toBe('units.1.name');
    expect(fieldFor('Units[1].Code')).toBe('units.3.code');
    // Of the whole list, or of an entry nothing sent: said above the form, never put on the agency's own name or code.
    expect(fieldFor('Units')).toBeUndefined();
    expect(fieldFor('Units[2].Code')).toBeUndefined();
    expect(fieldFor('Roles[2].Name')).toBeUndefined();
  });

  it('asks each field on one step, and sends the values trimmed', () => {
    expect(stepOf('code')).toBe(0);
    expect(stepOf('citationFormat')).toBe(1);
    expect(stepOf('agencyRoles')).toBe(2);
    expect(stepOf('units')).toBe(3);
    expect(stepOf('email')).toBe(4);
    const agency = {
      name: 'North Plano PD',
      code: 'npd',
      state: 'TX',
      timeZoneId: 'America/Chicago',
      timeDisplayFormat: '24h',
      incidentFormat: 'yyyy-xxxxxx',
      arrestFormat: 'AR-yyyy-xxxxxx',
      citationFormat: 'CT-yyyy-xxxxxx',
    };
    // Not asked for: what was typed about them before the box was cleared is not sent.
    expect(toSetUpRequest(values, defaults)).toStrictEqual(agency);
    expect(toSetUpRequest({ ...values, addAdministrator: true }, defaults)).toStrictEqual({
      ...agency,
      administrator: {
        firstName: 'Dana',
        lastName: 'Reyes',
        email: 'dana@example.gov',
        roles: ['Admin', 'RecordsClerk'],
      },
    });
  });

  it('sends the roles that were changed and the units that were typed, and nothing of the others', () => {
    const sent = (changes: Partial<SetupValues>) => {
      const { roles, units } = toSetUpRequest({ ...values, ...changes }, defaults);
      return { roles, units };
    };
    expect(sent({})).toStrictEqual({ roles: undefined, units: undefined });
    // Its own standard name is no name of the agency's, and a role left out is asked no name.
    expect(
      sent({
        agencyRoles: rolesWith({
          Admin: { name: ' Office manager ' },
          Officer: { name: ' Patrol officer ' },
          Dispatcher: { name: 'Telecommunicator', retired: true },
        }),
        units: [
          { name: ' Patrol ', code: ' ' },
          { name: '', code: ' ' },
          { name: 'Narcotics', code: ' NAR ' },
        ],
      }),
    ).toStrictEqual({
      roles: [
        { role: 'Admin', name: 'Office manager', retire: false },
        { role: 'Dispatcher', retire: true },
      ],
      units: [{ name: 'Patrol' }, { name: 'Narcotics', code: 'NAR' }],
    });
  });

  it('reads a unit with its code, unless the code only says the name again', () => {
    expect(unitText({ name: ' Patrol ', code: ' PAT ' })).toBe('Patrol (PAT)');
    expect(unitText({ name: 'Patrol', code: ' ' })).toBe('Patrol');
    expect(unitText({ name: 'Patrol Follow-up', code: 'PatrolFollowUp' })).toBe('Patrol Follow-up');
  });

  it('checks the names and codes typed for roles and units', () => {
    const wrong = (changes: Partial<SetupValues>) =>
      setupSchema.safeParse({ ...values, ...changes }).error?.issues.map((i) => `${i.path.join('.')}: ${i.message}`) ??
      [];
    expect(
      wrong({ agencyRoles: rolesWith({ Officer: { name: 'patrol OFFICER' }, Dispatcher: { name: 'X' } }) }),
    ).toEqual(['agencyRoles.2.name: A role’s name is 2 to 60 characters.']);
    expect(
      wrong({ agencyRoles: rolesWith({ Officer: { name: 'Deputy' }, RecordsClerk: { name: 'deputy ' } }) }),
    ).toEqual(['agencyRoles.3.name: Another role is called “deputy”. Choose another name.']);
    // Another standard role's name or key, also where the agency starts without that role or renamed it.
    expect(
      wrong({
        agencyRoles: rolesWith({
          Officer: { name: 'dispatcher' },
          Dispatcher: { name: 'Officer' },
          RecordsClerk: { retired: true, name: 'X' },
        }),
      }),
    ).toEqual([
      'agencyRoles.1.name: “dispatcher” is the name of another standard role. Choose another name.',
      'agencyRoles.2.name: “Officer” is the name of another standard role. Choose another name.',
    ]);
    expect(
      wrong({
        units: [
          { name: 'Patrol', code: 'P' },
          { name: ' ', code: '' },
          { name: 'patrol', code: 'p' },
          { name: '', code: 'K9' },
          { name: 'a'.repeat(101), code: 'b'.repeat(41) },
        ],
      }),
    ).toEqual([
      'units.2.name: There is already a unit called patrol in the list.',
      'units.2.code: Another unit in the list has the code p.',
      'units.3.name: Give the unit a name.',
      'units.4.name: A unit’s name is at most 100 characters.',
      'units.4.code: A unit’s code is at most 40 characters.',
    ]);
  });

  it("checks the first administrator only when their account is asked for, beside the agency's own fields", () => {
    const wrong = (changes: Partial<SetupValues>) =>
      setupSchema.safeParse({ ...values, ...changes }).error?.issues.map((i) => `${i.path.join('.')}: ${i.message}`) ??
      [];
    expect(wrong({ firstName: '', lastName: '', email: 'nobody' })).toEqual([]);
    expect(wrong({ addAdministrator: true })).toEqual([]);
    expect(wrong({ addAdministrator: true, firstName: ' ', lastName: '', email: '' })).toEqual([
      'firstName: Enter the first name.',
      'lastName: Enter the last name.',
      'email: Enter the e-mail address.',
    ]);
    expect(
      wrong({
        addAdministrator: true,
        firstName: 'a'.repeat(101),
        lastName: 'b'.repeat(101),
        email: 'nobody',
        name: '',
      }),
    ).toEqual([
      'name: Give the agency a name.',
      'firstName: The first name can be at most 100 characters.',
      'lastName: The last name can be at most 100 characters.',
      'email: Enter a valid e-mail address.',
    ]);
  });

  it('drops from what is left to add what the agency starts with', () => {
    const left = (administrator: 'none' | 'made' | 'notCreated', units = 0) =>
      stillToAdd(defaults, { administrator, units });
    expect(left('none')).toEqual(['The first administrator.', 'Its units.', 'Its rosters.']);
    expect(left('none', 1)).toEqual(['The first administrator.', 'Its rosters.']);
    expect(left('made')).toEqual(['Its units.', 'Its rosters.']);
    // Where it could not, the server's message says what to do, which may not be to add them.
    expect(left('notCreated')).toEqual([
      'The agency’s first administrator: see the message above.',
      'Its units.',
      'Its rosters.',
    ]);
  });

  it('offers the first administrator the roles the agency starts with, by its names for them', () => {
    const { agencyRoles } = initialValues(defaults);
    expect(administratorRoleNames(defaults, { agencyRoles, roles: [] })).toBe('Administrator');
    expect(administratorRoleNames(defaults, { agencyRoles, roles: ['RecordsClerk'] })).toBe(
      'Administrator, Records Clerk',
    );

    const changed = rolesWith({
      Admin: { name: 'Office manager' },
      Officer: { name: 'Deputy' },
      RecordsClerk: { retired: true },
    });
    expect(otherAdministratorRoles(defaults, changed)).toEqual([
      { role: 'Officer', name: 'Deputy' },
      { role: 'Dispatcher', name: 'Dispatcher' },
    ]);
    // One ticked before it was left out is neither shown nor sent.
    const given = { agencyRoles: changed, roles: ['RecordsClerk', 'Officer'] };
    expect(administratorRoleNames(defaults, given)).toBe('Office manager, Deputy');
    expect(toSetUpRequest({ ...values, ...given, addAdministrator: true }, defaults).administrator?.roles).toEqual([
      'Admin',
      'Officer',
    ]);
  });

  it("drops the setting's title from a refusal that opens with it", () => {
    expect(withoutTitle('Time zone must be an IANA time zone.', 'Time zone')).toBe('It must be an IANA time zone.');
    expect(withoutTitle('Incident number format: a format needs the year.', 'Incident number format')).toBe(
      'A format needs the year.',
    );
    expect(withoutTitle('Another agency uses NPD.', 'Agency code')).toBe('Another agency uses NPD.');
  });
});

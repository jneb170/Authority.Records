import {
  administratorRoleNames,
  numberFormatProblem,
  previewNumber,
  serverFieldFor,
  setupSchema,
  stepOf,
  stillToAdd,
  toSetUpRequest,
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
  stillToAdd: ['The first administrator.', 'Its rosters.'],
  administratorStillToAdd: 'The first administrator.',
  administratorRoles: [
    { name: 'Admin', displayName: 'Administrator' },
    { name: 'RecordsClerk', displayName: 'Records Clerk' },
  ],
} as unknown as SetupDefaults;

const values: SetupValues = {
  name: ' North Plano PD ',
  code: ' npd ',
  state: 'TX',
  timeZoneId: ' America/Chicago ',
  timeDisplayFormat: '24h',
  incidentFormat: 'yyyy-xxxxxx ',
  arrestFormat: 'AR-yyyy-xxxxxx',
  citationFormat: 'CT-yyyy-xxxxxx',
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
    const fieldFor = serverFieldFor(defaults);
    expect(fieldFor('code')).toBe('code');
    expect(fieldFor('agencystate')).toBe('state');
    expect(fieldFor('state')).toBe('state');
    expect(fieldFor('incidentformat')).toBe('incidentFormat');
    expect(fieldFor('email')).toBe('email');
    expect(fieldFor('firstname')).toBe('firstName');
    expect(fieldFor('roles')).toBe('roles');
    expect(fieldFor('somethingelse')).toBeUndefined();
  });

  it('asks each field on one step, and sends the values trimmed', () => {
    expect(stepOf('code')).toBe(0);
    expect(stepOf('citationFormat')).toBe(1);
    expect(stepOf('email')).toBe(2);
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
    expect(toSetUpRequest(values)).toStrictEqual(agency);
    expect(toSetUpRequest({ ...values, addAdministrator: true })).toStrictEqual({
      ...agency,
      administrator: {
        firstName: 'Dana',
        lastName: 'Reyes',
        email: 'dana@example.gov',
        roles: ['Admin', 'RecordsClerk'],
      },
    });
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

  it('drops the first administrator from what is left to add only when their account is made', () => {
    expect(stillToAdd(defaults, 'none')).toEqual(['The first administrator.', 'Its rosters.']);
    expect(stillToAdd(defaults, 'made')).toEqual(['Its rosters.']);
    // Where it could not, the server's message says what to do, which may not be to add them.
    expect(stillToAdd(defaults, 'notCreated')).toEqual([
      'The agency’s first administrator: see the message above.',
      'Its rosters.',
    ]);
    expect(administratorRoleNames(defaults, [])).toBe('Administrator');
    expect(administratorRoleNames(defaults, ['RecordsClerk'])).toBe('Administrator, Records Clerk');
  });

  it("drops the setting's title from a refusal that opens with it", () => {
    expect(withoutTitle('Time zone must be an IANA time zone.', 'Time zone')).toBe('It must be an IANA time zone.');
    expect(withoutTitle('Incident number format: a format needs the year.', 'Incident number format')).toBe(
      'A format needs the year.',
    );
    expect(withoutTitle('Another agency uses NPD.', 'Agency code')).toBe('Another agency uses NPD.');
  });
});

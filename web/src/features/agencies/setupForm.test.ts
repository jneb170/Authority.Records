import { numberFormatProblem, previewNumber, serverFieldFor, stepOf, toSetUpRequest, withoutTitle } from './setupForm';
import type { SetupDefaults } from './api';

const defaults = {
  fields: [
    { field: 'state', key: 'AgencyState' },
    { field: 'timeZoneId', key: 'TimeZoneId' },
    { field: 'incidentFormat', key: 'IncidentFormat' },
  ],
  applies: [],
  stillToAdd: [],
} as unknown as SetupDefaults;

describe('the setup form', () => {
  it('previews the first number of the year as the server writes it', () => {
    const at = new Date(Date.UTC(2026, 2, 7));
    expect(previewNumber('yyyy-xxxxxx', at)).toBe('2026-000001');
    expect(previewNumber('INC-yy-mmdd-xxx', at)).toBe('INC-26-0307-001');
    expect(previewNumber('AR-yyyy-X', at)).toBe('AR-2026-1');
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
    expect(fieldFor('somethingelse')).toBeUndefined();
  });

  it('asks each field on one step, and sends the values trimmed', () => {
    expect(stepOf('code')).toBe(0);
    expect(stepOf('citationFormat')).toBe(1);
    expect(
      toSetUpRequest({
        name: ' North Plano PD ',
        code: ' npd ',
        state: 'TX',
        timeZoneId: ' America/Chicago ',
        timeDisplayFormat: '24h',
        incidentFormat: 'yyyy-xxxxxx ',
        arrestFormat: 'AR-yyyy-xxxxxx',
        citationFormat: 'CT-yyyy-xxxxxx',
      }),
    ).toEqual({
      name: 'North Plano PD',
      code: 'npd',
      state: 'TX',
      timeZoneId: 'America/Chicago',
      timeDisplayFormat: '24h',
      incidentFormat: 'yyyy-xxxxxx',
      arrestFormat: 'AR-yyyy-xxxxxx',
      citationFormat: 'CT-yyyy-xxxxxx',
    });
  });

  it("drops the setting's title from a refusal that opens with it", () => {
    expect(withoutTitle('Time zone must be an IANA time zone.', 'Time zone')).toBe('It must be an IANA time zone.');
    expect(withoutTitle('Incident number format: a format needs the year.', 'Incident number format')).toBe(
      'A format needs the year.',
    );
    expect(withoutTitle('Another agency uses NPD.', 'Agency code')).toBe('Another agency uses NPD.');
  });
});

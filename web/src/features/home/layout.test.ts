// A person's home page by their job: the standard roles' pages, a role the agency made, several roles, and the settings over them.
import type { MySettings } from '../../api/mySettings';
import { automaticLayout, byWhatTheyMayDo, homeLayout, otherAreas, standardRoles } from './layout';

const can = (held: string[]) => (p: string) => held.includes(p);
const nothing = can([]);
const mine = (values: Record<string, string>) =>
  ({ settings: Object.entries(values).map(([key, value]) => ({ key, value })) }) as unknown as MySettings;

// What the standard patrol supervisor holds for coverage, beside what makes review their job.
const sergeant = can([
  'incident.read',
  'incident.write',
  'incident.approve',
  'arrest.approve',
  'nibrs.report',
  'name.merge',
  'release.read',
  'interface.review',
]);

describe('the page of a standard role', () => {
  it('is the role’s, whatever its permissions would open', () => {
    // The records unit's queues are not a sergeant's job, though the role may open them.
    expect(automaticLayout(['Supervisor'], sergeant)).toEqual({
      areas: ['review'],
      newButtons: 'lower',
      numbers: 'brief',
    });
    expect(automaticLayout(['Officer'], sergeant)).toEqual({ areas: [], newButtons: 'first', numbers: 'none' });
    expect(automaticLayout(['Records'], nothing)).toEqual({ areas: ['records'], newButtons: 'none', numbers: 'none' });
    expect(automaticLayout(['Command'], sergeant)).toEqual({ areas: [], newButtons: 'none', numbers: 'full' });
  });

  it('knows every role the product ships', () => {
    // RoleNames (Modules.Records.Domain): a new standard role needs a page here, or it is treated as one an agency made.
    expect(Object.keys(standardRoles).sort()).toEqual(
      [
        'Admin',
        'Analyst',
        'Auditor',
        'Command',
        'CustodianOfRecords',
        'Dispatcher',
        'EvidenceTechnician',
        'InternalAffairs',
        'InvestigationsSupervisor',
        'Investigator',
        'Officer',
        'Records',
        'RecordsManagementOfficer',
        'RecordsSupervisor',
        'Super',
        'Supervisor',
      ].sort(),
    );
  });

  it('adds the pages of several roles together', () => {
    // The demo's supervisor: patrol and investigations.
    expect(automaticLayout(['Supervisor', 'InvestigationsSupervisor'], sergeant)).toEqual({
      areas: ['review', 'cases'],
      newButtons: 'lower',
      numbers: 'brief',
    });
    // An officer who is also the records clerk: the queues lead, so the buttons stand under them.
    expect(automaticLayout(['Officer', 'Records'], nothing)).toEqual({
      areas: ['records'],
      newButtons: 'lower',
      numbers: 'none',
    });
    expect(automaticLayout(['Records', 'Command'], nothing).numbers).toBe('full');
  });
});

describe('the page of a role the agency made', () => {
  it('shows the kinds of work the person may act in, not only read', () => {
    expect(byWhatTheyMayDo(can(['nibrs.report', 'name.merge', 'release.read', 'interface.review'])).areas).toEqual([]);
    expect(byWhatTheyMayDo(can(['incident.approve'])).areas).toEqual(['review']);
    expect(byWhatTheyMayDo(can(['case.supervise'])).areas).toEqual(['cases']);
    expect(byWhatTheyMayDo(can(['nibrs.submit'])).areas).toEqual(['records']);
    expect(byWhatTheyMayDo(can(['release.prepare'])).areas).toEqual(['records']);
    expect(byWhatTheyMayDo(can(['incident.records-check'])).areas).toEqual(['records']);
  });

  it('places the buttons and the numbers by what the person does', () => {
    expect(byWhatTheyMayDo(can(['incident.write']))).toEqual({ areas: [], newButtons: 'first', numbers: 'none' });
    expect(byWhatTheyMayDo(can(['incident.write', 'incident.approve']))).toEqual({
      areas: ['review'],
      newButtons: 'lower',
      numbers: 'brief',
    });
    expect(byWhatTheyMayDo(can(['incident.write', 'nibrs.submit'])).newButtons).toBe('none');
    // Somebody who writes nothing and works no queue reads the numbers.
    expect(byWhatTheyMayDo(nothing)).toEqual({ areas: [], newButtons: 'none', numbers: 'full' });
  });

  it('brings beside a standard role only the work that role does not account for', () => {
    // The administrator may approve and supervise already: a narrow extra role does not fill their page with it.
    const admin = can(['incident.write', 'incident.approve', 'case.supervise']);
    expect(automaticLayout(['Admin', 'custom-4f2a'], admin)).toEqual(standardRoles.Admin);
    // Nor does it give a detective the New buttons, or the evidence room the agency's numbers.
    expect(automaticLayout(['Investigator', 'custom-4f2a'], can(['incident.write']))).toEqual(
      standardRoles.Investigator,
    );
    expect(automaticLayout(['EvidenceTechnician', 'custom-4f2a'], nothing)).toEqual(standardRoles.EvidenceTechnician);
  });

  it('speaks for an unknown role beside a standard one, and for somebody with no role', () => {
    expect(automaticLayout(['Officer', 'custom-4f2a'], can(['incident.write', 'nibrs.submit'])).areas).toEqual([
      'records',
    ]);
    expect(automaticLayout([], can(['incident.approve'])).areas).toEqual(['review']);
    // A standard role alone is not second-guessed by its permissions.
    expect(automaticLayout(['Officer'], can(['incident.approve'])).areas).toEqual([]);
  });
});

describe('what the agency, a role or the person chose', () => {
  it('stands over the automatic page, one setting at a time', () => {
    const chosen = homeLayout(
      ['Supervisor'],
      sergeant,
      mine({ HomeRecordsWork: 'Shown', HomeReviewWork: 'Automatic', HomeNewButtons: 'Hidden', HomeNumbers: 'Full' }),
    );
    expect(chosen).toEqual({ areas: ['review', 'records'], newButtons: 'none', numbers: 'full' });
    expect(homeLayout(['Supervisor'], sergeant, mine({ HomeReviewWork: 'Hidden' })).areas).toEqual([]);
    // An officer given the records queues finds the buttons under them, unless a setting says where they stand.
    expect(homeLayout(['Officer'], sergeant, mine({ HomeRecordsWork: 'Shown' })).newButtons).toBe('lower');
    expect(
      homeLayout(['Officer'], sergeant, mine({ HomeRecordsWork: 'Shown', HomeNewButtons: 'First' })).newButtons,
    ).toBe('first');
    expect(homeLayout(['Officer'], sergeant, mine({ HomeNewButtons: 'Lower', HomeNumbers: 'Brief' }))).toEqual({
      areas: [],
      newButtons: 'lower',
      numbers: 'brief',
    });
  });

  it('leaves the page of somebody who may open none of that work as it is', () => {
    // An agency that shows every kind of work to everyone: an officer's page keeps its shape.
    const all = mine({ HomeReviewWork: 'Shown', HomeCaseQueues: 'Shown', HomeRecordsWork: 'Shown' });
    expect(homeLayout(['Officer'], can(['incident.read', 'incident.write']), all)).toEqual(standardRoles.Officer);
  });

  it('is the automatic page while the settings are not read, or hold a value this version does not know', () => {
    const automatic = automaticLayout(['Supervisor'], sergeant);
    expect(homeLayout(['Supervisor'], sergeant, undefined)).toEqual(automatic);
    expect(homeLayout(['Supervisor'], sergeant, mine({}))).toEqual(automatic);
    expect(homeLayout(['Supervisor'], sergeant, mine({ HomeNumbers: 'Everything', HomeNewButtons: '' }))).toEqual(
      automatic,
    );
  });
});

describe('the other work a person may do', () => {
  it('is every kind their page leaves out that a permission opens', () => {
    const page = automaticLayout(['Supervisor'], sergeant);
    expect(otherAreas(page, sergeant)).toEqual(['records']);
    expect(otherAreas({ ...page, areas: ['review', 'records'] }, sergeant)).toEqual([]);
    expect(otherAreas(automaticLayout(['Officer'], nothing), nothing)).toEqual([]);
    expect(otherAreas(automaticLayout(['Admin'], sergeant), can(['incident.approve', 'case.supervise']))).toEqual([
      'review',
      'cases',
    ]);
  });
});

import { issueTargets } from './issueTargets';

// The codes CitationIssueRequirements gives its problems and warnings (Modules.Records.Domain/Common): the legal elements,
// the elements an agency may add, and the two appearance checks.
const legal = [
  'DefendantName',
  'DefendantAddress',
  'Offense',
  'OffenseDateTime',
  'OffenseLocation',
  'Officer',
  'Court',
  'CourtAddress',
  'AppearanceDateTime',
];
const optional = [
  'ViolationStatute',
  'OfficerIdentifier',
  'OfficerUnit',
  'DefendantDateOfBirth',
  'DefendantRaceOrEthnicity',
  'DriversLicense',
  'VehiclePlate',
  'DefendantSignature',
];
const checks = ['AppearanceTooSoon', 'AppearanceUnderStateFloor'];

describe('where the issue checklist items are supplied', () => {
  it.each([...legal, ...optional, ...checks])('%s links to a field and falls back to its card', (code) => {
    const ids = issueTargets(code);
    expect(ids.length).toBeGreaterThanOrEqual(2);
    // The last is always a card heading, which exists whether or not the citation is being edited.
    expect(ids.at(-1)).toMatch(/^citation-[a-z]+-title$/);
  });

  it('links nothing for a code it does not know', () => {
    expect(issueTargets('NewElement')).toEqual([]);
  });
});

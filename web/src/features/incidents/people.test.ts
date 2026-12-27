// What the People section offers follows the server's rules (ReportPersonRules, the review freeze), and the row's
// checks say what the server's validator would.
import type { CurrentUser } from '../../auth/session';
import type { IncidentReview } from './api';
import {
  ageText,
  describeBody,
  hasOpenAmendment,
  peopleRules,
  personRowFieldFor,
  personRowIssues,
  personRowValues,
  takesEstimatedAge,
  toUpdateRequest,
  type ReportPerson,
  type ReportPersonSnapshot,
} from './people';

const user = (...permissions: string[]) => ({ userId: 'me', permissions, roles: [] }) as unknown as CurrentUser;
const writer = user('records.read', 'records.write', 'name.read', 'picklist.read');
const report = (
  over: Partial<{ status: string; isDeleted: boolean; isVoided: boolean; reviewStatus: string }> = {},
) => ({
  status: 'Open',
  isDeleted: false,
  isVoided: false,
  reviewStatus: 'NotSubmitted',
  ...over,
});
const plain = { amendmentOpen: false, canModify: true };

describe('peopleRules', () => {
  it('offers every change on a draft or open report to a writer who reads names and picklists', () => {
    for (const status of ['Draft', 'Open'])
      expect(peopleRules(report({ status }), writer, plain)).toEqual({
        canAdd: true,
        takesRecent: false,
        canEdit: true,
        canChooseRole: true,
        canRefresh: true,
        canRemove: true,
        reason: undefined,
      });
  });

  it('offers nothing without records.write, and says nothing about it', () => {
    expect(peopleRules(report(), user('records.read', 'name.read', 'picklist.read'), plain)).toMatchObject({
      canAdd: false,
      canEdit: false,
      canRemove: false,
      reason: undefined,
    });
  });

  it('keeps a closed report’s copies: people change, but no copy is refreshed', () => {
    expect(peopleRules(report({ status: 'Closed' }), writer, plain)).toMatchObject({
      canAdd: true,
      canEdit: true,
      canRefresh: false,
      canRemove: true,
    });
  });

  it('takes no change on a voided, archived, deleted or pending report, and says why', () => {
    const cases: [ReturnType<typeof report>, RegExp][] = [
      [report({ isVoided: true, status: 'Voided' }), /voided/],
      [report({ status: 'Archived' }), /archived/],
      [report({ isDeleted: true }), /deleted/],
      [report({ reviewStatus: 'Pending' }), /waiting for review/],
    ];
    for (const [incident, why] of cases) {
      const rules = peopleRules(incident, writer, plain);
      expect([rules.canAdd, rules.canEdit, rules.canRefresh, rules.canRemove]).toEqual([false, false, false, false]);
      expect(rules.reason).toMatch(why);
    }
  });

  it('changes an approved report only under the user’s open amendment', () => {
    const approved = report({ reviewStatus: 'Approved' });
    expect(peopleRules(approved, writer, plain)).toMatchObject({ canAdd: false, canEdit: false, canRemove: false });
    expect(peopleRules(approved, writer, plain).reason).toMatch(/press Modify and say why/);
    expect(peopleRules(approved, writer, { amendmentOpen: false, canModify: false }).reason).toBe(
      'This report is approved, so its people cannot change.',
    );
    expect(peopleRules(approved, writer, { amendmentOpen: true, canModify: true })).toMatchObject({
      canAdd: true,
      canEdit: true,
      canRemove: true,
    });
    // An amended report is back in review and is changed as a reopened one is.
    expect(peopleRules(report({ reviewStatus: 'Amended' }), writer, plain).canEdit).toBe(true);
  });

  it('takes a person from the Recent panel only for a user who finds one without it: a victim whose name is kept from them is there', () => {
    const takes = (...more: string[]) =>
      peopleRules(report(), user('records.write', 'name.read', 'picklist.read', ...more), plain);
    expect(takes()).toMatchObject({ canAdd: true, takesRecent: false });
    expect(takes('name.write').takesRecent).toBe(true);
    expect(takes('records.pseudonym').takesRecent).toBe(true);
    expect(peopleRules(report(), user('records.write', 'name.write', 'picklist.read'), plain).takesRecent).toBe(false);
    expect(
      peopleRules(
        report({ status: 'Archived' }),
        user(...['records.write', 'name.read', 'name.write', 'picklist.read']),
        plain,
      ).takesRecent,
    ).toBe(false);
  });

  it('adds and refreshes only for a reader of names, and chooses a role only with picklist.read', () => {
    const noNames = peopleRules(report(), user('records.write', 'picklist.read'), plain);
    expect(noNames).toMatchObject({ canAdd: false, canRefresh: false, canEdit: true, canRemove: true });
    expect(noNames.reason).toMatch(/cannot read the name index/);
    const noPicklists = peopleRules(report(), user('records.write', 'name.read'), plain);
    expect(noPicklists).toMatchObject({ canAdd: false, canChooseRole: false, canEdit: true, canRefresh: true });
    expect(noPicklists.reason).toMatch(/picklists/);
  });
});

describe('hasOpenAmendment', () => {
  const review = (amendments: { isOpen: boolean; userId: string }[]) => ({ amendments }) as unknown as IncidentReview;
  it('is this user’s open amendment only', () => {
    expect(hasOpenAmendment(review([{ isOpen: true, userId: 'me' }]), writer)).toBe(true);
    expect(hasOpenAmendment(review([{ isOpen: false, userId: 'me' }]), writer)).toBe(false);
    expect(hasOpenAmendment(review([{ isOpen: true, userId: 'someone else' }]), writer)).toBe(false);
    expect(hasOpenAmendment(undefined, writer)).toBe(false);
  });
});

const snapshot = (over: Partial<ReportPersonSnapshot> = {}) =>
  ({ nameType: 'Person', dateOfBirth: null, displayName: 'Doe, John', ...over }) as ReportPersonSnapshot;
const person = (over: Partial<ReportPerson> = {}) =>
  ({
    involvementId: 'inv-1',
    roleId: 'role-victim',
    roleLabel: 'Victim',
    sequenceNumber: 1,
    statementTaken: null,
    estimatedAgeLow: null,
    estimatedAgeHigh: null,
    descriptionAtTime: null,
    ageAtTime: null,
    snapshot: snapshot(),
    ...over,
  }) as ReportPerson;

describe('the person on the report', () => {
  it('shows the date of birth with the age on the report’s date, or the estimate', () => {
    expect(ageText(person({ snapshot: snapshot({ dateOfBirth: '1990-11-20T00:00:00' }), ageAtTime: 36 }))).toBe(
      'Nov 20, 1990 (36)',
    );
    expect(ageText(person({ estimatedAgeLow: 30, estimatedAgeHigh: 35 }))).toBe('About 30 to 35');
    expect(ageText(person({ estimatedAgeLow: 30, estimatedAgeHigh: 30 }))).toBe('About 30');
    expect(ageText(person())).toBe('—');
  });

  it('takes an estimated age only for someone without a date of birth, never a business', () => {
    expect(takesEstimatedAge(person())).toBe(true);
    expect(takesEstimatedAge(person({ snapshot: null }))).toBe(true);
    expect(takesEstimatedAge(person({ snapshot: snapshot({ dateOfBirth: '1990-01-01T00:00:00' }) }))).toBe(false);
    expect(takesEstimatedAge(person({ snapshot: snapshot({ nameType: 'Business' }) }))).toBe(false);
  });

  it('describes the body from the report’s copy', () => {
    expect(describeBody(snapshot({ heightInches: 70, weightLbs: 180, hairColor: 'Brown', eyeColor: 'Blue' }))).toBe(
      '5′10″, 180 lbs, Brown hair, Blue eyes',
    );
    expect(describeBody(snapshot())).toBe('—');
  });
});

describe('the person’s row', () => {
  const values = (over = {}) => ({ ...personRowValues(person()), ...over });

  it('starts from the row as saved', () => {
    expect(
      personRowValues(
        person({ statementTaken: true, estimatedAgeLow: 30, estimatedAgeHigh: 35, descriptionAtTime: 'Red hoodie' }),
      ),
    ).toEqual({ roleId: 'role-victim', statement: 'yes', ageLow: '30', ageHigh: '35', description: 'Red hoodie' });
  });

  it('says what the server’s validator says', () => {
    expect(personRowIssues(values({ roleId: '' }), true)).toEqual({ roleId: 'Role is required.' });
    expect(personRowIssues(values({ ageLow: '121' }), true).ageLow).toBe('An estimated age must be between 0 and 120.');
    expect(personRowIssues(values({ ageHigh: 'thirty' }), true).ageHigh).toBe(
      'An estimated age must be a whole number of years.',
    );
    expect(personRowIssues(values({ ageLow: '40', ageHigh: '30' }), true)).toEqual({
      ageLow: 'The lower estimated age cannot be above the higher one.',
    });
    expect(personRowIssues(values({ description: 'x'.repeat(2001) }), true).description).toMatch(/2000/);
    // Measured as stored: trimmed.
    expect(personRowIssues(values({ description: ` ${'x'.repeat(2000)} ` }), true)).toEqual({});
    // An age that may not be given is not checked, and not sent.
    expect(personRowIssues(values({ ageLow: 'abc' }), false)).toEqual({});
  });

  it('sends the whole row, an estimate only where one may be given', () => {
    expect(toUpdateRequest(values({ statement: 'no', ageLow: ' 30 ', ageHigh: '', description: '  ' }), true)).toEqual({
      roleId: 'role-victim',
      statementTaken: false,
      estimatedAgeLow: 30,
      estimatedAgeHigh: null,
      descriptionAtTime: null,
    });
    expect(toUpdateRequest(values({ ageLow: '30' }), false)).toMatchObject({
      statementTaken: null,
      estimatedAgeLow: null,
      estimatedAgeHigh: null,
    });
  });

  it('places the server’s field errors on the row’s fields', () => {
    expect(personRowFieldFor('EstimatedAgeLow')).toBe('ageLow');
    expect(personRowFieldFor('request.DescriptionAtTime')).toBe('description');
    expect(personRowFieldFor('roleId')).toBe('roleId');
    expect(personRowFieldFor('NameId')).toBeUndefined();
  });
});

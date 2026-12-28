// Which of the report's people a NIBRS victim or offender is offered from (usability item 6, "Add from people"), and in
// what order: only someone the server would link, each once, those in the entry's own role first.
import { describe, expect, it } from 'vitest';
import type { LinkedArrestee, ReportPerson, ReportPersons } from '../people';
import type { NibrsOffender, NibrsVictim } from './api';
import { reportPersonChoices } from './reportPeople';
import { emptyNibrs } from './testLists';

const person = (nameId: string, role: string, sequenceNumber: number, over: Partial<ReportPerson> = {}): ReportPerson =>
  ({
    involvementId: `inv-${nameId}-${role}`,
    nameId,
    nameRecordNumber: 100,
    nameRecordDeleted: false,
    roleId: `role-${role}`,
    roleValue: role,
    roleLabel: role,
    sequenceNumber,
    snapshot: { nameType: 'Person', displayName: `${nameId.toUpperCase()}, Pat` },
    nameWithheld: false,
    ...over,
  }) as ReportPerson;

const arrestee = (nameId: string | null, over: Partial<LinkedArrestee> = {}): LinkedArrestee =>
  ({
    recordType: 'Arrest',
    recordId: `arr-${nameId}`,
    recordNumber: 41,
    recordNum: '2026-000041',
    date: '2026-12-01T00:00:00Z',
    nameId,
    nameRecordNumber: 200,
    displayName: `${(nameId ?? 'withheld').toUpperCase()}, Lee`,
    nameType: 'Person',
    nameWithheld: false,
    ...over,
  }) as LinkedArrestee;

const persons = (people: ReportPerson[], arrestees: LinkedArrestee[] = []): ReportPersons => ({ people, arrestees });

const victim = (id: string, nameId: string | null): NibrsVictim =>
  ({ id, sequenceNumber: 1, sequenceLabel: '001', details: { victimType: 'I', nameId } }) as NibrsVictim;
const offender = (id: string, nameId: string | null): NibrsOffender =>
  ({ id, sequenceNumber: 1, sequenceLabel: '01', isUnknown: false, details: { nameId } }) as NibrsOffender;

const newEntry = { entryId: undefined, linkedNameId: null };

describe('reportPersonChoices', () => {
  it('offers nothing until the people are read', () => {
    expect(reportPersonChoices(undefined, emptyNibrs(), 'victim', newEntry)).toEqual([]);
  });

  it("puts a victim's own role first, then the others in the report's order", () => {
    const report = persons([person('w', 'Witness', 1), person('s', 'Suspect', 1), person('v', 'Victim', 1)]);
    expect(reportPersonChoices(report, emptyNibrs(), 'victim', newEntry)).toEqual([
      { nameId: 'v', label: 'V, Pat', detail: 'Victim 1' },
      { nameId: 'w', label: 'W, Pat', detail: 'Witness 1' },
      { nameId: 's', label: 'S, Pat', detail: 'Suspect 1' },
    ]);
  });

  it("puts suspects, arrestees and the linked arrests' and citations' people first for an offender", () => {
    const report = persons(
      [person('w', 'Witness', 1), person('a', 'Arrestee', 1), person('s', 'Suspect', 1)],
      [arrestee('c', { recordType: 'Citation', recordNum: null, recordNumber: 7 })],
    );
    expect(reportPersonChoices(report, emptyNibrs(), 'offender', newEntry)).toEqual([
      { nameId: 'a', label: 'A, Pat', detail: 'Arrestee 1' },
      { nameId: 's', label: 'S, Pat', detail: 'Suspect 1' },
      { nameId: 'c', label: 'C, Lee', detail: 'Cited, citation No. 7' },
      { nameId: 'w', label: 'W, Pat', detail: 'Witness 1' },
    ]);
  });

  it("offers a linked arrest's person to an offender only, never to a victim", () => {
    const report = persons([], [arrestee('x')]);
    expect(reportPersonChoices(report, emptyNibrs(), 'victim', newEntry)).toEqual([]);
    expect(reportPersonChoices(report, emptyNibrs(), 'offender', newEntry)).toEqual([
      { nameId: 'x', label: 'X, Lee', detail: 'Arrest 2026-000041' },
    ]);
  });

  it('names each person once, with all their entries, and says when a pseudonym is on file', () => {
    const report = persons(
      [person('w', 'Witness', 2), person('w', 'Victim', 1, { pseudonym: 'Jane Roe' })],
      [arrestee('w')],
    );
    expect(reportPersonChoices(report, emptyNibrs(), 'victim', newEntry)).toEqual([
      { nameId: 'w', label: 'W, Pat', detail: 'Witness 2, Victim 1, pseudonym on file' },
    ]);
    expect(reportPersonChoices(report, emptyNibrs(), 'offender', newEntry)).toEqual([
      { nameId: 'w', label: 'W, Pat', detail: 'Witness 2, Victim 1, Arrest 2026-000041, pseudonym on file' },
    ]);
  });

  it('leaves out whom the server would not link: a withheld name, a record not in the index, a business', () => {
    const report = persons(
      [
        person('00000000-0000-0000-0000-000000000000', 'Victim', 1, { nameWithheld: true }),
        person('gone', 'Victim', 2, { nameRecordDeleted: true }),
        person('shop', 'Victim', 3, {
          snapshot: { nameType: 'Business', displayName: 'Corner Shop' } as ReportPerson['snapshot'],
        }),
        person('ok', 'Victim', 4),
      ],
      [
        arrestee(null, { nameWithheld: true }),
        arrestee('hidden', { nameWithheld: true }),
        // The arrest's copy names someone whose record the user's index no longer finds (deleted, or hidden from them).
        arrestee('deleted', { nameNotInIndex: true }),
        // A citation to a business.
        arrestee('store', { recordType: 'Citation', nameType: 'Business' }),
      ],
    );
    expect(reportPersonChoices(report, emptyNibrs(), 'offender', newEntry).map((c) => c.nameId)).toEqual(['ok']);
  });

  it('leaves out an entry with no copy, whose name type is unknown (it may be a business)', () => {
    const report = persons([person('bare', 'Victim', 1, { snapshot: null, nameRecordNumber: 55 })]);
    expect(reportPersonChoices(report, emptyNibrs(), 'victim', newEntry)).toEqual([]);
  });

  it('leaves out whoever another entry of the same kind already links, and whoever this form links now', () => {
    const report = persons([person('a', 'Victim', 1), person('b', 'Victim', 2), person('c', 'Victim', 3)]);
    const nibrs = emptyNibrs({ victims: [victim('v-1', 'a'), victim('v-2', 'b')], offenders: [offender('o-1', 'c')] });
    // A new victim: a and b are victims already; c is an offender, and may be a victim too (mutual combat).
    expect(reportPersonChoices(report, nibrs, 'victim', newEntry).map((c) => c.nameId)).toEqual(['c']);
    // Victim v-2 being edited, b unlinked in the form: b is offered again.
    expect(
      reportPersonChoices(report, nibrs, 'victim', { entryId: 'v-2', linkedNameId: null }).map((c) => c.nameId),
    ).toEqual(['b', 'c']);
    // Victim v-2 being edited, still linked to b: b is the one linked, not a choice.
    expect(
      reportPersonChoices(report, nibrs, 'victim', { entryId: 'v-2', linkedNameId: 'b' }).map((c) => c.nameId),
    ).toEqual(['c']);
    // An offender: only c is taken.
    expect(reportPersonChoices(report, nibrs, 'offender', newEntry).map((c) => c.nameId)).toEqual(['a', 'b']);
  });

  it("offers the report's organizations instead for an organization victim, with their type, and no arrest's person", () => {
    const business = (nameId: string, role: string, seq: number, organizationType: string | null) =>
      person(nameId, role, seq, {
        snapshot: { nameType: 'Business', displayName: nameId.toUpperCase() } as ReportPerson['snapshot'],
        organizationType,
      });
    const report = persons(
      [
        person('p', 'Victim', 1),
        business('church', 'Witness', 1, 'Religious'),
        business('store', 'Victim', 2, 'Business'),
        business('taken', 'Victim', 3, null),
      ],
      [arrestee('x')],
    );
    const nibrs = emptyNibrs({
      victims: [{ ...victim('v-1', 'taken'), details: { victimType: 'B', nameId: 'taken' } }],
    });
    expect(reportPersonChoices(report, nibrs, 'victim', { ...newEntry, organizations: true })).toEqual([
      { nameId: 'store', label: 'STORE', detail: 'Victim 2', organizationType: 'Business' },
      { nameId: 'church', label: 'CHURCH', detail: 'Witness 1', organizationType: 'Religious' },
    ]);
    // A person victim is still offered only the report's persons.
    expect(reportPersonChoices(report, nibrs, 'victim', newEntry).map((c) => c.nameId)).toEqual(['p']);
  });
});

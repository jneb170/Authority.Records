import { describe, expect, it } from 'vitest';
import { ApiProblem } from '../../../api/problems';
import type { IncidentFormValues } from '../incidentForm';
import { emptyUnidentified } from '../unidentified';
import {
  answerNotTheSame,
  answeredReports,
  changedSince,
  changePerson,
  emptyPerson,
  holdsTyped,
  personErrors,
  refusedPart,
  startQuestions,
  takeRecordOnFile,
  toStartRequest,
  unidentifiedLabel,
  withoutPersonErrors,
  type EntryPage,
  type StagedPerson,
} from './startRequest';

const zone = 'America/Chicago';
const modes = { ambiguousLocalTime: 'Reject', nonexistentLocalTime: 'Reject' };

const values: IncidentFormValues = {
  incidentNum: '',
  cfsNum: '',
  localNum: '',
  description: 'Found a wallet',
  occurredOn: '2026-12-20T14:30',
  occurredOnChoice: undefined,
  occurredTo: '',
  occurredToChoice: undefined,
  reportedOn: '2026-12-21T09:00',
  reportedOnChoice: undefined,
  locationId: 'loc-1',
};

const onFile: StagedPerson = {
  ref: 'a',
  nameId: 'name-1',
  label: 'Doe, Jane',
  roleIds: ['role-w'],
  differentFromRefs: [],
};
const roe = { lastName: ' Roe ', firstName: 'Sam', middleName: '', dateOfBirth: '1990-04-02', phone: '' };
const typed: StagedPerson = {
  ref: 'b',
  label: 'Roe, Sam',
  fresh: roe,
  roleIds: ['role-r', 'role-w'],
  differentFromRefs: [],
};

const page = (with_: Partial<EntryPage> = {}): EntryPage => ({
  startKey: 'key-1',
  type: { id: 'type-1', putsChargeOn: false, charges: [] },
  keepsTypeCharge: true,
  callId: undefined,
  values,
  reportedOnTouched: false,
  people: [onFile, typed],
  charges: [],
  narrative: '',
  notTheSameReportAs: [],
  ...with_,
});

const charge = (id: string) => ({ id, name: 'Theft', statute: 'PC 31.03', level: null, outsidePattern: false });

describe('toStartRequest', () => {
  it('sends the page with its start key, its type and its place by id', () => {
    const body = toStartRequest(page(), zone, modes);
    expect(body).toMatchObject({
      startKey: 'key-1',
      entryTypeId: 'type-1',
      fromCallId: null,
      description: 'Found a wallet',
      place: { locationId: 'loc-1' },
      occurredOnTimeZoneId: zone,
      narrative: null,
      chargeIds: [],
      filledAnswers: [],
    });
    expect(body.occurredOn).toBe('2026-12-20T14:30:00-06:00');
  });

  it('gives the same body for the same page, so a second press is answered with the first report', () => {
    expect(JSON.stringify(toStartRequest(page(), zone, modes))).toBe(
      JSON.stringify(toStartRequest(page(), zone, modes)),
    );
  });

  it('leaves Reported on to the server until the officer changes it', () => {
    expect(toStartRequest(page(), zone, modes).reportedOn).toBeNull();
    expect(toStartRequest(page({ reportedOnTouched: true }), zone, modes).reportedOn).toBe('2026-12-21T09:00:00-06:00');
  });

  it('names a person on file by the record and a new one by what was typed, each under the page’s key', () => {
    const [first, second] = toStartRequest(page(), zone, modes).people ?? [];
    expect(first).toEqual({ ref: 'a', nameId: 'name-1', roles: [{ roleId: 'role-w' }], differentFromRefs: [] });
    expect(second).toMatchObject({
      ref: 'b',
      new: {
        nameType: 'Person',
        lastOrBusinessName: 'Roe',
        firstName: 'Sam',
        middleName: null,
        dateOfBirth: '1990-04-02',
      },
      roles: [{ roleId: 'role-r' }, { roleId: 'role-w' }],
    });
    expect(second).not.toHaveProperty('nameId');
  });

  it('puts the type’s charge on only where the list says so, and lists it as an answer nobody chose', () => {
    const listsOne = { id: 'type-1', putsChargeOn: false, charges: [charge('c-1')] };
    expect(toStartRequest(page({ type: listsOne }), zone, modes)).toMatchObject({ chargeIds: [], filledAnswers: [] });

    const putsOn = { ...listsOne, putsChargeOn: true };
    expect(toStartRequest(page({ type: putsOn, charges: [{ id: 'c-2' }] }), zone, modes)).toMatchObject({
      chargeIds: ['c-1', 'c-2'],
      filledAnswers: [{ answer: 'charge', chargeId: 'c-1', kind: 'FromType' }],
    });
  });

  it('stops listing the type’s charge once the officer took it off, or added it themselves', () => {
    const putsOn = { id: 'type-1', putsChargeOn: true, charges: [charge('c-1')] };
    expect(toStartRequest(page({ type: putsOn, keepsTypeCharge: false }), zone, modes)).toMatchObject({
      chargeIds: [],
      filledAnswers: [],
    });
    expect(
      toStartRequest(page({ type: putsOn, keepsTypeCharge: false, charges: [{ id: 'c-1' }] }), zone, modes),
    ).toMatchObject({ chargeIds: ['c-1'], filledAnswers: [] });
  });

  it('without the type sends a blank report, with the charge still on and nothing listed as filled in', () => {
    const withCharge = page({ type: { ...page().type, putsChargeOn: true, charges: [{ id: 'c-1' }] as never } });
    const body = toStartRequest({ ...withCharge, withoutType: true }, zone, modes);
    expect(toStartRequest(withCharge, zone, modes).filledAnswers).toHaveLength(1);
    expect([body.entryTypeId, body.chargeIds, body.filledAnswers]).toEqual([null, ['c-1'], []]);
  });

  it('sends a narrative only when something is typed', () => {
    expect(toStartRequest(page({ narrative: '   ' }), zone, modes).narrative).toBeNull();
    expect(toStartRequest(page({ narrative: 'I spoke to Jane.' }), zone, modes).narrative).toEqual({
      title: 'Narrative',
      content: 'I spoke to Jane.',
      kindId: null,
    });
    expect(
      toStartRequest(page({ narrative: 'Asked and answered.', narrativeKindId: 'kind-1' }), zone, modes).narrative,
    ).toMatchObject({ kindId: 'kind-1' });
  });

  it('describes somebody not identified on a name record marked so, and their age and description on each role', () => {
    const seen: StagedPerson = {
      ref: 'u',
      label: 'Unidentified person',
      unidentified: { ...emptyUnidentified, height: '510', ageLow: '20', ageHigh: '30', description: ' Red hoodie ' },
      roleIds: ['role-s'],
      differentFromRefs: [],
    };
    expect(toStartRequest(page({ people: [seen] }), zone, modes).people).toEqual([
      {
        ref: 'u',
        new: expect.objectContaining({
          nameType: 'Person',
          isUnidentified: true,
          lastOrBusinessName: 'Unknown',
          heightInches: 70,
        }) as unknown,
        roles: [
          {
            roleId: 'role-s',
            statementTaken: null,
            estimatedAgeLow: 20,
            estimatedAgeHigh: 30,
            descriptionAtTime: 'Red hoodie',
          },
        ],
        differentFromRefs: [],
      },
    ]);
    // Nothing described: the role alone, as for anybody else.
    const nothing = { ...seen, unidentified: emptyUnidentified };
    expect(toStartRequest(page({ people: [nothing] }), zone, modes).people?.[0]?.roles).toEqual([{ roleId: 'role-s' }]);
  });

  it('carries the answers to the questions', () => {
    const answered = answerNotTheSame(
      [onFile, typed],
      {
        ref: 'b',
        problem: { matches: [], blocked: false, reasonRequired: true, reasonMissing: false },
        sameAs: [{ ref: 'c', action: 1 }],
      },
      { reviewedMatchNameIds: ['name-9'], notDuplicateReason: 'Different date of birth' },
    );
    const body = toStartRequest(page({ people: answered, notTheSameReportAs: ['inc-7'] }), zone, modes);
    expect(body.people?.[1]).toMatchObject({
      differentFromRefs: ['c'],
      new: { reviewedMatchNameIds: ['name-9'], notDuplicateReason: 'Different date of birth' },
    });
    expect(body.notTheSameReportAs).toEqual(['inc-7']);
  });

  it('“Use this one” sends the record in place of what was typed, under the same key and roles', () => {
    const used = takeRecordOnFile([onFile, typed], 'b', { id: 'name-9', label: 'Roe, Samuel', recordNumber: 41 });
    expect(toStartRequest(page({ people: used }), zone, modes).people?.[1]).toEqual({
      ref: 'b',
      nameId: 'name-9',
      roles: [{ roleId: 'role-r' }, { roleId: 'role-w' }],
      differentFromRefs: [],
    });
  });
});

describe('a person typed in', () => {
  it('holds the save once anything is typed, and while an entry of the list is open to change', () => {
    expect(holdsTyped(undefined)).toBe(false);
    expect(holdsTyped({ kind: 'person', values: emptyPerson })).toBe(false);
    expect(holdsTyped({ kind: 'person', values: { ...emptyPerson, phone: '972' } })).toBe(true);
    expect(holdsTyped({ kind: 'unidentified', values: emptyUnidentified })).toBe(false);
    expect(holdsTyped({ kind: 'unidentified', values: { ...emptyUnidentified, ageLow: '20' } })).toBe(true);
    expect(holdsTyped({ kind: 'person', ref: 'b', values: emptyPerson })).toBe(true);
  });

  it('typed again keeps the key and the roles, and no answer that was given about what it said before', () => {
    const asked = { ...typed, review: { reviewedMatchNameIds: ['name-9'], notDuplicateReason: null } };
    const other = { ...onFile, ref: 'c', nameId: undefined, differentFromRefs: ['b', 'z'] };
    const fresh = { ...emptyPerson, lastName: 'Rowe' };
    expect(changePerson([asked, other, onFile], 'b', { label: 'Rowe', fresh })).toEqual([
      { ...asked, label: 'Rowe', fresh, review: undefined, differentFromRefs: [] },
      { ...other, differentFromRefs: ['z'] },
      onFile,
    ]);
  });

  it('numbers the people nobody has identified from the second one on', () => {
    expect(unidentifiedLabel([onFile])).toBe('Unidentified person');
    expect(unidentifiedLabel([{ label: 'Unidentified person' }])).toBe('Unidentified person 2');
    // The first one taken off again: its name is free, and the second one's is not.
    expect(unidentifiedLabel([{ label: 'Unidentified person 2' }])).toBe('Unidentified person');
  });
});

describe('takeRecordOnFile', () => {
  it('makes one entry of two when the record is on the page already, with the roles of both', () => {
    expect(takeRecordOnFile([onFile, typed], 'b', { id: 'name-1', label: 'Doe, Jane' })).toEqual([
      { ...onFile, roleIds: ['role-w', 'role-r'] },
    ]);
  });

  it('changes nothing for a key the page does not hold', () => {
    expect(takeRecordOnFile([onFile, typed], 'zz', { id: 'name-9', label: 'Roe, Samuel' })).toEqual([onFile, typed]);
  });
});

describe('startQuestions', () => {
  const candidate = { nameId: 'name-9', recordNumber: 41, lastOrBusinessName: 'Roe' };
  const refusal = (body: Record<string, unknown>, code = 'report.possible-duplicates', status = 409) =>
    new ApiProblem(status, { code, ...body });

  it('reads every question of the one answer, by the page’s keys', () => {
    const asked = startQuestions(
      refusal({
        place: null,
        people: [
          {
            ref: 'b',
            index: 1,
            matches: [{ candidate, action: 2 }],
            blocked: false,
            reasonRequired: true,
            reasonMissing: false,
            sameAsEntries: [{ ref: 'c', index: 2, action: 1, evidence: [] }],
          },
        ],
        reports: [{ incidentId: 'inc-7', recordNumber: 7 }],
        property: [],
        vehicles: [],
      }),
    );
    expect(asked?.people).toHaveLength(1);
    expect(asked?.people[0]).toMatchObject({ ref: 'b', sameAs: [{ ref: 'c', action: 1 }] });
    expect(asked?.people[0]?.problem).toMatchObject({ blocked: false, reasonRequired: true });
    expect(asked?.people[0]?.problem.matches[0]?.candidate.nameId).toBe('name-9');
    expect(asked?.reports.map((r) => r.incidentId)).toEqual(['inc-7']);
    expect(asked?.other).toBe(false);
  });

  it('says when a question is about a part this page cannot answer', () => {
    expect(startQuestions(refusal({ place: { matches: [{}] }, people: [], reports: [] }))?.other).toBe(true);
    expect(startQuestions(refusal({ people: [], reports: [], vehicles: [{}] }))?.other).toBe(true);
  });

  it('is nothing for any other refusal', () => {
    expect(startQuestions(refusal({}, 'report.already-started'))).toBeUndefined();
    expect(startQuestions(refusal({}, 'report.possible-duplicates', 422))).toBeUndefined();
    expect(startQuestions(new Error('offline'))).toBeUndefined();
  });
});

describe('a refusal', () => {
  it.each([
    ['report', { part: 'report' }],
    ['place', { part: 'place' }],
    ['people[1]', { part: 'people', index: 1 }],
    ['charges', { part: 'charges' }],
    ['narrative', { part: 'narrative' }],
  ])('names its part: %s', (part, expected) => {
    expect(refusedPart({ part } as never)).toEqual(expected);
  });

  it.each([['vehicles[0]'], ['filledAnswers[0]'], [''], [undefined], [7]])('is the page’s own for %s', (part) => {
    expect(refusedPart({ part } as never)).toBeUndefined();
  });

  it('puts a person’s errors on their entry and keeps them out of the page’s list', () => {
    const error = new ApiProblem(400, {
      errors: {
        'People[1].New.LastOrBusinessName': ['Enter the last name.'],
        'People[1].Roles[0].RoleId': ['Choose a role.'],
        'Details.IncidentNum': ['Too long.'],
      },
    });
    expect([...personErrors(error.problem, [onFile, typed])]).toEqual([
      ['b', ['Enter the last name.', 'Choose a role.']],
    ]);
    expect(withoutPersonErrors(error).problem.errors).toEqual({ 'Details.IncidentNum': ['Too long.'] });
  });
});

describe('changedSince', () => {
  const sent = page({ charges: [{ id: 'c-2' }], narrative: 'I spoke to Jane.' });
  const says = (tries: EntryPage[], now: EntryPage) => changedSince(tries, now).map((c) => c.says);

  it('is empty for the page the request was made from', () => {
    expect(says([sent], { ...sent, people: [...sent.people], notTheSameReportAs: ['i-1'] })).toEqual([]);
  });

  it('names each change to make on the report, and the people added, changed or taken off', () => {
    const now: EntryPage = {
      ...sent,
      values: {
        ...sent.values,
        description: '',
        cfsNum: '26-1',
        locationId: 'loc-2',
        occurredOn: '',
        reportedOn: '2026-12-21T09:05',
      },
      people: [
        { ...onFile, roleIds: [...onFile.roleIds, 'r-9'] },
        { ...onFile, ref: 'z', nameId: 'name-9', recordNumber: 77, label: 'Poe, Ann' },
      ],
      charges: [],
      narrative: '',
    };
    expect(says([sent], now)).toEqual([
      'Description',
      'When it happened',
      'When it was reported',
      'Location',
      'Doe, Jane: change their roles or details',
      'Poe, Ann (#77): add them',
      'Roe, Sam (new, born Apr 2, 1990): take them off',
      'Charges',
      'Narrative',
      'Report numbers',
    ]);
  });

  it('names the charges once the type’s was taken off', () => {
    expect(says([sent], { ...sent, keepsTypeCharge: !sent.keepsTypeCharge })).toEqual(['Charges']);
  });

  it('takes somebody on file, taken off and chosen again, for the same person', () => {
    const again = { ...onFile, ref: 'z' };
    expect(says([sent], { ...sent, people: [again, typed] })).toEqual([]);
    expect(says([sent], { ...sent, people: [{ ...again, roleIds: ['r-9'] }, typed] })).toEqual([
      'Doe, Jane: change their roles or details',
    ]);
  });

  it('tells two people of one name apart, and names each of them', () => {
    const [wrong, right] = [41, 58].map((n) => ({ ...onFile, ref: `n${n}`, nameId: `name-${n}`, recordNumber: n }));
    expect(says([page({ people: [wrong as StagedPerson] })], page({ people: [right as StagedPerson] }))).toEqual([
      'Doe, Jane (#58): add them',
      'Doe, Jane (#41): take them off',
    ]);
    const twins = ['x', 'y'].map((ref) => ({ ...typed, ref, fresh: { ...roe, dateOfBirth: '' } }));
    const added = changedSince([page({ people: [] })], page({ people: twins }));
    expect(added.map((c) => c.says)).toEqual(['Roe, Sam (new): add them', 'Roe, Sam (new): add them']);
    expect(new Set(added.map((c) => c.key)).size).toBe(2);
  });

  it('takes roles in another order, and a space the request drops, for no change', () => {
    const roles = { ...typed, roleIds: [...typed.roleIds].reverse() };
    const spaced = { ...roles, fresh: { ...roe, firstName: 'Sam ' } };
    expect(says([sent], { ...sent, people: [onFile, spaced] })).toEqual([]);
    expect(says([page()], page({ narrative: ' ' }))).toEqual([]);
  });

  it('says a change since any of the tries, and says it once', () => {
    const second = { ...sent, people: [onFile], narrative: 'Second.' };
    expect(says([sent, second], { ...sent, narrative: 'Third.' })).toEqual([
      'Narrative',
      'Roe, Sam (new, born Apr 2, 1990): add them',
    ]);
  });
});

describe('answeredReports', () => {
  it('holds each report once and stays within what the server takes, the last question’s kept', () => {
    expect(answeredReports(['a', 'b'], ['b', 'c'])).toEqual(['a', 'b', 'c']);
    const before = Array.from({ length: 9 }, (_, i) => `old-${i}`);
    const all = answeredReports(before, ['x', 'y', 'z']);
    expect(all).toHaveLength(10);
    expect(all.slice(-3)).toEqual(['x', 'y', 'z']);
  });
});

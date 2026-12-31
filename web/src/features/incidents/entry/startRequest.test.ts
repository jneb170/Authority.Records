import { describe, expect, it } from 'vitest';
import { ApiProblem } from '../../../api/problems';
import type { IncidentFormValues } from '../incidentForm';
import { emptyUnidentified } from '../unidentified';
import {
  answerItemNotTheSame,
  answerNotTheSame,
  answeredReports,
  changedSince,
  changePerson,
  emptyPerson,
  holdsTyped,
  narrativeToSave,
  personErrors,
  refusedPart,
  joinedVictimTypes,
  startQuestions,
  takeItemOff,
  takeItemOnFile,
  takeRecordOnFile,
  toStartRequest,
  unidentifiedLabel,
  withoutPersonErrors,
  writtenName,
  type EntryPage,
  type StagedPerson,
} from './startRequest';
import { pairKey } from './assault';
import { noSection, violencePart, type HeldSection, type ViolenceForEntry } from './violence';
import { noCrimeAnswers, crimeState, type FillContext, type StagedItem, type CrimeAnswers } from './fills';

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

const charge = (id: string) => ({
  id,
  name: 'Theft',
  statute: 'PC 31.03',
  level: null,
  outsidePattern: false,
  nibrsCodes: ['23H'],
});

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

describe('a person as a sentence names them', () => {
  it('is first name first for a person typed on the page, with the middle name the page shows', () => {
    expect(writtenName(typed)).toBe('Sam Roe');
    expect(
      writtenName({
        ...typed,
        label: 'Rivera, Ana Maria',
        fresh: { ...emptyPerson, lastName: 'Rivera', firstName: 'Ana', middleName: 'Maria' },
      }),
    ).toBe('Ana Maria Rivera');
  });

  it('is first name first for a person chosen from the name search, by the parts it gave', () => {
    expect(writtenName({ ...onFile, filed: { lastName: 'Doe', firstName: 'Jane', middleName: '' } })).toBe('Jane Doe');
  });

  it('is exactly what the page shows where the page does not hold the name in parts', () => {
    // A pseudonym, or any label the page was given whole: never taken apart, never turned around.
    expect(writtenName({ ...onFile, label: 'Jane Doe 14' })).toBe('Jane Doe 14');
    expect(writtenName(onFile)).toBe('Doe, Jane');
    // A last name alone has nothing to turn around.
    expect(writtenName({ ...typed, label: 'Roe', fresh: { ...emptyPerson, lastName: 'Roe' } })).toBe('Roe');
    expect(writtenName({ ...onFile, filed: { lastName: 'Doe', firstName: ' ', middleName: '' } })).toBe('Doe, Jane');
  });

  it('is the page’s own words for somebody not identified', () => {
    expect(
      // Also where a name in parts is beside it: the page's words for them are the only ones.
      writtenName({ ...typed, label: 'Unidentified person 2', unidentified: emptyUnidentified }),
    ).toBe('Unidentified person 2');
  });

  it('is the record’s label after "Use this one", not what was typed before it', () => {
    const used = takeRecordOnFile([typed], 'b', { id: 'name-9', label: 'Roe, Samuel', recordNumber: 41 });
    expect(used[0]?.fresh).toBeDefined();
    expect(writtenName(used[0] ?? typed)).toBe('Roe, Samuel');
  });
});

describe('takeRecordOnFile', () => {
  it('makes one entry of two when the record is on the page already, with the roles of both', () => {
    expect(takeRecordOnFile([onFile, typed], 'b', { id: 'name-1', label: 'Doe, Jane' })).toEqual([
      { ...onFile, roleIds: ['role-w', 'role-r'], joined: ['b'] },
    ]);
  });

  it('leaves the kind of victim that was answered for the entry that went with the one that stays', () => {
    const joined = takeRecordOnFile([onFile, typed], 'b', { id: 'name-1', label: 'Harlan Outfitters' });
    expect(joinedVictimTypes({ b: 'B' }, joined)[onFile.ref]).toBe('B');
    // Its own answer stands, and one that joined nothing gets none.
    expect(joinedVictimTypes({ b: 'B', [onFile.ref]: 'G' }, joined)[onFile.ref]).toBe('G');
    expect(joinedVictimTypes({ b: 'B' }, [onFile])[onFile.ref]).toBeUndefined();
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
    expect(asked?.items).toEqual([]);
    expect(asked?.other).toBe(false);
  });

  it('reads an item’s question by the page’s key, with the records on file and the page’s other items', () => {
    const asked = startQuestions(
      refusal({
        people: [],
        reports: [],
        property: [
          {
            ref: 'item-2',
            index: 1,
            matches: [{ propertyItemId: 'prop-9', recordNumber: 88 }, null, { recordNumber: 3 }],
            reasonRequired: true,
            reasonMissing: false,
            sameAsEntries: [{ ref: 'item-1', index: 0, action: 2, evidence: ['SameSerial'] }],
          },
        ],
        vehicles: [],
      }),
    );
    expect(asked?.items).toEqual([
      {
        ref: 'item-2',
        matches: [{ propertyItemId: 'prop-9', recordNumber: 88 }],
        reasonRequired: true,
        reasonMissing: false,
        sameAs: [{ ref: 'item-1', action: 2 }],
      },
    ]);
    // It is asked on the page now: nothing about it is "a question this page cannot ask".
    expect(asked?.other).toBe(false);
  });

  it('cannot place an item’s question that names no entry', () => {
    expect(startQuestions(refusal({ people: [], reports: [], property: [{ index: 0, matches: [] }] }))?.other).toBe(
      true,
    );
  });

  it('says when a question is about a part this page cannot answer', () => {
    expect(startQuestions(refusal({ place: { matches: [{}] }, people: [], reports: [] }))?.other).toBe(true);
    // One vehicle is asked about; of a second this page knows nothing.
    expect(startQuestions(refusal({ people: [], reports: [], vehicles: [{}] }))?.other).toBe(false);
    expect(startQuestions(refusal({ people: [], reports: [], vehicles: [{}, {}] }))?.other).toBe(true);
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
    ['familyViolence', { part: 'familyViolence' }],
    ['vehicles[0]', { part: 'vehicles', index: 0 }],
  ])('names its part: %s', (part, expected) => {
    expect(refusedPart({ part } as never)).toEqual(expected);
  });

  it.each([['somethingElse[0]'], [''], [undefined], [7]])('is the page’s own for %s', (part) => {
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

describe('a crime pattern’s part of the save', () => {
  const laptop: StagedItem = {
    ref: 'item-1',
    descriptionCode: '07',
    descriptionLabel: 'Computer Hardware/Software',
    make: ' Dell ',
    model: 'Latitude',
    color: 'Black',
    value: '1,200',
    attached: false,
  };
  const answers = {
    ...noCrimeAnswers,
    anythingTaken: 'yes' as const,
    items: [laptop],
    whoDidIt: 'nobody' as const,
  };
  const state = crimeState('VehicleBurglary', answers, {
    placePremiseType: '18',
    reportsCargoTheft: true,
    victimRefs: ['a'],
    suspectRefs: [],
  });
  const crime = { items: [laptop], lossRoleId: 'role-stolen', state };

  it('sends none of its keys from a page without one, so that page’s body is as it was', () => {
    const body = toStartRequest(page(), zone, modes);
    for (const key of ['property', 'offenses', 'victims', 'offenders', 'unknownOffender', 'cargoTheft'])
      expect(body).not.toHaveProperty(key);
  });

  it('sends each item as a new one in the stolen role, with its value and no number', () => {
    const body = toStartRequest(page({ crime }), zone, modes);
    expect(body.property).toHaveLength(1);
    const item = body.property?.[0];
    expect(item?.ref).toBe('item-1');
    expect(item?.new?.details).toMatchObject({
      propertyDescriptionCode: '07',
      isIdentifiable: false,
      make: ' Dell '.trim(),
      model: 'Latitude',
      color: 'Black',
      serialNumberState: 'Unknown',
      serialNumber: null,
      ownerAppliedNumber: null,
    });
    expect(item?.roles).toEqual([{ roleId: 'role-stolen', facts: { value: 1200, isValueUnknown: false } }]);
  });

  it('sends an item already got back as stolen and as recovered, with the date and the same value', () => {
    const back = { ...laptop, recoveredOn: '2026-12-29' };
    const facts = { value: 1200, isValueUnknown: false };
    const rolesOf = (item: StagedItem) =>
      toStartRequest(page({ crime: { ...crime, recoveredRoleId: 'role-back', items: [item] } }), zone, modes)
        .property?.[0]?.roles;
    const both = [
      { roleId: 'role-stolen', facts },
      { roleId: 'role-back', involvedOn: '2026-12-29', facts },
    ];
    expect(rolesOf(back)).toEqual(both);
    // The record on file chosen in place of what was typed is on the report in the same two.
    expect(rolesOf({ ...back, propertyItemId: 'prop-9' })).toEqual(both);
    expect(rolesOf({ ...back, recoveredOn: '' })).toEqual([both[0]]);
  });

  it('sends an item with a serial number as one that can be told apart, with the number as marked', () => {
    const numbered = { ...laptop, serialNumber: ' 7hx-q2t3 ' };
    const body = toStartRequest(page({ crime: { ...crime, items: [numbered] } }), zone, modes);
    expect(body.property?.[0]?.new?.details).toMatchObject({
      isIdentifiable: true,
      serialNumberState: 'Known',
      serialNumber: '7hx-q2t3',
      ownerAppliedNumber: null,
    });
    // Nothing was answered about it yet.
    expect(body.property?.[0]?.new).toMatchObject({ reviewedMatchItemIds: null, notDuplicateReason: null });
    expect(body.property?.[0]?.differentFromRefs).toEqual([]);
  });

  it('answers an item’s question where its own create takes the answer', () => {
    const second = { ...laptop, ref: 'item-2', serialNumber: '7HXQ2T3' };
    const question = {
      ref: 'item-2',
      matches: [{ propertyItemId: 'prop-9' }, { propertyItemId: 'prop-8' }] as never[],
      reasonRequired: true,
      reasonMissing: false,
      sameAs: [{ ref: 'item-1', action: 2 }],
    };
    const answered = answerItemNotTheSame([{ ...laptop, serialNumber: '7HXQ2T3' }, second], question, 'Sold as a pair');
    const body = toStartRequest(page({ crime: { ...crime, items: answered } }), zone, modes);
    expect(body.property?.[1]?.new).toMatchObject({
      reviewedMatchItemIds: ['prop-9', 'prop-8'],
      notDuplicateReason: 'Sold as a pair',
    });
    expect(body.property?.[1]?.differentFromRefs).toEqual(['item-1']);
    // The other entry was asked nothing and says nothing.
    expect(body.property?.[0]?.new).toMatchObject({ reviewedMatchItemIds: null, notDuplicateReason: null });
    expect(body.property?.[0]?.differentFromRefs).toEqual([]);
  });

  it('sends an item answered "Use this one" as the record on file and nothing new, with the report’s own facts', () => {
    const record = {
      propertyItemId: 'prop-9',
      recordNumber: 88,
      propertyDescriptionCode: '07',
      propertyDescriptionLabel: 'Computer Hardware/Software',
      make: 'Dell',
      model: null,
    };
    const used = takeItemOnFile([{ ...laptop, serialNumber: '7HXQ2T3', attached: true }], 'item-1', record);
    expect(used).toEqual([
      expect.objectContaining({ propertyItemId: 'prop-9', recordNumber: 88, make: 'Dell', model: '', attached: true }),
    ]);
    // The number typed is the record's own now, and is no longer held on the page.
    expect(used[0]?.serialNumber).toBeUndefined();
    const item = toStartRequest(page({ crime: { ...crime, items: used } }), zone, modes).property?.[0];
    expect(item).toEqual({
      ref: 'item-1',
      propertyItemId: 'prop-9',
      roles: [{ roleId: 'role-stolen', facts: { value: 1200, isValueUnknown: false } }],
      differentFromRefs: [],
    });
  });

  it('keeps one entry where the record used is on the page already', () => {
    const record = {
      propertyItemId: 'prop-9',
      recordNumber: 88,
      propertyDescriptionCode: '07',
      propertyDescriptionLabel: 'Computer Hardware/Software',
      make: 'Dell',
      model: null,
    };
    const first = takeItemOnFile([laptop, { ...laptop, ref: 'item-2' }], 'item-1', record);
    expect(takeItemOnFile(first, 'item-2', record).map((i) => i.ref)).toEqual(['item-1']);
    // The value only the other entry has stays; one the first entry has is the first entry's.
    const valued = (one: string, two: string) =>
      takeItemOnFile(
        takeItemOnFile(
          [
            { ...laptop, value: one },
            { ...laptop, ref: 'item-2', value: two },
          ],
          'item-1',
          record,
        ),
        'item-2',
        record,
      ).map((i) => i.value);
    expect(valued('', '900')).toEqual(['900']);
    expect(valued('700', '900')).toEqual(['700']);
    // And so with the date it was recovered: the report would lose that it was.
    const recovered = (one: string | undefined, two: string | undefined) =>
      takeItemOnFile(
        [
          { ...laptop, propertyItemId: 'prop-9', recoveredOn: one },
          { ...laptop, ref: 'item-2', recoveredOn: two },
        ],
        'item-2',
        record,
      ).map((i) => i.recoveredOn);
    expect(recovered(undefined, '2026-12-20')).toEqual(['2026-12-20']);
    expect(recovered('2026-12-19', '2026-12-20')).toEqual(['2026-12-19']);
  });

  it('drops an answer about an item that was taken off since', () => {
    const items = [laptop, { ...laptop, ref: 'item-2', differentFromRefs: ['item-1', 'item-3'] }];
    expect(takeItemOff(items, 'item-1')).toEqual([{ ...laptop, ref: 'item-2', differentFromRefs: ['item-3'] }]);
  });

  it('says the value is unknown when none was typed', () => {
    const body = toStartRequest(page({ crime: { ...crime, items: [{ ...laptop, value: '' }] } }), zone, modes);
    expect(body.property?.[0]?.roles?.[0]?.facts).toEqual({ value: null, isValueUnknown: true });
  });

  it('sends the state answers, and lists exactly what the rules filled in with the value sent beside it', () => {
    const body = toStartRequest(page({ crime }), zone, modes);
    expect(body.offenses).toEqual(state.offenses);
    expect(body.victims).toEqual(state.victims);
    expect(body.unknownOffender).toBe(true);
    expect(body.cargoTheft).toBe(false);
    expect(body.filledAnswers).toEqual(
      state.filled.map((f) => ({ answer: f.answer, ref: f.ref ?? null, value: f.value, kind: f.kind })),
    );
    for (const listed of body.filledAnswers ?? []) {
      if (listed?.answer === '7')
        expect(body.offenses?.find((o) => o?.ref === listed.ref)?.details?.attemptedCompleted).toBe(listed.value);
      if (listed?.answer === '9')
        expect(body.offenses?.find((o) => o?.ref === listed.ref)?.details?.locationType).toBe(listed.value);
      if (listed?.answer === '24')
        expect(body.victims?.find((v) => v?.ref === listed.ref)?.details?.offenseCodes?.join(',')).toBe(listed.value);
    }
  });

  it('lists the type’s charge beside them', () => {
    const type = { id: 'type-1', putsChargeOn: true, charges: [{ id: 'charge-1' }] } as EntryPage['type'];
    const body = toStartRequest(page({ type, crime }), zone, modes);
    expect(body.filledAnswers?.[0]).toEqual({ answer: 'charge', chargeId: 'charge-1', kind: 'FromType' });
    expect(body.filledAnswers).toHaveLength(state.filled.length + 1);
  });

  it('gives the same body twice, so a second press saves nothing twice', () => {
    expect(toStartRequest(page({ crime }), zone, modes)).toEqual(toStartRequest(page({ crime }), zone, modes));
  });

  it('keeps its answers listed as filled in where the type was switched off, and drops the type’s charge from them', () => {
    const type = { id: 'type-1', putsChargeOn: true, charges: [{ id: 'charge-1' }] } as EntryPage['type'];
    const body = toStartRequest(page({ type, crime, withoutType: true }), zone, modes);
    expect(body.filledAnswers).toHaveLength(state.filled.length);
    expect(body.filledAnswers?.some((f) => f?.answer === 'charge')).toBe(false);
  });

  describe('after a save whose answer was lost', () => {
    const context = { placePremiseType: '18', reportsCargoTheft: true, victimRefs: ['a'], suspectRefs: [] };
    const crimeOf = (with_: Partial<CrimeAnswers>, ctx: Partial<FillContext> = {}) => {
      const all = { ...answers, ...with_ };
      return {
        items: all.anythingTaken === 'yes' ? all.items : [],
        lossRoleId: 'role-stolen',
        state: crimeState('VehicleBurglary', all, { ...context, ...ctx }),
      };
    };
    const changes = (with_: Partial<CrimeAnswers>, ctx?: Partial<FillContext>) =>
      changedSince([page({ crime })], page({ crime: crimeOf(with_, ctx) }));
    const says = (...now: Parameters<typeof changes>) => changes(...now).map((c) => c.says);
    const asListed = 'Black Dell Latitude (Computer Hardware/Software, $1,200)';

    it('says nothing while the page is the one that was sent, or only a question was answered since', () => {
      expect(says({})).toEqual([]);
      const review = { reviewedMatchItemIds: ['prop-9'], notDuplicateReason: null };
      expect(says({ items: [{ ...laptop, review, differentFromRefs: ['item-7'] }] })).toEqual([]);
    });

    it('names an item added, changed or taken off, and never by its serial number', () => {
      const added = changes({ items: [laptop, { ...laptop, ref: 'item-2', serialNumber: '7HXQ2T3' }] });
      expect(added.map((c) => c.says)).toEqual([`${asListed}: add it`]);
      expect(JSON.stringify(added)).not.toContain('7HXQ2T3');
      const record = { ...laptop, propertyItemId: 'prop-9', recordNumber: 88, color: '' };
      expect(says({ items: [record] })).toEqual(['Dell Latitude (#88): change its details']);
      const bare = { ...laptop, ref: 'item-4', make: '', model: '', color: '', value: '' };
      expect(says({ items: [bare] })).toEqual([
        'Computer Hardware/Software (value not known): add it',
        `${asListed}: take it off`,
      ]);
    });

    it('names an item that was said to be recovered since', () => {
      expect(says({ items: [{ ...laptop, recoveredOn: '2026-12-29' }] })).toEqual([`${asListed}: change its details`]);
    });

    it('names each of two items that read alike', () => {
      const twins = changes({ items: [laptop, { ...laptop, ref: 'item-2' }, { ...laptop, ref: 'item-3' }] });
      expect(twins).toHaveLength(2);
      expect(new Set(twins.map((c) => c.key)).size).toBe(2);
    });

    it('names each answer for the state report that differs, and no other', () => {
      expect(says({ own: { attempted: 'A' } })).toEqual(['NIBRS: attempted or completed']);
      expect(says({}, { placePremiseType: '13' })).toEqual(['NIBRS: location type']);
      expect(says({ bias: { '23F': { answer: 'no', kinds: [] } } })).toEqual(['NIBRS: bias']);
      expect(says({ own: { cargoTheft: true } })).toEqual(['NIBRS: cargo theft']);
      expect(says({ whoDidIt: 'seen', own: { suspectedOfUsing: ['A'] } })).toEqual([
        'NIBRS: suspected of using',
        'NIBRS: offenders',
      ]);
      expect(says({}, { victimRefs: [] })).toEqual(['NIBRS: victims']);
      expect(says({ anythingTaken: 'no' })).toEqual([
        `${asListed}: take it off`,
        'NIBRS: attempted or completed',
        'NIBRS: property',
      ]);
    });

    it('names an answer that only became the officer’s own: the saved report lists it as nobody’s choice', () => {
      const attempted = crime.state.offenses[0]?.details.attemptedCompleted ?? '';
      expect(attempted).toBe('C');
      expect(says({ own: { attempted } })).toEqual(['NIBRS: attempted or completed']);
      expect(says({ own: { cargoTheft: false } })).toEqual(['NIBRS: cargo theft']);
    });

    it('names an offense that came since, and not the answers it brings', () => {
      expect(says({ items: [laptop, { ...laptop, ref: 'item-2', attached: true }] })).toEqual([
        `${asListed}: add it`,
        'NIBRS: offenses',
        'NIBRS: victims',
      ]);
    });

    it('takes a victim on file, taken off and chosen again, for the same person', () => {
      const now = page({ people: [{ ...onFile, ref: 'z' }, typed], crime: crimeOf({}, { victimRefs: ['z'] }) });
      expect(changedSince([page({ crime })], now)).toEqual([]);
    });

    it('takes sentences alone for no narrative, as the request does', () => {
      const sentences = 'No suspect was seen.';
      const now = (narrative: string) => changedSince([page({ crime })], page({ crime, sentences, narrative }));
      expect(now(sentences)).toEqual([]);
      expect(now(`${sentences} I looked.`).map((c) => c.says)).toEqual(['Narrative']);
    });
  });
});

describe('what was found', () => {
  const bare = { make: '', model: '', color: '', value: '', attached: false };
  const handgun: StagedItem = {
    ...bare,
    ref: 'gun',
    descriptionCode: '13',
    descriptionLabel: 'Handgun',
    make: 'Glock',
    serialNumber: 'ABKX204',
    weapon: '12',
  };
  const heroin: StagedItem = {
    ...bare,
    ref: 'drug',
    descriptionCode: '10',
    descriptionLabel: 'Heroin',
    drug: { typeId: 'd-D', typeCode: 'D', measurementId: 'm-XX', measurementCode: 'XX', amount: '' },
  };
  const part = (items: StagedItem[]) => ({
    items,
    lossRoleId: undefined,
    foundRoles: { seized: 'role-6', evidence: 'role-e' },
    state: crimeState(
      'DrugsOrWeapon',
      { ...noCrimeAnswers, found: items },
      { placePremiseType: '13', reportsCargoTheft: true, victimRefs: [], suspectRefs: [] },
    ),
  });
  const sent = (items: StagedItem[]) => toStartRequest(page({ crime: part(items) }), zone, modes).property;

  it('goes on in the role of its kind, a drug with its line and no value said to be unknown', () => {
    const facts = { value: null, isValueUnknown: false };
    expect(sent([heroin, handgun])?.map((p) => p.roles)).toEqual([
      [
        {
          roleId: 'role-6',
          facts: { ...facts, drugLines: [{ drugTypeId: 'd-D', quantity: null, measurementId: 'm-XX' }] },
        },
      ],
      [{ roleId: 'role-e', facts: { ...facts, isValueUnknown: true } }],
    ]);
  });

  it('stays the weapon it is when the record on file is used, which says "Firearms" alone', () => {
    const record = {
      propertyItemId: 'p-9',
      recordNumber: 40018,
      propertyDescriptionCode: '13',
      propertyDescriptionLabel: 'Firearms',
      make: 'Glock',
      model: '19',
    };
    const used = takeItemOnFile([handgun], 'gun', record);
    expect(part(used).state.offenses[0]?.details.weapons).toEqual([{ code: '12', automatic: false }]);
    expect(sent(used)).toEqual([
      expect.objectContaining({
        propertyItemId: 'p-9',
        roles: [{ roleId: 'role-e', facts: { value: null, isValueUnknown: true } }],
      }),
    ]);
  });

  it('is told as a change after a save, with what they were doing with it', () => {
    const before = page({ crime: part([handgun]) });
    const doing = {
      ...part([handgun]),
      state: crimeState(
        'DrugsOrWeapon',
        { ...noCrimeAnswers, found: [handgun], activities: { '520': ['P'] } },
        { placePremiseType: '13', reportsCargoTheft: true, victimRefs: [], suspectRefs: [] },
      ),
    };
    expect(
      changedSince([before], page({ crime: doing }))
        .map((c) => c.says)
        .join(' '),
    ).toMatch(/what they were doing with it/);
    expect(
      changedSince([before], page({ crime: part([handgun, heroin]) }))
        .map((c) => c.says)
        .join(' '),
    ).toMatch(/Heroin/);
  });
});

describe('the sentences the page made', () => {
  const sentences = 'A laptop was reported taken. No suspect was seen.';
  it('are not saved as a narrative by themselves', () => {
    expect(narrativeToSave({ narrative: `${sentences}\n`, sentences })).toBeUndefined();
    expect(toStartRequest(page({ narrative: sentences, sentences }), zone, modes).narrative).toBeNull();
  });
  it('are saved once the officer adds to them', () => {
    const narrative = `${sentences} I spoke with the owner at the scene.`;
    expect(toStartRequest(page({ narrative, sentences }), zone, modes).narrative?.content).toBe(narrative);
  });
  it('leave a page without sentences as it was', () => {
    expect(narrativeToSave({ narrative: 'Typed by hand.', sentences: undefined })).toBe('Typed by hand.');
    expect(narrativeToSave({ narrative: '  ', sentences: '' })).toBeUndefined();
  });
});

describe('a refusal of a crime pattern’s part', () => {
  it.each([
    ['property[0]', { part: 'property', index: 0 }],
    ['offenses[1]', { part: 'state', index: 1 }],
    ['victims[0]', { part: 'state', index: 0 }],
    ['offenders', { part: 'state' }],
    ['filledAnswers[2]', { part: 'state', index: 2 }],
  ])('%s belongs to its part of the page', (part, expected) => {
    expect(refusedPart({ part } as never)).toEqual(expected);
  });
});

describe('an assault', () => {
  const suspect: StagedPerson = { ...typed, ref: 's', roleIds: ['role-s'] };
  const people = [onFile, suspect];
  const answers: CrimeAnswers = {
    ...noCrimeAnswers,
    whatTheyDid: 'ChokedOrSeriousRisk',
    whoDidIt: 'known',
    known: { [pairKey('a', 's')]: 'SE' },
    injuries: { a: ['M'] },
    weapons: ['85'],
    circumstances: { a: ['01'] },
  };
  const crimeOf = (with_: Partial<CrimeAnswers> = {}, victim = 'a') => ({
    items: [],
    lossRoleId: 'role-stolen',
    state: crimeState(
      'Assault',
      { ...answers, ...with_ },
      { placePremiseType: '20', reportsCargoTheft: true, victimRefs: [victim], suspectRefs: ['s'] },
    ),
  });
  const asks = {
    timeZoneId: zone,
    asksByStateLaw: true,
    asksLethality: false,
    choices: {},
    signRelationships: ['SE'],
    law: null,
    assaultMilitaryLaw: null,
  } as unknown as ViolenceForEntry;
  const violence = (with_: Partial<HeldSection> = {}, ref = 'a') =>
    violencePart(asks, { ...noSection, answer: 'Yes', ...with_ }, [
      { ref, roleId: 'role-w', roleLabel: 'Victim', isVictim: true },
    ]);
  const sent = page({ people, crime: crimeOf(), familyViolence: violence() });
  const says = (now: Partial<EntryPage>) => changedSince([sent], { ...sent, ...now }).map((c) => c.says);

  it('sends the family violence section in the one save, each victim by the page’s key, and lists nothing of it', () => {
    const body = toStartRequest(sent, zone, modes);
    expect(body.familyViolence).toMatchObject({ answer: 'Yes', victims: [{ personRef: 'a', roleId: 'role-w' }] });
    expect(body.victims?.[0]?.relationships).toEqual([{ offenderRef: 'offender-s', code: 'SE' }]);
    const listed = body.filledAnswers?.map((f) => f?.answer);
    expect(listed).toEqual(expect.arrayContaining(['offense', '7', '13', '24', '25', '33', '35']));
    expect(listed).not.toContain('8A');
    expect(listed).not.toContain('31');
  });

  it('sends no key for the section while nobody has answered, so an earlier page’s body stays as it was', () => {
    expect(toStartRequest(page({ people, crime: crimeOf() }), zone, modes)).not.toHaveProperty('familyViolence');
  });

  it('says each answer that changed after a save whose answer was lost, by its question alone', () => {
    expect(says({})).toEqual([]);
    expect(says({ crime: crimeOf({ weapons: ['40'] }) })).toEqual(['NIBRS: weapon or force']);
    expect(says({ crime: crimeOf({ otherWeapon: '65' }) })).toEqual(['NIBRS: weapon or force']);
    expect(says({ crime: crimeOf({ injuries: { a: ['N'] } }) })).toEqual(['NIBRS: injuries']);
    expect(says({ crime: crimeOf({ known: {} }) })).toEqual(['NIBRS: relationship to the suspect']);
    expect(says({ crime: crimeOf({ circumstances: {} }) })).toEqual(['NIBRS: circumstances']);
    expect(says({ familyViolence: undefined })).toEqual(['Family violence']);
    expect(says({ familyViolence: violence({ childrenPresent: 'yes' }) })).toEqual(['Family violence']);
  });

  it('takes a victim on file, taken off and chosen again, for the same person in both', () => {
    const again = {
      people: [{ ...onFile, ref: 'z' }, suspect],
      crime: crimeOf(
        { known: { [pairKey('z', 's')]: 'SE' }, injuries: { z: ['M'] }, circumstances: { z: ['01'] } },
        'z',
      ),
      familyViolence: violence({}, 'z'),
    };
    expect(says(again)).toEqual([]);
  });
});

describe('a report of no crime', () => {
  const bike: StagedItem = {
    ref: 'i1',
    descriptionCode: '04',
    label: 'Bicycles',
    make: 'Trek',
    model: '',
    color: 'red',
    serialNumber: '',
    value: '',
    differentFromRefs: [],
  } as unknown as StagedItem;
  const found = (items: StagedItem[], roleId: string | undefined = 'role-found') =>
    page({ foundProperty: { items, roleId } });
  const missing = (over: Partial<StagedPerson> = {}) => ({
    ...typed,
    roleIds: ['role-r', 'role-missing'],
    describedAs: ' Red hoodie ',
    ...over,
  });

  it('saves what was found in the role Found, with no value said to be unknown, and no offense or victim', () => {
    const body = toStartRequest(found([bike]), zone, modes);
    expect(body.property).toHaveLength(1);
    expect(body.property?.[0]?.roles).toEqual([
      expect.objectContaining({ roleId: 'role-found', facts: expect.objectContaining({ isValueUnknown: false }) }),
    ]);
    for (const key of ['offenses', 'victims', 'offenders', 'unknownOffender'])
      expect((body as unknown as Record<string, unknown>)[key] ?? null).toBeNull();
    expect(
      toStartRequest(found([{ ...bike, value: '1,200' }]), zone, modes).property?.[0]?.roles?.[0]?.facts,
    ).toMatchObject({ value: 1200, isValueUnknown: false });
  });

  it('is the body of an information report, to the letter, where nothing is listed', () => {
    expect(JSON.stringify(toStartRequest(found([]), zone, modes))).toBe(
      JSON.stringify(toStartRequest(page(), zone, modes)),
    );
  });

  it('saves what somebody missing wore once, with the role that says they are missing', () => {
    const of = (person: StagedPerson, missingRoleIds?: string[]) =>
      toStartRequest(page({ people: [person], missingRoleIds }), zone, modes).people?.[0]?.roles;
    expect(of(missing(), ['role-missing'])).toEqual([
      { roleId: 'role-r' },
      { roleId: 'role-missing', descriptionAtTime: 'Red hoodie' },
    ]);
    // The type was changed since: it is still theirs, so it is saved with the first role they hold.
    expect(of(missing())).toEqual([{ roleId: 'role-r', descriptionAtTime: 'Red hoodie' }, { roleId: 'role-missing' }]);
    expect(of(missing({ describedAs: '  ' }), ['role-missing'])).toEqual([
      { roleId: 'role-r' },
      { roleId: 'role-missing' },
    ]);
  });

  it('names a changed description, and an item found since, after a save whose answer was lost', () => {
    const says = (before: EntryPage, now: EntryPage) => changedSince([before], now).map((c) => c.says);
    const with_ = (describedAs: string) =>
      page({ people: [missing({ describedAs })], missingRoleIds: ['role-missing'] });
    expect(says(with_('Red hoodie'), with_(' Red hoodie '))).toEqual([]);
    expect(says(with_('Red hoodie'), with_('Blue coat')).join()).toMatch(/Roe, Sam/);
    expect(says(found([]), found([bike])).join()).toMatch(/Trek/);
    expect(says(found([bike]), found([bike]))).toEqual([]);
  });

  it('keeps the description where the record on file is used in place of what was typed', () => {
    const [taken] = takeRecordOnFile([missing()], 'b', { nameId: 'name-9', label: 'Roe, Samuel' } as never);
    expect(taken?.describedAs).toBe(' Red hoodie ');
  });

  it('keeps both descriptions where the record on file is on the page already', () => {
    const join = (kept?: string, other?: string) =>
      takeRecordOnFile(
        [
          missing({ ref: 'a', nameId: 'name-9', describedAs: kept }),
          missing({ ref: 'b', nameId: undefined, describedAs: other }),
        ],
        'b',
        { id: 'name-9', label: 'Roe, Samuel' },
      ).map((p) => p.describedAs);
    expect(join('Red hoodie', 'Gray backpack')).toEqual(['Red hoodie\nGray backpack']);
    expect(join('Red hoodie', ' Red hoodie ')).toEqual(['Red hoodie']);
    expect(join('', 'Gray backpack')).toEqual(['Gray backpack']);
    expect(join('Red hoodie', undefined)).toEqual(['Red hoodie']);
    expect(join()).toEqual([undefined]);
  });
});

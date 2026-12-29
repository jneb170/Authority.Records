import { describe, expect, it } from 'vitest';
import { ApiProblem } from '../../../api/problems';
import type { IncidentFormValues } from '../incidentForm';
import { emptyUnidentified } from '../unidentified';
import {
  answerItemNotTheSame,
  answerNotTheSame,
  changePerson,
  emptyPerson,
  holdsTyped,
  narrativeToSave,
  notOnDraft,
  personErrors,
  refusedPart,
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
import { noVehicleBurglaryAnswers, vehicleBurglaryState, type StagedItem } from './fills';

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
const typed: StagedPerson = {
  ref: 'b',
  label: 'Roe, Sam',
  fresh: { lastName: ' Roe ', firstName: 'Sam', middleName: '', dateOfBirth: '1990-04-02', phone: '' },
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

  it.each([['vehicles[0]'], [''], [undefined], [7]])('is the page’s own for %s', (part) => {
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

describe('notOnDraft', () => {
  const full = page({ charges: [{ id: 'c-2' }], narrative: 'I spoke to Jane.' });

  it('lists what the page holds that the earlier draft may not, and never lists nothing in silence', () => {
    const draft = { details: { description: 'Found a wallet' }, locationId: 'loc-1' } as never;
    expect(notOnDraft(full, draft)).toEqual([
      'when it happened, if you changed it',
      'Doe, Jane, if not on it yet',
      'Roe, Sam, if not on it yet',
      'the charges you added',
      'the narrative as it is now',
    ]);
  });

  it('names the description and the place where the draft holds others', () => {
    const draft = { details: { description: 'Found a purse' }, locationId: 'loc-2' } as never;
    expect(notOnDraft(full, draft).slice(0, 2)).toEqual(['the description as it is now', 'the place']);
  });

  it('names the numbers the draft does not hold, and when it was reported once that was changed', () => {
    const numbered = page({
      people: [],
      values: { ...values, cfsNum: '26-1', occurredOn: '' },
      reportedOnTouched: true,
    });
    const draft = (cfsNum: string) =>
      ({ details: { description: 'Found a wallet', cfsNum }, locationId: 'loc-1' }) as never;
    expect(notOnDraft(numbered, draft(''))).toEqual([
      'the report numbers you typed',
      'when it was reported, if you changed it',
    ]);
    expect(notOnDraft(numbered, draft('26-1'))).toEqual(['when it was reported, if you changed it']);
  });

  it('names them too where the draft cannot be read', () => {
    expect(notOnDraft(full, undefined).slice(0, 2)).toEqual(['the description', 'the place']);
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
    ...noVehicleBurglaryAnswers,
    anythingTaken: 'yes' as const,
    items: [laptop],
    whoDidIt: 'nobody' as const,
  };
  const state = vehicleBurglaryState(answers, {
    placePremiseType: '18',
    reportsCargoTheft: true,
    victimRefs: ['a'],
    suspectRefs: [],
  });
  const crime = { items: [laptop], stolenRoleId: 'role-stolen', state };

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

  it('names what a draft of an earlier try may lack', () => {
    expect(notOnDraft(page({ crime }), undefined)).toEqual(
      expect.arrayContaining(['what was taken, if not on it yet', 'the state report’s answers, in its NIBRS part']),
    );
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

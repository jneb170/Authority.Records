import { describe, expect, it } from 'vitest';
import { ApiProblem } from '../../../api/problems';
import type { IncidentFormValues } from '../incidentForm';
import {
  answerNotTheSame,
  notOnDraft,
  personErrors,
  refusedPart,
  startQuestions,
  takeRecordOnFile,
  toStartRequest,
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
    });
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
    expect([...personErrors(error.problem)]).toEqual([[1, ['Enter the last name.', 'Choose a role.']]]);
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

  it('names them too where the draft cannot be read', () => {
    expect(notOnDraft(full, undefined).slice(0, 2)).toEqual(['the description', 'the place']);
  });
});

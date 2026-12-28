// The custody record as typed, without the screen: what each answer asks, what a change of it clears, what a save sends
// and where a refusal goes.
import { ApiProblem } from '../../api/problems';
import {
  askedOf,
  checkCustody,
  clearedBy,
  custodyAnswers,
  juvenileCustodyAnswers,
  refusedFields,
  saysMore,
  timeKeys,
  toRequest,
  typedFrom,
  withAnswer,
  withTime,
  type TypedCustody,
} from './custodyForm';
import type { ArrestCustodyRecord } from './api';
import { at, custodyRecord, custodyZone as zone, juvenileRecord } from './custodyFixtures';

const blank = custodyRecord();
const typed = (over: Partial<TypedCustody> = {}, record = blank): TypedCustody => ({ ...typedFrom(record), ...over });
const ask = { ambiguousLocalTime: 'Ask', nonexistentLocalTime: 'Reject' } as const;
const booked = custodyRecord({
  version: 'v1',
  answer: 'Jail',
  facilityId: 'f1',
  bookedAt: at('2026-11-20T10:00'),
  magistrateAt: at('2026-11-20T16:00'),
  releasedAt: at('2026-11-21T09:00'),
  foreignNational: true,
  countryId: 'mx',
});

describe('the questions', () => {
  it.each([
    [
      'Jail',
      [
        'facilityId',
        'bookedAt',
        'medicalReleaseAt',
        'magistrateAt',
        'probableCauseAt',
        'magistrateName',
        'releasedAt',
        'releaseMethodId',
      ],
    ],
    ['CitedAndReleased', ['releasedAt']],
    ['ReleasedWithoutCharges', ['releasedAt']],
    [
      'Hospital',
      [
        'placeName',
        'medicalReleaseAt',
        'magistrateAt',
        'probableCauseAt',
        'magistrateName',
        'releasedAt',
        'releaseMethodId',
      ],
    ],
    ['OtherAgency', ['placeName', 'releasedAt']],
  ])('%s asks its own, and what is asked of every arrest', (answer, fields) => {
    expect([...askedOf(blank, typed({ answer }))]).toEqual([
      'answer',
      ...fields,
      'affidavitWritten',
      'foreignNational',
    ]);
  });

  it('asks only where the person went until it is answered, and of the consulate only for a foreign national', () => {
    expect([...askedOf(blank, typed())]).toEqual(['answer']);
    const asked = askedOf(blank, typed({ answer: 'Jail', foreignNational: 'yes' }));
    expect(['countryId', 'consularRightsAt', 'consulateToldAt'].every((k) => asked.has(k as never))).toBe(true);
  });

  it('offers on a new arrest the answers the server lists, each with the jail or the place it asks', () => {
    expect(custodyAnswers.map(({ code, label, asks }) => ({ code, label, asks }))).toEqual(
      blank.answers.map(({ code, label, fields }) => ({
        code,
        label,
        asks: ['facility', 'place'].find((f) => fields.includes(f)),
      })),
    );
    // The processing office is asked of every juvenile; here only of one who is there.
    const asks: Partial<Record<string, string>> = { 'juvenile-facility': 'juvenileFacility', place: 'place' };
    expect(juvenileCustodyAnswers.map(({ code, label, asks }) => ({ code, label, asks }))).toEqual(
      juvenileRecord().answers.map(({ code, label, fields }) => ({
        code,
        label,
        asks: code === 'ProcessingOffice' ? 'processingOffice' : fields.map((f) => asks[f]).find(Boolean),
      })),
    );
  });
});

describe('a change of the answer', () => {
  it('names what a save would clear, in the words of the record, and sends none of it', () => {
    const changed = typed({ answer: 'CitedAndReleased' }, booked);
    expect(clearedBy(booked, changed)).toEqual(['Jail', 'Booked at', 'Seen by a magistrate']);
    expect(toRequest(booked, changed, zone)).toMatchObject({
      expectedVersion: 'v1',
      answer: 'CitedAndReleased',
      facilityId: null,
      bookedAt: null,
      magistrateAt: null,
      releasedAt: { at: '2026-11-21T09:00:00', choice: null },
      foreignNational: true,
      countryId: 'mx',
    });
    expect(clearedBy(booked, typed({ foreignNational: 'no' }, booked))).toEqual(['Country']);
    expect(clearedBy(booked, typedFrom(booked))).toEqual([]);
  });

  it('does not make a hospital the agency the person was turned over to, and says that it goes', () => {
    const hospital = custodyRecord({ version: 'v1', answer: 'Hospital', placeName: 'Medical City' });
    const jail = withAnswer(hospital, typedFrom(hospital), 'Jail');
    for (const from of [typedFrom(hospital), jail]) {
      const agency = withAnswer(hospital, from, 'OtherAgency');
      expect(agency.placeName).toBe('');
      expect(clearedBy(hospital, agency)).toEqual(['Hospital']);
      expect(withAnswer(hospital, agency, 'Hospital').placeName).toBe('Medical City');
    }
    expect(clearedBy(hospital, jail)).toEqual(['Hospital']);
  });

  it('finds the name typed for each answer again', () => {
    const hospital = { ...withAnswer(blank, typed(), 'Hospital'), placeName: 'Medical City' };
    const agency = { ...withAnswer(blank, hospital, 'OtherAgency'), placeName: 'Allen Police Department' };
    const back = withAnswer(blank, withAnswer(blank, agency, 'Jail'), 'Hospital');
    expect(back.placeName).toBe('Medical City');
    expect(withAnswer(blank, back, 'OtherAgency').placeName).toBe('Allen Police Department');
    expect(toRequest(blank, agency, zone).placeName).toBe('Allen Police Department');
    // Each name that a save would leave out is said, though none is recorded.
    expect(clearedBy(blank, hospital)).toEqual([]);
    expect(clearedBy(blank, agency)).toEqual(['Hospital']);
    expect(clearedBy(blank, withAnswer(blank, agency, 'Jail'))).toEqual(['Hospital', 'Agency']);
    expect(clearedBy(blank, back)).toEqual(['Agency']);
  });

  it('is nothing to save when it is changed back', () => {
    expect(saysMore(booked, typedFrom(booked), zone)).toBe(false);
    expect(saysMore(booked, typed({ answer: 'OtherAgency' }, booked), zone)).toBe(true);
  });
});

describe('the times', () => {
  // 1:30 AM on Nov 1, 2026 happened twice in Chicago; this record holds the second.
  const second = custodyRecord({
    answer: 'Jail',
    bookedAt: { at: '2026-11-01T01:30:00', zone: 'CST', atUtc: '2026-11-01T07:30:00' },
  });

  it('sends a stored time back as it was read, and which of the two for one typed', () => {
    expect(typedFrom(second).choices).toEqual({ bookedAt: 'later' });
    expect(toRequest(second, typedFrom(second), zone).bookedAt).toEqual({ at: '2026-11-01T01:30:00', choice: null });
    const other = { ...typedFrom(second), choices: { bookedAt: 'earlier' as const } };
    expect(toRequest(second, other, zone).bookedAt).toEqual({ at: '2026-11-01T01:30:00', choice: 1 });
  });

  it('keeps no answer for another time, and finds it again when the stored one is typed back', () => {
    const moved = withTime(second, typedFrom(second), 'bookedAt', '2026-11-01T01:45');
    expect(moved.choices.bookedAt).toBeUndefined();
    expect(checkCustody(second, moved, zone, ask)).toEqual({
      bookedAtChoice: 'Choose which of the two times you mean.',
    });
    expect(checkCustody(second, moved, zone, { ambiguousLocalTime: 'Earlier' } as never)).toEqual({});
    expect(withTime(second, moved, 'bookedAt', '2026-11-01T01:30').choices.bookedAt).toBe('later');
  });

  it('refuses half a time and an hour the clocks skipped, only for a time that is asked', () => {
    const times = { ...typedFrom(blank).times, bookedAt: '2026-11-20T', releasedAt: '2026-03-08T02:30' };
    const errors = checkCustody(blank, typed({ answer: 'Jail', times }), zone, ask);
    expect(errors.bookedAt).toBe('Enter a date and time.');
    expect(errors.releasedAt).toMatch(/does not exist .* 2026-03-08 03:30/);
    expect(Object.keys(checkCustody(blank, typed({ answer: 'CitedAndReleased', times }), zone, ask))).toEqual([
      'releasedAt',
    ]);
    expect(checkCustody(blank, typed(), zone, ask)).toEqual({ answer: 'Say where the person went.' });
  });
});

describe('a refusal', () => {
  const refusal = (problem: object) => new ApiProblem(422, { status: 422, ...problem } as never);

  it('goes to the field its code names, whatever the field', () => {
    const read = (code: string) => refusedFields(refusal({ code, detail: 'No.' }), typed(), zone)?.errors;
    expect(read('arrest.custody.booked-at')).toEqual({ bookedAt: 'No.' });
    expect(read('arrest.custody.foreign-national')).toEqual({ foreignNational: 'No.' });
    // An archived arrest is no field's fault.
    expect(read('arrest.custody.archived')).toBeUndefined();
    expect(read('forbidden')).toBeUndefined();
  });

  it('asks which time the server means, also where this page read that the agency does not ask', () => {
    const times = { ...typedFrom(blank).times, bookedAt: '2026-11-01T01:30', releasedAt: '2026-11-20T09:00' };
    const read = refusedFields(
      refusal({
        code: 'validation',
        errors: { BookedAt: ['Twice.'], ReleasedAt: ['Bad.'], EntryTimeZoneId: ['Zone.'] },
      }),
      typed({ answer: 'Jail', times }),
      zone,
    );
    expect(read).toEqual({
      errors: { bookedAtChoice: 'Twice.', releasedAt: 'Bad.' },
      other: ['Zone.'],
      twice: ['bookedAt'],
    });
  });

  it('has every time in the request', () => {
    const all = Object.fromEntries(timeKeys.map((k) => [k, at('2026-11-20T10:00')]));
    const record = juvenileRecord(all, { answer: 'Jail', answers: blank.answers, foreignNational: true, ...all });
    const { juvenile, ...rest } = toRequest(record, typedFrom(record), zone);
    const sent: Record<string, unknown> = { ...rest, ...juvenile };
    for (const key of timeKeys) expect(sent[key]).toEqual({ at: '2026-11-20T10:00:00', choice: null });
  });
});

describe('a juvenile’s parts', () => {
  const full = juvenileRecord(
    {
      processingOfficeId: 'o1',
      processingInAt: at('2026-11-20T08:20'),
      processingOutAt: at('2026-11-20T10:00'),
      parentName: 'Alex Doe',
      parentRelation: 'Parent',
      parentToldAt: at('2026-11-20T08:40'),
      parentNote: 'By telephone.',
      courtOfficeToldAt: at('2026-11-20T09:00'),
      statementWarnedAt: at('2026-11-20T09:30'),
      statementWarnedBy: 'Hon. R. Ortiz',
      releasedToName: 'Alex Doe',
      releasedToRelation: 'Parent',
      returnPromised: false,
      caseHandling: 'Referred',
      caseHandledAt: at('2026-11-24T09:00'),
    },
    { version: 'v1', answer: 'ReleasedToAdult', releasedAt: at('2026-11-20T11:00') },
  );

  it('go back as they were read', () => {
    const { juvenile } = toRequest(full, typedFrom(full), zone);
    for (const [key, value] of Object.entries(juvenile ?? {})) {
      const read = full.juvenile?.[key as keyof typeof juvenile];
      expect([key, value]).toEqual([
        key,
        read && typeof read === 'object' ? { at: (read as { at: string }).at, choice: null } : read,
      ]);
    }
    expect(Object.keys(juvenile ?? {})).toHaveLength(16);
    expect(saysMore(full, typedFrom(full), zone)).toBe(false);
  });

  it('go with the answer that asked for them, by name', () => {
    const moved = withAnswer(full, typedFrom(full), 'School');
    expect(clearedBy(full, moved)).toEqual(['Released to', 'Who that is', 'Promised to bring the juvenile to court']);
    expect(toRequest(full, moved, zone).juvenile).toMatchObject({ releasedToName: null, parentName: 'Alex Doe' });
    // Taken back whole, nothing of it is sent.
    expect(toRequest(full, withAnswer(full, typedFrom(full), ''), zone)).toMatchObject({
      answer: null,
      juvenile: null,
    });
  });

  it('stay on an arrest that is no juvenile’s any more, but for what goes with its answer', () => {
    const adult: ArrestCustodyRecord = {
      ...full,
      answers: blank.answers.concat({ code: 'ReleasedToAdult', label: 'Released to', fields: ['released-at'] }),
      alwaysAsked: blank.alwaysAsked,
      juvenile: full.juvenile && { ...full.juvenile, applies: false },
    };
    const kept = typedFrom(adult);
    expect(clearedBy(adult, kept)).toEqual([]);
    expect(toRequest(adult, kept, zone).juvenile).toBeNull();
    expect(clearedBy(adult, withAnswer(adult, kept, 'Jail'))).toEqual([
      'Released to',
      'Who that is',
      'Promised to bring the juvenile to court',
    ]);
    expect(clearedBy(adult, { ...kept, clearJuvenile: true })).toHaveLength(15);
    expect(toRequest(adult, { ...kept, clearJuvenile: true }, zone).juvenile).toEqual({});
    expect(saysMore(adult, { ...kept, clearJuvenile: true }, zone)).toBe(true);
  });

  it('are named by a refusal under their own property', () => {
    const read = refusedFields(
      new ApiProblem(400, {
        status: 400,
        code: 'validation',
        errors: { 'Juvenile.ParentName': ['No.'], 'Juvenile.FacilityId': ['Gone.'], FacilityId: ['No jail.'] },
      }),
      typedFrom(full),
      zone,
    );
    expect(read?.errors).toEqual({ parentName: 'No.', juvenileFacilityId: 'Gone.', facilityId: 'No jail.' });
  });
});

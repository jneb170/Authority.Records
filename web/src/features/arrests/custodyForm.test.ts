// The custody record as typed, without the screen: what each answer asks, what a change of it clears, what a save sends
// and where a refusal goes.
import { ApiProblem } from '../../api/problems';
import {
  askedOf,
  checkCustody,
  clearedBy,
  custodyAnswers,
  refusedFields,
  saysMore,
  timeKeys,
  toRequest,
  typedFrom,
  withAnswer,
  withTime,
  type TypedCustody,
} from './custodyForm';
import { at, custodyRecord, custodyZone as zone } from './custodyFixtures';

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
    const record = custodyRecord({ answer: 'Jail', foreignNational: true, ...all });
    const sent = toRequest(record, typedFrom(record), zone);
    for (const key of timeKeys) expect(sent[key]).toEqual({ at: '2026-11-20T10:00:00', choice: null });
  });
});

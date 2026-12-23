// The custody record as it is typed (arrest to court PR 4): which questions each answer has, what a change of the answer
// takes away, and the save, which always sends the whole record (Documents/specs/arrest-to-court.md, D11). What an answer
// asks comes with the read; the rules (a time in the future, before the arrest) are the server's, refused by field.
import type { AgencySettings } from '../../api/agency';
import type { ApiProblem } from '../../api/problems';
import type { components } from '../../api/schema.gen';
import { yesNoText, yesNoValue } from '../../components/ChoiceField';
import { resolveLocal, toLocalInput, utcInstant } from '../../time/zonedTime';
import type { ArrestCustodyRecord, SaveArrestCustody } from './api';
import { AmbiguousChoice } from './arrestForm';
import { toWallInput } from './wallClock';

/**
 * Where a person can have gone (ArrestCustodyAnswers), for the new-arrest form, which has no arrest to read them from.
 * `asks` is the one more thing known when the arrest is entered.
 */
export const custodyAnswers = [
  { code: 'Jail', label: 'Taken to jail', asks: 'facility' },
  { code: 'CitedAndReleased', label: 'Cited and released', asks: undefined },
  { code: 'ReleasedWithoutCharges', label: 'Released without charges', asks: undefined },
  { code: 'Hospital', label: 'Held at a hospital', asks: 'place' },
  { code: 'OtherAgency', label: 'Turned over to another agency', asks: 'place' },
] as const;

/** What the new-arrest form asks, and could not save: the record's form starts from it, with why. */
export interface UnsavedCustody {
  answer: string;
  facilityId: string;
  placeName: string;
  problem: unknown;
}

/** BookingFacility has no default items: each agency names its own jails. */
export const noJails = 'No jails are listed yet. An administrator adds them to the Booking Facility picklist.';

export const custodyLimits = { place: 200, magistrateName: 100 } as const;

export const timeKeys = [
  'bookedAt',
  'medicalReleaseAt',
  'magistrateAt',
  'probableCauseAt',
  'releasedAt',
  'consularRightsAt',
  'consulateToldAt',
] as const;
export type TimeKey = (typeof timeKeys)[number];
export type FieldKey =
  | TimeKey
  | 'answer'
  | 'facilityId'
  | 'placeName'
  | 'magistrateName'
  | 'releaseMethodId'
  | 'affidavitWritten'
  | 'foreignNational'
  | 'countryId';
export type WhichTime = 'earlier' | 'later';

/** Each field's name in the read's lists and in a refusal (ArrestCustodyFields), in the order they are asked. */
const codes: Record<FieldKey, string> = {
  answer: 'answer',
  facilityId: 'facility',
  placeName: 'place',
  bookedAt: 'booked-at',
  medicalReleaseAt: 'medical-release-at',
  magistrateAt: 'magistrate-at',
  probableCauseAt: 'probable-cause-at',
  magistrateName: 'magistrate-name',
  releasedAt: 'released-at',
  releaseMethodId: 'release-method',
  affidavitWritten: 'affidavit',
  foreignNational: 'foreign-national',
  countryId: 'country',
  consularRightsAt: 'consular-rights-at',
  consulateToldAt: 'consulate-told-at',
};
const allKeys = Object.keys(codes) as FieldKey[];
const consular: readonly FieldKey[] = ['countryId', 'consularRightsAt', 'consulateToldAt'];

export const placeLabel = (answer: string) =>
  answer === 'Hospital' ? 'Hospital' : answer === 'OtherAgency' ? 'Agency' : 'Hospital or agency';

/** What each field is called, on the form, in the summary and in the record as read: the server's words, which a refusal has too. */
export const custodyLabels = (answer: string): Record<FieldKey, string> => ({
  answer: 'Where the person went',
  facilityId: 'Jail',
  placeName: placeLabel(answer),
  bookedAt: 'Booked at',
  medicalReleaseAt: 'Medical release',
  magistrateAt: 'Seen by a magistrate',
  probableCauseAt: 'Probable cause found',
  magistrateName: 'Magistrate',
  releasedAt: 'Released at',
  releaseMethodId: 'How released',
  affidavitWritten: 'Probable cause affidavit written',
  foreignNational: 'Foreign national?',
  countryId: 'Country',
  consularRightsAt: 'Told of the consulate',
  consulateToldAt: 'Consulate told',
});

export interface TypedCustody {
  /** '' while nobody has said. */
  answer: string;
  facilityId: string;
  placeName: string;
  /** The answer `placeName` was given under: a hospital's name is not an agency's. */
  placeOf: string;
  /** The names typed under the other answers, so that going back to one finds its own again. Never sent. */
  otherPlaces: Readonly<Record<string, string>>;
  magistrateName: string;
  releaseMethodId: string;
  affidavitWritten: boolean;
  /** 'yes', 'no' or '' while not answered. */
  foreignNational: string;
  countryId: string;
  /** On the clock of the record's zone, as a date-and-time field gives them. */
  times: Record<TimeKey, string>;
  /** Which of the two, for a time that happened twice. */
  choices: Partial<Record<TimeKey, WhichTime | undefined>>;
}

/** Which of the two times a stored one is; undefined for a time that happened once. */
function storedChoice(record: ArrestCustodyRecord, key: TimeKey): WhichTime | undefined {
  const stored = record[key];
  const read = stored && resolveLocal(toWallInput(stored.at), record.timeZoneId);
  if (!read || read.kind !== 'ambiguous') return undefined;
  return utcInstant(stored.atUtc) >= read.later.instant ? 'later' : 'earlier';
}

export function typedFrom(record: ArrestCustodyRecord): TypedCustody {
  const choices: TypedCustody['choices'] = {};
  for (const key of timeKeys) {
    const which = storedChoice(record, key);
    if (which) choices[key] = which;
  }
  return {
    answer: record.answer ?? '',
    facilityId: record.facilityId ?? '',
    placeName: record.placeName ?? '',
    placeOf: record.answer ?? '',
    otherPlaces: {},
    magistrateName: record.magistrateName ?? '',
    releaseMethodId: record.releaseMethodId ?? '',
    affidavitWritten: record.affidavitWritten,
    foreignNational: yesNoText(record.foreignNational),
    countryId: record.countryId ?? '',
    times: Object.fromEntries(timeKeys.map((key) => [key, toWallInput(record[key]?.at)])) as Record<TimeKey, string>,
    choices,
  };
}

/**
 * Another answer: a hospital and an agency share one field, so the name of the one is not kept as the name of the other.
 * What was typed or recorded for each comes back with its answer.
 */
export function withAnswer(record: ArrestCustodyRecord, typed: TypedCustody, answer: string): TypedCustody {
  const asksPlace = record.answers.find((a) => a.code === answer)?.fields.includes(codes.placeName) ?? false;
  if (!asksPlace || typed.placeOf === answer) return { ...typed, answer };
  return {
    ...typed,
    answer,
    placeOf: answer,
    placeName: typed.otherPlaces[answer] ?? ((record.answer === answer && record.placeName) || ''),
    otherPlaces: { ...typed.otherPlaces, [typed.placeOf]: typed.placeName },
  };
}

/** A time typed: the answer for a time that happened twice belongs to the time it was given for, never to another. */
export function withTime(record: ArrestCustodyRecord, typed: TypedCustody, key: TimeKey, value: string): TypedCustody {
  const which = value === toWallInput(record[key]?.at) ? storedChoice(record, key) : undefined;
  return {
    ...typed,
    times: { ...typed.times, [key]: value },
    choices: { ...typed.choices, [key]: which },
  };
}

/** The questions asked for what is typed now. Without an answer there is only that one. */
export function askedOf(record: ArrestCustodyRecord, typed: TypedCustody): ReadonlySet<FieldKey> {
  const answer = record.answers.find((a) => a.code === typed.answer);
  if (!answer) return new Set(['answer']);
  const asked = [...answer.fields, ...record.alwaysAsked];
  return new Set(
    allKeys.filter(
      (key) =>
        key === 'answer' ||
        (asked.includes(codes[key]) && (!consular.includes(key) || typed.foreignNational === 'yes')),
    ),
  );
}

const holds = (typed: TypedCustody, key: FieldKey): boolean =>
  key in typed.times ? typed.times[key as TimeKey] !== '' : Boolean(typed[key as Exclude<FieldKey, TimeKey>]);

/** What is typed, or was recorded, that a save would now leave out, by its name: the server refuses a part not asked. */
export function clearedBy(record: ArrestCustodyRecord, typed: TypedCustody): string[] {
  const asked = askedOf(record, typed);
  const labels = custodyLabels(typed.answer);
  // A place goes with its answer, recorded or only typed, also where the new one asks for a place of its own. Each is named as
  // its answer named it: a hospital's "Hospital" when the person is now said to be in jail.
  const named = Object.entries({ ...typed.otherPlaces, [typed.placeOf]: typed.placeName })
    .filter(([, name]) => name.trim())
    .map(([answer]) => answer);
  if (record.answer && record.placeName) named.push(record.answer);
  const places = new Set(named.filter((answer) => answer !== typed.answer).map(placeLabel));
  return allKeys.flatMap((key) =>
    key === 'placeName' ? [...places] : !asked.has(key) && holds(typed, key) ? [labels[key].replace(/\?$/, '')] : [],
  );
}

/** Anything a save would change. */
export const saysMore = (record: ArrestCustodyRecord, typed: TypedCustody, zone: string) =>
  JSON.stringify(toRequest(record, typed, zone)) !== JSON.stringify(toRequest(record, typedFrom(record), zone));

type Modes = Pick<AgencySettings, 'ambiguousLocalTime' | 'nonexistentLocalTime'>;

export const choiceKey = (key: TimeKey) => `${key}Choice` as const;

/** The times that happened twice, where the agency asks which one is meant. */
export const happenedTwice = (typed: TypedCustody, key: TimeKey, zone: string) =>
  resolveLocal(typed.times[key], zone)?.kind === 'ambiguous';
export const asksWhich = (modes: Partial<Modes>) => (modes.ambiguousLocalTime ?? 'Ask') === 'Ask';

/** What can be said before anything is sent, by field. */
export function checkCustody(
  record: ArrestCustodyRecord,
  typed: TypedCustody,
  zone: string,
  modes: Partial<Modes>,
): Record<string, string> {
  const errors: Record<string, string> = {};
  if (!typed.answer && !record.answer) errors.answer = 'Say where the person went.';
  const asked = askedOf(record, typed);
  const before = typedFrom(record);
  for (const key of timeKeys) {
    const value = typed.times[key];
    if (!asked.has(key) || !value) continue;
    const read = resolveLocal(value, zone);
    if (!read) errors[key] = 'Enter a date and time.';
    else if (value === before.times[key] && typed.choices[key] === before.choices[key]) continue;
    else if (read.kind === 'nonexistent' && (modes.nonexistentLocalTime ?? 'Reject') === 'Reject')
      errors[key] =
        `That time does not exist in ${zone}: the clocks went forward. Did you mean ${toLocalInput(read.shifted.instant, zone).replace('T', ' ')}?`;
    else if (read.kind === 'ambiguous' && asksWhich(modes) && !typed.choices[key])
      errors[choiceKey(key)] = 'Choose which of the two times you mean.';
  }
  return errors;
}

/** The whole record, with only what the answer asks. A time as it was read goes back as it was read, to stay the same instant. */
export function toRequest(record: ArrestCustodyRecord, typed: TypedCustody, zone: string): SaveArrestCustody {
  const asked = askedOf(record, typed);
  const text = (key: FieldKey, value: string) => (asked.has(key) && value.trim() ? value.trim() : null);
  const time = (key: TimeKey): components['schemas']['CustodyTimeRequest'] | null => {
    const value = typed.times[key];
    if (!asked.has(key) || !value) return null;
    const stored = record[key];
    if (stored && value === toWallInput(stored.at) && typed.choices[key] === storedChoice(record, key))
      return { at: stored.at, choice: null };
    const which = resolveLocal(value, zone)?.kind === 'ambiguous' ? typed.choices[key] : undefined;
    return {
      at: `${value}:00`,
      choice: which ? (which === 'later' ? AmbiguousChoice.standard : AmbiguousChoice.daylight) : null,
    };
  };
  return {
    expectedVersion: record.version ?? null,
    answer: typed.answer || null,
    facilityId: text('facilityId', typed.facilityId),
    placeName: text('placeName', typed.placeName),
    bookedAt: time('bookedAt'),
    medicalReleaseAt: time('medicalReleaseAt'),
    magistrateAt: time('magistrateAt'),
    magistrateName: text('magistrateName', typed.magistrateName),
    probableCauseAt: time('probableCauseAt'),
    releasedAt: time('releasedAt'),
    releaseMethodId: text('releaseMethodId', typed.releaseMethodId),
    affidavitWritten: asked.has('affidavitWritten') && typed.affidavitWritten,
    foreignNational: asked.has('foreignNational') ? yesNoValue(typed.foreignNational) : null,
    countryId: text('countryId', typed.countryId),
    consularRightsAt: time('consularRightsAt'),
    consulateToldAt: time('consulateToldAt'),
    entryTimeZoneId: zone,
  };
}

const prefix = 'arrest.custody.';

/**
 * The fields a refused save names: a 422 by its code (`arrest.custody.booked-at`), a 400 by the property of a time the
 * clocks skipped or repeated (`BookedAt`). `twice` holds the times refused that happened twice, to be asked for even
 * where this page read that the agency does not ask. Undefined when the refusal is about no field here.
 */
export function refusedFields(
  problem: ApiProblem,
  typed: TypedCustody,
  zone: string,
): { errors: Record<string, string>; other: string[]; twice: TimeKey[] } | undefined {
  const code = problem.code ?? '';
  const named = code.startsWith(prefix) ? allKeys.find((k) => codes[k] === code.slice(prefix.length)) : undefined;
  if (named) return { errors: { [named]: problem.message }, other: [], twice: [] };
  if (code !== 'validation') return undefined;
  const errors: Record<string, string> = {};
  const other: string[] = [];
  const twice: TimeKey[] = [];
  for (const [property, messages] of Object.entries(problem.problem.errors ?? {})) {
    const key = allKeys.find((k) => k.toLowerCase() === property.split('.')[0]?.toLowerCase());
    if (!key) other.push(messages.join(' '));
    else if (key in typed.times && happenedTwice(typed, key as TimeKey, zone)) {
      twice.push(key as TimeKey);
      errors[choiceKey(key as TimeKey)] = messages.join(' ');
    } else errors[key] = messages.join(' ');
  }
  if (Object.keys(errors).length === 0 && other.length === 0 && problem.problem.detail)
    other.push(problem.problem.detail);
  return { errors, other, twice };
}

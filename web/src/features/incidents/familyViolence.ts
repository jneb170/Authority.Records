// An incident's family violence section as it is typed (post-MVP item 7, Documents/specs/family-violence.md): which
// questions an answer has, what a save takes away, and the save, which always sends the whole section (D11). The answers,
// the people who can be listed, the points and the law come with the read; what is refused is the server's to say, by field.
import { queryOptions } from '@tanstack/react-query';
import type { AgencySettings } from '../../api/agency';
import { api, unwrap } from '../../api/client';
import type { ApiProblem } from '../../api/problems';
import type { components } from '../../api/schema.gen';
import { yesNoText, yesNoValue } from '../../components/ChoiceField';
import { happenedTwice, storedWhich, timeIssue, timeToSend, type WhichTime } from '../../time/enteredTime';
import { toWallInput } from '../../time/wallClock';
import { utcInstant } from '../../time/zonedTime';
import { incidentKeys } from './api';
import { roleText } from './people';

export type FamilyViolence = components['schemas']['FamilyViolenceDto'];
export type FamilyViolencePoint = components['schemas']['FamilyViolencePointDto'];
type RecordedVictim = components['schemas']['FamilyViolenceVictimDto'];
type RecordedTime = components['schemas']['CustodyTimeDto'];
type SaveFamilyViolence = components['schemas']['FamilyViolenceRequest'];

/** Under the readiness key: what changes that (a person, a relationship, a charge) can put the section to the officer. */
export const familyViolenceKey = (incidentId: string) =>
  [...incidentKeys.readiness(incidentId), 'family-violence'] as const;

export const familyViolenceQuery = (incidentId: string) =>
  queryOptions({
    queryKey: familyViolenceKey(incidentId),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/incidents/{id}/family-violence', { signal, params: { path: { id: incidentId } } })),
  });

/** Saves the whole section by itself, over the version it was read with, under the report's lock. */
export const saveFamilyViolence = (incidentId: string, body: SaveFamilyViolence) =>
  unwrap(() => api.PUT('/api/v1/incidents/{id}/family-violence', { params: { path: { id: incidentId } }, body }));

export const familyViolenceFormId = 'family-violence';
export const familyViolenceHeadingId = 'sec-family-violence';

/** The server's words for each question (FamilyViolenceFields.Label), which a refusal has too. */
export const sectionLabels = {
  answer: 'Is this family violence?',
  victims: 'Victims',
  childrenPresent: 'Children present',
  deadlyWeapon: 'Deadly weapon used or shown',
  earlierViolence: 'Earlier family violence between them',
  orderRequestedBy: 'Emergency protective order asked for by',
  fosterHome: 'The address is a foster home, or somebody involved lives at one',
  fosterHomeReportedAt: 'Told Family and Protective Services',
  suspectMilitary: 'The suspect is in the military',
  militaryNoticeAt: 'Notice sent to the military',
} as const;
export type SectionField = keyof typeof sectionLabels;

export const victimLabels = {
  involvementId: 'Victim',
  notice: 'Written notice given to the victim?',
  noticeGivenAt: 'Written notice given',
  noticeNotGiven: 'Why the notice was not given',
  breathingImpeded: 'Breathing or circulation impeded',
  injury: 'Injury',
  injuriesPhotographed: 'Injuries photographed',
  lethality: 'Lethality assessment',
} as const;
export type VictimField = keyof typeof victimLabels;

/** What each point is about (FamilyViolencePoints), above its sentence. One not known here has the sentence alone. */
const pointLabels: Partial<Record<string, string>> = {
  answer: 'Family violence?',
  victims: 'Victims',
  notice: 'Written notice',
  unlisted: 'Victim not listed',
  relationship: 'Relationship',
  breathing: 'Breathing impeded',
  'emergency-order': 'Emergency protective order',
  photos: 'Photographs',
  lethality: 'Lethality assessment',
  'foster-home': 'Foster home',
  'military-notice': 'Notice to the military',
};
export const pointLabel = (point: FamilyViolencePoint) => pointLabels[point.code] ?? 'Family violence';

/** How a point stands, in words. A deadline that passed while the page was open is past, whatever the read said. */
export function pointState(point: FamilyViolencePoint, now: number, format: (time: RecordedTime) => string) {
  const at = point.dueAt && format(point.dueAt);
  const past = point.state === 'past' || (point.state === 'due' && point.dueAt && utcInstant(point.dueAt.atUtc) < now);
  if (past) return { tone: 'past', text: at ? `Was due by ${at}` : 'Past due' } as const;
  if (point.state === 'due') return { tone: 'due', text: at ? `Due by ${at}` : 'Due' } as const;
  if (point.state === 'missing') return { tone: 'due', text: 'Still to do' } as const;
  return { tone: 'note', text: 'Note' } as const;
}

/** A person as the section names them: by their role and number, with the name where the report's people give it. */
export const personLabel = (
  person: Pick<FamilyViolence['people'][number], 'involvementId' | 'roleLabel' | 'sequenceNumber'>,
  names: ReadonlyMap<string, string>,
) => {
  const name = names.get(person.involvementId);
  return name ? `${roleText(person)}: ${name}` : roleText(person);
};

/** A time as typed: its value, and which of the two it is where the clocks repeated it. */
export interface TypedTime {
  value: string;
  which?: WhichTime | undefined;
}

export interface TypedVictim {
  /** 'yes', 'no' or '' while nobody has said. */
  notice: string;
  noticeGivenAt: TypedTime;
  noticeNotGiven: string;
  breathingImpeded: string;
  injury: string;
  injuriesPhotographed: string;
  lethality: string;
}

export interface TypedSection {
  /** '' while nobody has said. */
  answer: string;
  childrenPresent: string;
  deadlyWeapon: string;
  earlierViolence: string;
  orderRequestedBy: string;
  fosterHome: string;
  fosterHomeReportedAt: TypedTime;
  suspectMilitary: string;
  militaryNoticeAt: TypedTime;
  /** The people listed as victims, by their entry on the report. */
  listed: readonly string[];
  /** What is typed of each person, kept while one is taken off the list, so that putting them back loses nothing. */
  victims: Readonly<Record<string, TypedVictim>>;
}

const noVictim: TypedVictim = {
  notice: '',
  noticeGivenAt: { value: '' },
  noticeNotGiven: '',
  breathingImpeded: '',
  injury: '',
  injuriesPhotographed: '',
  lethality: '',
};
export const victimOf = (typed: TypedSection, id: string) => typed.victims[id] ?? noVictim;

export const isConcern = (answer: string) => answer === 'Yes' || answer === 'Possible';
/** An injury there is something to photograph of (FamilyViolenceInjuries.IsInjury). */
export const isInjury = (injury: string) => injury !== '' && injury !== 'None';

const typedTime = (time: RecordedTime | null, zone: string): TypedTime => ({
  value: toWallInput(time?.at),
  which: storedWhich(time, zone),
});

export function typedFrom(record: FamilyViolence): TypedSection {
  const zone = record.timeZoneId;
  return {
    answer: record.answer ?? '',
    childrenPresent: yesNoText(record.childrenPresent),
    deadlyWeapon: yesNoText(record.deadlyWeapon),
    earlierViolence: record.earlierViolence ?? '',
    orderRequestedBy: record.orderRequestedBy ?? '',
    fosterHome: yesNoText(record.fosterHome),
    fosterHomeReportedAt: typedTime(record.fosterHomeReportedAt, zone),
    suspectMilitary: yesNoText(record.suspectMilitary),
    militaryNoticeAt: typedTime(record.militaryNoticeAt, zone),
    listed: record.victims.map((v) => v.involvementId),
    victims: Object.fromEntries(
      record.victims.map((v) => [
        v.involvementId,
        {
          notice: v.noticeGivenAt ? 'yes' : v.noticeNotGiven ? 'no' : '',
          noticeGivenAt: typedTime(v.noticeGivenAt, zone),
          noticeNotGiven: v.noticeNotGiven ?? '',
          breathingImpeded: yesNoText(v.breathingImpeded),
          injury: v.injury ?? '',
          injuriesPhotographed: yesNoText(v.injuriesPhotographed),
          lethality: v.lethality ?? '',
        },
      ]),
    ),
  };
}

/** The answer chosen. A yes or a "may be" where there was none lists the report's victims, unless somebody is listed already. */
export function withAnswer(record: FamilyViolence, typed: TypedSection, answer: string): TypedSection {
  const begins = isConcern(answer) && !isConcern(typed.answer) && typed.listed.length === 0;
  return {
    ...typed,
    answer,
    listed: begins ? record.people.filter((p) => p.isVictim).map((p) => p.involvementId) : typed.listed,
  };
}

/** Listed or taken off, in the order the report has them. */
export const withListed = (record: FamilyViolence, typed: TypedSection, id: string, listed: boolean): TypedSection => ({
  ...typed,
  listed: record.people
    .map((p) => p.involvementId)
    .filter((person) => (person === id ? listed : typed.listed.includes(person))),
});

export const withVictim = (typed: TypedSection, id: string, change: Partial<TypedVictim>): TypedSection => ({
  ...typed,
  victims: { ...typed.victims, [id]: { ...victimOf(typed, id), ...change } },
});

/**
 * The lethality results a victim can be given: all where the agency makes the assessments; elsewhere only the one recorded before they were
 * switched off, to keep or clear; and none where nothing is asked.
 */
export const lethalityChoices = (record: FamilyViolence, id: string) => {
  const kept = record.victims.find((v) => v.involvementId === id)?.lethality;
  return record.choices.lethalityResults.filter((c) => record.asksLethality || c.code === kept);
};

/** The two questions that only one state's law asks can be answered; where no such law is on file, what is left is cleared. */
export const asksStateLaw = (record: FamilyViolence) => record.law !== null;

/** Whether saving takes away something typed or recorded that a "no" does not keep: all but the written notice (D13). */
export function noTakesAway(typed: TypedSection): boolean {
  return (
    typed.answer === 'No' &&
    [
      typed.childrenPresent,
      typed.deadlyWeapon,
      typed.earlierViolence,
      typed.orderRequestedBy,
      typed.fosterHome,
      typed.suspectMilitary,
      ...typed.listed.flatMap((id) => {
        const v = victimOf(typed, id);
        return [v.breathingImpeded, v.injury, v.lethality];
      }),
    ].some(Boolean)
  );
}

/** Without the people taken off the report since the form was opened: nothing on the screen could unlist one. */
export const stillOnReport = (record: FamilyViolence, typed: TypedSection): TypedSection => ({
  ...typed,
  listed: typed.listed.filter((id) => record.people.some((p) => p.involvementId === id)),
});

/** The victims a save sends: under a "no", those whose notice is answered. */
const sentVictims = (record: FamilyViolence, typed: TypedSection) =>
  stillOnReport(record, typed).listed.filter((id) => typed.answer !== 'No' || victimOf(typed, id).notice);

export function toRequest(record: FamilyViolence, typed: TypedSection): SaveFamilyViolence {
  const zone = record.timeZoneId;
  const concerns = isConcern(typed.answer);
  const code = (value: string) => (concerns && value ? value : null);
  const yes = (value: string) => (concerns ? yesNoValue(value) : null);
  const time = (typedTime: TypedTime, stored: RecordedTime | null | undefined, asked: boolean) =>
    asked && typedTime.value ? timeToSend(typedTime.value, typedTime.which, stored, zone) : null;
  return {
    expectedVersion: record.version,
    answer: typed.answer || null,
    childrenPresent: yes(typed.childrenPresent),
    deadlyWeapon: yes(typed.deadlyWeapon),
    earlierViolence: code(typed.earlierViolence),
    orderRequestedBy: code(typed.orderRequestedBy),
    fosterHome: yes(typed.fosterHome),
    fosterHomeReportedAt: time(
      typed.fosterHomeReportedAt,
      record.fosterHomeReportedAt,
      concerns && typed.fosterHome === 'yes',
    ),
    suspectMilitary: yes(typed.suspectMilitary),
    militaryNoticeAt: time(
      typed.militaryNoticeAt,
      record.militaryNoticeAt,
      concerns && typed.suspectMilitary === 'yes',
    ),
    victims: sentVictims(record, typed).map((id) => {
      const v = victimOf(typed, id);
      const stored = record.victims.find((r) => r.involvementId === id);
      return {
        involvementId: id,
        noticeGivenAt: time(v.noticeGivenAt, stored?.noticeGivenAt, v.notice === 'yes'),
        noticeNotGiven: v.notice === 'no' && v.noticeNotGiven ? v.noticeNotGiven : null,
        breathingImpeded: yes(v.breathingImpeded),
        injury: code(v.injury),
        injuriesPhotographed: isInjury(v.injury) ? yes(v.injuriesPhotographed) : null,
        lethality: code(v.lethality),
      };
    }),
    entryTimeZoneId: zone,
  };
}

/** The save that takes the whole section back, as if nobody had answered. */
export const clearRequest = (record: FamilyViolence): SaveFamilyViolence => ({
  ...toRequest(record, { ...typedFrom(record), answer: '', listed: [] }),
});

/** Anything a save would change. */
export const saysMore = (record: FamilyViolence, typed: TypedSection) =>
  JSON.stringify(toRequest(record, typed)) !== JSON.stringify(toRequest(record, typedFrom(record))) ||
  // "Yes, the notice was given" without its time yet is input too.
  typed.listed.some((id) => victimOf(typed, id).notice !== victimOf(typedFrom(record), id).notice);

/** A field's key among the errors, which its id is made of: `noticeGivenAt` of a victim is `<their entry>.noticeGivenAt`. */
export const victimKey = (id: string, field: VictimField) => `${id}.${field}`;
export const whichKey = (key: string) => `${key}.which`;

export interface TimeEntry {
  key: string;
  typed: TypedTime;
  stored: RecordedTime | null | undefined;
}

/** The times the form asks for now. */
export function askedTimes(record: FamilyViolence, typed: TypedSection): TimeEntry[] {
  const victims = typed.listed
    .filter((id) => typed.answer && victimOf(typed, id).notice === 'yes')
    .map((id) => ({
      key: victimKey(id, 'noticeGivenAt'),
      typed: victimOf(typed, id).noticeGivenAt,
      stored: record.victims.find((v) => v.involvementId === id)?.noticeGivenAt,
    }));
  if (!isConcern(typed.answer)) return victims;
  return [
    ...victims,
    ...(typed.fosterHome === 'yes'
      ? [{ key: 'fosterHomeReportedAt', typed: typed.fosterHomeReportedAt, stored: record.fosterHomeReportedAt }]
      : []),
    ...(typed.suspectMilitary === 'yes'
      ? [{ key: 'militaryNoticeAt', typed: typed.militaryNoticeAt, stored: record.militaryNoticeAt }]
      : []),
  ];
}

/** The fields that come and go with other answers, by their keys, for those on screen now. An error about one goes with it. */
export function shownFields(typed: TypedSection): ReadonlySet<string> {
  const concerns = isConcern(typed.answer);
  const shown = new Set<string>();
  const add = (key: string, when: boolean) => {
    if (when) shown.add(key).add(whichKey(key));
  };
  for (const id of typed.answer ? typed.listed : []) {
    const v = victimOf(typed, id);
    add(victimKey(id, 'involvementId'), true);
    add(victimKey(id, 'noticeGivenAt'), v.notice === 'yes');
    add(victimKey(id, 'noticeNotGiven'), v.notice === 'no');
    for (const field of ['breathingImpeded', 'injury', 'lethality'] as const) add(victimKey(id, field), concerns);
    add(victimKey(id, 'injuriesPhotographed'), concerns && isInjury(v.injury));
  }
  for (const field of [
    'childrenPresent',
    'deadlyWeapon',
    'earlierViolence',
    'orderRequestedBy',
    'fosterHome',
    'suspectMilitary',
  ] as const)
    add(field, concerns);
  add('fosterHomeReportedAt', concerns && typed.fosterHome === 'yes');
  add('militaryNoticeAt', concerns && typed.suspectMilitary === 'yes');
  return shown;
}

/** The errors left once a question is answered: one goes when its field is answered anew, or with the answer that asked for it. */
export function errorsLeft(
  errors: Readonly<Record<string, string>>,
  before: TypedSection,
  after: TypedSection,
  answered: readonly string[],
): Record<string, string> {
  const [was, is] = [shownFields(before), shownFields(after)];
  const gone = (key: string) => answered.includes(key) || (was.has(key) && !is.has(key));
  return Object.fromEntries(Object.entries(errors).filter(([key]) => !gone(key)));
}

/** What can be said before anything is sent, by the field's key. */
export function checkSection(
  record: FamilyViolence,
  typed: TypedSection,
  modes: Partial<Pick<AgencySettings, 'ambiguousLocalTime' | 'nonexistentLocalTime'>>,
): Record<string, string> {
  const errors: Record<string, string> = {};
  if (!typed.answer) errors.answer = 'Say whether this is family violence.';
  for (const id of typed.answer ? typed.listed : []) {
    const v = victimOf(typed, id);
    if (v.notice === 'yes' && !v.noticeGivenAt.value)
      errors[victimKey(id, 'noticeGivenAt')] = 'Enter when the notice was given.';
    if (v.notice === 'no' && !v.noticeNotGiven)
      errors[victimKey(id, 'noticeNotGiven')] = 'Choose why the notice was not given.';
  }
  for (const time of askedTimes(record, typed)) {
    const { value, which } = time.typed;
    // One left as it was read is sent back as it was read, whatever the clocks did.
    if (!value || (value === toWallInput(time.stored?.at) && which === storedWhich(time.stored, record.timeZoneId)))
      continue;
    const issue = timeIssue(value, which, record.timeZoneId, modes);
    if (issue.time) errors[time.key] = issue.time;
    if (issue.which) errors[whichKey(time.key)] = issue.which;
  }
  return errors;
}

/** What each error is called in the summary. */
export function errorLabels(
  record: FamilyViolence,
  typed: TypedSection,
  names: ReadonlyMap<string, string>,
): Record<string, string> {
  const labels: Record<string, string> = { ...sectionLabels };
  for (const person of record.people)
    for (const field of Object.keys(victimLabels) as VictimField[])
      labels[victimKey(person.involvementId, field)] = `${personLabel(person, names)}, ${victimLabels[field]}`;
  for (const { key } of askedTimes(record, typed)) labels[whichKey(key)] = `${labels[key]}, which time`;
  return labels;
}

/**
 * The fields a refused save names (`Victims[0].NoticeGivenAt`, `FosterHomeReportedAt`), by their keys here; a victim's by
 * the person the save sent in that place. `twice` holds the times refused that happened twice, to be asked for even where
 * this page read that the agency does not ask. Undefined when the refusal is about no field.
 */
export function refusedFields(
  problem: ApiProblem,
  sent: SaveFamilyViolence,
  zone: string,
): { errors: Record<string, string>; other: string[]; twice: string[] } | undefined {
  if (problem.code !== 'validation') return undefined;
  const errors: Record<string, string> = {};
  const other: string[] = [];
  const twice: string[] = [];
  const find = <T extends string>(labels: Record<T, string>, name: string) =>
    (Object.keys(labels) as T[]).find((k) => k.toLowerCase() === name.toLowerCase());
  for (const [property, messages] of Object.entries(problem.problem.errors ?? {})) {
    const message = messages.join(' ');
    const [, index, name] = /^(?:section\.)?victims\[(\d+)\]\.(\w+)$/i.exec(property) ?? [];
    let key: string | undefined;
    let at: string | undefined;
    if (index !== undefined && name !== undefined) {
      const victim = sent.victims?.[Number(index)];
      const field = find(victimLabels, name);
      if (victim && field) key = victimKey(victim.involvementId, field);
      if (field === 'noticeGivenAt') at = victim?.noticeGivenAt?.at;
    } else {
      const field = find(sectionLabels, property.replace(/^section\./i, ''));
      key = field;
      if (field === 'fosterHomeReportedAt' || field === 'militaryNoticeAt') at = sent[field]?.at;
    }
    if (!key) other.push(message);
    else if (at && happenedTwice(toWallInput(at), zone)) {
      twice.push(key);
      errors[whichKey(key)] = message;
    } else errors[key] = message;
  }
  if (Object.keys(errors).length === 0 && other.length === 0 && problem.problem.detail)
    other.push(problem.problem.detail);
  return { errors, other, twice };
}

/** What the read calls an answer. */
export const choiceLabel = (choices: readonly { code: string; label: string }[], code: string | null) =>
  code === null ? null : (choices.find((c) => c.code === code)?.label ?? code);

export type { RecordedVictim, RecordedTime, SaveFamilyViolence };

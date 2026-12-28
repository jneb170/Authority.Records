// The one save of a new report (roadmap 4.13, entry by type, E19 to E22), apart from the page so each rule has a test:
// the body of `POST /api/v1/incidents/start` from what the page holds, the duplicate questions of its 409 and where each
// answer goes, the part of the page a refusal names, and what a draft that was saved by an earlier try does not hold.
import { ApiProblem, type ProblemDetails } from '../../../api/problems';
import type { components } from '../../../api/schema.gen';
import type { AgencySettings } from '../../../api/agency';
import type { DuplicateProblem, DuplicateReview } from '../../../components/DuplicateReview';
import type { Charge, Incident, PossibleDuplicate } from '../api';
import { instantIso, occurredOnIso, type IncidentFormValues } from '../incidentForm';
import { unidentifiedNameRequest, unidentifiedRowRequest, type UnidentifiedValues } from '../unidentified';
import type { EntryChoice } from './api';

export type StartReportRequest = components['schemas']['StartReportRequest'];
export type StartReportResponse = components['schemas']['StartReportResponse'];

export const startCodes = {
  questions: 'report.possible-duplicates',
  alreadyStarted: 'report.already-started',
} as const;

/** The title the page gives the report's first narrative: the page asks for the text alone. */
export const narrativeTitle = 'Narrative';

/** A person typed in on the page, not on file yet: what an officer has at the scene. */
export interface NewPerson {
  lastName: string;
  firstName: string;
  middleName: string;
  /** A calendar date, `yyyy-mm-dd`, or empty. */
  dateOfBirth: string;
  phone: string;
}

/** A person on the page. Nothing of them is saved until the report is. */
export interface StagedPerson {
  /** The page's own key for the entry, made once and the same in every try. */
  ref: string;
  /** The name record, for a person on file, or for a new one answered "Use this one". */
  nameId?: string | undefined;
  recordNumber?: number | undefined;
  /** As the page shows them. */
  label: string;
  fresh?: NewPerson | undefined;
  /** Somebody not identified, as described: never matched with a name on file, so never a question. */
  unidentified?: UnidentifiedValues | undefined;
  roleIds: string[];
  /** The answers to this person's duplicate question (E21). */
  review?: DuplicateReview | undefined;
  /** Other new entries of the page that the officer said are somebody else. */
  differentFromRefs: string[];
}

/**
 * A person being typed in under Who and not yet put on the page's list. It is not on the report until "Add to the report",
 * so the page holds its save, and its leaving, while one has anything in it: it is never dropped in silence.
 */
export type TypedPerson = (
  { kind: 'person'; values: NewPerson } | { kind: 'unidentified'; values: UnidentifiedValues }
) & {
  /** The entry on the list being changed; left out, a new one. */
  ref?: string | undefined;
};

/** Whether anything is typed in it, or an entry of the list is open to change. */
export const holdsTyped = (typed: TypedPerson | undefined) =>
  typed !== undefined && (typed.ref !== undefined || Object.values(typed.values).some((v) => v.trim() !== ''));

/** Everything the page holds at a save. */
export interface EntryPage {
  startKey: string;
  type: Pick<EntryChoice, 'id' | 'putsChargeOn' | 'charges'>;
  /** The type was switched off while the page was open, and the officer saves the report without one, as a blank report. */
  withoutType?: boolean | undefined;
  /** False once the officer took the type's charge off. */
  keepsTypeCharge: boolean;
  callId: string | undefined;
  values: IncidentFormValues;
  /** Reported on as the page opened it is not sent: the server takes its own minute (post-MVP item 2). */
  reportedOnTouched: boolean;
  people: readonly StagedPerson[];
  charges: readonly Pick<Charge, 'id'>[];
  narrative: string;
  /** The kind the template that was inserted names (post-MVP item 12), where the agency has that kind. */
  narrativeKindId?: string | undefined;
  /** Reports the officer said are of another event. */
  notTheSameReportAs: readonly string[];
}

type TimeModes = Pick<AgencySettings, 'ambiguousLocalTime' | 'nonexistentLocalTime'>;

/** The type's charge, where the list says the type puts one on (never because it lists one: "As built: PR 8a"). */
export const typeChargeOf = (type: EntryPage['type']) => (type.putsChargeOn ? type.charges[0] : undefined);

const newName = (p: NewPerson, review: DuplicateReview | undefined): components['schemas']['CreateNameRequest'] => ({
  nameType: 'Person',
  lastOrBusinessName: p.lastName.trim(),
  firstName: p.firstName.trim() || null,
  middleName: p.middleName.trim() || null,
  dateOfBirth: p.dateOfBirth || null,
  primaryPhone: p.phone.trim() || null,
  isCitizen: false,
  isUnidentified: false,
  identifiers: [],
  reviewedMatchNameIds: review?.reviewedMatchNameIds ?? [],
  notDuplicateReason: review?.notDuplicateReason ?? null,
});

/**
 * The body. The same page gives the same body, so a second press or a retry after a lost answer is answered with the
 * report the first one saved (E22). A charge the type put on is named in `filledAnswers`, as an answer nobody chose.
 */
export function toStartRequest(page: EntryPage, zone: string, modes: TimeModes): StartReportRequest {
  const v = page.values;
  const typeCharge = page.keepsTypeCharge ? typeChargeOf(page.type) : undefined;
  const added = page.charges.map((c) => c.id).filter((id) => id !== typeCharge?.id);
  const narrative = page.narrative.trim();
  return {
    startKey: page.startKey,
    entryTypeId: page.withoutType ? null : page.type.id,
    fromCallId: page.callId ?? null,
    incidentNum: v.incidentNum.trim() || null,
    cfsNum: v.cfsNum,
    localNum: v.localNum,
    description: v.description,
    reportedOn: page.reportedOnTouched ? instantIso(v.reportedOn, v.reportedOnChoice, zone, modes) : null,
    occurredOn: occurredOnIso(v, zone, modes),
    occurredOnTimeZoneId: zone,
    occurredTo: instantIso(v.occurredTo, v.occurredToChoice, zone, modes),
    place: v.locationId ? { locationId: v.locationId } : null,
    people: page.people.map((p) => ({
      ref: p.ref,
      ...(p.nameId
        ? { nameId: p.nameId }
        : {
            new: p.unidentified ? unidentifiedNameRequest(p.unidentified) : newName(p.fresh ?? emptyPerson, p.review),
          }),
      roles: p.roleIds.map(
        (roleId) => (p.unidentified && unidentifiedRowRequest(p.unidentified, roleId)) || { roleId },
      ),
      differentFromRefs: p.nameId ? [] : p.differentFromRefs,
    })),
    chargeIds: [...(typeCharge ? [typeCharge.id] : []), ...added],
    filledAnswers:
      typeCharge && !page.withoutType ? [{ answer: 'charge', chargeId: typeCharge.id, kind: 'FromType' }] : [],
    narrative: narrative
      ? { title: narrativeTitle, content: page.narrative, kindId: page.narrativeKindId || null }
      : null,
    notTheSameReportAs: [...page.notTheSameReportAs],
  };
}

export const emptyPerson: NewPerson = { lastName: '', firstName: '', middleName: '', dateOfBirth: '', phone: '' };

/** A new person as the page names them: "Doe, Jane A". */
export const newPersonLabel = (p: NewPerson) =>
  [p.lastName.trim(), [p.firstName.trim(), p.middleName.trim()].filter(Boolean).join(' ')].filter(Boolean).join(', ');

/** What the page calls people nobody has identified, each with a number of its own from the second one on. */
export function unidentifiedLabel(people: readonly Pick<StagedPerson, 'label'>[]): string {
  const name = 'Unidentified person';
  for (let n = 1; ; n++) {
    const label = n === 1 ? name : `${name} ${n}`;
    if (!people.some((p) => p.label === label)) return label;
  }
}

/**
 * The list with an entry typed again in place of what it was: under the same key and roles, and with no answer to a
 * duplicate question left, its own or another entry's about it, since those were given for what it said before.
 */
export const changePerson = (
  people: readonly StagedPerson[],
  ref: string,
  now: Pick<StagedPerson, 'label' | 'fresh' | 'unidentified'>,
): StagedPerson[] =>
  people.map((p) =>
    p.ref === ref
      ? { ...p, ...now, review: undefined, differentFromRefs: [] }
      : p.differentFromRefs.includes(ref)
        ? { ...p, differentFromRefs: p.differentFromRefs.filter((r) => r !== ref) }
        : p,
  );

/** Another new entry of the same page that may be the same person. `action` 3: they have to be one entry. */
export interface SameEntry {
  ref: string;
  action: number;
}

/** One person's question, by the page's key. */
export interface PersonQuestion {
  ref: string;
  problem: DuplicateProblem;
  sameAs: SameEntry[];
}

/** Every duplicate question of one refused save (E21), in page order. */
export interface StartQuestions {
  people: PersonQuestion[];
  reports: PossibleDuplicate[];
  /** A question about a part this page never sends new (a place, an item, a vehicle): nothing here can answer it. */
  other: boolean;
}

interface PersonQuestionBody {
  ref?: string | null;
  matches?: DuplicateProblem['matches'];
  blocked?: boolean;
  reasonRequired?: boolean;
  reasonMissing?: boolean;
  sameAsEntries?: { ref?: string | null; action?: number }[];
}

const list = <T>(value: unknown): T[] => (Array.isArray(value) ? (value as T[]) : []);

/** The questions of a 409 `report.possible-duplicates`, or undefined for any other error. */
export function startQuestions(error: unknown): StartQuestions | undefined {
  if (!(error instanceof ApiProblem) || error.status !== 409 || error.code !== startCodes.questions) return undefined;
  const body = error.problem as Record<string, unknown>;
  const people = list<PersonQuestionBody | null>(body.people)
    .filter((q): q is PersonQuestionBody & { ref: string } => typeof q?.ref === 'string')
    .map((q) => ({
      ref: q.ref,
      problem: {
        matches: list<DuplicateProblem['matches'][number]>(q.matches).filter(
          (m) => m && typeof m === 'object' && m.candidate,
        ),
        blocked: q.blocked === true,
        reasonRequired: q.reasonRequired === true,
        reasonMissing: q.reasonMissing === true,
      },
      sameAs: list<{ ref?: string | null; action?: number }>(q.sameAsEntries)
        .filter((s): s is { ref: string; action?: number } => typeof s?.ref === 'string')
        .map((s) => ({ ref: s.ref, action: s.action ?? 1 })),
    }));
  const place = body.place as { matches?: unknown } | null | undefined;
  return {
    people,
    reports: list<PossibleDuplicate>(body.reports),
    other: list(place?.matches).length + list(body.property).length + list(body.vehicles).length > 0,
  };
}

/**
 * "Use this one": the record on file takes the place of what was typed, under the same key and roles. Where that record
 * is on the page already, the two entries are one person: the typed entry goes and its roles join the other, since a name
 * record is on a report's request once.
 */
export function takeRecordOnFile(
  people: readonly StagedPerson[],
  ref: string,
  record: { id: string; label: string; recordNumber?: number | undefined },
): StagedPerson[] {
  const typed = people.find((p) => p.ref === ref);
  if (!typed) return [...people];
  if (people.some((p) => p.ref !== ref && p.nameId === record.id))
    return people
      .filter((p) => p.ref !== ref)
      .map((p) => (p.nameId === record.id ? { ...p, roleIds: [...new Set([...p.roleIds, ...typed.roleIds])] } : p));
  return people.map((p) =>
    p.ref === ref
      ? { ...p, nameId: record.id, label: record.label, recordNumber: record.recordNumber, review: undefined }
      : p,
  );
}

/** "Not the same": the records shown are confirmed as somebody else, with the reason where the agency asks for one. */
export const answerNotTheSame = (
  people: readonly StagedPerson[],
  question: PersonQuestion,
  review: DuplicateReview,
): StagedPerson[] =>
  people.map((p) =>
    p.ref === question.ref
      ? {
          ...p,
          review,
          differentFromRefs: [...new Set([...p.differentFromRefs, ...question.sameAs.map((s) => s.ref)])],
        }
      : p,
  );

/** The most reports one request may answer for (`FindPossibleDuplicateIncidentsQuery.MaxResults`): as many as one question shows. */
const maxReportsAnswered = 10;

/**
 * The reports said to be of another event, those of the last question among them. A question shows every report it is about,
 * answered before or not, so what is left off the front was asked of a place or a time the page no longer has.
 */
export const answeredReports = (before: readonly string[], now: readonly string[]) =>
  [...before.filter((id) => !now.includes(id)), ...now].slice(-maxReportsAnswered);

/** The parts of the page a refusal can name. */
export type EntryPart = 'report' | 'place' | 'people' | 'charges' | 'narrative';

/**
 * Where a refusal belongs: `part` on the problem (`report`, `place`, `people[1]`, `charges`, `narrative`), with the entry's
 * place in its list where it names one. A part this page does not hold, or none, is the page's own message.
 */
export function refusedPart(problem: ProblemDetails): { part: EntryPart; index?: number } | undefined {
  const named = (problem as Record<string, unknown>).part;
  if (typeof named !== 'string') return undefined;
  const found = /^([a-zA-Z]+)(?:\[(\d+)\])?$/.exec(named);
  if (!found) return undefined;
  const part = found[1];
  if (part !== 'report' && part !== 'place' && part !== 'people' && part !== 'charges' && part !== 'narrative')
    return undefined;
  return found[2] === undefined ? { part } : { part, index: Number(found[2]) };
}

/**
 * A person's validation errors of a refusal, by the entry's key: the refusal names its place in the request that was sent
 * (`People[1].New.LastOrBusinessName`), and the page's list may have changed since.
 */
export function personErrors(
  problem: ProblemDetails,
  sent: readonly Pick<StagedPerson, 'ref'>[],
): Map<string, string[]> {
  const byRef = new Map<string, string[]>();
  for (const [key, messages] of Object.entries(problem.errors ?? {})) {
    const ref = sent[Number(/^People\[(\d+)\]/i.exec(key)?.[1] ?? NaN)]?.ref;
    if (ref !== undefined) byRef.set(ref, [...(byRef.get(ref) ?? []), ...messages]);
  }
  return byRef;
}

/** The refusal without its people's errors, which are shown on their entries: it is of other fields, or of none. */
export function withoutPersonErrors(error: ApiProblem): ApiProblem {
  const errors = Object.fromEntries(
    Object.entries(error.problem.errors ?? {}).filter(([key]) => !/^People\[/i.test(key)),
  );
  return new ApiProblem(error.status, { ...error.problem, errors });
}

/**
 * What the page holds that a draft saved by an earlier try may not (E22): the officer added it after a try whose answer
 * was lost. In the page's words, for the officer to add on the report; a part that cannot be compared from the report
 * alone is named whenever the page holds it, so nothing is dropped in silence.
 */
export function notOnDraft(page: EntryPage, draft: Pick<Incident, 'details' | 'locationId'> | undefined): string[] {
  const missing: string[] = [];
  const v = page.values;
  if (!draft) {
    if (v.description.trim()) missing.push('the description');
    if (v.locationId) missing.push('the place');
  } else {
    if (v.description.trim() && v.description.trim() !== (draft.details.description ?? '').trim())
      missing.push('the description as it is now');
    if (v.locationId && v.locationId !== draft.locationId) missing.push('the place');
  }
  const numbers = ['incidentNum', 'cfsNum', 'localNum'] as const;
  if (numbers.some((n) => v[n].trim() && v[n].trim() !== (draft?.details[n] ?? '').trim()))
    missing.push('the report numbers you typed');
  if (v.occurredOn || v.occurredTo) missing.push('when it happened, if you changed it');
  if (page.reportedOnTouched) missing.push('when it was reported, if you changed it');
  for (const p of page.people) missing.push(`${p.label}, if not on it yet`);
  if (page.charges.length > 0) missing.push('the charges you added');
  if (page.narrative.trim()) missing.push('the narrative as it is now');
  return missing;
}

/**
 * What the page holds now that the request it was saved from did not: the fields stay open while a save runs. In the page's
 * words, for the officer to add on the report. Answers to a question are not among them: they went with the request.
 */
export function changedSince(sent: EntryPage, now: EntryPage): string[] {
  const changed: string[] = [];
  const differs = (...fields: (keyof IncidentFormValues)[]) => fields.some((f) => sent.values[f] !== now.values[f]);
  if (differs('description')) changed.push('the description as it is now');
  if (differs('locationId')) changed.push('the place');
  if (differs('occurredOn', 'occurredOnChoice', 'occurredTo', 'occurredToChoice')) changed.push('when it happened');
  if (differs('reportedOn', 'reportedOnChoice')) changed.push('when it was reported');
  if (differs('incidentNum', 'cfsNum', 'localNum')) changed.push('the report numbers you typed');
  const saysOf = (p: StagedPerson) => JSON.stringify([p.nameId, p.fresh, p.unidentified, p.roleIds]);
  for (const p of now.people) {
    const was = sent.people.find((s) => s.ref === p.ref);
    if (!was) changed.push(p.label);
    else if (saysOf(was) !== saysOf(p)) changed.push(`${p.label}, as changed since`);
  }
  for (const p of sent.people)
    if (!now.people.some((n) => n.ref === p.ref)) changed.push(`${p.label}, who is on it and whom you took off`);
  const charges = (page: EntryPage) => JSON.stringify([page.keepsTypeCharge, page.charges.map((c) => c.id)]);
  if (charges(sent) !== charges(now)) changed.push('the charges as they are now');
  if (sent.narrative !== now.narrative) changed.push('the narrative as it is now');
  return changed;
}

// The one save of a new report (roadmap 4.13, entry by type, E19 to E22), apart from the page so each rule has a test:
// the body of `POST /api/v1/incidents/start` from what the page holds, the duplicate questions of its 409 and where each
// answer goes, the part of the page a refusal names, and what the page says now that an earlier try did not.
import { ApiProblem, type ProblemDetails } from '../../../api/problems';
import type { components } from '../../../api/schema.gen';
import type { AgencySettings } from '../../../api/agency';
import type { DuplicateProblem, DuplicateReview } from '../../../components/DuplicateReview';
import type { Charge, PossibleDuplicate } from '../api';
import { instantIso, occurredOnIso, type IncidentFormValues } from '../incidentForm';
import { formatCalendarDate } from '../people';
import { unidentifiedNameRequest, unidentifiedRowRequest, type UnidentifiedValues } from '../unidentified';
import { SerialStates, type PropertyMatchCandidate } from '../../property/api';
import { emptyValues, toCreateRequest } from '../../property/propertyForm';
import type { EntryChoice } from './api';
import type { StagedItem, StateAnswers } from './fills';
import { foundRoleId, type FoundRoleIds } from './found';
import type { VehicleParts, VehicleQuestion } from './stolenVehicle';
import { violenceRequest, type ViolencePart } from './violence';

export type StartReportRequest = components['schemas']['StartReportRequest'];
export type StartReportResponse = components['schemas']['StartReportResponse'];

export const startCodes = {
  questions: 'report.possible-duplicates',
  alreadyStarted: 'report.already-started',
} as const;

/** No answer that says what became of a request: the server may have done what it asked. */
export const answerLost = (error: unknown) => !(error instanceof ApiProblem) || error.status >= 500;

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

/** A person's name in its parts: typed on the page, or chosen from the name search. */
export type NameParts = Pick<NewPerson, 'lastName' | 'firstName' | 'middleName'>;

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
  /**
   * The name on file in its parts, as the name search gave it. The search holds true names only, and leaves out a person
   * this user may see only by a pseudonym, so a name in parts is never a pseudonym.
   */
  filed?: NameParts | undefined;
  /** The date of birth on file, as the name search gave it, for the age a missing person's article goes by. Never shown. */
  filedBirth?: string | undefined;
  /**
   * What they look like and what they wore, of somebody missing: the report's own description of them, saved with their role. Defined
   * once it was asked, so its field stays while it is there to read. Somebody not identified is described in `unidentified`.
   */
  describedAs?: string | undefined;
  /** A business or another organization, never a person: it has a name and no parts of one, and cannot be a suspect. */
  organization?: boolean | undefined;
  /** Somebody not identified, as described: never matched with a name on file, so never a question. */
  unidentified?: UnidentifiedValues | undefined;
  roleIds: string[];
  /** The answers to this person's duplicate question (E21). */
  review?: DuplicateReview | undefined;
  /** Other new entries of the page that the officer said are somebody else. */
  differentFromRefs: string[];
  /** Entries of the page that went into this one, as the same record on file: what was answered of them is this one's. */
  joined?: string[] | undefined;
}

/**
 * A person being typed in under Who and not yet put on the page's list. It is not on the report until "Add to the report",
 * so the page holds its save, and its leaving, while one has anything in it: it is never dropped in silence.
 */
export type TypedPerson = (
  | { kind: 'person'; values: NewPerson }
  | { kind: 'organization'; values: NewPerson }
  | { kind: 'unidentified'; values: UnidentifiedValues }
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
  /** The sentences the page made from the entries (E17). A box that holds only these is not a narrative (E18, rule 7). */
  sentences?: string | undefined;
  /** A crime pattern's part of the save: what was taken, and the state report's answers with the list of those filled in. */
  crime?: CrimePart | undefined;
  /** A report of found property: its items, and the agency's role for them. Another report of no crime has none. */
  foundProperty?: { items: readonly StagedItem[]; roleId: string | undefined } | undefined;
  /** The agency's roles of somebody missing: a description is saved with one of these where the person holds one. */
  missingRoleIds?: readonly string[] | undefined;
  /** The family violence section, once the officer answered whether it is family violence (E15). */
  familyViolence?: ViolencePart | undefined;
}

/** What a crime pattern's page adds to the one save. */
export interface CrimePart {
  /** The items taken or damaged, each put on the report in the role of that loss. */
  items: readonly StagedItem[];
  /** The agency's role for them (`PropertyInvolvementRole`): the one whose value is loss type 7, stolen, or 4, damaged. */
  lossRoleId: string | undefined;
  /** And its role for a recovered one (loss type 5), which an item already got back is put on in as well. */
  recoveredRoleId?: string | undefined;
  /** And of what was found, which is nobody's loss: each thing goes on in the role of its kind (`foundRoleId`). */
  foundRoles?: FoundRoleIds | undefined;
  /** A stolen vehicle's page: the vehicle, and the item that stands for its loss. */
  vehicle?: VehicleParts | undefined;
  state: StateAnswers;
}

/** The narrative as it is saved: nothing while the box is empty or still holds only the sentences the page made. */
export const narrativeToSave = (page: Pick<EntryPage, 'narrative' | 'sentences'>) =>
  page.narrative.trim() === '' || page.narrative.trim() === (page.sentences ?? '').trim() ? undefined : page.narrative;

const wholeDollars = (value: string) => {
  const n = Number(value.replace(/[,$\s]/g, ''));
  return value.trim() !== '' && Number.isInteger(n) && n >= 0 ? n : null;
};

/** An item as the page names it: its colour, make and model, or its kind where none of them was typed. */
export const itemLabel = (item: Pick<StagedItem, 'color' | 'make' | 'model' | 'descriptionLabel'>) =>
  [item.color, item.make, item.model]
    .map((p) => p.trim())
    .filter(Boolean)
    .join(' ') || item.descriptionLabel;

/** The items' names where each has to be told from the others: two that read alike get their place on the list too. */
export function itemNames(items: readonly StagedItem[]): ReadonlyMap<string, string> {
  const labels = items.map(itemLabel);
  return new Map(
    items.map((item, at) => {
      const label = labels[at] ?? '';
      return [item.ref, labels.indexOf(label) === labels.lastIndexOf(label) ? label : `${label}, item ${at + 1}`];
    }),
  );
}

/**
 * An item as the save takes it, on the report as stolen or as damaged with its value, and as recovered too where it was got back: the state
 * report counts the two apart, and takes the second with its date (data element 17). A new one goes by its kind, make, model and
 * colour; with a serial number it is one that can be told apart (the property form's own rule), so the save compares it
 * with the items on file and may ask about it, and the answer goes back in the fields its own create takes. An item the
 * officer answered "Use this one" for is sent as the record on file and nothing new. Of what was only found (`isLoss` false) no value is
 * asked, so with none the report does not say that nobody knows it.
 */
const itemRequest = (
  item: StagedItem,
  lossRoleId: string,
  recoveredRoleId: string | undefined,
  isLoss = true,
): components['schemas']['StartReportItemRequest'] => {
  const { drug } = item;
  const facts = {
    value: wholeDollars(item.value),
    // The state takes no value of a drug, so none is said to be unknown.
    isValueUnknown: wholeDollars(item.value) === null && !drug && isLoss,
    ...(drug && {
      drugLines: [
        {
          drugTypeId: drug.typeId,
          quantity: drug.amount.trim() === '' ? null : Number(drug.amount),
          measurementId: drug.measurementId,
        },
      ],
    }),
  };
  const roles = [
    { roleId: lossRoleId, facts },
    ...(item.recoveredOn && recoveredRoleId ? [{ roleId: recoveredRoleId, involvedOn: item.recoveredOn, facts }] : []),
  ];
  if (item.propertyItemId) return { ref: item.ref, propertyItemId: item.propertyItemId, roles, differentFromRefs: [] };
  const serial = (item.serialNumber ?? '').trim();
  return {
    ref: item.ref,
    new: toCreateRequest(
      {
        ...emptyValues(),
        propertyDescriptionCode: item.descriptionCode,
        isIdentifiable: serial ? 'yes' : 'no',
        serialNumberState: serial ? SerialStates.known : SerialStates.unknown,
        serialNumber: serial,
        make: item.make.trim(),
        model: item.model.trim(),
        color: item.color.trim(),
      },
      item.review,
    ),
    roles,
    differentFromRefs: [...(item.differentFromRefs ?? [])],
  };
};

type TimeModes = Pick<AgencySettings, 'ambiguousLocalTime' | 'nonexistentLocalTime'>;

/** The type's charge, where the list says the type puts one on (never because it lists one: "As built: PR 8a"). */
export const typeChargeOf = (type: EntryPage['type']) => (type.putsChargeOn ? type.charges[0] : undefined);

const newName = (
  p: NewPerson,
  review: DuplicateReview | undefined,
  organization: boolean | undefined,
): components['schemas']['CreateNameRequest'] => ({
  nameType: organization ? 'Business' : 'Person',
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

/** The role a person's description is saved with: one of somebody missing where they hold it, else their first. */
const describedRole = (p: StagedPerson, missingRoleIds: readonly string[] = []) =>
  (p.describedAs ?? '').trim() === '' || p.unidentified
    ? undefined
    : (p.roleIds.find((id) => missingRoleIds.includes(id)) ?? p.roleIds[0]);

/**
 * The body. The same page gives the same body, so a second press or a retry after a lost answer is answered with the
 * report the first one saved (E22). A charge the type put on is named in `filledAnswers`, as an answer nobody chose.
 */
export function toStartRequest(page: EntryPage, zone: string, modes: TimeModes): StartReportRequest {
  const v = page.values;
  const typeCharge = page.keepsTypeCharge ? typeChargeOf(page.type) : undefined;
  const added = page.charges.map((c) => c.id).filter((id) => id !== typeCharge?.id);
  const narrative = narrativeToSave(page);
  const crime = page.crime;
  const roleOf = (i: StagedItem) => (crime?.foundRoles ? foundRoleId(i, crime.foundRoles) : crime?.lossRoleId);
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
            new: p.unidentified
              ? unidentifiedNameRequest(p.unidentified)
              : newName(p.fresh ?? emptyPerson, p.review, p.organization),
          }),
      roles: p.roleIds.map(
        (roleId) =>
          (p.unidentified && unidentifiedRowRequest(p.unidentified, roleId)) || {
            roleId,
            ...(roleId === describedRole(p, page.missingRoleIds) && { descriptionAtTime: p.describedAs?.trim() }),
          },
      ),
      differentFromRefs: p.nameId ? [] : p.differentFromRefs,
    })),
    chargeIds: [...(typeCharge ? [typeCharge.id] : []), ...added],
    filledAnswers: [
      ...(typeCharge && !page.withoutType
        ? [{ answer: 'charge', chargeId: typeCharge.id, kind: 'FromType' as const }]
        : []),
      // Only what the rules filled in, each with the value sent beside it in this request.
      ...(crime?.state.filled ?? []).map((f) => ({
        answer: f.answer,
        ref: f.ref ?? null,
        value: f.value,
        kind: f.kind,
      })),
    ],
    narrative: narrative ? { title: narrativeTitle, content: narrative, kindId: page.narrativeKindId || null } : null,
    notTheSameReportAs: [...page.notTheSameReportAs],
    // A crime pattern's parts. A page without one sends none of these keys, so its body, and its digest, stay as they were.
    ...(crime && {
      property: [
        ...crime.items.flatMap((i) => {
          const roleId = roleOf(i);
          return roleId ? [itemRequest(i, roleId, crime.recoveredRoleId)] : [];
        }),
        ...(crime.vehicle?.property ?? []),
      ],
      // Only a page with a vehicle has the key, so the body of any other, and its digest, stay as they were.
      ...(crime.vehicle && { vehicles: crime.vehicle.vehicles }),
      offenses: crime.state.offenses,
      victims: crime.state.victims,
      offenders: crime.state.offenders,
      unknownOffender: crime.state.unknownOffender,
      cargoTheft: crime.state.cargoTheft,
    }),
    // Of no crime, only found property has any: every other report of no crime keeps the body, and the digest, of an information report.
    ...(page.foundProperty &&
      page.foundProperty.items.length > 0 && {
        property: page.foundProperty.items.flatMap((i) =>
          page.foundProperty?.roleId ? [itemRequest(i, page.foundProperty.roleId, undefined, false)] : [],
        ),
      }),
    ...(page.familyViolence && { familyViolence: violenceRequest(page.familyViolence) }),
  };
}

export const emptyPerson: NewPerson = { lastName: '', firstName: '', middleName: '', dateOfBirth: '', phone: '' };

/** A new person as the page names them: "Doe, Jane A". */
export const newPersonLabel = (p: NewPerson) =>
  [p.lastName.trim(), [p.firstName.trim(), p.middleName.trim()].filter(Boolean).join(' ')].filter(Boolean).join(', ');

/**
 * A person as a sentence names them (ruled 28 December 2026): first name first, "Ana Rivera", where the page holds the
 * name in its parts. Anybody else is written exactly as the page shows them: a person shown by a pseudonym or any other
 * label the page did not make from a first and a last name, somebody not identified, and a name with no first name.
 */
export function writtenName(p: Pick<StagedPerson, 'label' | 'nameId' | 'fresh' | 'filed' | 'unidentified'>): string {
  // A record on file goes by the parts the search gave; what was typed before "Use this one" is not its name.
  const parts = p.unidentified ? undefined : p.nameId ? p.filed : p.fresh;
  if (!parts?.firstName.trim() || !parts.lastName.trim()) return p.label;
  return [parts.firstName, parts.middleName, parts.lastName]
    .map((part) => part.trim())
    .filter(Boolean)
    .join(' ');
}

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

/** One new item's question, by the page's key. It holds no serial number: only that a record on file matches. */
export interface ItemQuestion {
  ref: string;
  matches: PropertyMatchCandidate[];
  reasonRequired: boolean;
  reasonMissing: boolean;
  /** Other new items of the page that may be the same item. */
  sameAs: SameEntry[];
}

/** Every duplicate question of one refused save (E21), in page order. */
export interface StartQuestions {
  people: PersonQuestion[];
  /** The new items under "What was taken" that may be on file, or may be one another. */
  items: ItemQuestion[];
  /** About the new vehicle of a stolen vehicle's page: there is one at most. */
  vehicle?: VehicleQuestion | undefined;
  reports: PossibleDuplicate[];
  /** A question about a part this page never sends new (a place): nothing here can answer it. */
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

interface ItemQuestionBody {
  ref?: string | null;
  matches?: PropertyMatchCandidate[];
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
  const sameAs = (entries: unknown) =>
    list<{ ref?: string | null; action?: number }>(entries)
      .filter((s): s is { ref: string; action?: number } => typeof s?.ref === 'string')
      .map((s) => ({ ref: s.ref, action: s.action ?? 1 }));
  const property = list<ItemQuestionBody | null>(body.property);
  const items = property
    .filter((q): q is ItemQuestionBody & { ref: string } => typeof q?.ref === 'string')
    .map((q) => ({
      ref: q.ref,
      matches: list<PropertyMatchCandidate>(q.matches).filter(
        (m) => m && typeof m === 'object' && typeof m.propertyItemId === 'string',
      ),
      reasonRequired: q.reasonRequired === true,
      reasonMissing: q.reasonMissing === true,
      sameAs: sameAs(q.sameAsEntries),
    }));
  const vehicles = list<Record<string, unknown> | null>(body.vehicles);
  const [asked] = vehicles;
  const vehicle: VehicleQuestion | undefined = asked
    ? {
        matches: list<VehicleQuestion['matches'][number]>(asked.matches).filter(
          (m) => m && typeof m === 'object' && typeof m.vehicleId === 'string',
        ),
        blocked: asked.blocked === true,
        reasonRequired: asked.reasonRequired === true,
        vinWarnings: list<unknown>(asked.vinWarnings).filter((w): w is string => typeof w === 'string'),
      }
    : undefined;
  const place = body.place as { matches?: unknown } | null | undefined;
  return {
    people,
    items,
    ...(vehicle && { vehicle }),
    reports: list<PossibleDuplicate>(body.reports),
    // An item's question with no key is one the page cannot place, as a place's is, and a second vehicle's.
    other: list(place?.matches).length + (property.length - items.length) + Math.max(0, vehicles.length - 1) > 0,
  };
}

/** Two descriptions of one person as one, so neither is dropped; undefined where it was asked of neither entry. */
const joinedDescription = (kept: string | undefined, other: string | undefined) => {
  const [first, second] = [(kept ?? '').trim(), (other ?? '').trim()];
  if (!first || !second || first === second) return kept?.trim() ? kept : (other ?? kept);
  return `${first}\n${second}`;
};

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
      .map((p) =>
        p.nameId === record.id
          ? {
              ...p,
              roleIds: [...new Set([...p.roleIds, ...typed.roleIds])],
              describedAs: joinedDescription(p.describedAs, typed.describedAs),
              joined: [...(p.joined ?? []), ref, ...(typed.joined ?? [])],
            }
          : p,
      );
  return people.map((p) =>
    p.ref === ref
      ? {
          ...p,
          nameId: record.id,
          label: record.label,
          recordNumber: record.recordNumber,
          review: undefined,
          // The record is shown by the label its question gave: a sentence writes that, not what was typed.
          filed: undefined,
        }
      : p,
  );
}

/** The kinds of victim answered, by entry: one that went into another entry leaves its answer there, unless that has its own. */
export const joinedVictimTypes = (
  victimTypes: Readonly<Record<string, string>>,
  people: readonly StagedPerson[],
): Record<string, string> =>
  people.reduce<Record<string, string>>(
    (all, p) => {
      const said = all[p.ref] || p.joined?.map((ref) => victimTypes[ref]).find(Boolean);
      return said ? { ...all, [p.ref]: said } : all;
    },
    { ...victimTypes },
  );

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

/** An item of the page's list taken off: no other item keeps an answer that it is not that one. */
export const takeItemOff = (items: readonly StagedItem[], ref: string): StagedItem[] =>
  items
    .filter((i) => i.ref !== ref)
    .map((i) =>
      i.differentFromRefs?.includes(ref)
        ? { ...i, differentFromRefs: i.differentFromRefs.filter((r) => r !== ref) }
        : i,
    );

/**
 * "Use this one" for an item: the record on file takes the place of what was typed, under the same key, with the value
 * and "attached to the car?" the officer gave, which are the report's and not the record's. The serial number typed
 * goes: the record holds its own. Where that record is on the page already the typed entry goes, since an item on file
 * is on a report's request once.
 */
export function takeItemOnFile(
  items: readonly StagedItem[],
  ref: string,
  record: Pick<
    PropertyMatchCandidate,
    'propertyItemId' | 'recordNumber' | 'propertyDescriptionCode' | 'propertyDescriptionLabel' | 'make' | 'model'
  >,
): StagedItem[] {
  const taken = items.find((i) => i.ref !== ref && i.propertyItemId === record.propertyItemId);
  if (taken) {
    // One item entered twice: the entry that stays takes what only the other one says, so neither's value, nor
    // that it was recovered, is dropped.
    const other = items.find((i) => i.ref === ref);
    const joined = {
      value: taken.value || (other?.value ?? ''),
      color: taken.color || (other?.color ?? ''),
      recoveredOn: taken.recoveredOn || other?.recoveredOn,
    };
    return takeItemOff(items, ref).map((i) => (i.ref === taken.ref ? { ...i, ...joined } : i));
  }
  return items.map((i) =>
    i.ref === ref
      ? {
          ...i,
          propertyItemId: record.propertyItemId,
          recordNumber: record.recordNumber,
          descriptionCode: record.propertyDescriptionCode,
          descriptionLabel: record.propertyDescriptionLabel,
          make: record.make ?? '',
          model: record.model ?? '',
          serialNumber: undefined,
          review: undefined,
          differentFromRefs: [],
        }
      : i,
  );
}

/** "Not the same" for an item: the records shown, and the page's other new items named, are confirmed as other items. */
export const answerItemNotTheSame = (
  items: readonly StagedItem[],
  question: ItemQuestion,
  reason: string | null,
): StagedItem[] =>
  items.map((i) =>
    i.ref === question.ref
      ? {
          ...i,
          review: { reviewedMatchItemIds: question.matches.map((m) => m.propertyItemId), notDuplicateReason: reason },
          differentFromRefs: [...new Set([...(i.differentFromRefs ?? []), ...question.sameAs.map((s) => s.ref)])],
        }
      : i,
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
export type EntryPart =
  'report' | 'place' | 'people' | 'charges' | 'narrative' | 'property' | 'vehicles' | 'state' | 'familyViolence';

/** The request's parts that belong to the state report block. */
const stateParts = ['offenses', 'victims', 'offenders', 'filledAnswers'];

/**
 * Where a refusal belongs: `part` on the problem (`report`, `place`, `people[1]`, `charges`, `narrative`), with the entry's
 * place in its list where it names one. A part this page does not hold, or none, is the page's own message.
 */
export function refusedPart(problem: ProblemDetails): { part: EntryPart; index?: number } | undefined {
  const named = (problem as Record<string, unknown>).part;
  if (typeof named !== 'string') return undefined;
  const found = /^([a-zA-Z]+)(?:\[(\d+)\])?$/.exec(named);
  if (!found) return undefined;
  const named_ = found[1] ?? '';
  const part = stateParts.includes(named_) ? 'state' : named_;
  if (
    part !== 'report' &&
    part !== 'place' &&
    part !== 'people' &&
    part !== 'charges' &&
    part !== 'narrative' &&
    part !== 'property' &&
    part !== 'vehicles' &&
    part !== 'state' &&
    part !== 'familyViolence'
  )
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

/** A change to make on the report an earlier try saved. */
export interface Change {
  /** What it is about: two changes may read alike, of two new people with one name. */
  key: string;
  says: string;
}

/** A person as a change names them. Two of the page may share a name, so with what tells them apart on its list. */
const whoIs = (p: StagedPerson) => {
  if (p.unidentified) return p.label;
  if (p.nameId) return p.recordNumber === undefined ? p.label : `${p.label} (#${p.recordNumber})`;
  const born = formatCalendarDate(p.fresh?.dateOfBirth);
  return `${p.label} (new${born ? `, born ${born}` : ''})`;
};

/**
 * An item as a change names it, with what tells two of one label apart on the page's list. Its serial number is not said:
 * it is on that list and nowhere else, as with a sentence and a duplicate question.
 */
const whichItem = (i: StagedItem) => {
  const label = itemLabel(i);
  if (i.propertyItemId) return i.recordNumber === undefined ? label : `${label} (#${i.recordNumber})`;
  // What a drug or a weapon is says it all: no value is asked of either.
  if (i.drug || i.weapon) return label;
  const value = wholeDollars(i.value);
  const apart = [value === null ? 'value not known' : `$${value.toLocaleString('en-US')}`];
  if (label !== i.descriptionLabel) apart.unshift(i.descriptionLabel);
  return `${label} (${apart.join(', ')})`;
};

/**
 * A page's answers for the state report, each under the words a change says, as text to compare. An offense's own answers
 * are those of the offenses in `both`: any other offense is a change by itself, and brings its answers with it.
 */
function stateSays(page: EntryPage, both: readonly string[]): [string, string][] {
  const state = page.crime?.state;
  if (!state) return [];
  // Somebody on file is the same one under another key of the page.
  const who = (ref: string | null | undefined) => page.people.find((p) => p.ref === ref)?.nameId ?? ref;
  // With whether the page filled it in: an answer the officer made their own is another request, also with the same value.
  const ofOffenses = (answer: (o: StateAnswers['offenses'][number]) => unknown, element?: string) =>
    JSON.stringify(
      state.offenses
        .filter((o) => both.includes(o.offenseCode))
        .map((o) => [answer(o), state.filled.some((f) => f.answer === element && f.ref === o.ref)]),
    );
  // A victim with no such answer says nothing of it: one added is a change by itself.
  const ofVictims = (answer: (v: StateAnswers['victims'][number]) => readonly unknown[], element?: string) =>
    JSON.stringify(
      state.victims
        .filter((v) => answer(v).length > 0)
        .map((v) => [who(v.personRef), answer(v), state.filled.some((f) => f.answer === element && f.ref === v.ref)]),
    );
  const offender = (ref: string | null | undefined) => who(state.offenders.find((o) => o.ref === ref)?.personRef);
  return [
    ['offenses', JSON.stringify(state.offenses.map((o) => o.offenseCode))],
    ['attempted or completed', ofOffenses((o) => o.details.attemptedCompleted, '7')],
    ['location type', ofOffenses((o) => o.details.locationType, '9')],
    ['suspected of using', ofOffenses((o) => o.details.offenderSuspectedOfUsing, '8')],
    ['bias', ofOffenses((o) => o.details.biasMotivations)],
    ['weapon or force', ofOffenses((o) => o.details.weapons?.map((w) => w.code), '13')],
    ['what they were doing with it', ofOffenses((o) => o.details.criminalActivities ?? [])],
    ['how they got in', ofOffenses((o) => o.details.methodOfEntry, '11')],
    ['rooms or units entered', ofOffenses((o) => o.details.premisesEntered)],
    ['property', ofOffenses((o) => o.propertyLoss)],
    [
      'victims',
      JSON.stringify(state.victims.map((v) => [who(v.personRef), v.details?.victimType, v.details?.offenseCodes])),
    ],
    ['injuries', ofVictims((v) => v.details?.injuries ?? [], '33')],
    [
      'relationship to the suspect',
      ofVictims((v) => (v.relationships ?? []).map((r) => [offender(r.offenderRef), r.code]), '35'),
    ],
    ['circumstances', ofVictims((v) => v.details?.circumstances ?? [])],
    ['offenders', JSON.stringify([state.unknownOffender, state.offenders.map((o) => who(o.personRef))])],
    ['cargo theft', JSON.stringify([state.cargoTheft, state.filled.some((f) => f.answer === '2A')])],
  ];
}

/**
 * What the page says now that the tries sent before do not: the officer changed it after a save whose answer was lost, and
 * any of those may be the one that made the report (E22). Each is a change to make on the report, one taken off the page
 * among them, so nothing is dropped, or left on, in silence. A person on file is the same one when they are taken off and
 * chosen again.
 */
export function changedSince(tries: readonly EntryPage[], now: EntryPage): Change[] {
  const changes = new Map<string, string>();
  const add = (says: string, key = says) => changes.set(key, says);
  const same = (a: StagedPerson, b: StagedPerson) =>
    a.ref === b.ref || (a.nameId !== undefined && a.nameId === b.nameId);
  // As the request sends them, so a space at the end of a name or roles given in another order are no change.
  const saysOf = (p: StagedPerson) =>
    JSON.stringify([
      p.nameId ?? p.unidentified ?? newName(p.fresh ?? emptyPerson, undefined, p.organization),
      [...p.roleIds].sort(),
      (p.describedAs ?? '').trim(),
    ]);
  const charges = (page: EntryPage) => JSON.stringify([page.keepsTypeCharge, page.charges.map((c) => c.id)]);
  const narrative = (page: EntryPage) => narrativeToSave(page) ?? '';
  // The section by its people on file, as the state report's answers are compared; what it says is not said in the change.
  const violence = (page: EntryPage) => {
    if (!page.familyViolence) return '';
    const { victims, ...section } = violenceRequest(page.familyViolence);
    const listed = (victims ?? []).map((v) => ({
      ...v,
      personRef: page.people.find((p) => p.ref === v?.personRef)?.nameId ?? v?.personRef,
    }));
    return JSON.stringify([section, listed]);
  };
  const sameItem = (a: StagedItem, b: StagedItem) =>
    a.ref === b.ref || (a.propertyItemId !== undefined && a.propertyItemId === b.propertyItemId);
  const saysOfItem = (i: StagedItem) =>
    JSON.stringify(itemRequest({ ...i, ref: '', review: undefined, differentFromRefs: [] }, '', 'recovered'));
  const itemsOf = (page: EntryPage) => page.crime?.items ?? page.foundProperty?.items ?? [];
  // Without the answer to its duplicate question, which is no change of the vehicle.
  const vehicle = (page: EntryPage) => {
    const { vehicles = [], property = [] } = page.crime?.vehicle ?? {};
    const own = vehicles.map((v) => ({
      ...v,
      new: v.new && { ...v.new, reviewedMatchVehicleIds: null, notDuplicateReason: null },
    }));
    return JSON.stringify([own, property]);
  };
  const offensesOf = (page: EntryPage) => page.crime?.state.offenses.map((o) => o.offenseCode) ?? [];
  for (const sent of tries) {
    const differs = (...fields: (keyof IncidentFormValues)[]) => fields.some((f) => sent.values[f] !== now.values[f]);
    if (sent.type.id !== now.type.id) add('Type of report');
    if (differs('description')) add('Description');
    if (differs('occurredOn', 'occurredOnChoice', 'occurredTo', 'occurredToChoice')) add('When it happened');
    if (differs('reportedOn', 'reportedOnChoice')) add('When it was reported');
    if (differs('locationId')) add('Location');
    for (const p of now.people) {
      const was = sent.people.find((s) => same(s, p));
      const key = p.nameId ?? p.ref;
      if (!was) add(`${whoIs(p)}: add them`, `add ${key}`);
      else if (saysOf(was) !== saysOf(p)) add(`${whoIs(p)}: change their roles or details`, `change ${key}`);
    }
    for (const p of sent.people)
      if (!now.people.some((n) => same(n, p))) add(`${whoIs(p)}: take them off`, `off ${p.nameId ?? p.ref}`);
    for (const i of itemsOf(now)) {
      const was = itemsOf(sent).find((s) => sameItem(s, i));
      if (!was) add(`${whichItem(i)}: add it`, `add item ${i.ref}`);
      else if (saysOfItem(was) !== saysOfItem(i)) add(`${whichItem(i)}: change its details`, `change item ${i.ref}`);
    }
    for (const i of itemsOf(sent))
      if (!itemsOf(now).some((n) => sameItem(n, i))) add(`${whichItem(i)}: take it off`, `off item ${i.ref}`);
    if (vehicle(sent) !== vehicle(now)) add('The vehicle, its value, or whether it was taken or found');
    if (charges(sent) !== charges(now)) add('Charges');
    if (narrative(sent) !== narrative(now)) add('Narrative');
    if (violence(sent) !== violence(now)) add('Family violence');
    if (differs('incidentNum', 'cfsNum', 'localNum')) add('Report numbers');
    const both = offensesOf(sent).filter((code) => offensesOf(now).includes(code));
    const was = new Map(stateSays(sent, both));
    for (const [answer, says] of stateSays(now, both)) if (was.get(answer) !== says) add(`NIBRS: ${answer}`);
  }
  return [...changes].map(([key, says]) => ({ key, says }));
}

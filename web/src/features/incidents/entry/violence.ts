// The family violence section on a report that is not saved yet (roadmap 4.13, entry by type, E15): the saved report's own section
// (familyViolence.ts), read from what the page asks, with the page's people by their keys, and sent in the one save. Nothing of
// it is filled in, preset or derived: not the answer, and not one of its questions. The state report's indicator stays the
// server's to work out from the answer.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../../api/client';
import { ApiProblem } from '../../../api/problems';
import type { components } from '../../../api/schema.gen';
import {
  isConcern,
  refusedFields,
  toRequest,
  victimOf,
  type FamilyViolence,
  type TypedSection,
  type TypedVictim,
} from '../familyViolence';
import { relationshipOf, simpleAssault, type AssaultAnswers } from './assault';

export type ViolenceForEntry = components['schemas']['FamilyViolenceForEntryDto'];
type ViolenceRequest = components['schemas']['StartReportFamilyViolenceRequest'];

/** What the section asks at this agency, before there is a report. */
export const violenceForEntryQuery = queryOptions({
  queryKey: ['family-violence', 'for-entry'] as const,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/incidents/family-violence/for-entry', { signal })),
});

/** Somebody of the page the section can list: a person, in a role that is no suspect's. */
export interface Listable {
  ref: string;
  roleId: string;
  roleLabel: string;
  isVictim: boolean;
}

/** The roles of a suspect, whose entry the section takes as no victim (FamilyViolenceCall.SuspectRoles). */
const suspectRoles: readonly string[] = ['Suspect', 'Arrestee'];

/**
 * The people of the page the section can list, each once: by their victim's role where they hold it, else by the first that
 * is no suspect's. A business is never one, nor is somebody who is a suspect and nothing else.
 */
export function listable(
  people: readonly { ref: string; roleIds: readonly string[]; organization?: boolean | undefined }[],
  roles: readonly { id: string; value: string; label: string }[],
): Listable[] {
  return people.flatMap((p) => {
    if (p.organization) return [];
    const held = p.roleIds.flatMap((id) => roles.find((r) => r.id === id) ?? []);
    const role = held.find((r) => r.value === 'Victim') ?? held.find((r) => !suspectRoles.includes(r.value));
    return role ? [{ ref: p.ref, roleId: role.id, roleLabel: role.label, isVictim: role.value === 'Victim' }] : [];
  });
}

/** The section as its fields read one: a saved report's with nothing recorded, its people by the page's keys. */
export const sectionRecord = (asks: ViolenceForEntry, people: readonly Listable[]): FamilyViolence => ({
  answer: null,
  signaled: false,
  childrenPresent: null,
  deadlyWeapon: null,
  earlierViolence: null,
  orderRequestedBy: null,
  orderMandatory: false,
  fosterHome: null,
  fosterHomeReportedAt: null,
  suspectMilitary: null,
  militaryNoticeAt: null,
  victims: [],
  people: people.map((p, at) => ({
    involvementId: p.ref,
    roleLabel: p.roleLabel,
    sequenceNumber: people.slice(0, at + 1).filter((other) => other.roleLabel === p.roleLabel).length,
    isVictim: p.isVictim,
  })),
  version: null,
  timeZoneId: asks.timeZoneId,
  asksByStateLaw: asks.asksByStateLaw,
  asksLethality: asks.asksLethality,
  choices: asks.choices,
  points: [],
  law: asks.law,
});

/**
 * The section as the page holds it. The answer comes before the people, so who is listed is worked out as they are entered
 * (`sectionNow`): `listed` holds only those the officer ticked themselves, and `takenOff` those they took off the list.
 */
export interface HeldSection extends TypedSection {
  takenOff: readonly string[];
  /** The entries already folded into another (`joinedSection`): each fold happens once. */
  folded: readonly string[];
}

const noTime = { value: '' };
export const noSection: HeldSection = {
  answer: '',
  childrenPresent: '',
  deadlyWeapon: '',
  earlierViolence: '',
  orderRequestedBy: '',
  fosterHome: '',
  fosterHomeReportedAt: noTime,
  suspectMilitary: '',
  militaryNoticeAt: noTime,
  listed: [],
  victims: {},
  takenOff: [],
  folded: [],
};

/**
 * The section as it stands with the people now on the page: with a yes or a "may be", every victim is listed until the officer
 * takes them off, as a saved report's section lists them; with a no, only who was ticked or whose notice was answered.
 */
export function sectionNow(held: HeldSection, people: readonly Listable[]): TypedSection {
  const { takenOff, ...typed } = held;
  const concerns = isConcern(held.answer);
  return {
    ...typed,
    listed: people
      .filter(
        ({ ref, isVictim }) =>
          !takenOff.includes(ref) &&
          (held.listed.includes(ref) || (isVictim && (concerns || victimOf(held, ref).notice !== ''))),
      )
      .map((p) => p.ref),
  };
}

/** What the page holds once its fields say `next`: who was ticked or taken off is the officer's, the rest of the list is not. */
export function holdSection(held: HeldSection, people: readonly Listable[], next: TypedSection): HeldSection {
  const before = sectionNow(held, people).listed;
  // Another answer may list the victims by itself, and nobody ticked those.
  const ticked = next.answer === held.answer ? next.listed.filter((ref) => !before.includes(ref)) : [];
  const off = before.filter((ref) => !next.listed.includes(ref));
  // Without a yes or a "may be" only a ticked box or an answered notice lists somebody, so unticking a ticked box takes nobody
  // off: a yes chosen afterwards still lists every victim.
  const kept = off.filter((ref) => isConcern(next.answer) || victimOf(next, ref).notice !== '');
  return {
    ...next,
    folded: held.folded,
    listed: [...held.listed.filter((ref) => !off.includes(ref) && !ticked.includes(ref)), ...ticked],
    takenOff: [...held.takenOff.filter((ref) => !off.includes(ref) && !ticked.includes(ref)), ...kept],
  };
}

/** One person's answers with those of a duplicate of them, question by question: an answer of their own stays. */
const withAnswersOf = (own: TypedVictim, other: TypedVictim): TypedVictim => ({
  // What goes with an answer goes together: a time or a reason with its notice, the photographs with their injury.
  ...(own.notice
    ? { notice: own.notice, noticeGivenAt: own.noticeGivenAt, noticeNotGiven: own.noticeNotGiven }
    : { notice: other.notice, noticeGivenAt: other.noticeGivenAt, noticeNotGiven: other.noticeNotGiven }),
  ...(own.injury
    ? { injury: own.injury, injuriesPhotographed: own.injuriesPhotographed }
    : { injury: other.injury, injuriesPhotographed: other.injuriesPhotographed }),
  breathingImpeded: own.breathingImpeded || other.breathingImpeded,
  lethality: own.lethality || other.lethality,
});

/**
 * The section with an entry that went into another one, as the same record on file: what was said of it is said of that one.
 * `listed` is who stood on the list before the two were joined. Somebody stays off it where an entry of theirs was taken off
 * and none was on it: unticking one of two listed entries takes nobody off, and one that never stood there lists nobody.
 */
export function joinedSection(
  held: HeldSection,
  people: readonly { ref: string; joined?: readonly string[] | undefined }[],
  listed: readonly string[],
): HeldSection {
  const folds = people.flatMap((p) => {
    const joined = (p.joined ?? []).filter((ref) => !held.folded.includes(ref));
    return joined.length > 0 ? [{ into: p.ref, joined }] : [];
  });
  if (folds.length === 0) return held;
  const into = new Map(folds.flatMap((f) => f.joined.map((ref) => [ref, f.into] as const)));
  const now = (ref: string) => into.get(ref) ?? ref;
  const victims = { ...held.victims };
  for (const [ref, said] of Object.entries(held.victims)) {
    const to = now(ref);
    if (to !== ref) victims[to] = victims[to] ? withAnswersOf(victims[to], said) : said;
  }
  const folding = new Set(folds.flatMap((f) => [f.into, ...f.joined]));
  return {
    ...held,
    victims,
    listed: [...new Set(held.listed.map(now))],
    takenOff: [
      ...held.takenOff.filter((ref) => !folding.has(ref)),
      ...folds
        .filter((f) => {
          const entries = [f.into, ...f.joined];
          return entries.some((ref) => held.takenOff.includes(ref)) && !entries.some((ref) => listed.includes(ref));
        })
        .map((f) => f.into),
    ],
    folded: [...held.folded, ...into.keys()],
  };
}

/** The section's part of the save. */
export interface ViolencePart {
  record: FamilyViolence;
  typed: TypedSection;
  people: readonly Listable[];
}

/** The part, or undefined while nobody has answered: nothing of the section is sent before that. */
export function violencePart(
  asks: ViolenceForEntry | undefined,
  held: HeldSection,
  people: readonly Listable[],
): ViolencePart | undefined {
  return asks && held.answer !== ''
    ? { record: sectionRecord(asks, people), typed: sectionNow(held, people), people }
    : undefined;
}

/** The part as `POST /incidents/start` takes it: each victim by the page's key and the role the section lists them in. */
export function violenceRequest({ record, typed, people }: ViolencePart): ViolenceRequest {
  const { victims, ...section } = toRequest(record, typed);
  // The version is of a section on file, and there is none yet.
  delete section.expectedVersion;
  return {
    ...section,
    victims: (victims ?? []).map(({ involvementId, ...answers }) => ({
      ...answers,
      personRef: involvementId,
      roleId: people.find((p) => p.ref === involvementId)?.roleId ?? null,
    })),
  };
}

/** The fields a refused save of the report names in this part (`FamilyViolence.Victims[0].NoticeGivenAt`), by their keys here. */
export function refusedSection(problem: ApiProblem, sent: ViolencePart): ReturnType<typeof refusedFields> {
  const own = Object.entries(problem.problem.errors ?? {}).flatMap(([key, messages]) => {
    const [, field] = /^familyViolence\.(.+)$/i.exec(key) ?? [];
    return field ? [[field, messages] as const] : [];
  });
  return refusedFields(
    new ApiProblem(problem.status, { ...problem.problem, errors: Object.fromEntries(own) }),
    toRequest(sent.record, sent.typed),
    sent.record.timeZoneId,
  );
}

/** Whether a refusal of the save names a field of this part, and the refusal without those. */
const ofSection = /^familyViolence\./i;
export const namesSection = (problem: ApiProblem) =>
  Object.keys(problem.problem.errors ?? {}).some((key) => ofSection.test(key));
export const withoutSectionErrors = (problem: ApiProblem) =>
  new ApiProblem(problem.status, {
    ...problem.problem,
    errors: Object.fromEntries(Object.entries(problem.problem.errors ?? {}).filter(([key]) => !ofSection.test(key))),
  });

/** Whether anything is typed that a page left, or a type changed, would lose. */
export const holdsSection = (held: HeldSection) =>
  held.answer !== '' || held.listed.length > 0 || Object.keys(held.victims).length > 0;

/**
 * Whether what is on the page puts the section to the officer, as a saved report's does: a relationship that is family's or a
 * couple's. It only brings the question into view. It answers nothing (E15).
 */
export const signsOfViolence = (
  a: Pick<AssaultAnswers, 'known' | 'knownOther'>,
  asks: Pick<ViolenceForEntry, 'signRelationships'> | undefined,
  victimRefs: readonly string[],
  suspectRefs: readonly string[],
): boolean =>
  asks !== undefined &&
  victimRefs.some((victim) =>
    suspectRefs.some((suspect) => {
      const said = victim === suspect ? undefined : relationshipOf(a, victim, suspect);
      return said !== undefined && asks.signRelationships.includes(said.code);
    }),
  );

/**
 * Whether the section says somebody's breathing or circulation was impeded beside a simple assault. The page says so beside
 * "What did they do?" and changes nothing: the officer chooses the class (E15).
 */
export const breathingBesideSimple = (section: TypedSection, offenseCodes: readonly string[]) =>
  offenseCodes.includes(simpleAssault) &&
  isConcern(section.answer) &&
  section.listed.some((ref) => victimOf(section, ref).breathingImpeded === 'yes');

/** The article to name beside the narrative (E8): the section has the only field for the military, and a "no" does not ask it. */
export const militaryToSay = (asks: Pick<ViolenceForEntry, 'assaultMilitaryLaw'> | undefined, answer: string) =>
  (answer === 'No' && asks?.assaultMilitaryLaw) || undefined;

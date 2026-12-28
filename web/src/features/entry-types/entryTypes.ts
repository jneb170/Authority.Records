// What the Entry types screen calls things, and what its form holds and sends (roadmap 4.13, entry by type, E1 to E3). Which
// patterns, kinds and parts there are, and which code each files, is read from `patterns` of GET /entry-types and never listed
// here: this file only gives the server's names their words, and a name it does not know is shown spelt out ("FromBuilding" as
// "From building"), so a pattern added on the server shows before its words are written. The server is the authority on every rule.
import type { EntryPattern, EntryType, EntryTypeCharge, EntryTypeChargeStatus, SaveEntryTypeRequest } from './api';

/** The longest name and hint the server takes (ReportEntryTypes), and the most charges one type names. */
export const entryTypeLimits = { name: 60, hint: 120, charges: 20 } as const;

/** The two groups of the list, in the order an officer sees them. */
export const groups = [
  { id: 'Crime', label: 'What happened?' },
  { id: 'NoCrime', label: 'No crime, but worth a report' },
] as const;

/** A name spelt out: "SuspectVehicle" as "Suspect vehicle". */
export function spelt(name: string) {
  const words = name
    .replace(/([a-z0-9])([A-Z])/g, '$1 $2')
    .replace(/([A-Z])([A-Z][a-z])/g, '$1 $2')
    .toLowerCase();
  return words.charAt(0).toUpperCase() + words.slice(1);
}

const patternWords: Record<string, string> = {
  Theft: 'Theft',
  VehicleBurglary: 'Vehicle burglary',
  Assault: 'Assault or family violence',
  Vandalism: 'Vandalism',
  Burglary: 'Burglary',
  StolenVehicle: 'Stolen vehicle',
  DrugsOrWeapon: 'Drugs or weapon found',
  Fraud: 'Fraud or identity theft',
  MissingPerson: 'Missing person or runaway',
  FoundProperty: 'Found property',
  WelfareCheck: 'Welfare check',
  Information: 'Other information report',
};

/** The kinds in the entry page's words (the specification's "What each pattern asks"), by pattern and the kind's code. */
const kindWords: Record<string, Record<string, string>> = {
  Theft: {
    Shoplifting: 'From a shop’s shelves',
    FromBuilding: 'From inside a building',
    FromVehicle: 'From a car',
    VehiclePart: 'A part of a car',
    FromPocket: 'From a pocket',
    PurseSnatched: 'A purse or bag snatched',
    CoinMachine: 'From a coin machine',
    Other: 'Anything else, a yard or a porch among them',
  },
  Assault: {
    Threat: 'Threatened, with no weapon shown and no attack',
    HitPushedOrGrabbed: 'Hit, pushed or grabbed',
    ChokedOrSeriousRisk: 'Choked, or a risk of serious injury',
    WeaponOrSeriousInjury: 'A weapon, or a serious injury',
  },
  Fraud: {
    FalseStory: 'A trick or false story',
    CardOrCashMachine: 'A card or a cash machine',
    Impersonation: 'Pretending to be someone',
    BenefitClaim: 'A benefit claim',
    WireOrPhone: 'By wire or phone',
    IdentityUsed: 'Somebody’s identity used',
    AccountBrokenInto: 'A computer or account broken into',
  },
};

const partWords: Record<string, string> = {
  VictimVehicle: 'The vehicle it was taken from',
  SuspectVehicle: 'Suspect vehicle',
  Witness: 'Witness',
  Files: 'Photographs and files',
  Evidence: 'Evidence',
  Arrest: 'Arrest',
  Pseudonym: 'The victim’s choice of a pseudonym',
};

export const patternLabel = (pattern: string) => patternWords[pattern] ?? spelt(pattern);
export const partLabel = (part: string) => partWords[part] ?? spelt(part);
export const groupLabel = (group: string) => groups.find((g) => g.id === group)?.label ?? spelt(group);

/** A kind in words with the offense code it files, as the server says it: "From a shop’s shelves (23C)". */
export function kindLabel(pattern: EntryPattern | undefined, code: string) {
  const words = kindWords[pattern?.name ?? '']?.[code] ?? spelt(code);
  const files = pattern?.kinds.find((k) => k.code === code)?.offenseCode;
  return files ? `${words} (${files})` : words;
}

/** "23A to 23H" for a run of codes that only differ in their last letter, else the codes with commas. */
export function codeList(codes: readonly string[]) {
  const [first, last] = [codes[0], codes[codes.length - 1]];
  const isRun =
    first !== undefined &&
    last !== undefined &&
    codes.length > 2 &&
    codes.every(
      (c, at) =>
        c.length === first.length &&
        c.slice(0, -1) === first.slice(0, -1) &&
        c.charCodeAt(c.length - 1) === first.charCodeAt(first.length - 1) + at,
    );
  return isRun ? `${first} to ${last}` : codes.join(', ');
}

/** What a pattern fills in for the state report, in a few words. */
export function filesWords(pattern: EntryPattern) {
  if (pattern.offenseCodes.length === 0) return 'Fills in no offense for the state report.';
  const codes = codeList(pattern.offenseCodes);
  if (pattern.offenseCodes.length === 1) return `Fills in the offense ${codes} for the state report.`;
  // One kind files one code. Without kinds the entries decide, and a report can carry several: 23F and 23G where both were taken.
  return pattern.kinds.length > 0
    ? `Fills in one of the offenses ${codes} for the state report, by the kind.`
    : `Fills in one or more of the offenses ${codes} for the state report, by what the officer enters.`;
}

/** Why an officer is not offered a charge today; nothing for one that is offered. */
export const chargeStatusWords: Record<EntryTypeChargeStatus, string | undefined> = {
  Offered: undefined,
  SwitchedOff: 'switched off',
  NotInEffect: 'not in effect today',
  OtherState: 'another state’s',
  NotInCatalog: 'not in the catalog',
};

/** Said of a charge whose NIBRS codes hold none of the pattern's (E3): the entry page fills in the pattern's code for no such charge. */
export const outsidePatternWords = 'choosing it fills in no offense for the state report';

/** A charge of a type as the form holds it. */
export interface DraftCharge {
  id: string;
  name: string;
  /** The statute and level, where the catalog has them. */
  detail: string;
  status: EntryTypeChargeStatus;
  outsidePattern: boolean;
  /** Chosen in this form and not saved yet: the server has not said whether it fits the pattern. */
  isNew: boolean;
}

/** What a charge is called: the catalog's name, or its state code where the catalog no longer has it. */
export const chargeName = (c: Pick<EntryTypeCharge, 'name' | 'dpsOffenseCode'>) =>
  c.name ?? (c.dpsOffenseCode ? `Offense code ${c.dpsOffenseCode}` : 'A charge');

export const chargeDetail = (c: { statute?: string | null | undefined; level?: string | null | undefined }) =>
  [c.statute, c.level].filter(Boolean).join(' · ');

/** What a charge's line adds after its name: why it is not offered, and that it fills in no offense. */
export const chargeNotes = (c: Pick<EntryTypeCharge, 'status' | 'outsidePattern'>) =>
  [chargeStatusWords[c.status], c.outsidePattern ? outsidePatternWords : undefined].filter(
    (words): words is string => words !== undefined,
  );

const draftCharge = (c: EntryTypeCharge & { id: string }): DraftCharge => ({
  id: c.id,
  name: chargeName(c),
  detail: chargeDetail(c),
  status: c.status,
  outsidePattern: c.outsidePattern,
  isNew: false,
});

const hasId = (c: EntryTypeCharge): c is EntryTypeCharge & { id: string } => c.id != null;

/** What the form holds while a type is added or changed. */
export interface TypeDraft {
  name: string;
  hint: string;
  group: string;
  /** "" until one is chosen, on a new type. */
  pattern: string;
  /** "" for "Ask the officer". */
  kind: string;
  openParts: string[];
  sentences: boolean;
  /** Whether the type names its state's usual charges, and none of the agency's own choosing. */
  followsState: boolean;
  charges: DraftCharge[];
}

export const draftOf = (type: EntryType | undefined): TypeDraft => ({
  name: type?.name ?? '',
  hint: type?.hint ?? '',
  group: type?.group ?? '',
  pattern: type?.pattern ?? '',
  kind: type?.kind ?? '',
  openParts: type?.openParts ?? [],
  sentences: type?.sentencesStartNarrative ?? true,
  followsState: type?.followsStateCharges ?? false,
  charges: type && !type.followsStateCharges ? type.charges.filter(hasId).map(draftCharge) : [],
});

/**
 * A type's own charges to start from when it stops following its state's: the usual ones an officer is offered today. One that
 * is off, out of effect or not in the catalog is left behind, since the server takes a newly chosen charge only if it is offered.
 */
export const startingCharges = (type: EntryType): DraftCharge[] =>
  type.charges
    .filter(hasId)
    .filter((c) => c.status === 'Offered')
    .map((c) => ({ ...draftCharge(c), isNew: true }));

export const isChanged = (draft: TypeDraft, original: TypeDraft) =>
  draft.name !== original.name ||
  draft.hint !== original.hint ||
  draft.group !== original.group ||
  draft.pattern !== original.pattern ||
  draft.kind !== original.kind ||
  draft.sentences !== original.sentences ||
  draft.followsState !== original.followsState ||
  draft.openParts.join(' ') !== original.openParts.join(' ') ||
  draft.charges.map((c) => c.id).join(' ') !== original.charges.map((c) => c.id).join(' ');

export type DraftErrors = Partial<Record<'name' | 'hint' | 'pattern' | 'charges', string>>;

/** What can be said before the server is asked; the server checks everything again. */
export function checkDraft(draft: TypeDraft): DraftErrors {
  const errors: DraftErrors = {};
  const name = draft.name.trim();
  if (!name) errors.name = 'Give the type a name.';
  else if (name.length > entryTypeLimits.name) errors.name = `A name is at most ${entryTypeLimits.name} characters.`;
  if (draft.hint.trim().length > entryTypeLimits.hint)
    errors.hint = `A hint is at most ${entryTypeLimits.hint} characters.`;
  if (!draft.pattern) errors.pattern = 'Choose what the type asks like.';
  if (!draft.followsState && draft.charges.length > entryTypeLimits.charges)
    errors.charges = `A type names at most ${entryTypeLimits.charges} charges.`;
  return errors;
}

/**
 * The request for a draft. A type that follows its state's usual charges sends no `chargeIds`, which is how the server is told so;
 * the pattern's parts are sent in the pattern's own order.
 */
export function toRequest(
  draft: TypeDraft,
  pattern: EntryPattern | undefined,
  edition: number | undefined,
): SaveEntryTypeRequest {
  const parts = pattern ? pattern.parts.filter((p) => draft.openParts.includes(p)) : draft.openParts;
  return {
    name: draft.name.trim(),
    hint: draft.hint.trim(),
    group: draft.group || null,
    pattern: draft.pattern,
    kind: draft.kind || null,
    openParts: parts,
    sentencesStartNarrative: draft.sentences,
    ...(draft.followsState ? {} : { chargeIds: draft.charges.map((c) => c.id) }),
    ...(edition === undefined ? {} : { edition }),
  };
}

/**
 * What a type does with its charges on a report (E3). It puts a charge on by itself only where it names exactly one, and an
 * officer is offered that one today. A type that names two or more puts none on, also while only one of them is offered: the
 * officer chooses it or not. The rule is the server's (`putsChargeOn` of the list an officer is given).
 */
export function chargeRule(named: number, offered: number) {
  if (named === 0) return 'Puts no charge on the report.';
  if (named === 1) {
    return offered === 1
      ? 'Puts its charge on the report.'
      : 'Puts no charge on the report: its charge is not offered today.';
  }
  if (offered === 0) return `Puts no charge on the report: none of its ${named} charges is offered today.`;
  if (offered === 1) return `The officer chooses its charge or none: 1 of its ${named} charges is offered today.`;
  return `The officer chooses one of its ${offered} charges.`;
}

/** The list with one id moved a step, or as it was when the step would leave it. */
export function stepped(ids: readonly string[], id: string, by: -1 | 1): string[] {
  const at = ids.indexOf(id);
  const to = at + by;
  if (at < 0 || to < 0 || to >= ids.length) return [...ids];
  const next = [...ids];
  next.splice(at, 1);
  next.splice(to, 0, id);
  return next;
}

/** A type's facts for the list, in short. */
export function factsOf(type: EntryType, pattern: EntryPattern | undefined): string[] {
  return [
    `Asks like ${patternLabel(type.pattern)}`,
    ...(pattern && pattern.kinds.length > 0
      ? [type.kind ? `Kind: ${kindLabel(pattern, type.kind)}` : 'Asks the officer the kind']
      : []),
    ...(type.openParts.length > 0 ? [`Starts open: ${type.openParts.map(partLabel).join(', ')}`] : []),
    ...(type.sentencesStartNarrative ? [] : ['The narrative starts empty']),
  ];
}

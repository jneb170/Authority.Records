// The Texas DPS addendum's parts of the NIBRS section (roadmap 1.2 PR 7b, 1.10N PRs 5 and 6), as the classic page's
// TexasFamilyViolencePanel, TexasSexualAssaultPanel and TexasDrugSeizurePanel drew them: the forms the editors hold,
// what each save sends, and how a stored line or seizure reads. Every code, meaning and limit comes from the server's
// lists (GET /nibrs/code-lists, its `texas` part); the commands check every DPS rule, so nothing here refuses what the
// server would accept: a form only asks.
import type {
  FamilyViolenceIndicator,
  IncidentNibrs,
  NibrsCodeList,
  NibrsCodeLists,
  NibrsTexasCodeLists,
  TexasDrugSeizure,
  TexasSexOffenseDetails,
  TexasSexOffenseLine,
  TexasSexOffenseLineItem,
} from './api';
import { meaningOf, personSummary } from './forms';
import { drugText } from './property';

/** A typed whole number: null when blank, undefined when it is not one (the form says so). */
export function wholeNumber(text: string): number | null | undefined {
  const t = text.trim();
  if (!t) return null;
  return /^\d+$/.test(t) ? Number(t) : undefined;
}

/** The codes of `values` in the list's order, then any the list no longer holds, so a stored value is not dropped. */
const ordered = (values: readonly string[], list: NibrsCodeList) => [
  ...list.codes.map((c) => c.code).filter((c) => values.includes(c)),
  ...values.filter((v) => !list.codes.some((c) => c.code === v)),
];

const blankToNull = (value: string) => (value.trim() ? value.trim() : null);

// ---------------------------------------------------------------------------------------------------------------
// Family violence (DPS Segment 8, T2)
// ---------------------------------------------------------------------------------------------------------------

/** The override select's first choice: report what the relationships say, or, where only the override keeps Segment 8, clear it. */
export function familyViolenceDerivedLabel(indicator: FamilyViolenceIndicator): string {
  if (indicator.derived === true) return 'As the relationships say (Y)';
  if (indicator.derived === false) return 'As the relationships say (N)';
  return indicator.override != null ? 'Clear the override' : 'As the relationships say (a choice is needed)';
}

/** The select's value for the stored override. */
export const familyViolenceValue = (indicator: FamilyViolenceIndicator) =>
  indicator.override == null ? '' : indicator.override ? 'Y' : 'N';

// ---------------------------------------------------------------------------------------------------------------
// Sexual assault (DPS Segment 9)
// ---------------------------------------------------------------------------------------------------------------

export interface SegmentPerson {
  age: string;
  sex: string;
  race: string;
  ethnicity: string;
}

export interface SexOffenseLineForm {
  /** The line edited; undefined for a new one. */
  lineId: string | undefined;
  /** The numbers as typed: blank is not 0 (0 is the unknown offender, and no victim at all). */
  victim: string;
  offender: string;
  codes: string[];
  /** The extended block (T-935), sent only with 03, 06 or 08. */
  victimPerson: SegmentPerson;
  offenderPerson: SegmentPerson;
  relationship: string;
  locationType: string;
  weapons: { code: string; automatic: boolean }[];
  injuries: string[];
  using: string[];
  bias: string[];
}

const noPerson: SegmentPerson = { age: '', sex: '', race: '', ethnicity: '' };

/**
 * A new line: the first NIBRS victim and offender with no line yet (one line per pair, T-930), else the first pair, else
 * victim 1 and offender 1.
 */
export function newSexOffenseLineForm(
  nibrs: IncidentNibrs,
  lines: readonly TexasSexOffenseLineItem[],
): SexOffenseLineForm {
  const taken = new Set(lines.map((l) => `${l.line.victimSequenceNumber}:${l.line.offenderSequenceNumber}`));
  const pairs = nibrs.victims.flatMap((v) =>
    nibrs.offenders.map((o) => ({ victim: v.sequenceNumber, offender: o.sequenceNumber })),
  );
  const pair = pairs.find((p) => !taken.has(`${p.victim}:${p.offender}`)) ?? pairs[0] ?? { victim: 1, offender: 1 };
  return {
    lineId: undefined,
    victim: String(pair.victim),
    offender: String(pair.offender),
    codes: [],
    victimPerson: { ...noPerson },
    offenderPerson: { ...noPerson },
    relationship: '',
    locationType: '',
    weapons: [],
    injuries: [],
    using: [],
    bias: [],
  };
}

/** The form a stored line opens with, its extended block included. */
export function sexOffenseLineFormFrom(item: TexasSexOffenseLineItem): SexOffenseLineForm {
  const { line } = item;
  const e = line.extended;
  return {
    lineId: item.id,
    victim: String(line.victimSequenceNumber),
    offender: String(line.offenderSequenceNumber),
    codes: [...line.codes],
    victimPerson: {
      age: e?.victimAge ?? '',
      sex: e?.victimSex ?? '',
      race: e?.victimRace ?? '',
      ethnicity: e?.victimEthnicity ?? '',
    },
    offenderPerson: {
      age: e?.offenderAge ?? '',
      sex: e?.offenderSex ?? '',
      race: e?.offenderRace ?? '',
      ethnicity: e?.offenderEthnicity ?? '',
    },
    relationship: e?.relationship ?? '',
    locationType: e?.locationType ?? '',
    weapons: (e?.weapons ?? []).map((w) => ({ code: w.code, automatic: w.automatic ?? false })),
    injuries: [...(e?.injuries ?? [])],
    using: [...(e?.offenderSuspectedOfUsing ?? [])],
    bias: [...(e?.biasMotivations ?? [])],
  };
}

/** The line has 03, 06 or 08, so it carries its own victim and offender data. */
export const isExtendedLine = (form: Pick<SexOffenseLineForm, 'codes'>, texas: NibrsTexasCodeLists) =>
  form.codes.some((c) => texas.extendedCodes.includes(c));

/** Why the line cannot be sent yet, or undefined: both numbers given as whole numbers, at least one code ticked. */
export function sexOffenseLineBlocked(form: SexOffenseLineForm): string | undefined {
  const victim = wholeNumber(form.victim);
  const offender = wholeNumber(form.offender);
  if (victim === null || offender === null)
    return "Enter the victim's and the offender's numbers (0 for an unknown offender).";
  if (victim === undefined || offender === undefined) return 'The numbers are whole numbers.';
  if (form.codes.length === 0) return 'Tick at least one Texas sex offense.';
  return undefined;
}

/**
 * The line as the commands take it: the codes in the list's order, and the extended block only for 03, 06 or 08, with
 * blank fields left out (the server fills them from the matching NIBRS victim and offender). A weapon keeps
 * "automatic" only where the FBI allows it. Call only once `sexOffenseLineBlocked` is undefined.
 */
export function toSexOffenseLine(
  form: SexOffenseLineForm,
  lists: NibrsCodeLists,
  texas: NibrsTexasCodeLists,
): TexasSexOffenseLine {
  let extended: TexasSexOffenseDetails | null = null;
  if (isExtendedLine(form, texas)) {
    extended = {
      victimAge: blankToNull(form.victimPerson.age),
      victimSex: blankToNull(form.victimPerson.sex),
      victimRace: blankToNull(form.victimPerson.race),
      victimEthnicity: blankToNull(form.victimPerson.ethnicity),
      offenderAge: blankToNull(form.offenderPerson.age),
      offenderSex: blankToNull(form.offenderPerson.sex),
      offenderRace: blankToNull(form.offenderPerson.race),
      offenderEthnicity: blankToNull(form.offenderPerson.ethnicity),
      relationship: blankToNull(form.relationship),
      locationType: blankToNull(form.locationType),
      weapons: form.weapons
        .filter((w) => w.code)
        .map((w) => ({ code: w.code, automatic: w.automatic && lists.rules.automaticWeapons.includes(w.code) })),
      injuries: ordered(form.injuries, lists.injury),
      offenderSuspectedOfUsing: ordered(form.using, lists.offenderSuspectedOfUsing),
      biasMotivations: ordered(form.bias, lists.biasMotivation),
    };
  }
  return {
    victimSequenceNumber: wholeNumber(form.victim) ?? 0,
    offenderSequenceNumber: wholeNumber(form.offender) ?? 0,
    codes: ordered(form.codes, texas.sexOffense),
    extended,
  };
}

/** What a line's save replaces, for the check that nobody changed it since the editor opened. */
export const sexOffenseLineSnapshot = (item: TexasSexOffenseLineItem) => JSON.stringify(item.line);

/** "03 = Indecency with a Child by Exposure, 06 = ...". */
export const sexOffenseCodesText = (codes: readonly string[], texas: NibrsTexasCodeLists) =>
  codes.map((c) => `${c} = ${meaningOf(texas.sexOffense, c)}`).join(', ');

/** The extended block in a sentence, for a reader to review what goes to DPS without opening the editor. */
export function extendedLineText(e: TexasSexOffenseDetails, lists: NibrsCodeLists): string {
  const person = (
    who: string,
    age?: string | null,
    sex?: string | null,
    race?: string | null,
    ethnicity?: string | null,
  ) => {
    const summary = personSummary({ age, sex, race, ethnicity }, lists);
    return `${who}: ${summary === 'No description' ? 'not described' : summary}`;
  };
  const parts = [
    person('Victim', e.victimAge, e.victimSex, e.victimRace, e.victimEthnicity),
    person('Offender', e.offenderAge, e.offenderSex, e.offenderRace, e.offenderEthnicity),
  ];
  if (e.relationship) parts.push(`relationship: ${meaningOf(lists.relationship, e.relationship)}`);
  if ((e.weapons ?? []).length > 0)
    parts.push(
      `weapons: ${(e.weapons ?? []).map((w) => meaningOf(lists.weaponForce, w.code) + (w.automatic ? ' (automatic)' : '')).join(', ')}`,
    );
  if ((e.injuries ?? []).length > 0)
    parts.push(`injuries: ${(e.injuries ?? []).map((c) => meaningOf(lists.injury, c)).join(', ')}`);
  if (e.locationType) parts.push(`location: ${meaningOf(lists.locationType, e.locationType)}`);
  if ((e.offenderSuspectedOfUsing ?? []).length > 0)
    parts.push(
      `suspected of using: ${(e.offenderSuspectedOfUsing ?? []).map((c) => meaningOf(lists.offenderSuspectedOfUsing, c)).join(', ')}`,
    );
  if ((e.biasMotivations ?? []).length > 0)
    parts.push(`bias: ${(e.biasMotivations ?? []).map((c) => meaningOf(lists.biasMotivation, c)).join(', ')}`);
  return parts.join('; ');
}

/** The help (InfoTip) of a line's age field: the forms the save reads, from the lists, and what a blank takes. */
export function segmentAgeHint(lists: NibrsCodeLists, victim: boolean): string {
  const codes = lists.rules.ageCodes.codes
    .filter((c) => victim || !lists.rules.victimOnlyAgeCodes.includes(c.code))
    .map((c) => `${c.code} = ${c.meaning}`)
    .join(', ');
  return `Years (34), a range (2530), or ${codes}. Blank takes the matching NIBRS ${victim ? "victim's" : "offender's"}.`;
}

/** The help under the numbers: the incident's NIBRS victims and offenders, and the numbers a line of its own may take. */
export function sexOffenseNumbersHelp(nibrs: IncidentNibrs, texas: NibrsTexasCodeLists): string {
  const victims = nibrs.victims.map((v) => `Victim ${v.sequenceLabel}`).join(', ') || 'none';
  const offenders = nibrs.offenders.map((o) => `Offender ${o.sequenceLabel}`).join(', ') || 'none';
  return (
    `Use a NIBRS victim's and offender's numbers when the line is about them (victims: ${victims}; offenders: ${offenders}). ` +
    `Otherwise give the line its own numbers: victim 1 to ${texas.maxVictimSequence}, offender 1 to ${texas.maxOffenderSequence}, or 0 for an unknown offender.`
  );
}

// ---------------------------------------------------------------------------------------------------------------
// Drug seizure (DPS Segment 8's drug part)
// ---------------------------------------------------------------------------------------------------------------

/** The drug seizure's six lab counts (T6), in the order of the lab drug types (T7) the lists give. */
const labKeys = [
  'methamphetamineLabs',
  'amphetamineLabs',
  'p2pLabs',
  'pcpLabs',
  'crackCocaineLabs',
  'otherLabs',
] as const satisfies readonly (keyof TexasDrugSeizure)[];

/** Each lab drug type (T7) with the seizure field that holds its count. */
export const labTypes = (texas: NibrsTexasCodeLists) =>
  texas.labDrugType.codes
    .slice(0, labKeys.length)
    .map((c, i) => ({ ...c, key: labKeys[i] as (typeof labKeys)[number] }));

export interface SeizureForm {
  /** T4's code, or blank. */
  fieldType: string;
  /** T5 as typed. */
  fieldCount: string;
  /** T6 as typed, by T7 code. */
  labs: Record<string, string>;
  /** T8 and T9 as typed. */
  precursors: { quantity: string; measurement: string }[];
}

export function seizureFormFrom(seizure: TexasDrugSeizure | null | undefined, texas: NibrsTexasCodeLists): SeizureForm {
  const labs: Record<string, string> = {};
  for (const t of labTypes(texas)) labs[t.code] = seizure?.[t.key] != null ? String(seizure[t.key]) : '';
  return {
    fieldType: seizure?.marijuanaFieldType != null ? String(seizure.marijuanaFieldType) : '',
    fieldCount: seizure?.marijuanaFieldCount != null ? String(seizure.marijuanaFieldCount) : '',
    labs,
    precursors: (seizure?.precursors ?? []).map((p) => ({ quantity: String(p.quantity), measurement: p.measurement })),
  };
}

/** The fields typed that are not whole numbers, by field id suffix: the form says so beside each. */
export function seizureFormErrors(form: SeizureForm): Record<string, string> {
  const errors: Record<string, string> = {};
  const whole = 'Enter a whole number.';
  if (wholeNumber(form.fieldCount) === undefined) errors['field-count'] = whole;
  for (const [code, text] of Object.entries(form.labs))
    if (wholeNumber(text) === undefined) errors[`labs-${code}`] = whole;
  form.precursors.forEach((p, i) => {
    if (wholeNumber(p.quantity) === undefined) errors[`precursor-${i}-quantity`] = whole;
  });
  return errors;
}

/**
 * The seizure as the command takes it. A precursor row half filled is sent as it stands, so the server says what it
 * lacks; a row left wholly blank is dropped. Nothing entered at all clears the seizure. Call only once
 * `seizureFormErrors` is empty.
 */
export function toSeizure(form: SeizureForm, texas: NibrsTexasCodeLists): TexasDrugSeizure {
  const seizure: TexasDrugSeizure = {
    marijuanaFieldType: wholeNumber(form.fieldType) ?? null,
    marijuanaFieldCount: wholeNumber(form.fieldCount) ?? null,
    precursors: form.precursors
      .filter((p) => p.quantity.trim() || p.measurement)
      .map((p) => ({ quantity: wholeNumber(p.quantity) ?? 0, measurement: p.measurement })),
  };
  for (const t of labTypes(texas)) seizure[t.key] = wholeNumber(form.labs[t.code] ?? '') ?? null;
  return seizure;
}

/** Nothing is entered: the save clears the seizure. */
export const isEmptySeizure = (seizure: TexasDrugSeizure) =>
  seizure.marijuanaFieldType == null &&
  seizure.marijuanaFieldCount == null &&
  labKeys.every((k) => seizure[k] == null) &&
  (seizure.precursors ?? []).length === 0;

/** What a seizure's save replaces, for the check that nobody changed it since the editor opened. */
export const seizureSnapshot = (seizure: TexasDrugSeizure | null | undefined) => JSON.stringify(seizure ?? null);

/** The stored seizure, a line per part, as the classic panel listed it. */
export function seizureLines(seizure: TexasDrugSeizure, texas: NibrsTexasCodeLists): string[] {
  const lines: string[] = [];
  if (seizure.marijuanaFieldType != null)
    lines.push(
      `Marijuana fields and gardens: ${seizure.marijuanaFieldCount ?? '—'} ${meaningOf(texas.marijuanaFieldType, String(seizure.marijuanaFieldType))}`,
    );
  const labs = labTypes(texas)
    .filter((t) => seizure[t.key] != null)
    .map((t) => `${t.meaning} ${seizure[t.key]}`);
  if (labs.length > 0) lines.push(`Clandestine labs: ${labs.join(', ')}`);
  const precursors = seizure.precursors ?? [];
  if (precursors.length > 0)
    lines.push(
      `Precursor chemicals: ${precursors
        .map((p) => `${p.quantity.toLocaleString('en-US')} ${meaningOf(texas.precursorMeasurement, p.measurement)}`)
        .join(', ')}`,
    );
  return lines;
}

/** The drug entries Segment 8 carries past the two the property segment reports. */
export const overflowText = (overflow: readonly Parameters<typeof drugText>[0][]) => overflow.map(drugText).join('; ');

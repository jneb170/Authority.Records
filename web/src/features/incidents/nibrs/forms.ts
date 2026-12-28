// The NIBRS editors' logic, pure so it is tested without a screen. Every code, limit and rule comes from the server's
// code lists (GET /nibrs/code-lists, nibrsCodeListsQuery): which fields an offense uses, the values an element takes,
// how many, and which stand alone. The screen decides nothing the check decides: what is missing or inconsistent is
// the check's findings, shown under the segments. As IncidentNibrsSection.razor does, a save sends only the fields
// that apply to the offense and the victim's type; a field the screen no longer shows is cleared, never kept hidden. A
// value saved earlier that a field no longer allows stays on screen, marked, until the user changes it.
import type {
  IncidentNibrs,
  NibrsCodeList,
  NibrsCodeLists,
  NibrsOffender,
  NibrsOffense,
  NibrsVictim,
  OffenderDetails,
  OffenseDetails,
  OffenseFields,
  VictimDetails,
} from './api';

export interface Option {
  id: string;
  label: string;
}

/** A value's meaning in its list, or the value itself when the list does not hold it (a code from an older list). */
export const meaningOf = (list: NibrsCodeList, code: string | null | undefined): string =>
  code ? (list.codes.find((c) => c.code === code)?.meaning ?? code) : '';

export const standsAlone = (list: NibrsCodeList, code: string) => list.standAlone.includes(code);

/** Whether two values of the list cannot be entered together (DE 12's N with J or G). */
export const excludeEachOther = (list: NibrsCodeList, a: string, b: string) =>
  list.exclusions.some((e) => (e.code === a && e.notWith.includes(b)) || (e.code === b && e.notWith.includes(a)));

/**
 * How a saved value is marked that the offense, or the victim's offenses, no longer allow (after a reclassification):
 * kept and shown, for the user to change; the check reports it until then. Never dropped without the user seeing it.
 */
const notAllowed = 'not allowed here';

/** The list's values as options, in the FBI's order, with "Not set" first. */
export function singleOptions(list: NibrsCodeList, current: string, keep: (code: string) => boolean = () => true) {
  const options: Option[] = [{ id: '', label: 'Not set' }];
  for (const c of list.codes)
    if (keep(c.code)) options.push({ id: c.code, label: c.meaning });
    else if (c.code === current) options.push({ id: c.code, label: `${c.meaning} (${notAllowed})` });
  if (current && !list.codes.some((c) => c.code === current)) options.push({ id: current, label: current });
  return options;
}

// ---------------------------------------------------------------------------------------------------------------
// Multi-valued elements: a column of selects (DE 8A, 12, 13, 31) or a set of boxes (DE 8, 33).
// ---------------------------------------------------------------------------------------------------------------

/**
 * How many selects a column shows for these values: one per value, and one more for the next while the list takes more
 * and the values do not end it (a stand-alone value is the only one).
 */
export function slotCount(values: readonly string[], list: NibrsCodeList): number {
  const ended = values.some((v) => standsAlone(list, v));
  return values.length + (values.length === 0 || (!ended && values.length < list.maxValues) ? 1 : 0);
}

/**
 * The options of one select in a column: the list's values (only `allowed`, when the offense limits them), without
 * those already chosen in another select or that cannot go with them. A stand-alone value is offered in the first
 * select, where choosing it replaces the rest (`setSlot`), and in a later one only when it is the only value. The
 * select's own value is always an option, so nothing saved disappears from the screen.
 */
export function slotOptions(
  values: readonly string[],
  index: number,
  list: NibrsCodeList,
  allowed?: readonly string[],
): Option[] {
  const current = values[index] ?? '';
  const others = values.filter((_, i) => i !== index);
  const offered = (code: string) =>
    (allowed === undefined || allowed.includes(code)) &&
    !others.includes(code) &&
    !others.some((o) => excludeEachOther(list, o, code)) &&
    (index === 0 || others.length === 0 || !standsAlone(list, code));
  const first = index === 0 ? 'Not set' : 'Remove this value';
  const options: Option[] = [{ id: '', label: values[index] === undefined && index > 0 ? 'Add another…' : first }];
  for (const c of list.codes)
    if (offered(c.code)) options.push({ id: c.code, label: c.meaning });
    else if (c.code === current)
      options.push({
        id: c.code,
        label: allowed === undefined || allowed.includes(c.code) ? c.meaning : `${c.meaning} (${notAllowed})`,
      });
  if (current && !list.codes.some((c) => c.code === current)) options.push({ id: current, label: current });
  return options;
}

/** Sets one select of a column: blank removes the value; a stand-alone value replaces the rest. */
export function setSlot(values: readonly string[], index: number, code: string, list: NibrsCodeList): string[] {
  if (!code) return values.filter((_, i) => i !== index);
  if (standsAlone(list, code)) return [code];
  const next = [...values];
  next[index] = code;
  return next.filter(
    (v, i) => i === index || (!standsAlone(list, v) && v !== code && !excludeEachOther(list, v, code)),
  );
}

/** Ticks or clears one box of a set: a stand-alone value clears the rest, any other clears the stand-alone ones. */
export function toggleValue(values: readonly string[], code: string, on: boolean, list: NibrsCodeList): string[] {
  if (!on) return values.filter((v) => v !== code);
  if (standsAlone(list, code)) return [code];
  const kept = values.filter((v) => !standsAlone(list, v) && !excludeEachOther(list, v, code));
  const listed = list.codes.map((c) => c.code);
  // In the list's order; a saved value the list no longer holds is kept after them.
  return [...listed.filter((c) => c === code || kept.includes(c)), ...kept.filter((v) => !listed.includes(v))];
}

/** Whether an unticked box is offered: not once the element holds as many values as it takes. */
export const boxOffered = (values: readonly string[], code: string, list: NibrsCodeList) =>
  values.includes(code) ||
  standsAlone(list, code) ||
  values.some((v) => standsAlone(list, v)) ||
  values.length < list.maxValues;

// ---------------------------------------------------------------------------------------------------------------
// Offenses (the Offense Segment, DE 6 to 13)
// ---------------------------------------------------------------------------------------------------------------

export interface OffenseForm {
  /** The offense's id; undefined for a new one. */
  id: string | undefined;
  code: string;
  attemptedCompleted: string;
  using: string[];
  bias: string[];
  locationType: string;
  /** DE 10 as typed. */
  premisesEntered: string;
  methodOfEntry: string;
  activities: string[];
  weapons: { code: string; automatic: boolean }[];
}

export const fieldsOf = (lists: NibrsCodeLists, code: string): OffenseFields | undefined =>
  lists.offenses.find((o) => o.code === code);

/** "13A Aggravated Assault"; a code the lists do not hold shows as itself. */
export const offenseLabel = (lists: NibrsCodeLists, code: string) => {
  const name = fieldsOf(lists, code)?.name;
  return name ? `${code} ${name}` : code;
};

/**
 * A new offense, as the classic page starts it: the first linked charge's code not reported yet, and DE 7 at the server's
 * default (Completed, the owner's ruling on #497). An offense read back keeps what was saved (offenseFormFrom).
 */
export function newOffenseForm(nibrs: IncidentNibrs, lists: NibrsCodeLists): OffenseForm {
  return {
    id: undefined,
    code: nibrs.unreportedChargeCodes?.[0] ?? '',
    attemptedCompleted: lists.attemptedCompleted.default ?? '',
    using: [],
    bias: [],
    locationType: '',
    premisesEntered: '',
    methodOfEntry: '',
    activities: [],
    weapons: [],
  };
}

export function offenseFormFrom(o: NibrsOffense): OffenseForm {
  const d = o.details;
  return {
    id: o.id,
    code: o.offenseCode,
    attemptedCompleted: d.attemptedCompleted ?? '',
    using: [...(d.offenderSuspectedOfUsing ?? [])],
    bias: [...(d.biasMotivations ?? [])],
    locationType: d.locationType ?? '',
    premisesEntered: d.premisesEntered == null ? '' : String(d.premisesEntered),
    methodOfEntry: d.methodOfEntry ?? '',
    activities: [...(d.criminalActivities ?? [])],
    weapons: (d.weapons ?? []).map((w) => ({ code: w.code, automatic: w.automatic ?? false })),
  };
}

/** DE 10 applies to the offense at this location (edits 252, 257). */
export const usesPremisesEntered = (fields: OffenseFields | undefined, locationType: string) =>
  Boolean(fields && locationType && fields.premisesEnteredLocationTypes.includes(locationType));

/** The DE 10 number typed, or null when blank; undefined when it is not a whole number (the form says so). */
export function premisesNumber(text: string): number | null | undefined {
  const t = text.trim();
  if (!t) return null;
  return /^\d+$/.test(t) ? Number(t) : undefined;
}

/** The offense's details as the save takes them: what the offense does not use is cleared. */
export function toOffenseDetails(form: OffenseForm, lists: NibrsCodeLists): OffenseDetails {
  const fields = fieldsOf(lists, form.code);
  const weapons = fields?.usesWeapons ? form.weapons.filter((w) => w.code) : [];
  return {
    attemptedCompleted: form.attemptedCompleted || null,
    // In the list's order; a saved value the list no longer holds is kept.
    offenderSuspectedOfUsing: [
      ...lists.offenderSuspectedOfUsing.codes.map((c) => c.code).filter((c) => form.using.includes(c)),
      ...form.using.filter((c) => !lists.offenderSuspectedOfUsing.codes.some((l) => l.code === c)),
    ],
    biasMotivations: form.bias.filter(Boolean),
    locationType: form.locationType || null,
    premisesEntered: usesPremisesEntered(fields, form.locationType)
      ? (premisesNumber(form.premisesEntered) ?? null)
      : null,
    methodOfEntry: fields?.usesMethodOfEntry ? form.methodOfEntry || null : null,
    criminalActivities: fields && fields.criminalActivities.length > 0 ? form.activities.filter(Boolean) : [],
    weapons: weapons.map((w) => ({
      code: w.code,
      automatic: w.automatic && lists.rules.automaticWeapons.includes(w.code),
    })),
  };
}

// ---------------------------------------------------------------------------------------------------------------
// Victims (the Victim Segment, DE 23 to 35)
// ---------------------------------------------------------------------------------------------------------------

export interface PersonForm {
  /** The person of the name index the segment is linked to. */
  nameId: string | null;
  nameLabel: string | null;
  /** The link the form opened with: the save sends it, so a link someone moved meanwhile is refused (422). */
  openedNameId: string | null;
  /**
   * The segment is linked to a victim with a pseudonym whom the user may not see (roadmap 1.27): the server sent no name
   * id and the pseudonym as the name, keeps the link when the save sends none, and refuses any other.
   */
  nameWithheld?: boolean;
  age: string;
  sex: string;
  race: string;
  ethnicity: string;
}

export interface VictimForm extends PersonForm {
  id: string | undefined;
  type: string;
  /**
   * Whether the type is the user's: a stored victim's, or one chosen in the form. A new victim's type is the form's guess
   * until then, and linking an organization replaces it with the type the organization's suggests (roadmap 1.13, D17).
   */
  typeChosen: boolean;
  /**
   * The organization of the name index a business, financial institution, government, religious organization or other
   * victim is linked to (D17), kept apart from the person (`nameId`), so a change of type never sends one as the other.
   */
  organizationId: string | null;
  organizationLabel: string | null;
  offenseCodes: string[];
  resident: string;
  officerActivity: string;
  officerAssignment: string;
  officerOri: string;
  circumstances: string[];
  justifiable: string;
  injuries: string[];
  /** DE 35 by offender number. */
  relationships: Record<number, string>;
}

const noPerson: PersonForm = {
  nameId: null,
  nameLabel: null,
  openedNameId: null,
  age: '',
  sex: '',
  race: '',
  ethnicity: '',
};

/**
 * A new victim: connected to the only offense when there is one, and, as the FBI's rules pair them (edits 464, 465),
 * Society/Public when every offense is a crime against society, an individual otherwise.
 */
export function newVictimForm(nibrs: IncidentNibrs, lists: NibrsCodeLists): VictimForm {
  const rules = lists.rules;
  const society = nibrs.offenses.length > 0 && nibrs.offenses.every((o) => o.crimeAgainst === 'Society');
  const individual = rules.personVictimTypes.find((t) => t !== rules.officerVictimType) ?? '';
  return {
    ...noPerson,
    id: undefined,
    type: society ? rules.societyVictimType : individual,
    typeChosen: false,
    organizationId: null,
    organizationLabel: null,
    offenseCodes: nibrs.offenses.length === 1 ? nibrs.offenses.map((o) => o.offenseCode) : [],
    resident: '',
    officerActivity: '',
    officerAssignment: '',
    officerOri: '',
    circumstances: [],
    justifiable: '',
    injuries: [],
    relationships: {},
  };
}

export function victimFormFrom(v: NibrsVictim, lists: NibrsCodeLists): VictimForm {
  const d = v.details;
  // The link is an organization's on an organization type (D17), a person's on any other (the server links nothing else).
  const organization = lists.rules.organizationVictimTypes.includes(d.victimType ?? '');
  return {
    id: v.id,
    nameId: organization ? null : (d.nameId ?? null),
    nameLabel: organization ? null : (v.nameDisplay ?? null),
    organizationId: organization ? (d.nameId ?? null) : null,
    organizationLabel: organization ? (v.nameDisplay ?? null) : null,
    openedNameId: d.nameId ?? null,
    nameWithheld: !d.nameId && !!v.pseudonym,
    age: d.age ?? '',
    sex: d.sex ?? '',
    race: d.race ?? '',
    ethnicity: d.ethnicity ?? '',
    type: d.victimType ?? '',
    typeChosen: true,
    offenseCodes: [...(d.offenseCodes ?? [])],
    resident: d.residentStatus ?? '',
    officerActivity: d.officerActivity ?? '',
    officerAssignment: d.officerAssignment ?? '',
    officerOri: d.officerOtherOri ?? '',
    circumstances: [...(d.circumstances ?? [])],
    justifiable: d.justifiableHomicideCircumstance ?? '',
    injuries: [...(d.injuries ?? [])],
    relationships: Object.fromEntries((d.relationships ?? []).map((r) => [r.offenderSequenceNumber, r.code])),
  };
}

/** What the victim's fields depend on: its type, and the offenses it is connected to (any of them, or their union). */
export interface VictimFields {
  isPerson: boolean;
  /** A business, financial institution, government, religious organization or other victim: linked to an organization. */
  isOrganization: boolean;
  isOfficer: boolean;
  usesInjury: boolean;
  /** The DE 31 values the victim's offenses allow, in the FBI's order; none when DE 31 does not apply. */
  circumstances: string[];
  usesJustifiable: boolean;
  requiresRelationships: boolean;
  allowsOfficer: boolean;
}

export function victimFields(
  form: Pick<VictimForm, 'type' | 'offenseCodes' | 'circumstances'>,
  lists: NibrsCodeLists,
): VictimFields {
  const rules = lists.rules;
  const connected = form.offenseCodes.map((c) => fieldsOf(lists, c)).filter((f): f is OffenseFields => f !== undefined);
  const allowed = new Set(connected.flatMap((f) => f.circumstances));
  const circumstances = lists.circumstances.codes.map((c) => c.code).filter((c) => allowed.has(c));
  return {
    isPerson: rules.personVictimTypes.includes(form.type),
    isOrganization: rules.organizationVictimTypes.includes(form.type),
    isOfficer: form.type === rules.officerVictimType,
    usesInjury: connected.some((f) => f.usesInjury),
    circumstances,
    usesJustifiable:
      circumstances.length > 0 && form.circumstances.some((c) => rules.justifiableHomicideCircumstances.includes(c)),
    requiresRelationships: connected.some((f) => f.requiresRelationships),
    allowsOfficer: connected.some((f) => f.allowsOfficerVictim),
  };
}

/**
 * The victim types offered: the officer type only when an offense the victim is connected to allows it (edit 482), or
 * when the victim already has it. A victim whose linked name is withheld from the user (a pseudonym) keeps that link
 * on every save, and only a type of the same kind may hold it (D17: a person for an individual or officer, an
 * organization for the others): only those are offered.
 */
export function victimTypeOptions(
  form: Pick<VictimForm, 'type' | 'nameWithheld'>,
  fields: VictimFields,
  lists: NibrsCodeLists,
): Option[] {
  const options = lists.victimType.codes
    .filter((c) => c.code !== lists.rules.officerVictimType || fields.allowsOfficer || form.type === c.code)
    .filter((c) => !form.nameWithheld || sameKind(lists, c.code, form.type))
    .map((c) => ({ id: c.code, label: c.meaning }));
  // No type yet (an organization with no suggested type was linked): said, until one is chosen.
  return form.type ? options : [{ id: '', label: 'Not set' }, ...options];
}

/** Whether two victim types link the same kind of name (D17): both a person's, or both an organization's. */
const sameKind = (lists: NibrsCodeLists, a: string, b: string) =>
  a === b ||
  (lists.rules.personVictimTypes.includes(a) && lists.rules.personVictimTypes.includes(b)) ||
  (lists.rules.organizationVictimTypes.includes(a) && lists.rules.organizationVictimTypes.includes(b));

/**
 * The DE 25 type the code lists suggest for an organization of this type (D17: business B, financial institution F,
 * government and law enforcement agency G, religious R), matched in any letter case as the server stores the codes; none
 * for any other type, or none recorded.
 */
export function suggestedVictimType(
  lists: NibrsCodeLists,
  organizationType: string | null | undefined,
): string | undefined {
  if (!organizationType) return undefined;
  const wanted = organizationType.toLowerCase();
  return lists.rules.suggestedVictimTypes.find((s) => s.organizationType.toLowerCase() === wanted)?.victimType;
}

/**
 * Linking an organization to a victim (D17). While the type is not the user's (`typeChosen`), it becomes the one the
 * organization's type suggests, or none to choose when it suggests none (a school or a hospital is a government's or a
 * business's, which the officer knows); a type the user chose is never changed. Nothing is copied from the organization.
 */
export function withOrganization(
  form: VictimForm,
  organization: { id: string; label: string; organizationType?: string | null | undefined } | null,
  lists: NibrsCodeLists,
): VictimForm {
  if (!organization) return { ...form, organizationId: null, organizationLabel: null };
  const linked = { ...form, organizationId: organization.id, organizationLabel: organization.label };
  return form.typeChosen
    ? linked
    : { ...linked, type: suggestedVictimType(lists, organization.organizationType) ?? '' };
}

/** The offenders a victim can be related to (DE 34): every numbered one, never 00. */
export const relatableOffenders = (nibrs: IncidentNibrs) =>
  nibrs.offenders.filter((o) => !o.isUnknown).sort((a, b) => a.sequenceNumber - b.sequenceNumber);

/** Whether the victim is related to as many offenders as the rules allow: another needs one cleared first. */
export const relationshipsFull = (form: VictimForm, lists: NibrsCodeLists) =>
  Object.values(form.relationships).filter(Boolean).length >= lists.rules.maxRelationships;

/** The victim's details as the save takes them: what its type and offenses do not use is cleared. */
export function toVictimDetails(form: VictimForm, nibrs: IncidentNibrs, lists: NibrsCodeLists): VictimDetails {
  const f = victimFields(form, lists);
  const related = new Set(relatableOffenders(nibrs).map((o) => o.sequenceNumber));
  const value = (s: string) => s.trim() || null;
  return {
    victimType: form.type,
    offenseCodes: form.offenseCodes,
    nameId: f.isPerson ? form.nameId : f.isOrganization ? form.organizationId : null,
    age: f.isPerson ? value(form.age) : null,
    sex: f.isPerson ? value(form.sex) : null,
    race: f.isPerson ? value(form.race) : null,
    ethnicity: f.isPerson ? value(form.ethnicity) : null,
    residentStatus: f.isPerson ? value(form.resident) : null,
    officerActivity: f.isOfficer ? value(form.officerActivity) : null,
    officerAssignment: f.isOfficer ? value(form.officerAssignment) : null,
    officerOtherOri: f.isOfficer ? (value(form.officerOri)?.toUpperCase() ?? null) : null,
    circumstances: f.circumstances.length > 0 ? form.circumstances.filter(Boolean) : [],
    justifiableHomicideCircumstance: f.usesJustifiable ? value(form.justifiable) : null,
    injuries: f.isPerson && f.usesInjury ? form.injuries : [],
    relationships: f.isPerson
      ? Object.entries(form.relationships)
          .map(([seq, code]) => ({ offenderSequenceNumber: Number(seq), code }))
          .filter((r) => r.code && related.has(r.offenderSequenceNumber))
          .sort((a, b) => a.offenderSequenceNumber - b.offenderSequenceNumber)
      : [],
  };
}

// ---------------------------------------------------------------------------------------------------------------
// Offenders (the Offender Segment, DE 36 to 39A)
// ---------------------------------------------------------------------------------------------------------------

export interface OffenderForm extends PersonForm {
  id: string | undefined;
}

export const newOffenderForm = (): OffenderForm => ({ ...noPerson, id: undefined });

export function offenderFormFrom(o: NibrsOffender): OffenderForm {
  const d = o.details;
  return {
    id: o.id,
    nameId: d.nameId ?? null,
    nameLabel: o.nameDisplay ?? null,
    openedNameId: d.nameId ?? null,
    nameWithheld: !d.nameId && !!o.pseudonym,
    age: d.age ?? '',
    sex: d.sex ?? '',
    race: d.race ?? '',
    ethnicity: d.ethnicity ?? '',
  };
}

export function toOffenderDetails(form: OffenderForm): OffenderDetails {
  const value = (s: string) => s.trim() || null;
  return {
    nameId: form.nameId,
    age: value(form.age),
    sex: value(form.sex),
    race: value(form.race),
    ethnicity: value(form.ethnicity),
  };
}

/**
 * Linking another person: the descriptors were the previous person's, so they are cleared and the save fills them. The
 * previous person is the one linked now or, after Unlink, the one the form opened with, so unlinking and then linking
 * someone else does not keep the first person's descriptors.
 */
export function withName<T extends PersonForm>(form: T, name: { id: string; label: string } | null): T {
  if (!name) return { ...form, nameId: null, nameLabel: null };
  const previous = form.nameId ?? form.openedNameId;
  const changed = previous !== null && previous !== name.id;
  return changed
    ? { ...form, nameId: name.id, nameLabel: name.label, age: '', sex: '', race: '', ethnicity: '' }
    : { ...form, nameId: name.id, nameLabel: name.label };
}

// ---------------------------------------------------------------------------------------------------------------
// Showing what is saved
// ---------------------------------------------------------------------------------------------------------------

/** "age 25–30 · male · White · Not Hispanic or Latino", from the codes and the lists. */
export function personSummary(
  d: { age?: string | null; sex?: string | null; race?: string | null; ethnicity?: string | null },
  lists: NibrsCodeLists,
): string {
  const parts: string[] = [];
  if (d.age) {
    const coded = lists.rules.ageCodes.codes.find((c) => c.code === d.age);
    parts.push(
      coded
        ? `age ${coded.meaning.toLowerCase()}`
        : `age ${d.age.length === 4 ? `${d.age.slice(0, 2)}–${d.age.slice(2)}` : d.age}`,
    );
  }
  if (d.sex) parts.push(meaningOf(lists.sex, d.sex).toLowerCase());
  if (d.race) parts.push(meaningOf(lists.race, d.race));
  if (d.ethnicity) parts.push(meaningOf(lists.ethnicity, d.ethnicity));
  return parts.length === 0 ? 'No description' : parts.join(' · ');
}

/** The help (InfoTip) of an age field: the forms the save reads, from the lists. */
export function ageHint(lists: NibrsCodeLists, victim: boolean): string {
  const codes = lists.rules.ageCodes.codes
    .filter((c) => victim || !lists.rules.victimOnlyAgeCodes.includes(c.code))
    .map((c) => `${c.code} = ${c.meaning}`)
    .join(', ');
  return `Years (34), a range (2530), or ${codes}. With a linked name, a blank age takes its age on the incident date.`;
}

/** The section's state in a few words, never in colour alone. */
export function checkSummary(nibrs: IncidentNibrs): string {
  if (nibrs.offenses.length === 0) return 'No Group A offense';
  return foundSummary(nibrs) ?? 'Passes the NIBRS check';
}

/** The report has something to check: a Group A offense, or a Texas Segment 9 line, which is reported without one. */
export const isChecked = (nibrs: IncidentNibrs) =>
  nibrs.offenses.length > 0 || (nibrs.texas?.sexualAssault.length ?? 0) > 0;

/**
 * How much the check found, errors before warnings; undefined for nothing. It can find something with no Group A offense
 * too: a standalone Texas Segment 9 is checked without one, and `checkSummary` does not say so.
 */
export function foundSummary(nibrs: IncidentNibrs): string | undefined {
  const errors = nibrs.errorCount ?? 0;
  const warnings = nibrs.warningCount ?? 0;
  if (errors > 0) return `${errors} to fix`;
  if (warnings > 0) return `${warnings} to check`;
  return undefined;
}

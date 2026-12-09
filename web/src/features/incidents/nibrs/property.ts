// What the NIBRS section shows of the property (roadmap 1.10N, D7 to D10 and D15), read from the server's view and code
// lists only: which offenses take an answer and which answers their DE 7 allows (NibrsOffenseFieldsDto.usesProperty,
// propertyLossAnswers), the derived None, the items on the report, and the drug types to choose from. No NIBRS rule is
// decided here; what is missing or wrong is the check's findings.
import type { IncidentNibrs, NibrsCodeLists, NibrsDrugPriority, NibrsOffense, NibrsPropertyDescription } from './api';
import { meaningOf, type Option } from './forms';

/** DE 14 1 = None and 8 = Unknown: the officer's answers, and the segments that report no item. */
const answerLossTypes = ['1', '8'];

/** Whether the offense's code uses property (error 074's list), so it takes "Property involved". */
export const usesProperty = (lists: NibrsCodeLists, code: string) =>
  lists.offenses.find((f) => f.code === code)?.usesProperty === true;

/** An offense of the incident uses property: the Property panel shows even when nothing is reported, or withheld. */
export const expectsProperty = (nibrs: IncidentNibrs, lists: NibrsCodeLists) =>
  nibrs.offenses.some((o) => usesProperty(lists, o.offenseCode));

/** The report items (by their number) the incident's segments report, other than None and Unknown; empty when withheld. */
export function reportedItems(nibrs: IncidentNibrs): number[] {
  const items = new Set<number>();
  for (const s of nibrs.property?.segments ?? [])
    if (!answerLossTypes.includes(s.lossType))
      for (const d of s.descriptions) for (const n of d.itemNumbers) items.add(n);
  return [...items].sort((a, b) => a - b);
}

/** "item 3", "items 1 and 2", "items 1, 2 and 4". */
export function itemsText(numbers: readonly number[]): string {
  if (numbers.length === 1) return `item ${numbers[0]}`;
  return `items ${numbers.slice(0, -1).join(', ')} and ${numbers[numbers.length - 1]}`;
}

/** A DE 14 value's meaning ("None"), from the code lists. */
export const lossMeaning = (lists: NibrsCodeLists, code: string) =>
  lists.property ? meaningOf(lists.property.lossType, code) : code;

/**
 * What "Property involved" says of an offense that uses property: the officer's answer; the None reported without being
 * asked (D9); withheld without property.read (D15), never "not answered"; the items on the report; or not answered.
 */
export function propertyInvolvedText(offense: NibrsOffense, nibrs: IncidentNibrs, lists: NibrsCodeLists): string {
  if (offense.propertyLoss) return lossMeaning(lists, offense.propertyLoss);
  if (offense.propertyLossDerived)
    return `${lossMeaning(lists, offense.propertyLossDerived)} (derived: every offense that uses property was attempted)`;
  if (!nibrs.property || nibrs.property.withheld) return 'Withheld';
  const items = reportedItems(nibrs);
  if (items.length > 0) return `The property on the report: ${itemsText(items)} (see Property)`;
  return 'Not answered';
}

/**
 * The answers the offense may be given, as options: those its saved DE 7 allows (a blank DE 7 allows what A allows), and
 * a stored answer it no longer allows, marked so, so it can be cleared. "Not answered" first. Empty when the offense takes
 * no answer at all.
 */
export function propertyAnswerOptions(offense: NibrsOffense, lists: NibrsCodeLists): Option[] {
  const fields = lists.offenses.find((f) => f.code === offense.offenseCode);
  if (!fields?.usesProperty || !lists.property) return [];
  const de7 = offense.details.attemptedCompleted || 'A';
  const allowed = fields.propertyLossAnswers?.find((a) => a.attemptedCompleted === de7)?.codes ?? [];
  const stored = offense.propertyLoss ?? null;
  if (allowed.length === 0 && !stored) return [];
  const options: Option[] = [{ id: '', label: 'Not answered' }];
  for (const c of lists.property.lossType.codes)
    if (allowed.includes(c.code)) options.push({ id: c.code, label: c.meaning });
    else if (c.code === stored)
      options.push({ id: c.code, label: `${c.meaning} (not allowed for this offense now: clear it)` });
  return options;
}

/** The offense whose None answer takes the drug types not seized (35A), answered None. */
export const takesDrugsNotSeized = (offense: NibrsOffense, lists: NibrsCodeLists) =>
  lists.property !== undefined &&
  offense.offenseCode === lists.property.drugsNotSeizedOffense &&
  offense.propertyLoss === '1';

/** A DE 20 value as "A = Crack Cocaine", as the view labels its drug entries. */
export const drugLabel = (lists: NibrsCodeLists, code: string) =>
  lists.property ? `${code} = ${meaningOf(lists.property.drugType, code)}` : code;

/** A description's DE 16: "$1,500", "$0 (fixed by the FBI)" where D3 fixes it, or "no value" for a blank one. */
export function valueText(d: NibrsPropertyDescription): string {
  if (d.value == null) return 'no value';
  const text = `$${d.value.toLocaleString('en-US')}`;
  return d.valueFixed ? `${text} (fixed by the FBI)` : text;
}

/** A drug entry: "E = Marijuana, 2.125 Pound", or the drug type alone (X, or a drug type not seized). */
export const drugText = (d: { drugTypeLabel: string; quantity?: number | null; measurementLabel?: string | null }) =>
  d.quantity != null
    ? `${d.drugTypeLabel}, ${Number(d.quantity.toFixed(3))} ${measurementMeaning(d.measurementLabel)}`
    : d.drugTypeLabel;

/** "LB = Pound" to "Pound": the view's measurement label is "code = meaning". */
const measurementMeaning = (label: string | null | undefined) => (label ? label.replace(/^[A-Z]{2} = /, '') : '');

/**
 * The drug types the incident's choice may name (D7): those seized, then a stored choice no longer among them, as
 * options; only codes the choice ranks (`drugPriorityCodes`).
 */
export function drugChoiceOptions(priority: NibrsDrugPriority, lists: NibrsCodeLists): Option[] {
  const ranked = lists.property?.drugPriorityCodes;
  const codes = [...new Set([...priority.seizedEntries.map((e) => e.drugType), ...priority.incidentChoice])].filter(
    (c) => !ranked || ranked.includes(c),
  );
  return codes.map((c) => ({ id: c, label: drugLabel(lists, c) }));
}

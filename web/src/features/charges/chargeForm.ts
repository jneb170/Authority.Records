// The Charges screen's rules that need no server (classic retirement B5b, as the classic Charges page had them): which
// levels a row may carry, which rows follow another state's law, how a row's statute and source read, and the editor's
// own checks before it sends. The server stays the authority: it refuses a level its state does not use, a NIBRS code that
// is not one and the rest, and the screen shows those refusals on their fields.
import type { Charge, ChargeBody, ChargeStates, OffenseLevel } from './api';

export const offenseNameMax = 200;

/** The editor's fields as typed: text throughout, the level as its key ('' for none chosen). */
export interface ChargeFields {
  offenseName: string;
  ucrCode: string;
  level: string;
  statuteCode: string;
  statuteCitation: string;
  dpsOffenseCode: string;
  ucrCategory: string;
  nibrsGroup: string;
  crimeAgainst: string;
  isCitationEligible: boolean;
  isActive: boolean;
}

export type ChargeFieldErrors = Partial<Record<'offenseName' | 'level', string>>;

/**
 * The levels a row of `state` may carry, with their labels, in the catalog's order. A state the server does not list (a
 * row stored with no state, or the agency's state unread) offers every level, as the classic page did: the server still
 * refuses a Texas level for another state.
 */
export function levelsFor(states: ChargeStates, state: string): { id: string; label: string }[] {
  const allowed = states.states.find((s) => s.code === state)?.levels;
  return states.levels
    .filter((l) => !allowed || allowed.includes(l.level))
    .map((l) => ({ id: String(l.level), label: l.label }));
}

/** The name of a state by its code, or the code when it names none. */
export const stateName = (states: ChargeStates, code: string) =>
  states.states.find((s) => s.code === code)?.name ?? code;

/** A row of another state's law than the agency's; nothing is, when the agency's state is unknown. */
export const isOtherState = (states: ChargeStates, charge: Charge) =>
  states.state.length > 0 && charge.state !== states.state;

/** The states, other than the agency's, whose rows the list holds, by code. */
export const otherStates = (states: ChargeStates, charges: Charge[]) =>
  [...new Set(charges.filter((c) => isOtherState(states, c)).map((c) => c.state))].sort();

/** DPS codes show for a Texas agency, and wherever the list already holds one (an agency that changed state). */
export const showDpsColumn = (states: ChargeStates, charges: Charge[]) =>
  states.hasDpsOffenseCodeList || charges.some((c) => c.dpsOffenseCode);

/** The code and section as the catalog stores them ("PC 30.02(c)(2)", "X CLASS C" kept), or undefined for neither. */
export function statuteAsStored(charge: Pick<Charge, 'statuteCode' | 'statuteCitation'>): string | undefined {
  const text = `${charge.statuteCode ?? ''} ${charge.statuteCitation ?? ''}`.trim();
  return text || undefined;
}

/** A row no longer offered: switched off, or closed by a later DPS list. */
export const isRetired = (charge: Charge) => !charge.isActive || Boolean(charge.effectiveTo);

/** Where the row comes from: the agency, or the DPS list's version and dates. */
export function sourceOf(charge: Charge): string {
  if (charge.isAgencyDefined) return 'Agency';
  const from = charge.effectiveFrom ? `, from ${charge.effectiveFrom}` : '';
  const to = charge.effectiveTo ? ` to ${charge.effectiveTo}` : '';
  return `DPS v${charge.dpsListVersion ?? '?'}${from}${to}`;
}

/** A new row's fields: active, no level chosen. */
export const emptyFields = (): ChargeFields => ({
  offenseName: '',
  ucrCode: '',
  level: '',
  statuteCode: '',
  statuteCitation: '',
  dpsOffenseCode: '',
  ucrCategory: '',
  nibrsGroup: '',
  crimeAgainst: '',
  isCitationEligible: false,
  isActive: true,
});

/**
 * A row's fields for its editor. The level is the row's, or for a row stored before levels were recorded the one its old
 * text reads as (the server's offenseLevel already is); a level its state does not use is cleared, so the administrator
 * chooses again, as the classic page did.
 */
export function fieldsOf(states: ChargeStates, charge: Charge): ChargeFields {
  const level = charge.offenseLevel ?? legacyLevel(states, charge);
  const allowed = levelsFor(states, charge.state);
  return {
    offenseName: charge.offenseName,
    ucrCode: charge.ucrCode,
    level: level !== undefined && allowed.some((l) => l.id === String(level)) ? String(level) : '',
    statuteCode: charge.statuteCode ?? '',
    statuteCitation: charge.statuteCitation ?? '',
    dpsOffenseCode: charge.dpsOffenseCode ?? '',
    ucrCategory: charge.ucrCategory,
    nibrsGroup: charge.nibrsGroup,
    crimeAgainst: charge.crimeAgainst,
    isCitationEligible: charge.isCitationEligible,
    isActive: charge.isActive,
  };
}

/**
 * The level a row stored with only the old free text (ChargeLevel, StateClass) reads as, as the server reads it
 * (OffenseLevels.FromLegacy): a felony of unstated degree, or a misdemeanor of class A, B, C or unstated, found by its DPS
 * level code. Undefined when it cannot tell.
 */
function legacyLevel(states: ChargeStates, charge: Charge): OffenseLevel | undefined {
  const level = charge.chargeLevel?.trim().toLowerCase();
  const cls = charge.stateClass?.trim().toLowerCase() ?? '';
  const byCode = (code: string) => states.levels.find((l) => l.code === code)?.level;
  if (level === 'felony') return byCode('F*');
  if (level !== 'misdemeanor') return undefined;
  if (cls === '') return byCode('M*');
  const match = /^class ([abc])$/.exec(cls);
  return match?.[1] ? byCode(`M${match[1].toUpperCase()}`) : undefined;
}

/** The editor's own checks: a name, within its length, and a level. */
export function checkCharge(fields: ChargeFields): ChargeFieldErrors {
  const errors: ChargeFieldErrors = {};
  if (!fields.offenseName.trim()) errors.offenseName = 'Enter the offense name.';
  else if (fields.offenseName.trim().length > offenseNameMax)
    errors.offenseName = `Keep the offense name to ${offenseNameMax} characters.`;
  if (!fields.level) errors.level = 'Choose the level / degree.';
  return errors;
}

/**
 * What Add and Save send: every field, as the classic page's Save did (a field left empty is cleared; the four NIBRS fields
 * are sent blank, never left out). Only for fields that passed checkCharge.
 */
export function bodyOf(fields: ChargeFields): ChargeBody & { isActive: boolean } {
  const optional = (value: string) => value.trim() || null;
  return {
    offenseName: fields.offenseName.trim(),
    ucrCode: fields.ucrCode.trim(),
    ucrCategory: fields.ucrCategory.trim(),
    nibrsGroup: fields.nibrsGroup.trim(),
    crimeAgainst: fields.crimeAgainst.trim(),
    offenseLevel: Number(fields.level),
    isCitationEligible: fields.isCitationEligible,
    isActive: fields.isActive,
    statuteCode: optional(fields.statuteCode),
    statuteCitation: optional(fields.statuteCitation),
    dpsOffenseCode: optional(fields.dpsOffenseCode),
  };
}

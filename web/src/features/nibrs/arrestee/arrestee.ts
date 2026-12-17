// An arrest's or a citation's NIBRS arrestee report (roadmap 1.2; classic retirement B6, the React citation; B11 the
// arrest), as the classic ArrestNibrsSection showed and edited it: how the apprehension is reported, DE 41 to 52 with the
// record's suggestions for blank fields, its other records, the linked incidents it is reported on, and the check's
// findings. Everything said here is the server's (GET /citations/{id}/nibrs) over the server's lists (GET
// /citations/nibrs/code-lists): no NIBRS rule is held here, and what is missing or wrong is the check's to say.
import type { components } from '../../../api/schema.gen';

export type ArresteeReport = components['schemas']['NibrsArrestReportDto'];
export type ArresteeDetails = components['schemas']['NibrsArresteeDetails'];
export type ArresteeSuggestions = components['schemas']['NibrsArresteeSource'];
export type ArresteeCodeLists = components['schemas']['NibrsArresteeCodeListsDto'];
export type ArresteeCodeList = components['schemas']['NibrsCodeListDto'];
export type ArresteeRecord = components['schemas']['NibrsArrestRecordDto'];
export type ArresteeKind = 'Arrest' | 'Citation';

/** The record's name in a sentence: "arrest" or "citation". */
export const recordNoun = (kind: ArresteeKind) => (kind === 'Arrest' ? 'arrest' : 'citation');

/** The noun for the record that holds the report the status is about (the apprehension's, not always the one shown). */
export const statusNoun = (sourceKind: string, fallback: 'arrest' | 'citation') =>
  sourceKind === 'Arrest' ? 'arrest' : sourceKind === 'Citation' ? 'citation' : fallback;

/** How the record is reported now (the server's `reportKind`), in a sentence, as the classic section words it. */
export function reportKindText(report: ArresteeReport, kind: ArresteeKind): string {
  switch (report.reportKind) {
    case 'Arrestee':
      return report.incidents.length > 0
        ? 'Reported as the arrestee of the linked incidents marked below.'
        : 'Reported as the arrestee of its linked incidents.';
    case 'GroupB':
      return 'Reported as a Group B Arrest Report of its own.';
    case 'WaitingForIncident':
      return 'The arrest offense is a Group A offense: this is reported as an arrestee once a linked incident reports a Group A offense.';
    case 'NotReportedYet': {
      const once =
        report.onceReportedKind === 'Arrestee'
          ? ', as the arrestee of its linked incidents.'
          : report.onceReportedKind === 'GroupB'
            ? ', as a Group B Arrest Report.'
            : '.';
      return `Not reported yet: the ${recordNoun(kind)} is reported once it is ${kind === 'Arrest' ? 'opened' : 'issued'}${once}`;
    }
    default: {
      const reason = report.notReportedReason?.trim().replace(/\.+$/, '');
      return `Not reported to NIBRS${reason ? `: ${reason}.` : '.'}`;
    }
  }
}

/** A value's meaning in its list, or undefined when the list does not hold it. */
export const meaningIn = (list: ArresteeCodeList, code: string | null | undefined) =>
  code ? list.codes.find((c) => c.code === code)?.meaning : undefined;

/** "S = Summoned/Cited", the value as stored; else the suggestion a blank takes on save; else a dash. */
export function codeText(list: ArresteeCodeList, code: string | null | undefined, suggested?: string | null): string {
  const meaning = meaningIn(list, code);
  if (meaning) return `${code} = ${meaning}`;
  if (code) return code;
  const hint = meaningIn(list, suggested);
  return hint ? `— (suggested: ${suggested} = ${hint})` : '—';
}

/** An offense by its code: "13B Simple Assault", or the code alone when the list does not hold it. */
export const offenseName = (lists: ArresteeCodeLists, code: string) => {
  const o = lists.arrestOffenses.find((x) => x.code === code);
  return o ? `${o.code} ${o.name}` : code;
};

/** DE 45 as stored, else the suggestion from the charges, else a dash. */
export function offenseText(lists: ArresteeCodeLists, code: string | null | undefined, suggested?: string | null) {
  if (code) return offenseName(lists, code);
  return suggested ? `— (suggested from the charges: ${offenseName(lists, suggested)})` : '—';
}

/** DE 46 in words: "Handgun (automatic), Lethal Cutting Instrument", or a dash. */
export function armedWithText(lists: ArresteeCodeLists, details: ArresteeDetails): string {
  const weapons = details.armedWith ?? [];
  if (weapons.length === 0) return '—';
  return weapons
    .map((w) => `${meaningIn(lists.armedWith, w.code) ?? w.code}${w.automatic ? ' (automatic)' : ''}`)
    .join(', ');
}

/** DE 47 to 50 as stored; when every one is blank, the record's suggestion for them; else a dash. */
export function personText(lists: ArresteeCodeLists, details: ArresteeDetails, suggestions: ArresteeSuggestions) {
  const parts = (p: { age?: string | null; sex?: string | null; race?: string | null; ethnicity?: string | null }) =>
    [
      p.age ? `age ${p.age}` : undefined,
      meaningIn(lists.sex, p.sex)?.toLowerCase(),
      meaningIn(lists.race, p.race),
      meaningIn(lists.ethnicity, p.ethnicity),
    ].filter((x): x is string => Boolean(x));
  const stored = parts(details);
  if (stored.length > 0) return stored.join(' · ');
  const suggested = parts(suggestions);
  return suggested.length === 0 ? '—' : `— (suggested: ${suggested.join(' · ')})`;
}

/** The form's values: text, a blank being "take the suggestion" (or nothing) on save. */
export interface ArresteeForm {
  typeOfArrest: string;
  arrestOffenseCode: string;
  armed: [ArmedSlot, ArmedSlot];
  age: string;
  sex: string;
  race: string;
  ethnicity: string;
  residentStatus: string;
  juvenileDisposition: string;
}

export interface ArmedSlot {
  code: string;
  automatic: boolean;
}

export function arresteeFormFrom(d: ArresteeDetails): ArresteeForm {
  const weapons = d.armedWith ?? [];
  const slot = (i: number): ArmedSlot => ({ code: weapons[i]?.code ?? '', automatic: weapons[i]?.automatic ?? false });
  return {
    typeOfArrest: d.typeOfArrest ?? '',
    arrestOffenseCode: d.arrestOffenseCode ?? '',
    armed: [slot(0), slot(1)],
    age: d.age ?? '',
    sex: d.sex ?? '',
    race: d.race ?? '',
    ethnicity: d.ethnicity ?? '',
    residentStatus: d.residentStatus ?? '',
    juvenileDisposition: d.juvenileDisposition ?? '',
  };
}

/**
 * Whether the second weapon is offered: once the first is chosen and is not one that stands alone (01 = Unarmed, errors
 * 607 and 707), up to the list's maximum. A second already stored stays shown, for the user to change.
 */
export const offersSecondWeapon = (lists: ArresteeCodeLists, form: ArresteeForm) =>
  lists.armedWith.maxValues > 1 &&
  (form.armed[1].code !== '' ||
    (form.armed[0].code !== '' && !lists.armedWith.standAlone.includes(form.armed[0].code)));

/**
 * The PUT body. Blanks go as null, which the server fills from the record's suggestions. A citation's DE 43 is always S,
 * set by the server, so it is never sent. A weapon is marked automatic only where the list allows it (the firearms).
 */
export function toArresteeDetails(form: ArresteeForm, kind: ArresteeKind, lists: ArresteeCodeLists): ArresteeDetails {
  const blank = (v: string) => (v.trim() ? v.trim() : null);
  return {
    typeOfArrest: kind === 'Arrest' ? blank(form.typeOfArrest) : null,
    arrestOffenseCode: blank(form.arrestOffenseCode),
    armedWith: form.armed
      .filter((w) => w.code !== '')
      .map((w) => ({ code: w.code, automatic: w.automatic && lists.automaticWeapons.includes(w.code) })),
    age: blank(form.age),
    sex: blank(form.sex),
    race: blank(form.race),
    ethnicity: blank(form.ethnicity),
    residentStatus: blank(form.residentStatus),
    juvenileDisposition: blank(form.juvenileDisposition),
  } as ArresteeDetails;
}

/** Whether what is typed differs from the values the form opened on. */
export const formChanged = (form: ArresteeForm, opened: ArresteeForm) =>
  JSON.stringify(form) !== JSON.stringify(opened);

/**
 * The offenses DE 45 offers, those the record's charges suggest first: the current value always stays offered, also one
 * the list no longer holds.
 */
export function offenseOptions(
  lists: ArresteeCodeLists,
  candidates: readonly string[],
  current: string,
  suggested?: string | null,
) {
  const blank = suggested ? `Not set (suggested: ${offenseName(lists, suggested)})` : 'Not set';
  const options = [{ id: '', label: blank }];
  for (const code of candidates) options.push({ id: code, label: `${offenseName(lists, code)} (from the charges)` });
  for (const o of lists.arrestOffenses)
    if (!candidates.includes(o.code)) options.push({ id: o.code, label: `${o.code} ${o.name} (${o.group})` });
  if (current && !options.some((o) => o.id === current)) options.push({ id: current, label: current });
  return options;
}

/** A list's values as options, "Not set" first, saying the suggestion a blank takes when there is one. */
export function codeOptions(list: ArresteeCodeList, current: string, suggested?: string | null) {
  const hint = meaningIn(list, suggested);
  const options = [{ id: '', label: hint ? `Not set (suggested: ${hint})` : 'Not set' }];
  for (const c of list.codes) options.push({ id: c.code, label: c.meaning });
  if (current && !list.codes.some((c) => c.code === current)) options.push({ id: current, label: current });
  return options;
}

/** The hint under the age field, from the server's list of the codes an arrestee's age may take. */
export const ageHint = (lists: ArresteeCodeLists) =>
  `Years (34), a range (2530), or ${lists.ageCodes.codes.map((c) => `${c.code} = ${c.meaning}`).join(', ')}.`;

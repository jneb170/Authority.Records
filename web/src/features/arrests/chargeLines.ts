// The charges of an arrest as the screen holds them while they are edited: the whole list, in the arrest's own order, with
// each line's counts, offense date and family violence answer as typed (Documents/specs/arrest-to-court.md, D2 and D3). A
// save sends the whole list (UpdateArrestRequest.charges), or null when nothing changed. The same charge may stand on two
// lines, so a line is known by its own key, never by its charge.
import type { components } from '../../api/schema.gen';
import type { Charge } from '../../api/lookups';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { yesNoText, yesNoValue } from '../../components/ChoiceField';
import type { RecordCharge } from './api';

export type ArrestChargeInput = components['schemas']['ArrestChargeInput'];

/** ArrestChargeLink.MaxCounts. */
export const maxCounts = 99;

export interface ChargeLine {
  /** The saved line's id, or a made-up one for a line not saved yet. */
  key: string;
  /** The arrest's own line, which a save names; null for a line not saved yet. */
  lineId: string | null;
  charge: Pick<Charge, 'offenseName' | 'isActive' | 'isCitationEligible'> & {
    id: string;
    levelLabel?: string | null | undefined;
    statuteCitation?: string | null | undefined;
    statuteLabel?: string | null | undefined;
    dpsOffenseCode?: string | null | undefined;
    nibrsLabel?: string | null | undefined;
  };
  linkedAtUtc?: string | undefined;
  /** As typed. */
  counts: string;
  /** yyyy-mm-dd; '' when it is not known, or is the arrest's own date. */
  offenseDate: string;
  /** 'yes', 'no', or '' while not answered. */
  familyViolence: string;
  /** A saved line to be taken off: it stays on screen, struck through, until the save. */
  removed?: boolean;
}

/** The lines on screen, and the saved ones they were changed from. */
export interface StagedCharges {
  base: ChargeLine[];
  lines: ChargeLine[];
}

export const fromRead = (charges: readonly RecordCharge[]): ChargeLine[] =>
  charges.map((c, i) => ({
    key: c.arrestLine?.lineId ?? `${c.chargeId}-${i}`,
    lineId: c.arrestLine?.lineId ?? null,
    charge: { ...c, id: c.chargeId },
    linkedAtUtc: c.linkedAtUtc,
    counts: String(c.arrestLine?.counts ?? 1),
    offenseDate: c.arrestLine?.offenseDate ?? '',
    familyViolence: yesNoText(c.arrestLine?.familyViolence),
  }));

let made = 0;
const newLine = (charge: ChargeLine['charge'], offenseDate: string): ChargeLine => ({
  key: `new-${++made}`,
  lineId: null,
  charge,
  counts: '1',
  offenseDate,
  familyViolence: '',
});

const kept = (lines: readonly ChargeLine[]) => lines.filter((l) => !l.removed);

/** The place a line will have on the arrest, from 1; undefined for one being taken off. */
export const placeOf = (lines: readonly ChargeLine[], key: string) => {
  const at = kept(lines).findIndex((l) => l.key === key);
  return at < 0 ? undefined : at + 1;
};

/**
 * Adds a charge at the end. A line being taken off that says the same (charge and offense date) stays instead; a charge
 * already on the arrest with that offense date is not added again: it takes more counts, or another date.
 */
export function addCharge(
  lines: ChargeLine[],
  charge: ChargeLine['charge'],
  offenseDate: string,
): { lines: ChargeLine[]; key: string; did: 'added' | 'kept' | 'already' } {
  const same = lines.filter((l) => l.charge.id === charge.id && l.offenseDate === offenseDate);
  const there = same.find((l) => !l.removed);
  if (there) return { lines, key: there.key, did: 'already' };
  const back = same[0];
  if (back) return { lines: undoRemove(lines, back.key), key: back.key, did: 'kept' };
  const line = newLine(charge, offenseDate);
  return { lines: [...lines, line], key: line.key, did: 'added' };
}

/** The same charge on a line of its own, right after it, for an offense on another date. */
export function addAgain(lines: ChargeLine[], key: string): { lines: ChargeLine[]; key: string } {
  const at = lines.findIndex((l) => l.key === key);
  const from = lines[at];
  if (!from) return { lines, key };
  const line = newLine(from.charge, '');
  return { lines: [...lines.slice(0, at + 1), line, ...lines.slice(at + 1)], key: line.key };
}

/** Takes a line off: a saved one stays on screen, marked, until the save; one not saved yet just goes. */
export const removeLine = (lines: ChargeLine[], key: string): ChargeLine[] =>
  lines.flatMap((l) => (l.key !== key ? [l] : l.lineId ? [{ ...l, removed: true }] : []));

export const undoRemove = (lines: ChargeLine[], key: string): ChargeLine[] =>
  lines.map((l) => (l.key === key ? { ...l, removed: false } : l));

export const changeLine = (
  lines: ChargeLine[],
  key: string,
  change: Partial<Pick<ChargeLine, 'counts' | 'offenseDate' | 'familyViolence'>>,
): ChargeLine[] => lines.map((l) => (l.key === key ? { ...l, ...change } : l));

/** Moves a line one place up (-1) or down (1) among the lines that stay. */
export function moveLine(lines: ChargeLine[], key: string, by: -1 | 1): ChargeLine[] {
  const from = lines.findIndex((l) => l.key === key);
  let to = from + by;
  while (lines[to]?.removed) to += by;
  const line = lines[from];
  if (!line || to < 0 || to >= lines.length) return lines;
  const rest = lines.filter((l) => l !== line);
  return [...rest.slice(0, to), line, ...rest.slice(to)];
}

const said = (lines: readonly ChargeLine[]) =>
  JSON.stringify(kept(lines).map((l) => [l.key, l.counts.trim(), l.offenseDate, l.familyViolence]));

/** Whether two lists would save the same charges, in the same order, with the same answers. */
export const sameLines = (a: readonly ChargeLine[], b: readonly ChargeLine[]) => said(a) === said(b);

/** The whole list as a save sends it, without the lines taken off. */
export const toChargeInputs = (lines: readonly ChargeLine[]): ArrestChargeInput[] =>
  kept(lines).map((l) => ({
    chargeId: l.charge.id,
    lineId: l.lineId,
    counts: Number(l.counts),
    offenseDate: l.offenseDate || null,
    familyViolence: yesNoValue(l.familyViolence),
  }));

export type LineField = 'counts' | 'offenseDate' | 'charge';

export interface LineError {
  key: string;
  field: LineField;
  message: string;
}

/** A field of a line, as the form's fields are named (its id, and its entry in the error summary). */
export const lineFieldName = (key: string, field: LineField) => `charges.${key}.${field}`;

/** What the server would refuse (ArrestChargeInputRules), said on the line before anything is sent. */
export function lineErrors(lines: readonly ChargeLine[], arrestedOn: string | undefined): LineError[] {
  const errors: LineError[] = [];
  const seen = new Set<string>();
  for (const l of kept(lines)) {
    const counts = l.counts.trim();
    if (!/^\d{1,2}$/.test(counts) || Number(counts) < 1)
      errors.push({ key: l.key, field: 'counts', message: `Enter from 1 to ${maxCounts} counts.` });
    if (l.offenseDate && arrestedOn && l.offenseDate > arrestedOn)
      errors.push({
        key: l.key,
        field: 'offenseDate',
        message: 'The offense date cannot be after the date of the arrest.',
      });
    const says = [l.charge.id, l.offenseDate, l.familyViolence].join();
    if (seen.has(says))
      errors.push({
        key: l.key,
        field: 'offenseDate',
        message:
          'This charge is already on the arrest with the same offense date. Give it more counts, or a different offense date.',
      });
    seen.add(says);
  }
  return errors;
}

const serverFields: Record<string, LineField> = { counts: 'counts', offensedate: 'offenseDate' };

/**
 * A refused save's errors about the lines (`Charges[2].OffenseDate`), each on the line that was sent in that place, and
 * the refusal without them, for the rest of the form.
 */
export function takeLineErrors(problem: unknown, sent: readonly ChargeLine[]): { errors: LineError[]; rest: unknown } {
  if (!(problem instanceof ApiProblem) || problem.code !== ProblemCodes.validation)
    return { errors: [], rest: problem };
  const lines = kept(sent);
  const errors: LineError[] = [];
  const others: Record<string, string[]> = {};
  for (const [name, messages] of Object.entries(problem.problem.errors ?? {})) {
    const at = /(?:^|\.)charges\[(\d+)\](?:\.(\w+))?$/i.exec(name);
    const line = at ? lines[Number(at[1])] : undefined;
    if (line)
      errors.push({
        key: line.key,
        field: serverFields[(at?.[2] ?? '').toLowerCase()] ?? 'charge',
        message: messages.join(' '),
      });
    else others[name] = messages;
  }
  if (errors.length === 0) return { errors, rest: problem };
  // Its detail says the same as the errors just placed: it is not repeated for a form with none of its own.
  return { errors, rest: new ApiProblem(problem.status, { ...problem.problem, detail: undefined, errors: others }) };
}

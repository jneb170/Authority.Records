// The report's offenses as charge links, staged on screen and sent with the save (chargeIdsToAdd and
// chargeIdsToRemove), as RecordChargesSection stages them. Pure, so it is tested without a screen.
import type { Charge, RecordCharge } from './api';
import type { ChargeChanges } from './incidentForm';

export interface OffenseRow {
  chargeId: string;
  offenseName: string;
  levelLabel: string | null | undefined;
  statuteCitation: string | null | undefined;
  /** Carried only by charges from a state's code list where the agency's state has one (StateProfile). */
  dpsOffenseCode: string | null | undefined;
  nibrsLabel: string | null | undefined;
  isActive: boolean;
  state: 'linked' | 'adding' | 'removing';
  /** Only for a charge from the catalogue search (the linked list carries no dates). */
  effectiveFrom?: string | null | undefined;
  effectiveTo?: string | null | undefined;
}

export interface StagedCharges {
  add: Charge[];
  remove: string[];
}

export const noStagedCharges: StagedCharges = { add: [], remove: [] };

export function offenseRows(linked: readonly RecordCharge[], staged: StagedCharges): OffenseRow[] {
  const rows: OffenseRow[] = linked.map((c) => ({
    chargeId: c.chargeId,
    offenseName: c.offenseName,
    levelLabel: c.levelLabel,
    statuteCitation: c.statuteCitation,
    dpsOffenseCode: c.dpsOffenseCode,
    nibrsLabel: c.nibrsLabel,
    isActive: c.isActive,
    state: staged.remove.includes(c.chargeId) ? 'removing' : 'linked',
  }));
  for (const c of staged.add)
    rows.push({
      chargeId: c.id,
      offenseName: c.offenseName,
      levelLabel: c.levelLabel,
      statuteCitation: c.statuteCitation,
      dpsOffenseCode: c.dpsOffenseCode,
      nibrsLabel: c.nibrsLabel,
      isActive: c.isActive,
      state: 'adding',
      effectiveFrom: c.effectiveFrom,
      effectiveTo: c.effectiveTo,
    });
  return rows;
}

/** Whether the charge is on the report or about to be (so it is not added twice). */
export const isOnReport = (chargeId: string, linked: readonly RecordCharge[], staged: StagedCharges) =>
  staged.add.some((c) => c.id === chargeId) ||
  (linked.some((c) => c.chargeId === chargeId) && !staged.remove.includes(chargeId));

/** Adds a charge; one staged for removal is simply kept instead. */
export function stageAdd(staged: StagedCharges, charge: Charge, linked: readonly RecordCharge[]): StagedCharges {
  if (staged.remove.includes(charge.id)) return { ...staged, remove: staged.remove.filter((id) => id !== charge.id) };
  if (isOnReport(charge.id, linked, staged)) return staged;
  return { ...staged, add: [...staged.add, charge] };
}

/** Removes a charge: a staged one is dropped, a linked one is staged for removal. */
export function stageRemove(staged: StagedCharges, chargeId: string): StagedCharges {
  if (staged.add.some((c) => c.id === chargeId)) return { ...staged, add: staged.add.filter((c) => c.id !== chargeId) };
  if (staged.remove.includes(chargeId)) return staged;
  return { ...staged, remove: [...staged.remove, chargeId] };
}

/** Undoes a staged removal. */
export const unstageRemove = (staged: StagedCharges, chargeId: string): StagedCharges => ({
  ...staged,
  remove: staged.remove.filter((id) => id !== chargeId),
});

export const toChargeChanges = (staged: StagedCharges): ChargeChanges => ({
  add: staged.add.map((c) => c.id),
  remove: staged.remove,
});

export const hasStagedCharges = (staged: StagedCharges) => staged.add.length > 0 || staged.remove.length > 0;

/**
 * Whether a charge from the catalogue was in effect on the date (yyyy-mm-dd, in the report's zone). The save does not
 * check effective dates (SaveIncidentPageHandler), so the screen warns; it never blocks. Unknown when either is missing.
 */
export function inEffectOn(
  row: Pick<OffenseRow, 'effectiveFrom' | 'effectiveTo'>,
  date: string | undefined,
): boolean | undefined {
  if (!date || (row.effectiveFrom === undefined && row.effectiveTo === undefined)) return undefined;
  if (row.effectiveFrom && date < row.effectiveFrom) return false;
  if (row.effectiveTo && date > row.effectiveTo) return false;
  return true;
}

/** The occurred-on field's date part: the charge search's effectiveOn. The field is already in the report's zone. */
export const occurredOnDate = (occurredOnLocal: string) =>
  /^\d{4}-\d{2}-\d{2}/.test(occurredOnLocal) ? occurredOnLocal.slice(0, 10) : undefined;

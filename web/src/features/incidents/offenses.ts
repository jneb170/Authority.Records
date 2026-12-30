// The report's offenses as charge links, staged on screen and sent with the save (chargeIdsToAdd and
// chargeIdsToRemove), as RecordChargesSection stages them. Pure, so it is tested without a screen.
import type { Charge, RecordCharge } from './api';
import type { ChargeChanges } from './incidentForm';

export interface OffenseRow {
  chargeId: string;
  offenseName: string;
  levelLabel: string | null | undefined;
  /** The server's statute label ("PC 30.02", or "no statute" for a generic charge), not the raw citation. */
  statuteCitation: string | null | undefined;
  /** Carried only by charges from a state's code list where the agency's state has one (StateProfile). */
  dpsOffenseCode: string | null | undefined;
  nibrsLabel: string | null | undefined;
  isActive: boolean;
  state: 'linked' | 'adding' | 'removing';
}

/** A charge about to be added, as far as a screen shows it: of the catalogue's search, or of a type's own list. */
export type StagedCharge = Pick<
  Charge,
  | 'id'
  | 'offenseName'
  | 'levelLabel'
  | 'statuteLabel'
  | 'statuteCitation'
  | 'dpsOffenseCode'
  | 'nibrsLabel'
  | 'isActive'
  | 'readableName'
  | 'nibrsCandidateCodes'
  | 'ucrCode'
>;

export interface StagedCharges {
  add: StagedCharge[];
  remove: string[];
}

export const noStagedCharges: StagedCharges = { add: [], remove: [] };

export function offenseRows(linked: readonly RecordCharge[], staged: StagedCharges): OffenseRow[] {
  const rows: OffenseRow[] = linked.map((c) => ({
    chargeId: c.chargeId,
    offenseName: c.offenseName,
    levelLabel: c.levelLabel,
    statuteCitation: c.statuteLabel || c.statuteCitation,
    dpsOffenseCode: c.dpsOffenseCode,
    nibrsLabel: c.nibrsLabel,
    isActive: c.isActive,
    state: staged.remove.includes(c.chargeId) ? 'removing' : 'linked',
  }));
  for (const c of staged.add) {
    // Saved, and read back before the staged ones are let go (or added by somebody else meanwhile): it is on the report once.
    if (linked.some((l) => l.chargeId === c.id)) continue;
    rows.push({
      chargeId: c.id,
      offenseName: c.offenseName,
      levelLabel: c.levelLabel,
      statuteCitation: c.statuteLabel || c.statuteCitation,
      dpsOffenseCode: c.dpsOffenseCode,
      nibrsLabel: c.nibrsLabel,
      isActive: c.isActive,
      state: 'adding',
    });
  }
  return rows;
}

/** Whether the charge is on the report or about to be (so it is not added twice). */
export const isOnReport = (chargeId: string, linked: readonly RecordCharge[], staged: StagedCharges) =>
  staged.add.some((c) => c.id === chargeId) ||
  (linked.some((c) => c.chargeId === chargeId) && !staged.remove.includes(chargeId));

/** Adds a charge; one staged for removal is simply kept instead. */
export function stageAdd(staged: StagedCharges, charge: StagedCharge, linked: readonly RecordCharge[]): StagedCharges {
  if (staged.remove.includes(charge.id)) return { ...staged, remove: staged.remove.filter((id) => id !== charge.id) };
  if (isOnReport(charge.id, linked, staged)) return staged;
  return { ...staged, add: [...staged.add, charge] };
}

/** Removes a charge: a staged one is dropped, a linked one is staged for removal; one that is both (somebody else added it) is both. */
export function stageRemove(
  staged: StagedCharges,
  chargeId: string,
  linked: readonly RecordCharge[] = [],
): StagedCharges {
  const isStaged = staged.add.some((c) => c.id === chargeId);
  const add = isStaged ? staged.add.filter((c) => c.id !== chargeId) : staged.add;
  if (isStaged && !linked.some((c) => c.chargeId === chargeId)) return { ...staged, add };
  return { add, remove: staged.remove.includes(chargeId) ? staged.remove : [...staged.remove, chargeId] };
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

/** The occurred-on field's date part: the charge search's effectiveOn. The field is already in the report's zone. */
export const occurredOnDate = (occurredOnLocal: string) =>
  /^\d{4}-\d{2}-\d{2}/.test(occurredOnLocal) ? occurredOnLocal.slice(0, 10) : undefined;

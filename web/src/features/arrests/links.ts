// What the user has staged to change in the arrest's links while editing: another arrestee, or the arrestee's details
// copied again from the name record, incidents to link or unlink, another primary incident, charges to add or remove. Nothing is sent until Save, which carries them in the
// one PUT (UpdateArrestRequest: nameId, primaryIncidentId, incidentIdsToAdd and -Remove, chargeIdsToAdd and -Remove),
// as the classic page does.
// Before the save they are reconciled with the newest read, so a link someone else added or removed meanwhile is
// neither added twice nor removed again (Documents/specs/web-arrests.md, "The save body").

import type { Charge } from '../../api/lookups';

/** An incident as the screen shows it while staged: enough to name it. */
export interface IncidentRef {
  id: string;
  recordNumber: number;
  incidentNum: string;
  /** The report waits for supervisor review (reviewStatus Pending): the server refuses to change its links. */
  awaitingReview?: boolean | undefined;
}

/** A charge from the catalogue search, staged to be added on save. */
export type StagedCharge = Charge;

export interface StagedLinks {
  /** Another arrestee, chosen in the name search. The server copies the snapshot from them on save. */
  arrestee?: { id: string; label: string } | undefined;
  /**
   * The arrestee's details copied again from the linked name record on save ("Copy from the name record", classic
   * retirement B11; the classic page's "Copy current Name"): `refreshAtTimeOfName`, with no snapshot sent.
   */
  refreshSnapshot?: boolean | undefined;
  /** Another primary incident (an id), or undefined when the primary is unchanged. */
  primaryIncidentId?: string | undefined;
  addIncidents: IncidentRef[];
  removeIncidentIds: string[];
  /** Charges chosen in the catalogue search, to link on save. */
  addCharges: StagedCharge[];
  removeChargeIds: string[];
}

export const noLinks: StagedLinks = { addIncidents: [], removeIncidentIds: [], addCharges: [], removeChargeIds: [] };

/**
 * Whether anything staged would still change the arrest. With the newest read (`latest`, and `linkedIds`, its linked
 * incidents), what someone else has already done meanwhile no longer counts: an add they linked, a remove they
 * unlinked, an arrestee or a primary they chose too. An unlink of the primary never counts: it is not sent.
 */
export function hasLinkChanges(
  s: StagedLinks,
  linkedIds?: readonly string[],
  latest?: { nameId: string | null; primaryIncidentId?: string | null | undefined },
  linkedChargeIds?: readonly string[],
): boolean {
  const chargeAdds = linkedChargeIds ? s.addCharges.filter((c) => !linkedChargeIds.includes(c.id)) : s.addCharges;
  const chargeRemoves = linkedChargeIds
    ? s.removeChargeIds.filter((id) => linkedChargeIds.includes(id))
    : s.removeChargeIds;
  if (chargeAdds.length > 0 || chargeRemoves.length > 0) return true;
  const adds = linkedIds ? s.addIncidents.filter((i) => !linkedIds.includes(i.id)) : s.addIncidents;
  // An unlink of the primary is never sent (reconcileLinks), so it changes nothing.
  const primaryId = s.primaryIncidentId ?? latest?.primaryIncidentId;
  const removes = s.removeIncidentIds.filter((id) => (!linkedIds || linkedIds.includes(id)) && id !== primaryId);
  const arrestee = s.arrestee !== undefined && s.arrestee.id !== latest?.nameId;
  const primary = s.primaryIncidentId !== undefined && s.primaryIncidentId !== latest?.primaryIncidentId;
  return arrestee || Boolean(s.refreshSnapshot) || primary || adds.length > 0 || removes.length > 0;
}

/** Stage an incident to link. Choosing one staged for removal undoes the removal instead. */
export function stageAdd(s: StagedLinks, incident: IncidentRef, linkedIds: readonly string[]): StagedLinks {
  if (s.removeIncidentIds.includes(incident.id))
    return { ...s, removeIncidentIds: s.removeIncidentIds.filter((id) => id !== incident.id) };
  if (linkedIds.includes(incident.id) || s.addIncidents.some((i) => i.id === incident.id)) return s;
  return { ...s, addIncidents: [...s.addIncidents, incident] };
}

/**
 * Stage an incident to unlink: a staged add is dropped, a linked one marked. The primary cannot be unlinked. A staged
 * add someone else linked meanwhile (`linkedIds`) is both: its row shows it as linked, so unlinking it must unlink it
 * (as `stageChargeRemove` does).
 */
export function stageRemove(s: StagedLinks, id: string, linkedIds: readonly string[] = []): StagedLinks {
  if (s.addIncidents.some((i) => i.id === id)) {
    const dropped = {
      ...s,
      addIncidents: s.addIncidents.filter((i) => i.id !== id),
      primaryIncidentId: s.primaryIncidentId === id ? undefined : s.primaryIncidentId,
    };
    return linkedIds.includes(id) && !s.removeIncidentIds.includes(id)
      ? { ...dropped, removeIncidentIds: [...s.removeIncidentIds, id] }
      : dropped;
  }
  if (s.removeIncidentIds.includes(id)) return s;
  return { ...s, removeIncidentIds: [...s.removeIncidentIds, id] };
}

export function undoRemove(s: StagedLinks, id: string): StagedLinks {
  return { ...s, removeIncidentIds: s.removeIncidentIds.filter((x) => x !== id) };
}

/** Make an incident (linked, or staged to link) the primary. It is linked too; the server links the primary anyway. */
export function stagePrimary(s: StagedLinks, id: string, storedPrimaryId: string | null | undefined): StagedLinks {
  return {
    ...s,
    primaryIncidentId: id === storedPrimaryId ? undefined : id,
    removeIncidentIds: s.removeIncidentIds.filter((x) => x !== id),
  };
}

export interface ReconciledLinks {
  nameId: string | null | undefined;
  /** Copy the arrestee's details again from the name record: never with another arrestee, whose details the server copies anyway. */
  refreshSnapshot: boolean;
  primaryIncidentId: string | null;
  incidentIdsToAdd: string[];
  incidentIdsToRemove: string[];
  /** As staged: the server treats an add already linked, or a remove no longer linked, as nothing to do. */
  chargeIdsToAdd: string[];
  chargeIdsToRemove: string[];
  /** Staged removals not sent: the incident is the primary (on the newest read, or as staged). */
  primaryConflicts: string[];
}

/**
 * The links part of the save, against the newest read: `latest` is the arrest as last read, `linkedIds` its linked
 * incidents as last read. An add already linked and a remove no longer linked are dropped. A remove of the primary is
 * never sent (the validator refuses it: "The primary incident cannot be removed") and is reported instead.
 */
export function reconcileLinks(
  s: StagedLinks,
  latest: { nameId: string | null; primaryIncidentId?: string | null | undefined },
  linkedIds: readonly string[],
): ReconciledLinks {
  const primaryIncidentId = s.primaryIncidentId ?? latest.primaryIncidentId ?? null;
  const primaryConflicts = s.removeIncidentIds.filter((id) => id === primaryIncidentId);
  return {
    nameId: s.arrestee?.id ?? latest.nameId,
    refreshSnapshot: Boolean(s.refreshSnapshot) && !s.arrestee,
    primaryIncidentId,
    incidentIdsToAdd: s.addIncidents.map((i) => i.id).filter((id) => !linkedIds.includes(id)),
    incidentIdsToRemove: s.removeIncidentIds.filter((id) => linkedIds.includes(id) && id !== primaryIncidentId),
    chargeIdsToAdd: s.addCharges.map((c) => c.id),
    chargeIdsToRemove: s.removeChargeIds,
    primaryConflicts,
  };
}

/** Whether a charge is on the arrest or about to be, so it is not added twice. */
export const chargeOnArrest = (chargeId: string, linkedChargeIds: readonly string[], s: StagedLinks) =>
  s.addCharges.some((c) => c.id === chargeId) ||
  (linkedChargeIds.includes(chargeId) && !s.removeChargeIds.includes(chargeId));

/** Stage a charge to add. Choosing one staged for removal keeps it instead; one already on the arrest is no change. */
export function stageChargeAdd(s: StagedLinks, charge: StagedCharge, linkedChargeIds: readonly string[]): StagedLinks {
  if (s.removeChargeIds.includes(charge.id)) {
    const kept = { ...s, removeChargeIds: s.removeChargeIds.filter((id) => id !== charge.id) };
    // Someone else unlinked it meanwhile: dropping the removal alone would leave it off the arrest, so it is added.
    return linkedChargeIds.includes(charge.id) ? kept : { ...kept, addCharges: [...kept.addCharges, charge] };
  }
  if (chargeOnArrest(charge.id, linkedChargeIds, s)) return s;
  return { ...s, addCharges: [...s.addCharges, charge] };
}

/**
 * Stage a charge to remove: a staged add is dropped, a linked one marked. A staged add someone else linked meanwhile
 * is both: the row shows it as linked, so removing it must unlink it.
 */
export function stageChargeRemove(
  s: StagedLinks,
  chargeId: string,
  linkedChargeIds: readonly string[] = [],
): StagedLinks {
  if (s.addCharges.some((c) => c.id === chargeId)) {
    const dropped = { ...s, addCharges: s.addCharges.filter((c) => c.id !== chargeId) };
    return linkedChargeIds.includes(chargeId) && !s.removeChargeIds.includes(chargeId)
      ? { ...dropped, removeChargeIds: [...s.removeChargeIds, chargeId] }
      : dropped;
  }
  if (s.removeChargeIds.includes(chargeId)) return s;
  return { ...s, removeChargeIds: [...s.removeChargeIds, chargeId] };
}

export const undoChargeRemove = (s: StagedLinks, chargeId: string): StagedLinks => ({
  ...s,
  removeChargeIds: s.removeChargeIds.filter((id) => id !== chargeId),
});

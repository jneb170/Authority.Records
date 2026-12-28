// What the user has staged to change in the arrest's links while editing: another arrestee, or the arrestee's details
// copied again from the name record, incidents to link or unlink, another primary incident, the charges. Nothing is sent
// until Save, which carries them in the one PUT (UpdateArrestRequest: nameId, primaryIncidentId, incidentIdsToAdd and
// -Remove, charges).
// Before the save the incidents are reconciled with the newest read, so a link someone else added or removed meanwhile is
// neither added twice nor removed again (Documents/specs/web-arrests.md, "The save body"). The charges go as the whole
// ordered list (chargeLines.ts), so a save over charges changed meanwhile is a version conflict, not a merge.

import { sameLines, toChargeInputs, type ArrestChargeInput, type ChargeLine, type StagedCharges } from './chargeLines';

/** An incident as the screen shows it while staged: enough to name it. */
export interface IncidentRef {
  id: string;
  recordNumber: number;
  incidentNum: string;
  /** The report waits for supervisor review (reviewStatus Pending): the server refuses to change its links. */
  awaitingReview?: boolean | undefined;
}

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
  /** The arrest's charges as changed on screen, or undefined while they are as last read. */
  charges?: StagedCharges | undefined;
}

export const noLinks: StagedLinks = { addIncidents: [], removeIncidentIds: [] };

/** Stages the charge lines, or nothing once they say what the saved ones say again. */
export const stageCharges = (s: StagedLinks, base: ChargeLine[], lines: ChargeLine[]): StagedLinks => ({
  ...s,
  charges: sameLines(base, lines) ? undefined : { base, lines },
});

/**
 * Whether anything staged would still change the arrest. With the newest read (`latest`, and `linkedIds`, its linked
 * incidents), what someone else has already done meanwhile no longer counts: an add they linked, a remove they
 * unlinked, an arrestee or a primary they chose too. An unlink of the primary never counts: it is not sent.
 */
export function hasLinkChanges(
  s: StagedLinks,
  linkedIds?: readonly string[],
  latest?: { nameId: string | null; primaryIncidentId?: string | null | undefined },
): boolean {
  if (s.charges) return true;
  const adds = linkedIds ? s.addIncidents.filter((i) => !linkedIds.includes(i.id)) : s.addIncidents;
  // An unlink of the primary is never sent (reconcileLinks), so it changes nothing.
  const primaryId = s.primaryIncidentId ?? latest?.primaryIncidentId;
  const removes = s.removeIncidentIds.filter((id) => (!linkedIds || linkedIds.includes(id)) && id !== primaryId);
  const arrestee = s.arrestee !== undefined && s.arrestee.id !== latest?.nameId;
  const primary = s.primaryIncidentId !== undefined && s.primaryIncidentId !== latest?.primaryIncidentId;
  return arrestee || Boolean(s.refreshSnapshot) || primary || adds.length > 0 || removes.length > 0;
}

/** The incidents staged on an arrest, or on a citation (citations/citationLinks.ts). */
type IncidentChanges = Pick<StagedLinks, 'addIncidents' | 'removeIncidentIds'>;

/** Stage an incident to link. Choosing one staged for removal undoes the removal instead. */
export function stageAdd<T extends IncidentChanges>(s: T, incident: IncidentRef, linkedIds: readonly string[]): T {
  if (s.removeIncidentIds.includes(incident.id))
    return { ...s, removeIncidentIds: s.removeIncidentIds.filter((id) => id !== incident.id) };
  if (linkedIds.includes(incident.id) || s.addIncidents.some((i) => i.id === incident.id)) return s;
  return { ...s, addIncidents: [...s.addIncidents, incident] };
}

/**
 * Stage an incident to unlink: a staged add is dropped, a linked one marked. The primary cannot be unlinked. A staged
 * add someone else linked meanwhile (`linkedIds`) is both: its row shows it as linked, so unlinking it must unlink it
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

export function undoRemove<T extends IncidentChanges>(s: T, id: string): T {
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
  /** The whole list as changed on screen; null leaves the arrest's charges as they are. */
  charges: ArrestChargeInput[] | null;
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
    charges: s.charges ? toChargeInputs(s.charges.lines) : null,
    primaryConflicts,
  };
}

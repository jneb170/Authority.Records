// What the user has staged to change in the citation's links while editing: incidents to link or unlink, charges to
// add or remove (Documents/specs/web-citations.md, "Staged incident and charge changes"). Nothing is sent until Save,
// which carries them in the one PUT (incidentIdsToAdd and -Remove, chargeIdsToAdd and -Remove). The staging of
// incidents is the arrest's (arrests/links.ts); an arrest's charges are a list with counts and dates (chargeLines.ts), a
// citation's are only linked or not.
// Before the save the staged changes are reconciled with the newest read of the links, so a link someone else added or
// removed meanwhile is neither added twice nor removed again.

import type { Charge } from '../../api/lookups';
import type { IncidentRef } from '../arrests/links';

export { stageAdd, undoRemove, type IncidentRef } from '../arrests/links';

/** A charge from the catalog search, staged to be added on save. */
export type StagedCharge = Charge;

export interface StagedCitationLinks {
  addIncidents: IncidentRef[];
  removeIncidentIds: string[];
  /** Charges chosen in the catalog search, to link on save. */
  addCharges: StagedCharge[];
  removeChargeIds: string[];
}

export const noCitationLinks: StagedCitationLinks = {
  addIncidents: [],
  removeIncidentIds: [],
  addCharges: [],
  removeChargeIds: [],
};

/** Whether a charge is on the citation or about to be, so it is not added twice. */
export const chargeOnCitation = (chargeId: string, linkedChargeIds: readonly string[], s: StagedCitationLinks) =>
  s.addCharges.some((c) => c.id === chargeId) ||
  (linkedChargeIds.includes(chargeId) && !s.removeChargeIds.includes(chargeId));

/** Stage a charge to add. Choosing one staged for removal keeps it instead; one already on the citation is no change. */
export function stageChargeAdd(
  s: StagedCitationLinks,
  charge: StagedCharge,
  linkedChargeIds: readonly string[],
): StagedCitationLinks {
  if (s.removeChargeIds.includes(charge.id)) {
    const kept = { ...s, removeChargeIds: s.removeChargeIds.filter((id) => id !== charge.id) };
    // Someone else unlinked it meanwhile: dropping the removal alone would leave it off the citation, so it is added.
    return linkedChargeIds.includes(charge.id) ? kept : { ...kept, addCharges: [...kept.addCharges, charge] };
  }
  if (chargeOnCitation(charge.id, linkedChargeIds, s)) return s;
  return { ...s, addCharges: [...s.addCharges, charge] };
}

/**
 * Stage a charge to remove: a staged add is dropped, a linked one marked. A staged add someone else linked meanwhile
 * is both: the row shows it as linked, so removing it must unlink it.
 */
export function stageChargeRemove(
  s: StagedCitationLinks,
  chargeId: string,
  linkedChargeIds: readonly string[] = [],
): StagedCitationLinks {
  if (s.addCharges.some((c) => c.id === chargeId)) {
    const dropped = { ...s, addCharges: s.addCharges.filter((c) => c.id !== chargeId) };
    return linkedChargeIds.includes(chargeId) && !s.removeChargeIds.includes(chargeId)
      ? { ...dropped, removeChargeIds: [...s.removeChargeIds, chargeId] }
      : dropped;
  }
  if (s.removeChargeIds.includes(chargeId)) return s;
  return { ...s, removeChargeIds: [...s.removeChargeIds, chargeId] };
}

export const undoChargeRemove = (s: StagedCitationLinks, chargeId: string): StagedCitationLinks => ({
  ...s,
  removeChargeIds: s.removeChargeIds.filter((id) => id !== chargeId),
});

/**
 * Stage an incident to unlink: a staged link is dropped, a linked one marked. A staged link someone else made
 * meanwhile is both: its row shows it as linked, so unlinking it must unlink it (as `stageChargeRemove` does).
 */
export function stageRemove(
  s: StagedCitationLinks,
  id: string,
  linkedIds: readonly string[] = [],
): StagedCitationLinks {
  const marked = s.removeIncidentIds.includes(id) ? s.removeIncidentIds : [...s.removeIncidentIds, id];
  if (s.addIncidents.some((i) => i.id === id)) {
    const dropped = { ...s, addIncidents: s.addIncidents.filter((i) => i.id !== id) };
    return linkedIds.includes(id) ? { ...dropped, removeIncidentIds: marked } : dropped;
  }
  return { ...s, removeIncidentIds: marked };
}

/** The four link lists of the save's body (UpdateCitationRequest). */
export interface CitationLinkChanges {
  incidentIdsToAdd: string[];
  incidentIdsToRemove: string[];
  chargeIdsToAdd: string[];
  chargeIdsToRemove: string[];
}

export const noLinkChanges: CitationLinkChanges = {
  incidentIdsToAdd: [],
  incidentIdsToRemove: [],
  chargeIdsToAdd: [],
  chargeIdsToRemove: [],
};

/**
 * The links part of the save, against the newest read of the linked incidents and charges (their ids). An add already
 * linked and a remove no longer linked are dropped. A list not read (undefined) is taken as staged.
 */
export function reconcileCitationLinks(
  s: StagedCitationLinks,
  linkedIncidentIds: readonly string[] | undefined,
  linkedChargeIds: readonly string[] | undefined,
): CitationLinkChanges {
  const adds = (ids: string[], linked: readonly string[] | undefined) =>
    linked ? ids.filter((id) => !linked.includes(id)) : ids;
  const removes = (ids: string[], linked: readonly string[] | undefined) =>
    linked ? ids.filter((id) => linked.includes(id)) : ids;
  return {
    incidentIdsToAdd: adds(
      s.addIncidents.map((i) => i.id),
      linkedIncidentIds,
    ),
    incidentIdsToRemove: removes(s.removeIncidentIds, linkedIncidentIds),
    chargeIdsToAdd: adds(
      s.addCharges.map((c) => c.id),
      linkedChargeIds,
    ),
    chargeIdsToRemove: removes(s.removeChargeIds, linkedChargeIds),
  };
}

/** Whether anything staged would still change the citation, against the links as last read. */
export function hasCitationLinkChanges(
  s: StagedCitationLinks,
  linkedIncidentIds?: readonly string[],
  linkedChargeIds?: readonly string[],
): boolean {
  const r = reconcileCitationLinks(s, linkedIncidentIds, linkedChargeIds);
  return (
    r.incidentIdsToAdd.length + r.incidentIdsToRemove.length + r.chargeIdsToAdd.length + r.chargeIdsToRemove.length > 0
  );
}

/**
 * What is staged without what the newest read shows already done (an add linked, a remove no longer linked); the same
 * object when nothing is dropped. A list not read (undefined) keeps its type as staged.
 */
export function pruneCitationLinks(
  s: StagedCitationLinks,
  linkedIncidentIds: readonly string[] | undefined,
  linkedChargeIds: readonly string[] | undefined,
): StagedCitationLinks {
  const next = {
    addIncidents: linkedIncidentIds ? s.addIncidents.filter((i) => !linkedIncidentIds.includes(i.id)) : s.addIncidents,
    removeIncidentIds: linkedIncidentIds
      ? s.removeIncidentIds.filter((id) => linkedIncidentIds.includes(id))
      : s.removeIncidentIds,
    addCharges: linkedChargeIds ? s.addCharges.filter((c) => !linkedChargeIds.includes(c.id)) : s.addCharges,
    removeChargeIds: linkedChargeIds
      ? s.removeChargeIds.filter((id) => linkedChargeIds.includes(id))
      : s.removeChargeIds,
  };
  const same =
    next.addIncidents.length === s.addIncidents.length &&
    next.removeIncidentIds.length === s.removeIncidentIds.length &&
    next.addCharges.length === s.addCharges.length &&
    next.removeChargeIds.length === s.removeChargeIds.length;
  return same ? s : next;
}

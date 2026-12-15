// What the user has staged to change in the citation's links while editing: incidents to link or unlink, charges to
// add or remove (Documents/specs/web-citations.md, "Staged incident and charge changes"). Nothing is sent until Save,
// which carries them in the one PUT (incidentIdsToAdd and -Remove, chargeIdsToAdd and -Remove). The staging itself is
// the arrest's (arrests/links.ts), without what a citation does not have: no other arrestee and no primary incident.
// Before the save the staged changes are reconciled with the newest read of the links, so a link someone else added or
// removed meanwhile is neither added twice nor removed again.

import { noLinks, type StagedLinks } from '../arrests/links';

export {
  chargeOnArrest as chargeOnCitation,
  stageAdd,
  stageChargeAdd,
  stageChargeRemove,
  undoChargeRemove,
  undoRemove,
  type IncidentRef,
} from '../arrests/links';

/** The arrest's staged links with neither an arrestee nor a primary incident ever set. */
export type StagedCitationLinks = Omit<StagedLinks, 'arrestee' | 'primaryIncidentId'>;

export const noCitationLinks: StagedCitationLinks = noLinks;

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

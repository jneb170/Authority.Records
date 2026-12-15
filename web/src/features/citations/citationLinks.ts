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
  stageRemove,
  undoChargeRemove,
  undoRemove,
  type IncidentRef,
} from '../arrests/links';

/** The arrest's staged links with neither an arrestee nor a primary incident ever set. */
export type StagedCitationLinks = Omit<StagedLinks, 'arrestee' | 'primaryIncidentId'>;

export const noCitationLinks: StagedCitationLinks = noLinks;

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

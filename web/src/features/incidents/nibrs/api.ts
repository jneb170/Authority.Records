// The incident's NIBRS report over /api/v1 (Modules.Records.UI/Api/NibrsApiEndpoints.cs, roadmap 1.2): the view with its
// segments, administrative answers, arrestees, Texas segments, report status and the check's findings (GET
// /incidents/{id}/nibrs), the offense, victim and offender writes, cargo theft, the exceptional clearance, the property's
// two edits (roadmap 1.10N: an offense's answer None or Unknown, and the drug types reported first), the Texas DPS
// addendum's writes (the family violence override, the Segment 9 sexual assault lines and the Segment 8 drug seizure),
// and recording what the state answered (its acceptance or deletion of the report); and the code lists and field rules
// the editors follow (GET /nibrs/code-lists, 1.2 PR 6c), so the screen holds no NIBRS code or rule of its own. The
// segment writes, the Texas ones included, follow the incident's lock (free on a draft nobody holds, the caller's lock
// afterwards); the clearance and the state's answers take none.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../../api/client';
import type { components } from '../../../api/schema.gen';
import { incidentKeys } from '../api';

export type IncidentNibrs = components['schemas']['IncidentNibrsDto'];
export type NibrsAdministrative = components['schemas']['IncidentNibrsAdministrativeDto'];
export type NibrsOffense = components['schemas']['IncidentOffenseDto'];
export type NibrsVictim = components['schemas']['IncidentVictimDto'];
export type NibrsOffender = components['schemas']['IncidentOffenderDto'];
export type NibrsFinding = components['schemas']['NibrsFinding'];
export type OffenseDetails = components['schemas']['IncidentOffenseDetails'];
export type VictimDetails = components['schemas']['IncidentVictimDetails'];
export type OffenderDetails = components['schemas']['IncidentOffenderDetails'];
export type NibrsCodeLists = components['schemas']['NibrsCodeListsDto'];
export type NibrsCodeList = components['schemas']['NibrsCodeListDto'];
export type OffenseFields = components['schemas']['NibrsOffenseFieldsDto'];
export type SegmentRules = components['schemas']['NibrsSegmentRulesDto'];
export type NibrsProperty = components['schemas']['IncidentNibrsPropertyDto'];
export type NibrsPropertySegment = components['schemas']['IncidentNibrsPropertySegmentDto'];
export type NibrsPropertyDescription = components['schemas']['IncidentNibrsPropertyDescriptionDto'];
export type NibrsDrugEntry = components['schemas']['IncidentNibrsDrugEntryDto'];
export type NibrsDrugPriority = components['schemas']['IncidentNibrsDrugPriorityDto'];
export type NibrsPropertyCodeLists = components['schemas']['NibrsPropertyCodeListsDto'];
export type NibrsArrestee = components['schemas']['IncidentArresteeDto'];
export type NibrsArrestRecord = components['schemas']['NibrsArrestRecordDto'];
export type NibrsTexas = components['schemas']['IncidentNibrsTexasDto'];
export type NibrsTexasCodeLists = components['schemas']['NibrsTexasCodeListsDto'];
export type FamilyViolenceIndicator = components['schemas']['TexasFamilyViolenceIndicator'];
export type TexasSexOffenseLineItem = components['schemas']['IncidentTexasSexOffenseDto'];
export type TexasSexOffenseLine = components['schemas']['TexasSexOffenseLine'];
export type TexasSexOffenseDetails = components['schemas']['TexasSexOffenseDetails'];
export type TexasDrugSeizure = components['schemas']['TexasDrugSeizure'];
export type NibrsReportStatus = components['schemas']['NibrsReportStatusDto'];

export const nibrsKey = (incidentId: string) => [...incidentKeys.detail(incidentId), 'nibrs'] as const;

export const incidentNibrsQuery = (incidentId: string) =>
  queryOptions({
    queryKey: nibrsKey(incidentId),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/incidents/{id}/nibrs', { signal, params: { path: { id: incidentId } } })),
  });

/**
 * The FBI's code lists and the field rules (national; the Texas part follows the agency's state). They change only with
 * a release, so they are read once a session: the cache is cleared on every sign-in, sign-out and change of user.
 */
export const nibrsCodeListsQuery = () =>
  queryOptions({
    queryKey: ['nibrs-code-lists'] as const,
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/nibrs/code-lists', { signal })),
    staleTime: Infinity,
  });

const path = (id: string) => ({ params: { path: { id } } });

export const addOffense = (incidentId: string, offenseCode: string, details: OffenseDetails) =>
  unwrap(() =>
    api.POST('/api/v1/incidents/{id}/nibrs/offenses', { ...path(incidentId), body: { offenseCode, details } }),
  );

/**
 * `expectedVersion`: the `incidentVersion` of a read whose offense is the one the form opened on. An answer the entry page
 * filled in can follow a later entry while the form is open (4.13, entry by type, E13), and the form saves every field: a
 * save over that is refused (409 `concurrency`), or the old value would be put back as the officer's own.
 */
export const updateOffense = (
  incidentId: string,
  offenseId: string,
  offenseCode: string,
  details: OffenseDetails,
  expectedVersion: string | null,
) =>
  unwrap(() =>
    api.PUT('/api/v1/incidents/{id}/nibrs/offenses/{offenseId}', {
      params: { path: { id: incidentId, offenseId } },
      body: { offenseCode, details, expectedVersion },
    }),
  );

export const removeOffense = (incidentId: string, offenseId: string) =>
  unwrap(() =>
    api.DELETE('/api/v1/incidents/{id}/nibrs/offenses/{offenseId}', {
      params: { path: { id: incidentId, offenseId } },
    }),
  );

/** Adds an offense for each linked charge that maps to one Group A code not reported yet; answers the codes added. */
export const addOffensesFromCharges = (incidentId: string) =>
  unwrap(() => api.POST('/api/v1/incidents/{id}/nibrs/offenses/from-charges', path(incidentId)));

export const addVictim = (incidentId: string, details: VictimDetails) =>
  unwrap(() => api.POST('/api/v1/incidents/{id}/nibrs/victims', { ...path(incidentId), body: details }));

/**
 * `openedNameId`: the name the form opened with, so a link someone moved meanwhile is refused, not put back.
 * `expectedVersion`: the `incidentVersion` of a read whose victim is the one the form opened on, so a save the incident
 * moves on before (a victim's pseudonym withdrawn) is refused (409 `concurrency`) rather than saving the screened entry
 * (roadmap 1.27 follow-up).
 */
export const updateVictim = (
  incidentId: string,
  victimId: string,
  details: VictimDetails,
  openedNameId: string | null,
  expectedVersion: string | null,
) =>
  unwrap(() =>
    api.PUT('/api/v1/incidents/{id}/nibrs/victims/{victimId}', {
      params: { path: { id: incidentId, victimId } },
      body: { details, openedNameId, expectedVersion },
    }),
  );

export const removeVictim = (incidentId: string, victimId: string) =>
  unwrap(() =>
    api.DELETE('/api/v1/incidents/{id}/nibrs/victims/{victimId}', { params: { path: { id: incidentId, victimId } } }),
  );

export const addOffender = (incidentId: string, details: OffenderDetails) =>
  unwrap(() => api.POST('/api/v1/incidents/{id}/nibrs/offenders', { ...path(incidentId), body: details }));

/** Records that nothing is known about the offenders: the single offender 00. */
export const addUnknownOffender = (incidentId: string) =>
  unwrap(() => api.POST('/api/v1/incidents/{id}/nibrs/offenders/unknown', path(incidentId)));

/** As `updateVictim`, with the offender's `incidentVersion`. */
export const updateOffender = (
  incidentId: string,
  offenderId: string,
  details: OffenderDetails,
  openedNameId: string | null,
  expectedVersion: string | null,
) =>
  unwrap(() =>
    api.PUT('/api/v1/incidents/{id}/nibrs/offenders/{offenderId}', {
      params: { path: { id: incidentId, offenderId } },
      body: { details, openedNameId, expectedVersion },
    }),
  );

export const removeOffender = (incidentId: string, offenderId: string) =>
  unwrap(() =>
    api.DELETE('/api/v1/incidents/{id}/nibrs/offenders/{offenderId}', {
      params: { path: { id: incidentId, offenderId } },
    }),
  );

/** DE 2A: true, false, or null to clear the answer. */
export const setCargoTheft = (incidentId: string, cargoTheft: boolean | null) =>
  unwrap(() => api.PUT('/api/v1/incidents/{id}/nibrs/cargo-theft', { ...path(incidentId), body: { cargoTheft } }));

/**
 * An offense's property answer (DE 14, D8 and D16): 1 = None, 8 = Unknown, or null to clear it (with the drug types).
 * `drugTypesNotSeized`, for a 35A answered None only, replaces the stored ones; null keeps none. Its own request, never
 * part of the offense's save, so an editor that does not change it never clears it. `expectedVersion` as in `updateOffense`.
 */
export const setPropertyLoss = (
  incidentId: string,
  offenseId: string,
  propertyLoss: string | null,
  drugTypesNotSeized: string[] | null,
  expectedVersion: string | null,
) =>
  unwrap(() =>
    api.PUT('/api/v1/incidents/{id}/nibrs/offenses/{offenseId}/property-loss', {
      params: { path: { id: incidentId, offenseId } },
      body: { propertyLoss, drugTypesNotSeized, expectedVersion },
    }),
  );

/** The drug types reported first past three seized drug entries (D7), in order; empty follows the agency's order. */
export const setDrugPriority = (incidentId: string, drugTypes: string[]) =>
  unwrap(() => api.PUT('/api/v1/incidents/{id}/nibrs/drug-priority', { ...path(incidentId), body: { drugTypes } }));

export interface ClearanceRequest {
  code: string;
  /** The agency's date, yyyy-mm-dd. */
  date: string;
  conditionsConfirmed: boolean;
  reason: string;
}

export const setClearance = (incidentId: string, body: ClearanceRequest) =>
  unwrap(() => api.PUT('/api/v1/incidents/{id}/nibrs/clearance', { ...path(incidentId), body }));

export const removeClearance = (incidentId: string, reason: string) =>
  unwrap(() => api.POST('/api/v1/incidents/{id}/nibrs/clearance/removal', { ...path(incidentId), body: { reason } }));

/** The Texas family violence indicator (DPS T2): true or false sets it by hand, null reports the value the relationships give. */
export const setTexasFamilyViolence = (incidentId: string, override: boolean | null) =>
  unwrap(() =>
    api.PUT('/api/v1/incidents/{id}/nibrs/texas/family-violence', { ...path(incidentId), body: { override } }),
  );

/** Replaces the Texas drug seizure (DPS Segment 8); a seizure with nothing entered clears it. */
export const setTexasDrugSeizure = (incidentId: string, seizure: TexasDrugSeizure) =>
  unwrap(() => api.PUT('/api/v1/incidents/{id}/nibrs/texas/drug-seizure', { ...path(incidentId), body: seizure }));

export const addTexasSexOffense = (incidentId: string, line: TexasSexOffenseLine) =>
  unwrap(() => api.POST('/api/v1/incidents/{id}/nibrs/texas/sexual-assault', { ...path(incidentId), body: line }));

export const updateTexasSexOffense = (incidentId: string, lineId: string, line: TexasSexOffenseLine) =>
  unwrap(() =>
    api.PUT('/api/v1/incidents/{id}/nibrs/texas/sexual-assault/{lineId}', {
      params: { path: { id: incidentId, lineId } },
      body: line,
    }),
  );

export const removeTexasSexOffense = (incidentId: string, lineId: string) =>
  unwrap(() =>
    api.DELETE('/api/v1/incidents/{id}/nibrs/texas/sexual-assault/{lineId}', {
      params: { path: { id: incidentId, lineId } },
    }),
  );

/**
 * That the state accepted the report as it was shown: `expectedFingerprint` is the status's `currentFingerprint`, so a
 * report changed since is refused (409 `concurrency`) and nothing is recorded. `acceptedOn` is the agency's date,
 * yyyy-mm-dd; `reference` the state's confirmation number, optional.
 */
export const recordNibrsAcceptance = (
  incidentId: string,
  body: { expectedFingerprint: string; acceptedOn: string; reference: string | null },
) => unwrap(() => api.POST('/api/v1/incidents/{id}/nibrs/acceptance', { ...path(incidentId), body }));

/** That the state deleted its report of the incident; `deletedOn` is the agency's date, yyyy-mm-dd. */
export const recordNibrsDeletion = (incidentId: string, deletedOn: string) =>
  unwrap(() => api.POST('/api/v1/incidents/{id}/nibrs/deletion', { ...path(incidentId), body: { deletedOn } }));

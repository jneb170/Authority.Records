// The vehicle index over /api/v1/vehicles and the vehicles on an incident over /api/v1/incidents/{id}/vehicles
// (Modules.Records.UI/Api/VehicleApiEndpoints.cs, roadmap 1.9). One query-key factory, so every mutation invalidates
// exactly what it changed. A VIN, a plate or an owner-applied number never goes into a URL or a query key (D21): the
// match search and the plate and VIN searches are POSTs whose bodies stay in the component that sends them.
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';
import type { LockRoutes } from '../../locks/useRecordLock';

export type Vehicle = components['schemas']['VehicleDto'];
export type VehicleListItem = components['schemas']['VehicleListItemDto'];
export type VehiclePage = components['schemas']['PagedResultOfVehicleListItemDto'];
export type VehicleDetailsRequest = components['schemas']['VehicleDetailsRequest'];
export type VehiclePlateRequest = components['schemas']['VehiclePlateRequest'];
export type VehiclePlate = components['schemas']['VehiclePlateDto'];
export type VehiclePersonLink = components['schemas']['VehiclePersonLinkDto'];
export type VehicleMatchCandidate = components['schemas']['VehicleMatchCandidateDto'];
export type VehicleStatusNotice = components['schemas']['VehicleStatusNoticeDto'];
export type VehicleStatusEntry = components['schemas']['VehicleStatusEntryDto'];
export type CreateVehicleRequest = components['schemas']['CreateVehicleRequest'];
export type CreateVehicleResult = components['schemas']['CreateVehicleResult'];
export type UpdateVehicleRequest = components['schemas']['UpdateVehicleRequest'];
export type UpdateVehicleResult = components['schemas']['UpdateVehicleDetailsResult'];
export type FindVehicleMatchesRequest = components['schemas']['FindVehicleMatchesQuery'];
export type LinkVehiclePersonRequest = components['schemas']['LinkVehiclePersonRequest'];
export type RecordVehicleStatusRequest = components['schemas']['RecordVehicleStatusRequest'];
export type RestoreVehicleRequest = components['schemas']['RestoreVehicleRequest'];
export type Involvement = components['schemas']['InvolvementDto'];
export type ReportVehicles = components['schemas']['ReportVehiclesDto'];
export type ReportVehicle = components['schemas']['ReportVehicleDto'];
export type ReportPropertyVehicle = components['schemas']['ReportPropertyVehicleDto'];
export type ReportVehicleFacts = components['schemas']['ReportVehicleFactsInput'];
export type LinkVehicleRequest = components['schemas']['LinkVehicleRequest'];
export type PicklistItem = components['schemas']['PicklistItemDto'];

/** The list's filters, sort and page. Never a VIN, plate or owner-applied number. */
export interface VehicleListParams {
  /** NCIC VMA code, exact. */
  make?: string | undefined;
  /** NCIC VST code, exact. */
  style?: string | undefined;
  /** NCIC VCO code: the first or the second colour. */
  color?: string | undefined;
  /** One of the fixed vehicle types (VehicleTypes). */
  type?: string | undefined;
  yearFrom?: number | undefined;
  yearTo?: number | undefined;
  /** True: your agency's vehicles with no identifier too (identifiedOnly=false). */
  all?: boolean | undefined;
  /** Typed text: kept in the history entry's state, never the address (routes.tsx). */
  model?: string | undefined;
  sort: string;
  desc: boolean;
  page: number;
  size: number;
}

/** The server's sort keys (VehicleListSorts). */
export const VehicleSort = {
  recordNumber: 'RecordNumber',
  make: 'Make',
  modelYear: 'ModelYear',
  updated: 'Updated',
} as const;

/** The picklists the vehicle screens use (PicklistTypes.cs). The vehicle stores codes, matched on `value` (D3). */
export const VehiclePicklists = {
  make: 'VehicleMake',
  style: 'VehicleStyle',
  color: 'VehicleColor',
  plateType: 'PlateType',
  state: 'State',
  type: 'VehicleType',
  status: 'VehicleStatus',
  personRole: 'VehiclePersonRole',
  involvementRole: 'VehicleInvolvementRole',
  propertyDescription: 'PropertyDescription',
  propertyRole: 'PropertyInvolvementRole',
} as const;

/** Whether the VIN is recorded (VehicleVinStates): every vehicle has one, so there is no "None" (D2). */
export const VinStates = { known: 'Known', unknown: 'Unknown' } as const;
export type VinState = (typeof VinStates)[keyof typeof VinStates];

export const vehicleKeys = {
  all: ['vehicles'] as const,
  list: (params: VehicleListParams) => ['vehicles', 'list', params] as const,
  detail: (id: string) => ['vehicles', 'detail', id] as const,
  crossReferences: (id: string) => ['vehicles', 'detail', id, 'cross-references'] as const,
  reports: (id: string) => ['vehicles', 'detail', id, 'reports'] as const,
  status: (id: string) => ['vehicles', 'detail', id, 'status'] as const,
  // Under the incident's keys too, so a change to the incident (or to its vehicles) refreshes the panel.
  onIncident: (incidentId: string) => ['incidents', 'detail', incidentId, 'vehicles'] as const,
};

export const vehicleListQuery = (params: VehicleListParams) =>
  queryOptions({
    queryKey: vehicleKeys.list(params),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/vehicles', {
          signal,
          params: {
            query: {
              MakeCode: params.make || undefined,
              Model: params.model || undefined,
              StyleCode: params.style || undefined,
              ColorCode: params.color || undefined,
              VehicleTypeCode: params.type || undefined,
              ModelYearFrom: params.yearFrom,
              ModelYearTo: params.yearTo,
              IdentifiedOnly: params.all ? false : undefined,
              Sort: params.sort,
              Descending: params.desc,
              Page: params.page,
              PageSize: params.size,
            },
          },
        }),
      ),
    placeholderData: keepPreviousData,
  });

export const vehicleQuery = (id: string) =>
  queryOptions({
    queryKey: vehicleKeys.detail(id),
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/vehicles/{id}', { signal, params: { path: { id } } })),
  });

export const crossReferencesQuery = (id: string) =>
  queryOptions({
    queryKey: vehicleKeys.crossReferences(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/vehicles/{id}/cross-references', { signal, params: { path: { id } } })),
  });

/**
 * The caller's agency's reports the vehicle is on, and the property entries of items naming it (D24). A list is null
 * when it is withheld (no report type, or no property, can be read), and each report type left out is named in
 * `withheldReportTypes` (#515), never shown as none.
 */
export const vehicleReportsQuery = (id: string) =>
  queryOptions({
    queryKey: vehicleKeys.reports(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/vehicles/{id}/reports', { signal, params: { path: { id } } })),
  });

/** The caller's agency's status entries on the vehicle, and what other agencies chose to tell (D6, D7). */
export const vehicleStatusQuery = (id: string) =>
  queryOptions({
    queryKey: vehicleKeys.status(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/vehicles/{id}/status', { signal, params: { path: { id } } })),
  });

/** Whether a write's answer carries the index's result, not a bare `{ recordNumber }` or nothing. */
function hasField<K extends string>(value: unknown, key: K): value is Record<K, unknown> {
  return typeof value === 'object' && value !== null && key in value;
}

/**
 * Creates a vehicle. 201 with the id, record number and cross-references; for a role that may add vehicles but not
 * read the index, 201 with the record number only (no id: there is nothing it can open).
 */
export const createVehicle = async (body: CreateVehicleRequest) => {
  const created: unknown = await unwrap(() => api.POST('/api/v1/vehicles', { body }));
  const recordNumber = hasField(created, 'recordNumber') ? Number(created.recordNumber) : undefined;
  return {
    result: hasField(created, 'id') ? (created as CreateVehicleResult) : undefined,
    recordNumber,
  };
};

/**
 * Saves the details: the changed fields and cross-references, or undefined (204) for a role that may not read.
 * `expectedVersion` is the vehicle's version when the edit began: a save over a newer one is a 409 `concurrency`.
 */
export const saveVehicle = async (id: string, body: UpdateVehicleRequest) => {
  const saved: unknown = await unwrap(() => api.PUT('/api/v1/vehicles/{id}', { params: { path: { id } }, body }));
  return hasField(saved, 'crossReferences') ? (saved as UpdateVehicleResult) : undefined;
};

/** Deletes the vehicle (it can be restored). Refused while any agency's report, status entry or property names it. */
export const deleteVehicle = (id: string) =>
  unwrap(() => api.DELETE('/api/v1/vehicles/{id}', { params: { path: { id } } }));

/** Restores a deleted vehicle; a restore meets the duplicate check as a create does (409, then the review). */
export const restoreVehicle = (id: string, body: RestoreVehicleRequest = {}) =>
  unwrap(() => api.POST('/api/v1/vehicles/{id}/restore', { params: { path: { id } }, body }));

/**
 * Search before create. A POST, so a VIN, plate or owner-applied number never travels in a URL; and not a query, so
 * nothing of it becomes a query-cache key or stays in the cache.
 */
export const findVehicleMatches = (body: FindVehicleMatchesRequest, signal?: AbortSignal) =>
  unwrap(() => api.POST('/api/v1/vehicles/matches', { body, signal }));

/** Vehicles with a plate that fits a pattern (`?` one character, `*` any run; at least four known). A POST too. */
export const searchByPlate = (
  pattern: string,
  stateCode: string | null,
  page: number,
  pageSize: number,
  signal?: AbortSignal,
) => unwrap(() => api.POST('/api/v1/vehicles/search/plate', { body: { pattern, stateCode, page, pageSize }, signal }));

/** Vehicles by the whole VIN, or its last six to eight characters. A POST too. */
export const searchByVin = (vin: string, page: number, pageSize: number, signal?: AbortSignal) =>
  unwrap(() => api.POST('/api/v1/vehicles/search/vin', { body: { vin, page, pageSize }, signal }));

/** A vehicle by its record number (a number a user reads off a print or a report). */
export const vehicleByNumber = (recordNumber: number, signal?: AbortSignal) =>
  unwrap(() => api.GET('/api/v1/vehicles/by-number/{recordNumber}', { signal, params: { path: { recordNumber } } }));

/**
 * A status entry is one agency's report fact and takes no lock on the shared vehicle (D6): while the screen edits, it
 * goes out without first renewing a lock it does not need, so a lapsed lock never stops a theft being recorded.
 */
export const writesWithoutLock = (subPath: string) => /^\/status(\/|$)/.test(subPath);

export const vehicleLockRoutes = (id: string): LockRoutes => ({
  writesWithoutLock,
  acquire: () => unwrap(() => api.POST('/api/v1/vehicles/{id}/lock', { params: { path: { id } } })),
  renew: () => unwrap(() => api.POST('/api/v1/vehicles/{id}/lock/renew', { params: { path: { id } } })),
  release: () => unwrap(() => api.DELETE('/api/v1/vehicles/{id}/lock', { params: { path: { id } } })),
  releaseUrl: `/api/v1/vehicles/${encodeURIComponent(id)}/lock`,
});

// Plates and person links: under the vehicle's lock (Vehicle.EnsureCanModify), as its details are.

/** Records a plate: its id and the other vehicles with that plate (its cross-references). */
export const recordPlate = (id: string, body: VehiclePlateRequest) =>
  unwrap(() => api.POST('/api/v1/vehicles/{id}/plates', { params: { path: { id } }, body }));

/** Records the day the plate came off the vehicle. */
export const endPlate = (id: string, plateId: string, toDate: string) =>
  unwrap(() =>
    api.PUT('/api/v1/vehicles/{id}/plates/{plateId}/end', { params: { path: { id, plateId } }, body: { toDate } }),
  );

/** Takes a plate entered in error off the vehicle (kept, with who and when). */
export const removePlate = (id: string, plateId: string) =>
  unwrap(() => api.DELETE('/api/v1/vehicles/{id}/plates/{plateId}', { params: { path: { id, plateId } } }));

export const linkPerson = (id: string, body: LinkVehiclePersonRequest) =>
  unwrap(() => api.POST('/api/v1/vehicles/{id}/persons', { params: { path: { id } }, body }));

export const endPersonLink = (id: string, linkId: string, toDate: string) =>
  unwrap(() =>
    api.PUT('/api/v1/vehicles/{id}/persons/{linkId}/end', { params: { path: { id, linkId } }, body: { toDate } }),
  );

export const removePersonLink = (id: string, linkId: string) =>
  unwrap(() => api.DELETE('/api/v1/vehicles/{id}/persons/{linkId}', { params: { path: { id, linkId } } }));

// Status entries: the agency's own, no lock (D6).

export const recordStatus = (id: string, body: RecordVehicleStatusRequest) =>
  unwrap(() => api.POST('/api/v1/vehicles/{id}/status', { params: { path: { id } }, body }));

/** Removes a status entered in error, with the reason (vehicle.supervise, D8). */
export const removeStatus = (id: string, entryId: string, reason: string) =>
  unwrap(() =>
    api.DELETE('/api/v1/vehicles/{id}/status/{entryId}', { params: { path: { id, entryId } }, body: { reason } }),
  );

// The vehicles on an incident (D12): no lock on the incident; the report's status rules are the server's.

export const incidentVehiclesQuery = (incidentId: string) =>
  queryOptions({
    queryKey: vehicleKeys.onIncident(incidentId),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/incidents/{id}/vehicles', { signal, params: { path: { id: incidentId } } })),
  });

/** Puts a vehicle on the incident: the entry's id, and `linkedToExisting` when it was there in that role already. */
export const linkVehicle = (incidentId: string, body: LinkVehicleRequest) =>
  unwrap(() => api.POST('/api/v1/incidents/{id}/vehicles', { params: { path: { id: incidentId } }, body }));

/**
 * Saves what the incident says about the vehicle (every fact replaced). `expectedVersion` is the entry's
 * `incidentVersion` when the form opened: a save over a newer version of the incident (a victim's pseudonym withdrawn
 * since) is refused with `concurrency` (roadmap 1.27 follow-up), as the property card's is.
 */
export const saveVehicleFacts = (
  incidentId: string,
  involvementId: string,
  facts: ReportVehicleFacts,
  expectedVersion: string | null,
) =>
  unwrap(() =>
    api.PUT('/api/v1/incidents/{id}/vehicles/{involvementId}', {
      params: { path: { id: incidentId, involvementId } },
      body: { facts, expectedVersion },
    }),
  );

/** Changes the role or the date: the id of the entry that now holds it (a role change makes a new entry). */
export const changeVehicleRole = (
  incidentId: string,
  involvementId: string,
  roleId: string,
  involvedOn: string | null,
) =>
  unwrap(() =>
    api.PUT('/api/v1/incidents/{id}/vehicles/{involvementId}/role', {
      params: { path: { id: incidentId, involvementId } },
      body: { roleId, involvedOn },
    }),
  );

/** Replaces the incident's copy of the vehicle (and of the plate seen) with the vehicle as it is now. */
export const refreshVehicleCopy = (incidentId: string, involvementId: string) =>
  unwrap(() =>
    api.POST('/api/v1/incidents/{id}/vehicles/{involvementId}/refresh', {
      params: { path: { id: incidentId, involvementId } },
    }),
  );

/** Takes the vehicle off the incident in that role (kept as history). */
export const unlinkVehicle = (incidentId: string, involvementId: string) =>
  unwrap(() =>
    api.DELETE('/api/v1/incidents/{id}/vehicles/{involvementId}', {
      params: { path: { id: incidentId, involvementId } },
    }),
  );

// A stolen or recovered vehicle on a report is property (D24): a property item naming the vehicle, put on the report
// with a property role, through the property requests (property.write and property.read), so its NIBRS facts (loss
// type, value, recovery date) are in one place. These two calls are the incident panel's; the Property section shows
// the entry afterwards.

/** The NIBRS property descriptions (DE 15) of motor vehicles: only these may name a vehicle record. */
export const motorVehicleDescriptions = ['03', '05', '24', '28', '37'] as const;

/** DE 14 loss types the panel offers (NibrsCodes.Property.cs): a property role's `value`. */
export const VehicleLossTypes = { recovered: '5', stolen: '7' } as const;

/**
 * Makes the property item that names the vehicle: its description code and no VIN, make or model of its own (the
 * vehicle holds them). The item is kept to the agency (not identifiable, so not in the shared property index): a
 * shared item reported stolen would tell other agencies of the theft through the property notice
 * (`PropertyStolenNotice`), past the agency's vehicle setting (`VehicleStatusNotice`, D7), and even with both off its
 * existence would hint at one. The vehicle itself is the shared record; each report's property entry is the agency's.
 */
export const createVehicleProperty = (vehicleId: string, propertyDescriptionCode: string) =>
  unwrap(() =>
    api.POST('/api/v1/property', {
      body: {
        details: {
          propertyDescriptionCode,
          isIdentifiable: false,
          articleTypeCode: null,
          make: null,
          model: null,
          serialNumberState: 'Unknown',
          serialNumber: null,
          ownerAppliedNumber: null,
          color: null,
          size: null,
          description: null,
          gunTypeCode: null,
          gunMakeCode: null,
          caliber: null,
          barrelLength: null,
          finish: null,
          importer: null,
          vehicleId,
        },
        reviewedMatchItemIds: null,
        notDuplicateReason: null,
      },
    }),
  );

export type LinkPropertyRequest = components['schemas']['LinkPropertyRequest'];

/** Puts the item on the incident in a property role (POST /incidents/{id}/property). */
export const linkVehicleProperty = (incidentId: string, body: LinkPropertyRequest) =>
  unwrap(() => api.POST('/api/v1/incidents/{id}/property', { params: { path: { id: incidentId } }, body }));

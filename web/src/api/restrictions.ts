// A record's restrictions over /api/v1/records/{type}/{id}: which marks it carries, the ledger and access list behind them,
// and marking, lifting and setting the list (roadmap 1.3; the screens 1.3R PR 10). Shared by every record that has them
// (components/RestrictionsPanel.tsx). Who is told what is the server's: it leaves out what the reader's role does not open.
import { queryOptions } from '@tanstack/react-query';
import type { components } from './schema.gen';
import { api, unwrap } from './client';
import { ProblemCodes } from './problems';

export type RestrictableType = 'incidents' | 'arrests' | 'citations' | 'field-contacts';
export type RecordRestrictions = components['schemas']['RecordRestrictionsDto'];
export type RestrictionEntry = components['schemas']['RecordRestrictionEntryDto'];
export type AccessListChoices = components['schemas']['AccessListChoicesDto'];

export const restrictionKeys = {
  /** Every record of one type: a change whose record is not named here, or changes several. */
  type: (type: RestrictableType) => ['restrictions', type] as const,
  record: (type: RestrictableType, id: string) => ['restrictions', type, id] as const,
  marks: (type: RestrictableType, id: string) => ['restrictions', type, id, 'marks'] as const,
  details: (type: RestrictableType, id: string) => ['restrictions', type, id, 'details'] as const,
  choices: ['restrictions', 'access-list-choices'] as const,
};

/** The marks a record carries and whether the reader may mark it: what its page says at its top, with no reason and no name. */
export const restrictionMarksQuery = (type: RestrictableType, id: string) =>
  queryOptions({
    queryKey: restrictionKeys.marks(type, id),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/records/{type}/{id}/restriction-marks', { params: { path: { type, id } }, signal }),
      ),
  });

/**
 * The ledger and the access list. The server logs each read as a view of the record, so it is read when somebody asks for
 * it (the panel's dialog) and after a change they make, never on a visit, on coming back to the window or from a copy kept.
 */
export const restrictionsQuery = (type: RestrictableType, id: string) =>
  queryOptions({
    queryKey: restrictionKeys.details(type, id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/records/{type}/{id}/restrictions', { params: { path: { type, id } }, signal })),
    staleTime: Number.POSITIVE_INFINITY,
    gcTime: 0,
    refetchOnReconnect: false,
    refetchOnWindowFocus: false,
  });

/** The users and units an access list may name. Only for somebody who may set one (`record.restrict`). */
export const accessListChoicesQuery = queryOptions({
  queryKey: restrictionKeys.choices,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/records/access-list-choices', { signal })),
});

export const markRecord = (type: RestrictableType, id: string, category: string, reason: string) =>
  unwrap(() =>
    api.POST('/api/v1/records/{type}/{id}/restrictions', {
      params: { path: { type, id } },
      body: { category, reason },
    }),
  );

export const liftMark = (type: RestrictableType, id: string, category: string, reason: string) =>
  unwrap(() =>
    api.POST('/api/v1/records/{type}/{id}/restrictions/{category}/lift', {
      params: { path: { type, id, category } },
      body: { reason },
    }),
  );

/**
 * Replaces the whole list: whoever is not named in it is taken off. `from` is the list as it was read: the server refuses
 * the change when somebody changed it since, or a person taken off meanwhile would be back on it.
 */
export const setAccessList = (
  type: RestrictableType,
  id: string,
  userIds: string[],
  unitIds: string[],
  from: { users: string[]; units: string[] },
) =>
  unwrap(() =>
    api.PUT('/api/v1/records/{type}/{id}/access-list', {
      params: { path: { type, id } },
      body: { userIds, unitIds, fromUserIds: from.users, fromUnitIds: from.units },
    }),
  );

/**
 * Refusals that say the record is no longer what the dialog shows: marked or lifted by somebody else, its list changed, or
 * a mark put on it that this reader's role does not open.
 */
export const outdatedCodes: ReadonlySet<string | undefined> = new Set([
  'record.restriction.applied',
  'record.restriction.not-applied',
  'record.access-list.not-restricted',
  'record.access-list.changed',
  ProblemCodes.forbidden,
]);

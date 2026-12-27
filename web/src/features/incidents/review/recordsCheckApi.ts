// Records' check of an approved report (post-MVP item 14; Documents/specs/records-review.md): the reads and the three
// steps. Everything here answers "off" (`on: false`, or 404 for the list) unless the agency has Records check approved
// reports; the screens ask only where the agency's settings say it is on (`recordsReviewOn`).
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../../api/client';
import type { components } from '../../../api/schema.gen';
import { incidentKeys } from '../api';

type Schemas = components['schemas'];
export type RecordsCheck = Schemas['IncidentRecordsCheckDto'];
export type RecordsCheckEntry = Schemas['RecordsCheckEntryDto'];
export type RecordsCheckChange = Schemas['RecordsCheckChangeDto'];
export type RecordsCheckList = Schemas['RecordsCheckListDto'];
export type RecordsCheckListItem = Schemas['RecordsCheckListItemDto'];

/** The two lists (`RecordsCheckLists`). */
export type RecordsCheckTab = 'ToCheck' | 'WithOfficer';
export type RecordsCheckAnswer = 'NothingToChange' | 'Fixed';

export interface RecordsCheckListParams {
  list: RecordsCheckTab;
  unitId?: string | undefined;
  officerUserId?: string | undefined;
  /** Only reports approved at least this many days ago. */
  approvedDaysAgo?: number | undefined;
  page: number;
  size: number;
}

export const recordsCheckKeys = {
  /** Both lists and the officer's own: a step on any report can move it between them. */
  all: ['incidents', 'records-check'] as const,
  list: (params: RecordsCheckListParams) => ['incidents', 'records-check', 'list', params] as const,
  /** Under the report's own key: whatever reads the report again reads its check again too. Its narratives name it (incidentNarratives.ts). */
  one: (id: string) => [...incidentKeys.detail(id), 'records-check'] as const,
};

/** Where one report stands in Records' check, what is new since the last one, and what this user may do. */
export const recordsCheckQuery = (id: string) =>
  queryOptions({
    queryKey: recordsCheckKeys.one(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/incidents/{id}/records-check', { signal, params: { path: { id } } })),
  });

/** A page of one of Records' two lists, with both counts and the officers it can be narrowed to (incident.records-check). */
export const recordsCheckListQuery = (params: RecordsCheckListParams) =>
  queryOptions({
    queryKey: recordsCheckKeys.list(params),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/incidents/records-check', {
          signal,
          params: {
            query: {
              List: params.list,
              UnitId: params.unitId,
              OfficerUserId: params.officerUserId,
              ApprovedDaysAgo: params.approvedDaysAgo,
              Page: params.page,
              PageSize: params.size,
            },
          },
        }),
      ),
    placeholderData: keepPreviousData,
  });

const at = (id: string) => ({ params: { path: { id } } });

/** What a page read, sent back with a step so the server can tell whether it is still what stands. */
export interface RecordsCheckReading {
  basisUtc: string | null;
  latestStepId: string | null;
}

/**
 * The three steps. `basisUtc` is the read's own value and `latestStepId` the id of its last step, both sent back unchanged:
 * the server refuses a step taken on an older reading of the report or of its check (`records-review.changed`), so nobody
 * undoes a colleague's send-back from a page that did not show it. Each answers the check as it now stands, or nothing
 * for somebody who may take the step and not read the report.
 */
export const recordsCheckSteps = {
  check: (id: string, reading: RecordsCheckReading) =>
    unwrap(() => api.POST('/api/v1/incidents/{id}/records-check/check', { ...at(id), body: reading })),
  sendBack: (id: string, reading: RecordsCheckReading, note: string) =>
    unwrap(() => api.POST('/api/v1/incidents/{id}/records-check/send-back', { ...at(id), body: { ...reading, note } })),
  answer: (id: string, { latestStepId }: RecordsCheckReading, answer: RecordsCheckAnswer, note: string) =>
    unwrap(() =>
      api.POST('/api/v1/incidents/{id}/records-check/answer', { ...at(id), body: { latestStepId, answer, note } }),
    ),
};

/**
 * The plain mark where Records prepares something from a report (the incident page, the NIBRS queue, the page that
 * prepares a release copy): "Not yet checked by Records", or "Sent back Jan 3, with the officer". Nothing for a report
 * Records has checked, one the check does not cover, and while the check is off. Never printed or copied.
 */
export function recordsCheckMark(state: string | null | undefined, sentBackOn: string | undefined): string | undefined {
  if (state === 'Due') return 'Not yet checked by Records';
  if (state === 'WithOfficer') return sentBackOn ? `Sent back ${sentBackOn}, with the officer` : 'With the officer';
  return undefined;
}

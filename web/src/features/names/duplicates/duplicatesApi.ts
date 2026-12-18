// The possible duplicate queue and merging two names, over /api/v1 (Modules.Records.UI/Api/NameIndexApiEndpoints.cs,
// 1.25 PR 12c): the queue a page at a time, a pair marked as not the same or put back, a scan now, two names compared for
// a merge and merged (classic retirement B9; the Blazor NameDuplicates and NameMerge pages). Every route needs name.merge;
// the server decides, and the locks a merge takes and what it moves are the command's.
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../../api/client';
import type { components } from '../../../api/schema.gen';

export type DuplicatePage = components['schemas']['NameDuplicatePageDto'];
export type DuplicatePair = components['schemas']['NameDuplicateCandidateDto'];
export type DuplicateSide = components['schemas']['NameDuplicateSideDto'];
export type MatchEvidence = components['schemas']['MatchEvidenceDto'];
export type ScanResult = components['schemas']['NameDuplicateScanResult'];
export type MergePreview = components['schemas']['NameMergePreviewDto'];
export type MergeSide = components['schemas']['NameMergeSideDto'];
export type MergeField = components['schemas']['NameMergeFieldDto'];
export type MergeResult = components['schemas']['MergeNamesResult'];

/** NameDuplicateStatuses, in the order of the queue's tabs (as the Blazor page listed them). */
export const duplicateStatuses = ['Open', 'Dismissed', 'Closed', 'Merged'] as const;
export type DuplicateStatus = (typeof duplicateStatuses)[number];

/** The queue's page size: the Blazor page's 25 (the API's default; at most 100). */
export const duplicatePageSize = 25;

export const duplicateKeys = {
  all: ['names', 'duplicates'] as const,
  page: (status: DuplicateStatus, page: number) => ['names', 'duplicates', status, page] as const,
  previews: ['names', 'merge-preview'] as const,
  preview: (first: number, second: number) => ['names', 'merge-preview', first, second] as const,
};

/** A page of the queue in one status, strongest first (Open) or latest reviewed first (the others). */
export const duplicatePageQuery = (status: DuplicateStatus, page: number) =>
  queryOptions({
    queryKey: duplicateKeys.page(status, page),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/names/duplicates', {
          signal,
          // The names the OpenAPI document gives (the parameters record's); the server binds them in any case.
          params: { query: { Status: status, Page: page, PageSize: duplicatePageSize } },
        }),
      ),
    // Another page of the same tab keeps the last one shown while it loads; another tab never shows the last tab's pairs
    // (labelled as the new tab, with the old tab's actions).
    placeholderData: (previous, previousQuery) =>
      previousQuery?.queryKey[2] === status ? keepPreviousData(previous) : undefined,
  });

/** Marks the pair as two different people or businesses: later scans leave it alone. */
export const dismissDuplicate = (candidateId: string) =>
  unwrap(() => api.POST('/api/v1/names/duplicates/{candidateId}/dismiss', { params: { path: { candidateId } } }));

/** Puts a pair marked as different back on the queue, scored again. */
export const reopenDuplicate = (candidateId: string) =>
  unwrap(() => api.POST('/api/v1/names/duplicates/{candidateId}/reopen', { params: { path: { candidateId } } }));

/** Scans the names created or changed since the last scan, as the Blazor page's Scan now. */
export const scanDuplicates = () => unwrap(() => api.POST('/api/v1/names/duplicates/scan'));

/**
 * Two names, by record number, compared for a merge: who they are, what is linked to each in the reviewer's agency, the
 * fields where they differ (the SSN masked), the evidence and what stops the merge. A POST that reads (the server records
 * it as a view). Either number not a name in the jurisdiction is a 404 ApiProblem, which the screen words. Read again
 * on returning to the window, as the app's reads are: a name taken for editing meanwhile shows as a problem.
 */
export const mergePreviewQuery = (first: number, second: number) =>
  queryOptions({
    queryKey: duplicateKeys.preview(first, second),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.POST('/api/v1/names/merge-preview', {
          signal,
          body: { firstRecordNumber: first, secondRecordNumber: second },
        }),
      ),
  });

export interface MergeRequest {
  survivorNameId: string;
  retiredNameId: string;
  fieldsFromRetired: string[];
  reason: string;
  duplicateCandidateId: string | null;
}

/** Merges the retired name into the survivor, with the reason the reviewer typed (kept with the merge). */
export const mergeNames = (body: MergeRequest) => unwrap(() => api.POST('/api/v1/names/merge', { body }));

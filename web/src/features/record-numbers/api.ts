// The numbers that two or more records share (roadmap 3.10): GET /api/v1/record-numbers/duplicates (incident.correct-number).
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';

export type DuplicateNumber = components['schemas']['DuplicateNumberDto'];

export const duplicateNumbersQuery = (page: number, size: number) =>
  queryOptions({
    queryKey: ['record-numbers', 'duplicates', page, size] as const,
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/record-numbers/duplicates', {
          signal,
          params: { query: { pageNumber: page, pageSize: size } },
        }),
      ),
    placeholderData: keepPreviousData,
    // Each read is a row of the audit log: not on every focus.
    refetchOnWindowFocus: false,
  });

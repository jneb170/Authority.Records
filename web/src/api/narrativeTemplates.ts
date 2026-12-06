// An agency's narrative templates as a writer is offered them (roadmap 2.4): GET /api/v1/narrative-templates/for-report,
// which needs picklist.read and returns the active templates that list none of the offense codes (offered for every
// report) or one of those sent. The administrator's screen has its own routes (features/narrative-templates/api.ts).
// A template's text is plain text an administrator typed: it goes into the narrative box as a value, never as markup.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from './client';
import type { components } from './schema.gen';

export type NarrativeTemplateChoice = components['schemas']['NarrativeTemplateChoiceDto'];

const normalise = (codes: readonly string[]) => [...new Set(codes.map((c) => c.trim().toUpperCase()).filter(Boolean))].sort();

export const narrativeTemplatesForReportQuery = (offenseCodes: readonly string[]) => {
  const codes = normalise(offenseCodes);
  return queryOptions({
    queryKey: ['narrative-templates', 'for-report', codes] as const,
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/narrative-templates/for-report', { signal, params: { query: { offenseCode: codes } } })),
  });
};

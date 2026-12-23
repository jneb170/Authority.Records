// The narrative templates a writer is offered (roadmap 2.4): GET /api/v1/narrative-templates/for-report, which needs
// picklist.read and returns the active templates that list none of the offense codes (offered for every report) or one of
// those sent: the writer's own, their roles', the agency's and the region's, less what a layer hid (roadmap 3.11, D32). The administrator's screen has its own routes (features/narrative-templates/api.ts).
// A template's text is plain text somebody typed: it goes into the narrative box as a value, never as markup.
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

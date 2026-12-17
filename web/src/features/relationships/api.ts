// A record's related records (classic retirement B3): GET /api/v1/{area}/by-number/{n}/relationships, the one
// GetRecordRelationshipsQuery under five routes (RelationshipApiEndpoints.cs). The answer holds only what the caller may
// see: a record they may not see is a 404 like a number not there, and a group they may see nothing of is left out.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';
import { Permissions } from '../../auth/permissions';

export type RecordRelationships = components['schemas']['RecordRelationshipsDto'];
export type RelatedRecord = components['schemas']['RecordRelationshipItemDto'];

/** The record types whose related records have a screen, by their area's path segment. */
export type RelationshipArea = 'incidents' | 'arrests' | 'citations' | 'names' | 'locations';

/** Each area's record type as the API names it (RecordRelationshipRecordTypes), its noun and its read permission. */
export const relationshipAreas: Record<
  RelationshipArea,
  { recordType: string; singular: string; read: string; module?: string }
> = {
  incidents: { recordType: 'Incident', singular: 'incident', read: Permissions.incidentRead, module: 'incidents' },
  arrests: { recordType: 'Arrest', singular: 'arrest', read: Permissions.arrestRead, module: 'arrests' },
  citations: { recordType: 'Citation', singular: 'citation', read: Permissions.citationRead, module: 'citations' },
  names: { recordType: 'Name', singular: 'name', read: Permissions.nameRead },
  locations: { recordType: 'Location', singular: 'location', read: Permissions.locationRead },
};

/** The area of a record type the API names, or undefined for one this app has no screen for. */
export const areaOf = (recordType: string): RelationshipArea | undefined =>
  (Object.keys(relationshipAreas) as RelationshipArea[]).find((a) => relationshipAreas[a].recordType === recordType);

export const relationshipsQuery = (area: RelationshipArea, recordNumber: number) =>
  queryOptions({
    queryKey: ['relationships', area, recordNumber],
    queryFn: ({ signal }) => {
      const params = { path: { recordNumber } };
      switch (area) {
        case 'incidents':
          return unwrap(() => api.GET('/api/v1/incidents/by-number/{recordNumber}/relationships', { signal, params }));
        case 'arrests':
          return unwrap(() => api.GET('/api/v1/arrests/by-number/{recordNumber}/relationships', { signal, params }));
        case 'citations':
          return unwrap(() => api.GET('/api/v1/citations/by-number/{recordNumber}/relationships', { signal, params }));
        case 'names':
          return unwrap(() => api.GET('/api/v1/names/by-number/{recordNumber}/relationships', { signal, params }));
        case 'locations':
          return unwrap(() => api.GET('/api/v1/locations/by-number/{recordNumber}/relationships', { signal, params }));
      }
    },
  });

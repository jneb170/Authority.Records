// A connection's mappings, sample and crosswalks over /api/v1/interfaces/connections/{id} (InterfaceMappingApiEndpoints.cs,
// roadmap 1G.0 PRs 4 and 7). Reading takes interface.read; a draft, its lines and a sample interface.configure; putting one
// live interface.activate; opening the sample, the preview and answering a code interface.content as well. The sample and
// the preview are content: each reading of them is recorded, so they are read when asked for, not when the window comes back.
import { queryOptions, type QueryClient } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';
import { interfaceKeys } from './api';

export type Mapping = components['schemas']['InterfaceMappingDto'];
export type MappingLine = components['schemas']['InterfaceMappingLineDto'];
export type OurField = components['schemas']['InterfaceMappingFieldDto'];
export type ChangeKind = MappingLine['change'];
export type FieldKind = OurField['kind'];
export type DatePattern = NonNullable<MappingLine['pattern']>;
export type UnitConversion = NonNullable<MappingLine['conversion']>;
export type LetterCase = NonNullable<MappingLine['case']>;
export type MappingStatus = Mapping['version']['status'];
export type SampleSummary = components['schemas']['InterfaceMappingSampleSummaryDto'];
export type SampleField = components['schemas']['InterfaceSampleFieldDto'];
export type Suggestion = components['schemas']['InterfaceMappingSuggestionDto'];
export type Preview = components['schemas']['InterfaceMappingPreviewDto'];
export type PreviewItem = components['schemas']['InterfacePreviewItemDto'];
export type PreviewValue = components['schemas']['InterfacePreviewValueDto'];
export type OnRecent = components['schemas']['InterfaceMappingOnRecentDto'];
export type RecentMessage = components['schemas']['InterfaceRecentMessageDto'];
export type Crosswalk = components['schemas']['InterfaceCrosswalkDto'];
export type CrosswalkEntry = components['schemas']['InterfaceCrosswalkEntryDto'];
export type Disposition = CrosswalkEntry['disposition'];

/** A message type by its key and version. */
export interface TypeRef {
  key: string;
  version: number;
}

/** Under the connection's own key, so whatever reads the connection again reads these again; the content ones are apart. */
export const mappingKeys = {
  mappings: (id: string) => [...interfaceKeys.detail(id), 'mapping'] as const,
  mapping: (id: string, mappingId: string) => [...interfaceKeys.detail(id), 'mapping', mappingId] as const,
  crosswalks: (id: string) => [...interfaceKeys.detail(id), 'crosswalks'] as const,
  sample: (id: string, sampleId: string) => ['interfaces', 'sample', id, sampleId] as const,
  previews: (id: string) => ['interfaces', 'preview', id] as const,
};

export const mappingQuery = (id: string, mappingId: string) =>
  queryOptions({
    queryKey: mappingKeys.mapping(id, mappingId),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/interfaces/connections/{id}/mappings/{mappingId}', {
          params: { path: { id, mappingId } },
          signal,
        }),
      ),
  });

/** The sample opened: its fields with examples, and the matches suggested. A replaced sample has another id, so another key. */
export const sampleQuery = (id: string, sample: Pick<SampleSummary, 'id' | 'messageTypeKey' | 'messageTypeVersion'>) =>
  queryOptions({
    queryKey: mappingKeys.sample(id, sample.id),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/interfaces/connections/{id}/samples/{messageTypeKey}/{messageTypeVersion}', {
          params: {
            path: { id, messageTypeKey: sample.messageTypeKey, messageTypeVersion: sample.messageTypeVersion },
          },
          signal,
        }),
      ),
    staleTime: Infinity,
    refetchOnWindowFocus: false,
  });

/** A version, as saved, run on the sample. Another revision or another sample is another key. */
export const previewQuery = (id: string, mapping: Mapping) =>
  queryOptions({
    queryKey: [...mappingKeys.previews(id), mapping.version.id, mapping.version.revision, mapping.sample?.id] as const,
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/interfaces/connections/{id}/mappings/{mappingId}/preview', {
          params: { path: { id, mappingId: mapping.version.id } },
          signal,
        }),
      ),
    refetchOnWindowFocus: false,
  });

/** A version, as saved, run on the last messages that came, beside the live one. Each run is recorded: never made by itself again (RecentMessagesScreen.tsx, for a version that changed). */
export const onRecentQuery = (id: string, version: Pick<Mapping['version'], 'id' | 'revision'>, isAskedFor = true) =>
  queryOptions({
    enabled: isAskedFor,
    queryKey: [...mappingKeys.previews(id), 'recent', version.id, version.revision] as const,
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/interfaces/connections/{id}/mappings/{mappingId}/recent', {
          params: { path: { id, mappingId: version.id } },
          signal,
        }),
      ),
    // It shows what messages said: dropped with the page.
    gcTime: 0,
    retry: false,
    refetchOnWindowFocus: false,
  });

export const crosswalksQuery = (id: string) =>
  queryOptions({
    queryKey: mappingKeys.crosswalks(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/interfaces/connections/{id}/crosswalks', { params: { path: { id } }, signal })),
    // A message held a moment ago has put its codes on these lists, and what says so leads here: never from the cache.
    refetchOnMount: 'always',
  });

export const startDraft = (id: string, type: TypeRef, copyFromMappingId?: string) =>
  unwrap(() =>
    api.POST('/api/v1/interfaces/connections/{id}/mappings', {
      params: { path: { id } },
      body: {
        messageTypeKey: type.key,
        messageTypeVersion: type.version,
        copyFromMappingId: copyFromMappingId ?? null,
      },
    }),
  );

export const saveLines = (id: string, mappingId: string, lines: MappingLine[], expectedRevision: number) =>
  unwrap(() =>
    api.PUT('/api/v1/interfaces/connections/{id}/mappings/{mappingId}/lines', {
      params: { path: { id, mappingId } },
      body: { lines, expectedRevision },
    }),
  );

/** `acceptanceGoesOn`: the connection's automatic acceptance goes on under the new version; without it, it stops. */
export const putLive = (id: string, mappingId: string, expectedRevision: number, acceptanceGoesOn = false) =>
  unwrap(() =>
    api.POST('/api/v1/interfaces/connections/{id}/mappings/{mappingId}/put-live', {
      params: { path: { id, mappingId } },
      body: { expectedRevision, acceptanceGoesOn },
    }),
  );

export const discardDraft = (id: string, mappingId: string, expectedRevision: number) =>
  unwrap(() =>
    api.POST('/api/v1/interfaces/connections/{id}/mappings/{mappingId}/discard', {
      params: { path: { id, mappingId } },
      body: { expectedRevision },
    }),
  );

/** The file goes as it is, with its own type: the server takes no form for a sample. */
export const uploadSample = (id: string, type: TypeRef, file: Blob, contentType: string) =>
  unwrap(() =>
    api.PUT('/api/v1/interfaces/connections/{id}/samples/{messageTypeKey}/{messageTypeVersion}', {
      params: { path: { id, messageTypeKey: type.key, messageTypeVersion: type.version } },
      body: file as unknown as string,
      bodySerializer: (body) => body as unknown as BodyInit,
      headers: { 'Content-Type': contentType },
    }),
  );

export const answerCode = (
  id: string,
  listKey: string,
  body: components['schemas']['SetInterfaceCrosswalkEntryRequest'],
) =>
  unwrap(() =>
    api.PUT('/api/v1/interfaces/connections/{id}/crosswalks/{listKey}/entries', {
      params: { path: { id, listKey } },
      body,
    }),
  );

/**
 * After a change to a mapping: the version as answered, and what it touches (the versions, the connection's steps) read again.
 * Another version kept from before is read again when it is shown: the one that was live has ended once this one is.
 */
export async function mappingChanged(queryClient: QueryClient, id: string, mapping: Mapping): Promise<void> {
  const key = mappingKeys.mapping(id, mapping.version.id);
  await queryClient.cancelQueries({ queryKey: key, exact: true });
  queryClient.setQueryData(key, mapping);
  await Promise.all([
    queryClient.invalidateQueries({ queryKey: interfaceKeys.detail(id), exact: true }),
    queryClient.invalidateQueries({ queryKey: interfaceKeys.mappings(id) }),
    queryClient.invalidateQueries({
      queryKey: mappingKeys.mappings(id),
      predicate: (q) => !q.queryKey.includes(mapping.version.id),
    }),
  ]);
}

/** After an answer: the crosswalk as answered, and the counts and previews that follow the answers read again when shown. */
export async function codesChanged(queryClient: QueryClient, id: string): Promise<void> {
  await Promise.all([
    queryClient.invalidateQueries({ queryKey: mappingKeys.crosswalks(id) }),
    queryClient.invalidateQueries({ queryKey: mappingKeys.previews(id) }),
    queryClient.invalidateQueries({ queryKey: interfaceKeys.activity }),
  ]);
}

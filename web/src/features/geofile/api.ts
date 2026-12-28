// The agency's area layers and their boundaries, for the screens that load them (roadmap 1.12, D14 to D16 and D22;
// Modules.Records.UI/Api/AreaApiEndpoints.cs). Reading takes location.read, every change admin.geofile. Boundaries are never changed once
// loaded, so what was read of a version stays right until the version goes.
import { queryOptions, skipToken, type QueryClient } from '@tanstack/react-query';
import { areaLayersRoot, reportCatalogKey } from '../../api/areaLayers';
import { api, postFormWithProgress, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';

export type { AreaLayer } from '../../api/areaLayers';
export type AreaVersion = components['schemas']['AreaVersionDto'];
export type Area = components['schemas']['AreaDto'];
export type AreaImport = components['schemas']['AreaImportDto'];
export type AreaFileProblem = components['schemas']['AreaFileProblem'];
export type SaveAreaLayerRequest = components['schemas']['SaveAreaLayerRequest'];
export type UpdateAreaLayerRequest = components['schemas']['UpdateAreaLayerRequest'];

/** A layer's versions, the latest date first, drafts among them. */
export const areaVersionsQuery = (layerId: string) =>
  queryOptions({
    queryKey: [...areaLayersRoot, layerId, 'versions'] as const,
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/area-layers/{id}/versions', { signal, params: { path: { id: layerId } } })),
  });

/** The areas of a version with their shapes, for the drawing: megabytes for a city's census tracts, so read once. */
export const areaShapesQuery = (layerId: string, versionId: string | undefined) =>
  queryOptions({
    queryKey: [...areaLayersRoot, layerId, 'shapes', versionId] as const,
    queryFn: versionId
      ? ({ signal }) =>
          unwrap(() =>
            api.GET('/api/v1/area-layers/{id}/versions/{versionId}/areas', {
              signal,
              params: { path: { id: layerId, versionId }, query: { geometry: true } },
            }),
          )
      : skipToken,
    staleTime: Infinity,
  });

/** Reads the layers and versions again, not the shapes, which no change moves. The reports offer the layers, so their catalog goes stale too. */
export const refreshAreaLayers = (queryClient: QueryClient) => {
  void queryClient.invalidateQueries({ queryKey: reportCatalogKey });
  return queryClient.invalidateQueries({ queryKey: areaLayersRoot, predicate: (q) => q.queryKey[2] !== 'shapes' });
};

export const createAreaLayer = (body: SaveAreaLayerRequest) => unwrap(() => api.POST('/api/v1/area-layers', { body }));

export const updateAreaLayer = (id: string, body: UpdateAreaLayerRequest) =>
  unwrap(() => api.PUT('/api/v1/area-layers/{id}', { params: { path: { id } }, body }));

export interface BoundaryUpload {
  file: File;
  format: 'GeoJson' | 'AddressRanges';
  effectiveOn: string;
  codeProperty?: string | undefined;
  nameProperty?: string | undefined;
  parentCodeProperty?: string | undefined;
}

export function loadBoundaries(layerId: string, upload: BoundaryUpload, signal?: AbortSignal) {
  const form = new FormData();
  form.append('format', upload.format);
  form.append('effectiveOn', upload.effectiveOn);
  for (const name of ['codeProperty', 'nameProperty', 'parentCodeProperty'] as const) {
    const value = upload[name];
    if (value) form.append(name, value);
  }
  form.append('file', upload.file, upload.file.name);
  return postFormWithProgress<AreaImport>(
    `/api/v1/area-layers/${encodeURIComponent(layerId)}/versions`,
    form,
    signal ? { signal } : {},
  );
}

export const activateVersion = (layerId: string, versionId: string, replacesVersionId: string | undefined) =>
  unwrap(() =>
    api.POST('/api/v1/area-layers/{id}/versions/{versionId}/activate', {
      params: { path: { id: layerId, versionId } },
      body: { replacesVersionId: replacesVersionId ?? null },
    }),
  );

export const deleteDraft = (layerId: string, versionId: string) =>
  unwrap(() =>
    api.DELETE('/api/v1/area-layers/{id}/versions/{versionId}', { params: { path: { id: layerId, versionId } } }),
  );

export const rederiveReports = (layerId: string, body: components['schemas']['RederiveAreasRequest']) =>
  unwrap(() => api.POST('/api/v1/area-layers/{id}/rederive', { params: { path: { id: layerId } }, body }));

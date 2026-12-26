// The agency's area layers (roadmap 1.12, D14; Modules.Records.UI/Api/AreaApiEndpoints.cs): what the screens that load them
// (features/geofile), the Locations list's filter and the reports' area filter read alike. Features do not import each other, so it lives here.
import { queryOptions, skipToken } from '@tanstack/react-query';
import { api, unwrap } from './client';
import type { components } from './schema.gen';

export type AreaLayer = components['schemas']['AreaLayerDto'];

/** Everything read of the layers: a change to one refreshes it all. */
export const areaLayersRoot = ['area-layers'] as const;

/** The reports a reader may run (features/reports/api.ts): each offers the layers in force, so a change to a layer refreshes it too. */
export const reportCatalogKey = ['reports', 'catalog'] as const;

/** All the agency's layers by name, those with no boundaries in force too. */
export const allAreaLayersQuery = queryOptions({
  queryKey: areaLayersRoot,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/area-layers', { signal })),
  staleTime: 10 * 60_000,
});

/** The layers with boundaries in force, for a filter. */
export const areaLayersQuery = queryOptions({
  ...allAreaLayersQuery,
  select: (layers) => layers.filter((l) => l.inForceVersionId),
});

/** The areas of a layer as they are in force, by code. */
export const layerAreasQuery = (layer: Pick<AreaLayer, 'id' | 'inForceVersionId'> | undefined) => {
  const versionId = layer?.inForceVersionId;
  return queryOptions({
    queryKey: [...areaLayersRoot, layer?.id, 'areas', versionId] as const,
    queryFn:
      layer && versionId
        ? ({ signal }) =>
            unwrap(() =>
              api.GET('/api/v1/area-layers/{id}/versions/{versionId}/areas', {
                signal,
                params: { path: { id: layer.id, versionId } },
              }),
            )
        : skipToken,
    staleTime: 10 * 60_000,
  });
};

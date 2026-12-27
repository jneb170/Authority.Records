// The boundaries the page draws on: the areas of a layer as they are in force, with their shapes. A city's census tracts
// are megabytes, so the list is read first (the reports' filter reads it too) and the shapes only for a layer small
// enough to draw with every code written (BoundaryDrawing's `mostLabels`). Reading takes location.read.
import { useQuery } from '@tanstack/react-query';
import { layerAreasQuery, type AreaLayer } from '../../api/areaLayers';
import { areaShapesQuery, type Area } from '../geofile/api';
import { mostLabels } from '../geofile/BoundaryDrawing';

export interface AreaShapes {
  /** The layer's areas by code, without their shapes; undefined while they are read and for no layer. */
  list: readonly { code: string; name: string }[] | undefined;
  /** The same areas with their shapes; undefined while they are read, for no layer, and for one too large to draw. */
  shapes: readonly Area[] | undefined;
}

export function useAreaShapes(
  layer: Pick<AreaLayer, 'id' | 'inForceVersionId'> | undefined,
  enabled: boolean,
): AreaShapes {
  const list = useQuery({ ...layerAreasQuery(layer), enabled: enabled && layer !== undefined });
  const drawable = list.data !== undefined && list.data.length > 0 && list.data.length <= mostLabels;
  const shapes = useQuery({
    ...areaShapesQuery(layer?.id ?? '', drawable ? (layer?.inForceVersionId ?? undefined) : undefined),
    enabled: enabled && drawable,
  });
  return { list: list.data, shapes: shapes.data && shapes.data.length > 0 ? shapes.data : undefined };
}

// The boundaries the page draws on: the areas of a layer as they are in force, with their shapes. A city's census tracts
// are megabytes, so the list is read first (the reports' filter reads it too) and the shapes only for a layer small
// enough to draw (BoundaryDrawing's `mostLabels`). Reading takes location.read.
import { useQuery } from '@tanstack/react-query';
import { layerAreasQuery, type AreaLayer } from '../../api/areaLayers';
import { areaShapesQuery, type Area } from '../geofile/api';
import { mostLabels } from '../geofile/BoundaryDrawing';

/**
 * Why there are, or are not, shapes to draw: being read; not read, for a failure; more areas than are drawn; none, as a
 * layer loaded as address ranges has none; or here.
 */
export type ShapesState = 'loading' | 'failed' | 'too-many' | 'no-shapes' | 'drawn';

export interface AreaShapes {
  /** The layer's areas by code, without their shapes; undefined while they are read and for no layer. */
  list: readonly { code: string; name: string }[] | undefined;
  /** The same areas with their shapes, at least one of them drawable; undefined in every state but 'drawn'. */
  shapes: readonly Area[] | undefined;
  /** For a layer; 'no-shapes' without one. */
  state: ShapesState;
}

export function useAreaShapes(
  layer: Pick<AreaLayer, 'id' | 'inForceVersionId'> | undefined,
  enabled: boolean,
): AreaShapes {
  const list = useQuery({ ...layerAreasQuery(layer), enabled: enabled && layer !== undefined });
  const drawable = list.data !== undefined && list.data.length > 0 && list.data.length <= mostLabels;
  const read = useQuery({
    ...areaShapesQuery(layer?.id ?? '', drawable ? (layer?.inForceVersionId ?? undefined) : undefined),
    enabled: enabled && drawable,
  });
  const shapes = drawable && read.data?.some((a) => a.geometry && a.box) ? read.data : undefined;
  const state = (): ShapesState => {
    if (shapes) return 'drawn';
    if (list.isLoading || read.isLoading) return 'loading';
    if ((list.error && !list.data) || (read.error && !read.data)) return 'failed';
    return (list.data?.length ?? 0) > mostLabels ? 'too-many' : 'no-shapes';
  };
  return { list: list.data, shapes, state: state() };
}

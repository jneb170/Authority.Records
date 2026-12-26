// A layer of four beats and its versions, as the server gives them, for this folder's tests.
import type { Area, AreaLayer, AreaVersion } from './api';

export const districts: AreaLayer = {
  id: '11111111-1111-4111-8111-111111111111',
  kind: 'District',
  name: 'Patrol districts',
  parentLayerId: null,
  usableInPublicOutputs: false,
  version: 1,
  versions: 1,
  drafts: 0,
  inForceVersionId: 'd1',
};
export const beats: AreaLayer = {
  ...districts,
  id: '22222222-2222-4222-8222-222222222222',
  kind: 'Beat',
  name: 'Patrol beats',
  parentLayerId: districts.id,
  usableInPublicOutputs: true,
  version: 3,
  versions: 2,
  drafts: 1,
  inForceVersionId: 'v1',
};

export const active: AreaVersion = {
  id: 'v1',
  layerId: beats.id,
  status: 'Active',
  effectiveOn: '2026-01-01',
  inForceToday: true,
  inForceThrough: null,
  replacedByVersionId: null,
  format: 'GeoJson',
  fileName: 'beats-2026.geojson',
  fileBytes: 2048,
  fileSha256: 'ab',
  areaCount: 2,
  addressRangeCount: 0,
  refusedCount: 0,
  farFromAgency: false,
  box: { south: 33, west: -96.8, north: 33.1, east: -96.6 },
  loadedAtUtc: '2025-12-20T18:00:00Z',
  loadedBy: 'Ada Admin',
  activatedAtUtc: '2025-12-21T18:00:00Z',
  activatedBy: 'Ada Admin',
  reportsToRederive: null,
};
export const draft: AreaVersion = {
  ...active,
  id: 'v2',
  status: 'Draft',
  effectiveOn: '2027-01-01',
  inForceToday: false,
  fileName: 'beats-2027.geojson',
  activatedAtUtc: null,
  activatedBy: null,
};

/** A square area a tenth of a degree wide, `column` tenths east of -96.8. */
export function square(code: string, column: number, over: Partial<Area> = {}): Area {
  const [west, east, south, north] = [-96.8 + column / 10, -96.7 + column / 10, 33, 33.1];
  return {
    code,
    name: code,
    parentCode: '1',
    addressRanges: 0,
    box: { south, west, north, east },
    geometry: {
      type: 'MultiPolygon',
      coordinates: [
        [
          [
            [west, south],
            [east, south],
            [east, north],
            [west, north],
            [west, south],
          ],
        ],
      ],
    },
    ...over,
  };
}

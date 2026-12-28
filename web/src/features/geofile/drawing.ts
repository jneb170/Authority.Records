// A version's shapes as a drawing: where each goes on a sheet of a fixed form, with no map behind it. An area is a GeoJSON MultiPolygon,
// longitude first (AreaGeometryDto). A city is small enough that a degree of longitude can stand for one length across all of it.
import type { Area } from './api';

export interface Box {
  south: number;
  west: number;
  north: number;
  east: number;
}

/** The sheet, in the drawing's own units: four by three. */
export const sheet = { width: 1000, height: 750 } as const;
const margin = 30;

type Ring = readonly (readonly number[])[];

export function boxOf(boxes: readonly (Box | null | undefined)[]): Box | undefined {
  const known = boxes.filter((b) => b !== null && b !== undefined);
  if (known.length === 0) return undefined;
  return {
    south: Math.min(...known.map((b) => b.south)),
    west: Math.min(...known.map((b) => b.west)),
    north: Math.max(...known.map((b) => b.north)),
    east: Math.max(...known.map((b) => b.east)),
  };
}

export type Project = (lng: number, lat: number) => [x: number, y: number];

/** The box in the middle of the sheet, as large as it fits, north up. */
export function projection(box: Box): Project {
  const across = Math.cos((((box.south + box.north) / 2) * Math.PI) / 180);
  const width = Math.max((box.east - box.west) * across, 1e-9);
  const height = Math.max(box.north - box.south, 1e-9);
  const scale = Math.min((sheet.width - 2 * margin) / width, (sheet.height - 2 * margin) / height);
  const left = (sheet.width - width * scale) / 2;
  const top = (sheet.height - height * scale) / 2;
  return (lng, lat) => [left + (lng - box.west) * across * scale, top + (box.north - lat) * scale];
}

const ringPath = (ring: Ring, project: Project) =>
  `${ring
    .map((point, i) => {
      const [x, y] = project(point[0] ?? 0, point[1] ?? 0);
      return `${i === 0 ? 'M' : 'L'}${x.toFixed(1)} ${y.toFixed(1)}`;
    })
    .join('')}Z`;

/** The area's whole shape as one path, its holes too (drawn with the even-odd rule); undefined for an area of address ranges. */
export const pathOf = (area: Pick<Area, 'geometry'>, project: Project): string | undefined =>
  area.geometry?.coordinates.flatMap((polygon) => polygon.map((ring) => ringPath(ring, project))).join('');

/**
 * A point inside the area for its code, which the middle of its box is not where a beat bends round another: the middle of the widest stretch
 * within it, looking across at a few heights.
 */
export function labelPoint(area: Pick<Area, 'geometry' | 'box'>): { lng: number; lat: number } | undefined {
  const { geometry, box } = area;
  if (!geometry || !box) return undefined;
  let best: { lng: number; lat: number; width: number } | undefined;
  for (const part of [0.5, 0.35, 0.65, 0.2, 0.8]) {
    const lat = box.south + (box.north - box.south) * part;
    for (const polygon of geometry.coordinates) {
      const crossings = polygon.flatMap((ring) => crossingsAt(ring, lat)).sort((a, b) => a - b);
      for (let i = 0; i + 1 < crossings.length; i += 2) {
        const [from, to] = [crossings[i] ?? 0, crossings[i + 1] ?? 0];
        // The middle height is best unless another is clearly wider.
        const width = (to - from) * (part === 0.5 ? 1.25 : 1);
        if (!best || width > best.width) best = { lng: (from + to) / 2, lat, width };
      }
    }
  }
  return best && { lng: best.lng, lat: best.lat };
}

function crossingsAt(ring: Ring, lat: number): number[] {
  const found: number[] = [];
  for (let i = 0; i + 1 < ring.length; i++) {
    const [ax = 0, ay = 0] = ring[i] ?? [];
    const [bx = 0, by = 0] = ring[i + 1] ?? [];
    if (ay > lat !== by > lat) found.push(ax + ((lat - ay) / (by - ay)) * (bx - ax));
  }
  return found;
}

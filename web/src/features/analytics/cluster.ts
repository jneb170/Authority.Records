// Points clustered at agency zoom (D21): records near each other on screen are drawn as one marker with their count, so
// a week of activity reads as places rather than a pile of pins. A grid of screen cells in Web Mercator: points in the
// same cell at the map's zoom are one cluster. From `exactFromZoom` on, only points at the very same coordinates are
// grouped (several records at one address), so every other record has its own marker.

export interface Point {
  lat: number;
  lng: number;
}

export interface Cluster<T extends Point> {
  /** A stable key for the cluster at this zoom. */
  key: string;
  /** Where its marker goes: the mean of its points. */
  lat: number;
  lng: number;
  points: T[];
}

/** The tile size of Web Mercator at zoom 0, in pixels. */
const tile = 256;

/** A point's position in world pixels at a zoom. */
export function worldPixels(p: Point, zoom: number): { x: number; y: number } {
  const scale = tile * 2 ** zoom;
  const sin = Math.min(Math.max(Math.sin((p.lat * Math.PI) / 180), -0.9999), 0.9999);
  return {
    x: ((p.lng + 180) / 360) * scale,
    y: (0.5 - Math.log((1 + sin) / (1 - sin)) / (4 * Math.PI)) * scale,
  };
}

export function clusterPoints<T extends Point>(
  points: readonly T[],
  zoom: number,
  cellPx = 56,
  exactFromZoom = 17,
): Cluster<T>[] {
  const cells = new Map<string, T[]>();
  for (const p of points) {
    let key: string;
    if (zoom >= exactFromZoom) {
      key = `${p.lat.toFixed(6)},${p.lng.toFixed(6)}`;
    } else {
      const { x, y } = worldPixels(p, zoom);
      key = `${Math.floor(x / cellPx)}:${Math.floor(y / cellPx)}`;
    }
    const cell = cells.get(key);
    if (cell) cell.push(p);
    else cells.set(key, [p]);
  }
  return [...cells.entries()].map(([key, members]) => ({
    key,
    lat: members.reduce((s, p) => s + p.lat, 0) / members.length,
    lng: members.reduce((s, p) => s + p.lng, 0) / members.length,
    points: members,
  }));
}

/** The box that holds every point, for fitting the map to them; undefined for none. */
export function bounds(
  points: readonly Point[],
): { north: number; south: number; east: number; west: number } | undefined {
  if (points.length === 0) return undefined;
  let north = -90;
  let south = 90;
  let east = -180;
  let west = 180;
  for (const p of points) {
    north = Math.max(north, p.lat);
    south = Math.min(south, p.lat);
    east = Math.max(east, p.lng);
    west = Math.min(west, p.lng);
  }
  return { north, south, east, west };
}

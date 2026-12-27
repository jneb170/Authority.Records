// The hot-spot squares (roadmap 2.8) as the map, the drawing and the list all name and choose them, and the records of
// one square. The server sends a square's edges and its count, never a record: a square's records come from the activity
// map's own read (the records the reader may open, with their links), made only when a square is chosen.
import type { AnalyticsHotSpots, AnalyticsMapMarker, AnalyticsMapWindow, HotSpotCell } from './api';

export const cellKey = (c: HotSpotCell) => `${c.south},${c.west}`;

export const cellBox = ({ south, west, north, east }: HotSpotCell) => ({ south, west, north, east });

/** "12 incidents", or "12 records" where arrests or citations are counted with them. */
export const counted = (n: number, onlyIncidents: boolean) =>
  `${n.toLocaleString()} ${onlyIncidents ? 'incident' : 'record'}${n === 1 ? '' : 's'}`;

/** "12 records in this square: press to list them": what a square is called where it is chosen. */
export const squareName = (c: HotSpotCell) => `${counted(c.count, false)} in this square: press to list them`;

/** The activity map's windows that end today, shortest first, with their days. */
const windowDays: readonly [AnalyticsMapWindow, number][] = [
  ['Last7Days', 7],
  ['Last28Days', 28],
  ['Last90Days', 90],
];

/** How many days one of those windows holds. */
export const windowDaysOf = (window: AnalyticsMapWindow) => windowDays.find(([w]) => w === window)?.[1] ?? 90;

/** The shortest of the map's windows that holds the squares' days, or the longest there is. */
export const windowFor = (days: number): AnalyticsMapWindow =>
  windowDays.find(([, held]) => held >= days)?.[0] ?? 'Last90Days';

/** The records of a square among those the map read: of the kinds and the days it counts, inside its edges, newest first. */
export function recordsIn(cell: HotSpotCell, hot: AnalyticsHotSpots, markers: readonly AnalyticsMapMarker[]) {
  return markers
    .filter(
      (m) =>
        (m.recordType === 'Incident' ||
          (m.recordType === 'Arrest' && hot.includesArrests) ||
          (m.recordType === 'Citation' && hot.includesCitations)) &&
        m.date >= hot.from &&
        m.date <= hot.to &&
        m.lat >= cell.south &&
        m.lat < cell.north &&
        m.lng >= cell.west &&
        m.lng < cell.east,
    )
    .reverse();
}

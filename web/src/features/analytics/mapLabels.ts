// How a mapped record reads: its type in words and as a letter on its marker (so a layer is never told by colour alone),
// and where it opens.
import type { AnalyticsMapMarker } from './api';

export const recordTypes = ['Incident', 'Arrest', 'Citation'] as const;
export type MappedType = (typeof recordTypes)[number];

const paths: Record<string, string> = { Incident: 'incidents', Arrest: 'arrests', Citation: 'citations' };

/** "incidents", the record type's path under /app. */
export const recordPath = (recordType: string) => paths[recordType] ?? 'incidents';

/** "I", "A", "C" on a single record's marker. */
export const typeLetter = (recordType: string) => recordType.charAt(0).toUpperCase();

/** "Incident 26-004102", a marker's tooltip. */
export const markerTitle = (m: AnalyticsMapMarker) => `${m.recordType} ${m.label}`;

export const typeLabels: Record<MappedType, string> = {
  Incident: 'Incidents',
  Arrest: 'Arrests',
  Citation: 'Citations',
};

// The records of a hot-spot square among those the activity map read: of the kinds and days the squares count, inside its
// edges, newest first; and which of the map's windows holds the squares' days.
import { expect, it } from 'vitest';
import type { AnalyticsHotSpots, AnalyticsMapMarker } from './api';
import { counted, recordsIn, windowFor } from './hotSpots';

const cell = { south: 33, west: -96.8, north: 33.01, east: -96.79, count: 2 };
const hot = {
  from: '2026-10-01',
  to: '2026-12-27',
  includesArrests: false,
  includesCitations: false,
} as AnalyticsHotSpots;
const marker = (recordId: string, over: Partial<AnalyticsMapMarker> = {}): AnalyticsMapMarker => ({
  recordType: 'Incident',
  recordId,
  recordNumber: 1,
  label: recordId,
  lat: 33.005,
  lng: -96.795,
  date: '2026-11-01',
  atUtc: null,
  dateEstimated: false,
  ...over,
});

it('takes the records inside the edges, the south and west ones included, newest first', () => {
  const markers = [
    marker('first', { lat: 33, lng: -96.8 }),
    marker('on-the-north-edge', { lat: 33.01 }),
    marker('on-the-east-edge', { lng: -96.79 }),
    marker('last', { date: '2026-12-27' }),
  ];
  expect(recordsIn(cell, hot, markers).map((m) => m.recordId)).toEqual(['last', 'first']);
});

it('takes only the days and the kinds the squares count', () => {
  const markers = [
    marker('before', { date: '2026-09-30' }),
    marker('incident'),
    marker('arrest', { recordType: 'Arrest' }),
    marker('citation', { recordType: 'Citation' }),
  ];
  const ids = (over: Partial<AnalyticsHotSpots>) =>
    recordsIn(cell, { ...hot, ...over }, markers).map((m) => m.recordId);
  expect(ids({})).toEqual(['incident']);
  expect(ids({ includesArrests: true })).toEqual(['arrest', 'incident']);
  expect(ids({ includesCitations: true })).toEqual(['citation', 'incident']);
});

it("reads the shortest of the map's windows that holds the squares' days, or the longest there is", () => {
  expect([7, 8, 28, 29, 90, 180].map(windowFor)).toEqual([
    'Last7Days',
    'Last28Days',
    'Last28Days',
    'Last90Days',
    'Last90Days',
    'Last90Days',
  ]);
});

it('names what is counted', () => {
  expect([counted(1, true), counted(2, true), counted(1, false)]).toEqual(['1 incident', '2 incidents', '1 record']);
});

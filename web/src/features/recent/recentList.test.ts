// How the Recent panel groups the user's records and what it says of each (roadmap 5.1).
import { describe, expect, it } from 'vitest';
import type { RecentRecord } from './api';
import { recentDetail, recentGroups, recentTitle, recentWhen, zoneName } from './recentList';

const record = (over: Partial<RecentRecord>): RecentRecord => ({
  recordType: 'Incident',
  recordId: over.identifier ?? 'r',
  recordNumber: 1,
  identifier: '26-000001',
  detail: null,
  nameType: null,
  fullName: null,
  dateOfBirth: null,
  status: null,
  lastAtUtc: null,
  pinned: false,
  ...over,
});
const zone = { timeZone: 'America/Chicago', clock: '24h' };
/** 27 Dec 2026, 00:30 in Chicago: already the 27th there, and 06:30 UTC. */
const now = Date.UTC(2026, 11, 27, 6, 30);

describe('what a row says', () => {
  it.each([
    [{ recordType: 'Incident', identifier: '26-004613', status: 'Draft' }, 'Incident 26-004613', 'Report · Draft'],
    [{ recordType: 'Arrest', identifier: '#10000', status: 'Active' }, 'Arrest #10000', 'Arrest · Active'],
    [
      { recordType: 'Warrant', identifier: 'W-1', status: 'ReturnedUnserved' },
      'Warrant W-1',
      'Warrant · Returned unserved',
    ],
    [
      { recordType: 'Name', identifier: 'Carter, Marcus', detail: 'born 03/12/1994', nameType: 'Person' },
      'Carter, Marcus',
      'Person · born 03/12/1994',
    ],
    [{ recordType: 'Name', identifier: 'Lone Star Pawn', nameType: 'Business' }, 'Lone Star Pawn', 'Business'],
    [{ recordType: 'Location', identifier: 'City Hall', detail: '1520 K Ave' }, 'City Hall', 'Place · 1520 K Ave'],
    [
      { recordType: 'Vehicle', identifier: '2019 Toyota Camry', detail: 'TX KXR4821' },
      '2019 Toyota Camry',
      'Vehicle · TX KXR4821',
    ],
    [{ recordType: 'PropertyItem', identifier: '#12', detail: 'Dell Latitude' }, '#12', 'Property · Dell Latitude'],
  ])('%o', (over, title, detail) => {
    expect(recentTitle(record(over))).toBe(title);
    expect(recentDetail(record(over))).toBe(detail);
  });
});

describe('the groups', () => {
  const early = record({ identifier: '26-000009', lastAtUtc: '2026-12-27T06:05:00Z' });
  const evening = record({
    recordType: 'Name',
    recordId: 'n',
    identifier: 'Carter, Marcus',
    lastAtUtc: '2026-12-27T05:59:00Z',
  });
  const older = record({ recordType: 'Location', recordId: 'l', lastAtUtc: '2026-12-23T20:00:00Z' });
  const oldest = record({ recordType: 'Vehicle', recordId: 'v', lastAtUtc: '2026-12-01T20:00:00Z' });
  const list = { items: [early, evening, older, oldest], pinnedItems: [] };
  const said = (...args: Parameters<typeof recentGroups>) =>
    recentGroups(...args).map((g) => [g.label, ...g.rows.map((r) => `${r.item.recordType} ${r.when}`)]);

  it("are by the agency's own day, with a time while it tells something and a date after that", () => {
    expect(said(list, 'all', zone, now)).toEqual([
      ['Today', 'Incident 00:05'],
      ['Yesterday, Dec 26', 'Name 23:59'],
      ['Earlier', 'Location Dec 23', 'Vehicle Dec 1'],
    ]);
    // The same instants an hour west are all on the 26th.
    expect(said(list, 'all', { timeZone: 'America/Denver', clock: '12h' }, now)[0]).toEqual([
      'Today',
      'Incident 11:05 PM',
      'Name 10:59 PM',
    ]);
  });

  it('lead with the pinned records, which are not listed twice', () => {
    const pinned = { ...evening, pinned: true };
    const never = record({ recordType: 'Case', recordId: 'c', pinned: true });
    expect(
      said(
        { items: [early, { ...evening, pinned: true }], pinnedItems: [pinned, { ...early, pinned: true }, never] },
        'all',
        zone,
        now,
      ),
    ).toEqual([['Pinned', 'Name Dec 26', 'Incident 00:05', 'Case ']]);
  });

  it('hold only the kinds the filter asks for', () => {
    expect(said(list, 'people', zone, now)).toEqual([['Yesterday, Dec 26', 'Name 23:59']]);
    expect(said(list, 'reports', zone, now)).toEqual([['Today', 'Incident 00:05']]);
    expect(said({ items: [early], pinnedItems: [older] }, 'vehicles', zone, now)).toEqual([]);
  });
});

it('says the time for today and the date otherwise where there are no headings', () => {
  expect(recentWhen({ lastAtUtc: '2026-12-27T06:05:00Z' }, zone, now)).toBe('00:05');
  expect(recentWhen({ lastAtUtc: '2026-12-27T05:59:00Z' }, zone, now)).toBe('Dec 26');
  expect(recentWhen({ lastAtUtc: null }, zone, now)).toBe('');
  expect(zoneName('America/Chicago', now)).toBe('CST');
});

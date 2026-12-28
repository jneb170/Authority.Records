import {
  formatClockTime,
  formatInstant,
  formatInstantRange,
  resolveLocal,
  toLocalInput,
  toOffsetIso,
  otherZoneLabel,
  zoneAbbreviation,
  zoneAbbreviationFor,
} from './zonedTime';

const chicago = 'America/Chicago';

describe('resolveLocal', () => {
  it('finds the one instant of an ordinary time', () => {
    const r = resolveLocal('2026-11-26T13:40', chicago);
    expect(r).toEqual({ kind: 'exact', instant: Date.UTC(2026, 10, 26, 19, 40), offset: -360 });
  });

  it('finds both instants of a time in the repeated hour (fall back)', () => {
    const r = resolveLocal('2026-11-01T01:30', chicago);
    expect(r?.kind).toBe('ambiguous');
    if (r?.kind !== 'ambiguous') return;
    expect(r.earlier.offset).toBe(-300); // daylight
    expect(r.later.offset).toBe(-360); // standard
  });

  it('flags a time in the skipped hour (spring forward) and gives the shifted instant', () => {
    const r = resolveLocal('2026-03-08T02:30', chicago);
    expect(r?.kind).toBe('nonexistent');
    if (r?.kind !== 'nonexistent') return;
    expect(toLocalInput(r.shifted.instant, chicago)).toBe('2026-03-08T03:30');
  });

  it('rejects text that is not a datetime-local value', () => {
    expect(resolveLocal('26/11/2026 13:40', chicago)).toBeUndefined();
  });
});

describe('round trip', () => {
  it('shows an instant in the zone and writes it back with the same offset', () => {
    const instant = Date.UTC(2026, 6, 4, 2, 15);
    const local = toLocalInput(instant, chicago);
    expect(local).toBe('2026-07-03T21:15');
    const r = resolveLocal(local, chicago);
    expect(r?.kind === 'exact' && toOffsetIso(r.instant, r.offset)).toBe('2026-07-03T21:15:00-05:00');
  });
});

describe('formatInstant', () => {
  it('follows the agency clock', () => {
    const instant = Date.UTC(2026, 10, 26, 19, 40);
    expect(formatInstant(instant, chicago, '24h')).toContain('13:40');
    expect(formatInstant(instant, chicago, '12h')).toMatch(/01:40\s?PM/);
  });
});

describe('formatClockTime', () => {
  it('gives the time of day in the zone with the agency clock and no date', () => {
    const instant = Date.UTC(2026, 10, 26, 19, 40);
    expect(formatClockTime(instant, chicago, '24h')).toBe('13:40 CST');
    expect(formatClockTime(instant, chicago, '12h')).toMatch(/^01:40\s?PM CST$/);
  });
});

describe('formatInstantRange', () => {
  const range = (from: string, to: string, clock = '24h') =>
    formatInstantRange(Date.parse(from), Date.parse(to), chicago, clock);

  it('says once what both ends share', () => {
    expect(range('2026-12-18T10:30:00Z', '2026-12-18T13:10:00Z')).toBe('Dec 18, 2026, 04:30 to 07:10 CST');
    expect(range('2026-12-24T04:00:00Z', '2026-12-24T13:00:00Z')).toBe('Dec 23, 22:00 to Dec 24, 2026, 07:00 CST');
    expect(range('2027-01-01T04:00:00Z', '2027-01-01T07:00:00Z')).toBe('Dec 31, 2026, 22:00 to Jan 1, 2027, 01:00 CST');
    expect(range('2026-12-18T17:30:00Z', '2026-12-18T19:10:00Z', '12h')).toMatch(
      /^Dec 18, 2026, 11:30\sAM to 01:10\sPM CST$/,
    );
  });

  it('names the zone twice when the clocks change between them', () => {
    // 1 November 2026: 01:30 CDT, then 01:30 CST an hour later.
    expect(range('2026-11-01T06:30:00Z', '2026-11-01T07:30:00Z')).toBe('Nov 1, 2026, 01:30 CDT to 01:30 CST');
  });
});

describe('zoneAbbreviation', () => {
  it('gives the zone by the short name people use, for the season', () => {
    expect(zoneAbbreviation(Date.UTC(2026, 11, 26, 4, 16), chicago)).toBe('CST');
    expect(zoneAbbreviation(Date.UTC(2026, 6, 4, 18), chicago)).toBe('CDT');
    expect(zoneAbbreviation(Date.UTC(2026, 6, 4, 18), 'America/Phoenix')).toBe('MST');
  });
});

describe('zoneAbbreviationFor', () => {
  const now = Date.UTC(2026, 11, 27, 5);

  it('names the zone at the time entered', () => {
    expect(zoneAbbreviationFor('2026-12-25T22:16', chicago, now)).toBe('CST');
    expect(zoneAbbreviationFor('2026-07-04T22:16', chicago, now)).toBe('CDT');
  });

  it('names both in the hour that comes twice, and the one after the gap in the hour that is skipped', () => {
    expect(zoneAbbreviationFor('2026-11-01T01:30', chicago, now)).toBe('CDT/CST');
    expect(zoneAbbreviationFor('2026-03-08T02:30', chicago, now)).toBe('CDT');
  });

  it('goes by the date while the time is missing or half typed, and by now while the field is empty', () => {
    expect(zoneAbbreviationFor('2026-07-04T', chicago, now)).toBe('CDT');
    expect(zoneAbbreviationFor('2026-07-04T14', chicago, now)).toBe('CDT');
    expect(zoneAbbreviationFor('', chicago, now)).toBe('CST');
    expect(zoneAbbreviationFor('T1430', chicago, now)).toBe('CST');
  });

  it('keeps to a name while a year is being typed, never an old offset', () => {
    for (const year of ['0002', '0020', '0202', '1890'])
      expect(zoneAbbreviationFor(`${year}-07-04T`, chicago, now), year).toBe('CST');
  });
});

describe('otherZoneLabel', () => {
  it('names a stored zone only when it is not one of the agency’s own', () => {
    expect(otherZoneLabel('EST', chicago)).toBe('EST');
    for (const own of ['CST', 'CDT', chicago, '', null, undefined])
      expect(otherZoneLabel(own, chicago), String(own)).toBeUndefined();
  });

  it('knows its own zone by the server’s label, where the browser’s differs, and by its id', () => {
    for (const own of ['AST', 'ADT', 'AKST', 'AKDT'])
      expect(otherZoneLabel(own, 'America/Anchorage'), own).toBeUndefined();
    expect(otherZoneLabel('CST', 'Pacific/Guam')).toBeUndefined();
    expect(otherZoneLabel('CST', 'America/Anchorage')).toBe('CST');
    expect(otherZoneLabel('UTC-06:00', chicago, chicago)).toBeUndefined();
    expect(otherZoneLabel('EST', chicago, 'America/New_York')).toBe('EST');
    // The same letters on another clock are another zone; another name for the same clock is not.
    expect(otherZoneLabel('CST', 'Pacific/Guam', chicago)).toBe('CST');
    expect(otherZoneLabel('AST', 'America/Anchorage', 'America/Puerto_Rico')).toBe('AST');
    expect(otherZoneLabel('CST', chicago, 'US/Central')).toBeUndefined();
    expect(otherZoneLabel('CST', chicago, 'Not/AZone')).toBeUndefined();
  });
});

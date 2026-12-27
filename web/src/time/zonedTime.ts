// Wall-clock times in an IANA zone, for entering and showing instants as the record's zone sees them (#134). The API
// takes an instant with its offset plus the zone id (UpdateIncidentRequest.OccurredOn, OccurredOnTimeZoneId). Times
// in the hour a clock change repeats or skips are handled by the agency's settings (AmbiguousLocalTime,
// NonexistentLocalTime; LocalTimeEntryModes.cs), never by a hard-coded rule.

/**
 * An instant from the API. The DTOs carry UTC as a DateTime. One read from the database is written with a "Z"
 * ("2026-11-26T13:17:40.4438632Z"); one that never was, or that an older server wrote, may have no zone designator,
 * which Date.parse would read as the browser's local time. Read that as UTC; a value with a "Z" or an offset is
 * taken as it says.
 */
export function utcInstant(value: string): number {
  return Date.parse(/(Z|[+-]\d{2}:?\d{2})$/i.test(value) ? value : `${value}Z`);
}

/** The zone's offset from UTC, in minutes, at an instant. */
export function offsetMinutes(timeZone: string, instant: number): number {
  const parts = new Intl.DateTimeFormat('en-US', { timeZone, timeZoneName: 'longOffset' }).formatToParts(instant);
  const name = parts.find((p) => p.type === 'timeZoneName')?.value ?? 'GMT';
  const match = /GMT([+-])(\d{2}):?(\d{2})?/.exec(name);
  if (!match) return 0;
  const minutes = Number(match[2]) * 60 + Number(match[3] ?? 0);
  return match[1] === '-' ? -minutes : minutes;
}

/** "2026-11-26T13:40" (as a datetime-local input gives it) for an instant in a zone. */
export function toLocalInput(instant: number, timeZone: string): string {
  const parts = Object.fromEntries(
    new Intl.DateTimeFormat('en-CA', {
      timeZone,
      year: 'numeric',
      month: '2-digit',
      day: '2-digit',
      hour: '2-digit',
      minute: '2-digit',
      hourCycle: 'h23',
    })
      .formatToParts(instant)
      .map((p) => [p.type, p.value]),
  );
  return `${parts.year}-${parts.month}-${parts.day}T${parts.hour}:${parts.minute}`;
}

export type LocalTimeResult =
  | { kind: 'exact'; instant: number; offset: number }
  | { kind: 'ambiguous'; earlier: { instant: number; offset: number }; later: { instant: number; offset: number } }
  | { kind: 'nonexistent'; shifted: { instant: number; offset: number } };

/** Every instant at which the zone's clock reads `local` ("YYYY-MM-DDTHH:mm"). */
export function resolveLocal(local: string, timeZone: string): LocalTimeResult | undefined {
  const match = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2})$/.exec(local);
  if (!match) return undefined;
  const [, y, mo, d, h, mi] = match.map(Number) as [number, number, number, number, number, number];
  const wall = Date.UTC(y, mo - 1, d, h, mi);
  // The two offsets in force within a day either side cover any clock change.
  const candidates = new Set([offsetMinutes(timeZone, wall - 86_400_000), offsetMinutes(timeZone, wall + 86_400_000)]);
  const hits = [...candidates]
    .map((offset) => ({ instant: wall - offset * 60_000, offset }))
    .filter((c) => offsetMinutes(timeZone, c.instant) === c.offset)
    .sort((a, b) => a.instant - b.instant);
  if (hits.length === 1) return { kind: 'exact', ...(hits[0] as { instant: number; offset: number }) };
  if (hits.length === 2)
    return {
      kind: 'ambiguous',
      earlier: hits[0] as { instant: number; offset: number },
      later: hits[1] as { instant: number; offset: number },
    };
  // In the skipped hour: the same wall time read with the offset before the gap lands after it.
  const before = offsetMinutes(timeZone, wall - 86_400_000);
  const instant = wall - before * 60_000;
  return { kind: 'nonexistent', shifted: { instant, offset: offsetMinutes(timeZone, instant) } };
}

/** An instant as ISO 8601 with the given offset: "2026-11-26T13:40:00-06:00". */
export function toOffsetIso(instant: number, offset: number): string {
  const local = new Date(instant + offset * 60_000).toISOString().slice(0, 19);
  const sign = offset < 0 ? '-' : '+';
  const abs = Math.abs(offset);
  return `${local}${sign}${String(Math.floor(abs / 60)).padStart(2, '0')}:${String(abs % 60).padStart(2, '0')}`;
}

/** An instant for display in a zone, with the agency's 12- or 24-hour clock and the zone's abbreviation. */
export function formatInstant(instant: number, timeZone: string, timeDisplayFormat: string): string {
  return new Intl.DateTimeFormat('en-US', {
    timeZone,
    year: 'numeric',
    month: 'short',
    day: 'numeric',
    hour: '2-digit',
    minute: '2-digit',
    hourCycle: timeDisplayFormat === '12h' ? 'h12' : 'h23',
    timeZoneName: 'short',
  }).format(instant);
}

/** The time of day of an instant in a zone, with the agency's 12- or 24-hour clock and the zone's abbreviation. */
export function formatClockTime(instant: number, timeZone: string, timeDisplayFormat: string): string {
  return new Intl.DateTimeFormat('en-US', {
    timeZone,
    hour: '2-digit',
    minute: '2-digit',
    hourCycle: timeDisplayFormat === '12h' ? 'h12' : 'h23',
    timeZoneName: 'short',
  }).format(instant);
}

/** The zone's short name at an instant, as people say it: "CST", "CDT" ("GMT-9" where the browser has no name for it). */
export function zoneAbbreviation(instant: number, timeZone: string): string {
  const parts = new Intl.DateTimeFormat('en-US', { timeZone, hour: '2-digit', timeZoneName: 'short' }).formatToParts(
    instant,
  );
  return parts.find((p) => p.type === 'timeZoneName')?.value ?? timeZone;
}

/**
 * The short name of the zone a date-and-time field's value is on, to stand beside the time: at the time entered once it
 * is whole ("CDT/CST" in the hour that comes twice when the clocks go back), at noon of the date while only the date
 * is in, and at this moment while the field is empty or half typed.
 */
export function zoneAbbreviationFor(local: string, timeZone: string, now: number = Date.now()): string {
  const read = resolveLocal(local, timeZone) ?? resolveLocal(`${local.slice(0, 10)}T12:00`, timeZone);
  // A year half typed (0002, 0202) is no date to name a zone by: old years have offsets ("GMT-5:50:36"), not names.
  if (!read || Number(local.slice(0, 4)) < 1970) return zoneAbbreviation(now, timeZone);
  if (read.kind === 'exact') return zoneAbbreviation(read.instant, timeZone);
  if (read.kind === 'nonexistent') return zoneAbbreviation(read.shifted.instant, timeZone);
  return `${zoneAbbreviation(read.earlier.instant, timeZone)}/${zoneAbbreviation(read.later.instant, timeZone)}`;
}

/** The calendar date of an instant in a zone: "Dec 18, 2026". */
export function formatInstantDate(instant: number, timeZone: string): string {
  return new Intl.DateTimeFormat('en-US', { timeZone, year: 'numeric', month: 'short', day: 'numeric' }).format(
    instant,
  );
}

/**
 * The first and last dates of a range, for one phrase: the last is left out when both are the same day, and the first goes
 * without its year when the last has the same one.
 */
export function formatInstantDates(from: number, to: number, timeZone: string): [first: string, last?: string] {
  const [first, last] = [formatInstantDate(from, timeZone), formatInstantDate(to, timeZone)];
  if (first === last) return [first];
  return [first.slice(-4) === last.slice(-4) ? first.slice(0, first.lastIndexOf(',')) : first, last];
}

/**
 * From one instant to another in a zone, saying once what both share: "Dec 18, 2026, 04:30 to 07:10 CST" on one date,
 * "Dec 23, 22:00 to Dec 24, 2026, 07:00 CST" over midnight. The zone's abbreviation is given twice where a clock change
 * falls between them.
 */
export function formatInstantRange(from: number, to: number, timeZone: string, timeDisplayFormat: string): string {
  const zoneName = (instant: number) => formatClockTime(instant, timeZone, timeDisplayFormat).split(' ').at(-1) ?? '';
  const time = (instant: number) =>
    formatClockTime(instant, timeZone, timeDisplayFormat).split(' ').slice(0, -1).join(' ');
  const [startDate, endDate] = formatInstantDates(from, to, timeZone);
  const start = zoneName(from) === zoneName(to) ? time(from) : `${time(from)} ${zoneName(from)}`;
  const end = `${time(to)} ${zoneName(to)}`;
  return endDate ? `${startDate}, ${start} to ${endDate}, ${end}` : `${startDate}, ${start} to ${end}`;
}

/** The words' first letters, as the server names a zone (AgencyTimeZone.Abbreviation): "Alaska Standard Time" is AST. */
const zoneInitials = (instant: number, timeZone: string) =>
  (
    new Intl.DateTimeFormat('en-US', { timeZone, timeZoneName: 'long' })
      .formatToParts(instant)
      .find((p) => p.type === 'timeZoneName')?.value ?? ''
  )
    .split(' ')
    .map((word) => word.charAt(0).toUpperCase())
    .join('');

/**
 * The zone a stored time carries ("EST") when it is not `timeZone`: the record was entered on another zone's clock.
 * Undefined when it is this zone's, or none is stored. The label is the server's, which for a few zones is not the
 * browser's (Alaska's is AST there and AKST here), so both are this zone's own; `storedId`, the stored zone's id,
 * settles it where the record has one: Alaska's AST is not Puerto Rico's, and two ids of one clock are one zone.
 */
export function otherZoneLabel(
  stored: string | null | undefined,
  timeZone: string,
  storedId?: string | null,
): string | undefined {
  if (!stored || stored === timeZone || storedId === timeZone) return undefined;
  const year = new Date().getUTCFullYear();
  const winterAndSummer = [Date.UTC(year, 0, 15), Date.UTC(year, 6, 15)];
  if (storedId && isKnownZone(storedId))
    return winterAndSummer.every((t) => offsetMinutes(storedId, t) === offsetMinutes(timeZone, t)) ? undefined : stored;
  const own = winterAndSummer.flatMap((t) => [zoneAbbreviation(t, timeZone), zoneInitials(t, timeZone)]);
  return own.includes(stored) ? undefined : stored;
}

const isKnownZone = (timeZone: string) => {
  try {
    new Intl.DateTimeFormat('en-US', { timeZone });
    return true;
  } catch {
    return false;
  }
};

/** The note under a time that is still on another zone's clock. */
export const recordedInAnotherZone = (zone: string) =>
  `Recorded in ${zone}. A changed time is entered on this agency’s clock.`;

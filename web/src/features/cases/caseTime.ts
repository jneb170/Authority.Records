// The dates a case shows. Instants (…AtUtc) come from the API in UTC without a zone and are shown in the agency's
// zone; due dates and "today" are agency dates ("2026-11-30") and are shown as they are, never converted.
import { utcInstant } from '../../time/zonedTime';

const monthDay = new Intl.DateTimeFormat('en-US', { timeZone: 'UTC', year: 'numeric', month: 'short', day: 'numeric' });

/** An agency date ("2026-11-30") as "Nov 30, 2026"; anything else as it came. */
export function formatAgencyDate(date: string): string {
  const m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(date);
  if (!m) return date;
  return monthDay.format(Date.UTC(Number(m[1]), Number(m[2]) - 1, Number(m[3])));
}

/** The date, in the agency's zone, of an instant the API wrote in UTC ("Nov 30, 2026"). */
export function formatInstantDate(utc: string, timeZone: string): string {
  return new Intl.DateTimeFormat('en-US', { timeZone, year: 'numeric', month: 'short', day: 'numeric' }).format(
    utcInstant(utc),
  );
}

/** Whole days from an instant to now (the classic page's `(int)(DateTime.UtcNow - asked).TotalDays`), never negative. */
export function daysSince(utc: string, now: number = Date.now()): number {
  return Math.max(0, Math.floor((now - utcInstant(utc)) / 86_400_000));
}

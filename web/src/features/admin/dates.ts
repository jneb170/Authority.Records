// Calendar dates on the structure screens. The structure routes take and give agency-local dates (`yyyy-MM-dd`, an
// assignment's end date its last day; OrganizationApiEndpoints.cs), so "today" is the agency's date in its time zone
// (IAgencyClock.Today on the server), never the browser's, and a date is read from its text, never through
// `new Date(...)`, which would shift it by the browser's offset.

/** Today's date (`yyyy-MM-dd`) in an IANA time zone. */
export function todayIn(timeZone: string, now: number = Date.now()): string {
  // en-CA formats as YYYY-MM-DD.
  return new Intl.DateTimeFormat('en-CA', { timeZone, year: 'numeric', month: '2-digit', day: '2-digit' }).format(now);
}

/** Whether the text is a calendar date the API takes: `yyyy-MM-dd`, a real day. */
export function isCalendarDate(value: string): boolean {
  const m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(value);
  if (!m) return false;
  const [y, mo, d] = [Number(m[1]), Number(m[2]), Number(m[3])];
  if (y < 1 || mo < 1 || mo > 12 || d < 1) return false;
  // Day 0 of the next month is the last day of this one, in UTC so no offset moves it.
  return d <= new Date(Date.UTC(y, mo, 0)).getUTCDate();
}

const months = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];

/** "Dec 9, 2026" for an agency-local date ("2026-12-09"); anything else as it came. */
export function formatDate(value: string | null | undefined): string {
  const m = /^(\d{4})-(\d{2})-(\d{2})/.exec(value ?? '');
  if (!m) return value ?? '';
  return `${months[Number(m[2]) - 1]} ${Number(m[3])}, ${m[1]}`;
}

/** The days from one calendar date to a later one: 0 for the same day. */
export function daysUntil(from: string, to: string): number {
  // Both at midnight UTC, so no clock change makes a day shorter or longer.
  return Math.round((Date.parse(`${to}T00:00:00Z`) - Date.parse(`${from}T00:00:00Z`)) / 86_400_000);
}

/** The day after a calendar date. */
export function dayAfter(date: string): string {
  return new Date(Date.parse(`${date}T00:00:00Z`) + 86_400_000).toISOString().slice(0, 10);
}

/**
 * Whether a last day is near enough to be marked: from the agency's today, within the days its setting "Mark assignments about to
 * end" gives (`assignmentEndingNoticeDays`; 0 marks none).
 */
export function endsSoon(endsOn: string | null | undefined, today: string, noticeDays: number): endsOn is string {
  if (!endsOn || noticeDays <= 0) return false;
  return endsOn >= today && daysUntil(today, endsOn) <= noticeDays;
}

/** "ends today", "ends tomorrow", "ends in 5 days": a last day in words, for a mark beside the days themselves. */
export function endingWords(endsOn: string, today: string): string {
  const days = daysUntil(today, endsOn);
  if (days === 0) return 'ends today';
  if (days === 1) return 'ends tomorrow';
  return `ends in ${days} days`;
}

/** The same where the day is written nowhere else: "ends in 5 days, on Jan 4, 2027". */
export function endingOn(endsOn: string, today: string): string {
  const words = endingWords(endsOn, today);
  return daysUntil(today, endsOn) > 1 ? `${words}, on ${formatDate(endsOn)}` : words;
}

/** The days of something held from a day, or from the start (`startsOn` null), until a last day or for good; one day is said once. */
export function heldDays({ startsOn, endsOn }: { startsOn: string | null; endsOn: string | null }): string {
  if (startsOn === null) return endsOn === null ? 'For good' : `Until ${formatDate(endsOn)}`;
  if (startsOn === endsOn) return formatDate(startsOn);
  return endsOn === null ? `From ${formatDate(startsOn)}` : `${formatDate(startsOn)} to ${formatDate(endsOn)}`;
}

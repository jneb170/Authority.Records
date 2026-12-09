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

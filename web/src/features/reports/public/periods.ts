// The calendar periods a public table may be prepared for (D41: a whole month, quarter or year that has ended; the server
// also refuses one whose media blotters have not all closed, public-output-period-open), and how an output is named on
// the screens. Dates are agency-local calendar dates (YYYY-MM-DD), never instants.

export type PeriodKind = 'Month' | 'Quarter' | 'Year';

const monthNames = [
  'January',
  'February',
  'March',
  'April',
  'May',
  'June',
  'July',
  'August',
  'September',
  'October',
  'November',
  'December',
];
const shortMonths = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];

/** Today on the agency's calendar (en-CA formats as YYYY-MM-DD). */
export function todayIn(timeZone: string, now: number = Date.now()): string {
  return new Intl.DateTimeFormat('en-CA', { timeZone, year: 'numeric', month: '2-digit', day: '2-digit' }).format(now);
}

const pad = (n: number) => String(n).padStart(2, '0');

/** A YYYY-MM-DD date's year, month (1 to 12) and day. */
function ymd(date: string): [number, number, number] {
  const m = /^(\d{4})-(\d{2})-(\d{2})/.exec(date);
  return m ? [Number(m[1]), Number(m[2]), Number(m[3])] : [1970, 1, 1];
}

/** The calendar day before `date`. */
export function dayBefore(date: string): string {
  const [y, m, d] = ymd(date);
  const t = new Date(Date.UTC(y, m - 1, d - 1));
  return t.toISOString().slice(0, 10);
}

/**
 * The periods of a kind that have ended by `today`, most recent first: `count` of them, each with its first day (what the
 * API takes as `start`) and how it reads.
 */
export function endedPeriods(kind: PeriodKind, today: string, count: number): { start: string; label: string }[] {
  const [year, month] = ymd(today);
  const out: { start: string; label: string }[] = [];
  if (kind === 'Year') {
    for (let y = year - 1; out.length < count; y--) out.push({ start: `${y}-01-01`, label: String(y) });
  } else if (kind === 'Quarter') {
    let q = Math.floor((month - 1) / 3); // the current quarter, 0 to 3: the one before it is the last ended
    let y = year;
    while (out.length < count) {
      q -= 1;
      if (q < 0) {
        q = 3;
        y -= 1;
      }
      out.push({ start: `${y}-${pad(q * 3 + 1)}-01`, label: quarterLabel(y, q) });
    }
  } else {
    let m = month - 1; // 1-based: the month before the current one
    let y = year;
    while (out.length < count) {
      if (m < 1) {
        m = 12;
        y -= 1;
      }
      out.push({ start: `${y}-${pad(m)}-01`, label: `${monthNames[m - 1] ?? ''} ${y}` });
      m -= 1;
    }
  }
  return out;
}

/**
 * The ended periods offered, with `start` added where it is the first day of an ended period of the kind older than the
 * list reaches (a correction of an old issue starts there rather than on another period).
 */
export function offeredPeriods(
  kind: PeriodKind,
  today: string,
  count: number,
  start: string | undefined,
): { start: string; label: string }[] {
  const periods = endedPeriods(kind, today, count);
  if (!start || periods.some((p) => p.start === start)) return periods;
  const m = /^(\d{4})-(\d{2})-01$/.exec(start);
  const month = m ? Number(m[2]) : 0;
  const aligned =
    kind === 'Year'
      ? month === 1
      : kind === 'Quarter'
        ? month >= 1 && month <= 12 && month % 3 === 1
        : month >= 1 && month <= 12;
  const oldest = periods[periods.length - 1]?.start;
  return m && aligned && oldest && start < oldest ? [...periods, { start, label: periodLabel(kind, start) }] : periods;
}

const quarterLabel = (y: number, q: number) =>
  `Q${q + 1} ${y} (${shortMonths[q * 3] ?? ''} to ${shortMonths[q * 3 + 2] ?? ''})`;

/** How a period reads from its kind and first day: "November 2026", "Q3 2026 (Jul to Sep)", "2025". */
export function periodLabel(kind: string | null | undefined, start: string | null | undefined): string {
  const m = /^(\d{4})-(\d{2})-\d{2}/.exec(start ?? '');
  if (!m) return start ?? '';
  const y = Number(m[1]);
  const month = Number(m[2]);
  if (kind === 'Year') return String(y);
  if (kind === 'Quarter') return quarterLabel(y, Math.floor((month - 1) / 3));
  return `${monthNames[month - 1] ?? ''} ${y}`;
}

/** The kinds of period a public table may be prepared for, in the catalogue's words. */
export const periodKindLabels: Record<string, string> = { Month: 'A month', Quarter: 'A quarter', Year: 'A year' };

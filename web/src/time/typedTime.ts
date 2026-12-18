// A date and time as an officer types them (backlog-react-usability item 4): the time of day as 1430, 14:30 or 2:30p,
// on the agency's 24-hour wall clock, beside a date. The forms keep one value per date and time, shaped as a
// datetime-local input gives it ("2026-11-26T14:30"), so their checks (resolveLocal, the agency's ambiguous and
// nonexistent local-time settings) are unchanged. A value only half entered is kept as typed, never as blank, so a
// save cannot read a slip of the keyboard as a cleared time (isPartialDateTime).

const datePattern = /^\d{4}-\d{2}-\d{2}$/;
const dateTimePattern = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}$/;

const pad = (n: number) => String(n).padStart(2, '0');

/**
 * "HH:mm" for a time of day as typed, or undefined when it is not one. Takes 1430, 0930, 930, 14:30, 9.30, 14 (the
 * hour), and on a 12-hour clock 2:30p, 230pm, 2 PM, 12a (midnight) and 12p (noon). Spaces are ignored.
 */
export function parseTypedTime(text: string): string | undefined {
  let t = text.trim().toLowerCase().replace(/\s+/g, '');
  if (!t) return undefined;
  let meridiem: 'a' | 'p' | undefined;
  const suffix = /([ap])\.?(?:m\.?)?$/.exec(t);
  if (suffix) {
    meridiem = suffix[1] as 'a' | 'p';
    t = t.slice(0, suffix.index);
  }
  let hours: number;
  let minutes: number;
  let match: RegExpExecArray | null;
  if ((match = /^(\d{1,2})[:.](\d{2})$/.exec(t))) {
    hours = Number(match[1]);
    minutes = Number(match[2]);
  } else if (/^\d{3,4}$/.test(t)) {
    hours = Number(t.slice(0, -2));
    minutes = Number(t.slice(-2));
  } else if (/^\d{1,2}$/.test(t)) {
    hours = Number(t);
    minutes = 0;
  } else return undefined;
  if (minutes > 59) return undefined;
  if (meridiem) {
    if (hours < 1 || hours > 12) return undefined;
    hours = (hours % 12) + (meridiem === 'p' ? 12 : 0);
  } else if (hours > 23) return undefined;
  return `${pad(hours)}:${pad(minutes)}`;
}

/**
 * The form's value for a date and a typed time: "2026-11-26T14:30" when both are whole, "" when both are empty, and
 * otherwise what was typed ("2026-11-26T", "T14:30", "2026-11-26T25"; "?T…" for a date the browser holds half typed),
 * which no form reads as a time and isPartialDateTime reports.
 */
export function joinDateTime(date: string, timeText: string, dateHalfTyped = false): string {
  const typed = timeText.trim();
  if (!date && !dateHalfTyped && !typed) return '';
  const time = parseTypedTime(typed);
  if (datePattern.test(date) && !dateHalfTyped && time) return `${date}T${time}`;
  return `${dateHalfTyped ? '?' : date}T${typed}`;
}

/** The date ("yyyy-mm-dd", or "" when there is none) and the time as typed in a form's date-time value. */
export function splitDateTime(value: string | null | undefined): { date: string; time: string } {
  const v = value ?? '';
  const t = v.indexOf('T');
  if (t < 0) return { date: datePattern.test(v) ? v : '', time: '' };
  const date = v.slice(0, t);
  return { date: datePattern.test(date) ? date : '', time: v.slice(t + 1) };
}

/** True for a date-time value only half entered (a date without a time, a time without a date, a time not understood). */
export function isPartialDateTime(value: string | null | undefined): boolean {
  return Boolean(value) && !dateTimePattern.test(value ?? '');
}

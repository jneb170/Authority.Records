// Pure helpers for showing a name and searching by age. Dates of birth are calendar dates: the API writes them as a
// midnight with no zone ("1985-03-12T00:00:00"), so only the date part is read, never through `new Date(...)`, which
// would shift it by the browser's offset. "Today" is the agency's date in its time zone (IAgencyClock.Today on the
// server), never the browser's.

/** YYYY-MM-DD of a date the API wrote as a date-time, or undefined. */
export function calendarDate(value: string | null | undefined): string | undefined {
  const match = value ? /^(\d{4}-\d{2}-\d{2})/.exec(value) : null;
  return match?.[1];
}

/** Today's date (YYYY-MM-DD) in an IANA time zone. */
export function todayIn(timeZone: string, now: number = Date.now()): string {
  // en-CA formats as YYYY-MM-DD.
  return new Intl.DateTimeFormat('en-CA', { timeZone, year: 'numeric', month: '2-digit', day: '2-digit' }).format(now);
}

interface Ymd {
  y: number;
  m: number;
  d: number;
}

function parse(date: string): Ymd {
  const [y, m, d] = date.split('-').map(Number);
  return { y: y ?? 0, m: m ?? 1, d: d ?? 1 };
}

const pad = (n: number, width = 2) => String(n).padStart(width, '0');
const format = ({ y, m, d }: Ymd) => `${pad(y, 4)}-${pad(m)}-${pad(d)}`;
const daysIn = (y: number, m: number) => new Date(Date.UTC(y, m, 0)).getUTCDate();

/** As .NET's DateTime.AddYears: 29 February becomes 28 February in a year that has none. */
export function addYears(date: string, years: number): string {
  const { y, m, d } = parse(date);
  const year = y + years;
  return format({ y: year, m, d: Math.min(d, daysIn(year, m)) });
}

/** As .NET's DateTime.AddDays(1) on a calendar date. */
export function addDay(date: string): string {
  const { y, m, d } = parse(date);
  const next = new Date(Date.UTC(y, m - 1, d + 1));
  return format({ y: next.getUTCFullYear(), m: next.getUTCMonth() + 1, d: next.getUTCDate() });
}

/** Whole years from a date of birth to today; undefined without a date of birth or for one in the future. */
export function ageOn(dateOfBirth: string | undefined, today: string): number | undefined {
  if (!dateOfBirth) return undefined;
  // As the removed Blazor name pages did (NameDetails.razor, NameList.razor): `if (dob.AddYears(age) > today) age--`, with .NET's
  // AddYears, so someone born on 29 February turns a year older on 28 February in a year without one.
  let age = parse(today).y - parse(dateOfBirth).y;
  if (addYears(dateOfBirth, age) > today) age -= 1;
  return age >= 0 ? age : undefined;
}

/**
 * The date-of-birth bounds the list sends, after the ages are turned into dates exactly as the Blazor list did
 * (NameList.razor, ApplyFilters, removed in classic retirement B8d): a minimum age sets "born on or before today minus that many years", a maximum age
 * sets "born on or after today minus (max + 1) years, plus one day". An age replaces a typed date bound on its side.
 */
export function dateOfBirthRange(
  filters: {
    dobFrom?: string | undefined;
    dobTo?: string | undefined;
    ageMin?: number | undefined;
    ageMax?: number | undefined;
  },
  today: string | undefined,
): { from: string | undefined; to: string | undefined } {
  let from = filters.dobFrom;
  let to = filters.dobTo;
  // Without the agency's date an age cannot be turned into dates; the caller waits for the settings.
  if (today !== undefined) {
    if (filters.ageMin !== undefined) to = addYears(today, -filters.ageMin);
    if (filters.ageMax !== undefined) from = addDay(addYears(today, -(filters.ageMax + 1)));
  }
  return { from, to };
}

/** "Last, First Middle" for a person, the name as entered for a business. */
export function displayName(
  name: { nameType: string; lastOrBusinessName: string; firstName?: string | null; middleName?: string | null },
  suffix?: string,
): string {
  if (name.nameType === 'Business') return name.lastOrBusinessName;
  const given = [name.firstName, name.middleName].filter(Boolean).join(' ');
  const last = [name.lastOrBusinessName, suffix].filter(Boolean).join(' ');
  return given ? `${last}, ${given}` : last;
}

/** Height in inches as 5′ 11″ (written out for screen readers by the caller where it matters). */
export function formatHeight(inches: number | null | undefined): string | undefined {
  if (inches === null || inches === undefined) return undefined;
  const feet = Math.floor(inches / 12);
  return `${feet}′ ${inches % 12}″`;
}

/** A US-style date for display: 03/12/1985. Calendar dates have no zone, so none is applied. */
export function formatDate(date: string | undefined): string | undefined {
  if (!date) return undefined;
  const { y, m, d } = parse(date);
  return `${pad(m)}/${pad(d)}/${pad(y, 4)}`;
}

/**
 * An SSN shape (with or without dashes or spaces), or one unbroken run of five or more digits (a licence, FBI or
 * local number). Business names may hold short numbers, separately ("Unit 5 Apt 1234 Towing", "Studio 54 100"); a
 * name does not hold an unbroken run of five.
 */
export function looksLikeIdentifier(value: string) {
  return /\d{3}[- ]?\d{2}[- ]?\d{4}/.test(value) || /\d{5,}/.test(value);
}

/** The most words a name search reads (the server's `NameSearchTerm.MaxWords`); more is refused, not cut short. */
export const maxNameWords = 6;

/** What a name search box says when its term holds more than {@link maxNameWords} words. */
export const tooManyNameWordsText = `Enter at most ${maxNameWords} words.`;

/** Whether a name term holds more words than the server reads: split on white space and commas, as it splits them. */
export function tooManyNameWords(term: string | null | undefined): boolean {
  return (term ?? '').split(/[\s,]+/).filter(Boolean).length > maxNameWords;
}

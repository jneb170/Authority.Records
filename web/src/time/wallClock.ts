// A record's wall-clock time: the time on the clock in the zone it was entered in ("2026-11-20T14:30:00", with its
// zone's label beside it, as an arrest's arrestedAtZone or a citation's issuedAtZone): not a UTC instant. It is shown as
// it came, never converted, and never read with utcInstant or formatInstant (Documents/specs/web-arrests.md, "Times").

const shape = /^(\d{4})-(\d{2})-(\d{2})(?:T(\d{2}):(\d{2})(?::\d{2}(?:\.\d+)?)?)?$/;

const months = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];

/** The parts of a wall-clock value, or undefined when it is not one. */
export function wallClockParts(value: string | null | undefined) {
  const m = shape.exec(value ?? '');
  if (!m) return undefined;
  const [, y, mo, d, h, mi] = m;
  return { date: `${y}-${mo}-${d}`, time: h !== undefined ? `${h}:${mi}` : undefined };
}

/** "Nov 20, 2026" for the date part of a wall-clock value. */
export function formatWallDate(value: string | null | undefined): string {
  const p = wallClockParts(value);
  if (!p) return value ?? '';
  const [y, mo, d] = p.date.split('-').map(Number) as [number, number, number];
  return `${months[mo - 1]} ${d}, ${y}`;
}

/** "Nov 20, 2026, 14:30 CST" (or "02:30 PM" on a 12-hour clock); "Nov 20, 2026, time unknown" when only the date is known. */
export function formatWallClock(
  value: string | null | undefined,
  zone: string | null | undefined,
  timeDisplayFormat: string,
  timeUnknown = false,
): string {
  const p = wallClockParts(value);
  if (!p) return value ?? '';
  const date = formatWallDate(value);
  if (timeUnknown || !p.time) return `${date}, time unknown`;
  const [h, mi] = p.time.split(':').map(Number) as [number, number];
  const time =
    timeDisplayFormat === '12h'
      ? `${String(h % 12 === 0 ? 12 : h % 12).padStart(2, '0')}:${String(mi).padStart(2, '0')} ${h < 12 ? 'AM' : 'PM'}`
      : p.time;
  return [`${date}, ${time}`, zone].filter(Boolean).join(' ');
}

/** "2026-11-20T14:30", as a datetime-local input takes it. */
export function toWallInput(value: string | null | undefined): string {
  const p = wallClockParts(value);
  if (!p) return '';
  return `${p.date}T${p.time ?? '00:00'}`;
}

/** Whole years between a date of birth and a date ("yyyy-mm-dd"), or undefined when either is missing or the birth is later. */
export function ageOn(dateOfBirth: string | null | undefined, on: string | null | undefined): number | undefined {
  const b = wallClockParts(dateOfBirth);
  const o = wallClockParts(on);
  if (!b || !o) return undefined;
  const [by, bm, bd] = b.date.split('-').map(Number) as [number, number, number];
  const [oy, om, od] = o.date.split('-').map(Number) as [number, number, number];
  let age = oy - by;
  if (om < bm || (om === bm && od < bd)) age -= 1;
  return age < 0 ? undefined : age;
}

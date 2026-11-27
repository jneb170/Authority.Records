// "Done on": when a piece of work on a case was done, entered as the agency's wall-clock time and sent as an instant
// with its offset (LogCaseActivityRequest.PerformedAt). A time in the hour the clocks skip, or in the hour they repeat,
// follows the agency's settings (nonexistentLocalTime, ambiguousLocalTime), as the incident form does
// (features/incidents/incidentForm.ts; features do not import each other). The classic page refuses a time after now.
import type { AgencySettings } from '../../api/agency';
import { resolveLocal, toLocalInput, toOffsetIso } from '../../time/zonedTime';

export type TimeModes = Pick<AgencySettings, 'ambiguousLocalTime' | 'nonexistentLocalTime'>;
export type Occurrence = '' | 'earlier' | 'later';

/** Now, to the minute, on the agency's clock: the field's starting value. */
export const nowLocal = (zone: string, now: number = Date.now()) => toLocalInput(now, zone);

/** Whether the time typed falls in a repeated hour the agency asks about. */
export function needsOccurrence(local: string, zone: string, modes: TimeModes): boolean {
  return resolveLocal(local, zone)?.kind === 'ambiguous' && (modes.ambiguousLocalTime ?? 'Ask') === 'Ask';
}

/** What is wrong with the time typed, for its field; undefined when it can be sent. */
export function checkPerformed(
  local: string,
  occurrence: Occurrence,
  zone: string,
  modes: TimeModes,
  now: number = Date.now(),
): { field: 'when' | 'whenChoice'; message: string } | undefined {
  if (!local) return { field: 'when', message: 'Enter when the activity was done.' };
  const r = resolveLocal(local, zone);
  if (!r) return { field: 'when', message: 'Enter a date and time.' };
  if (r.kind === 'nonexistent' && (modes.nonexistentLocalTime ?? 'Reject') === 'Reject')
    return {
      field: 'when',
      message: `That time does not exist in ${zone}: the clocks went forward. Did you mean ${toLocalInput(r.shifted.instant, zone).replace('T', ' ')}?`,
    };
  if (r.kind === 'ambiguous' && (modes.ambiguousLocalTime ?? 'Ask') === 'Ask' && !occurrence)
    return { field: 'whenChoice', message: 'Choose which of the two times you mean.' };
  // The instant that would be sent: in a repeated hour the occurrence chosen, or the agency's default one.
  const pick = occurrence || (modes.ambiguousLocalTime === 'AssumeStandard' ? 'later' : 'earlier');
  const instant =
    r.kind === 'exact'
      ? r.instant
      : r.kind === 'nonexistent'
        ? r.shifted.instant
        : (pick === 'later' ? r.later : r.earlier).instant;
  // The field is to the minute: the current minute is not in the future.
  if (instant > Math.floor(now / 60_000) * 60_000 + 59_999)
    return { field: 'when', message: 'It cannot be in the future.' };
  return undefined;
}

/** The instant the time typed means, with its offset ("2026-11-20T14:30:00-06:00"); undefined when unreadable. */
export function performedIso(
  local: string,
  occurrence: Occurrence,
  zone: string,
  modes: TimeModes,
): string | undefined {
  const r = resolveLocal(local, zone);
  if (!r) return undefined;
  if (r.kind === 'exact') return toOffsetIso(r.instant, r.offset);
  if (r.kind === 'nonexistent') return toOffsetIso(r.shifted.instant, r.shifted.offset);
  const pick = occurrence || (modes.ambiguousLocalTime === 'AssumeStandard' ? 'later' : 'earlier');
  const chosen = pick === 'later' ? r.later : r.earlier;
  return toOffsetIso(chosen.instant, chosen.offset);
}

/** An agency date some days after another ("2026-11-27" + 7 → "2026-12-04"). */
export function addDays(date: string, days: number): string {
  const [y, m, d] = date.split('-').map(Number) as [number, number, number];
  return new Date(Date.UTC(y, m - 1, d + days)).toISOString().slice(0, 10);
}

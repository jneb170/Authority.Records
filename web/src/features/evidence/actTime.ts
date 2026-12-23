// When a custody act happened (roadmap 1.11, D8): left blank, it is now, the server's time. Entered, it is the agency's
// wall-clock time, sent as an instant with its offset; more than 15 minutes before now it is a late entry, which needs a
// reason (the server's EvidenceActRules decide; this only says so first). A time in the hour the clocks skip, or in the hour
// they repeat, follows the agency's settings, as the case activity's "Done on" does (features do not import each other).
import type { AgencySettings } from '../../api/agency';
import { resolveLocal, toLocalInput, toOffsetIso } from '../../time/zonedTime';

export type TimeModes = Pick<AgencySettings, 'ambiguousLocalTime' | 'nonexistentLocalTime'>;
export type Occurrence = '' | 'earlier' | 'later';

/** EvidenceItem.LateEntryAfter: an act recorded this long after it happened is a late entry. */
export const lateEntryMinutes = 15;

/** Whether the time typed falls in a repeated hour the agency asks about. */
export function needsOccurrence(local: string, zone: string, modes: TimeModes): boolean {
  return (
    Boolean(local) && resolveLocal(local, zone)?.kind === 'ambiguous' && (modes.ambiguousLocalTime ?? 'Ask') === 'Ask'
  );
}

function instantOf(local: string, occurrence: Occurrence, zone: string, modes: TimeModes) {
  const r = resolveLocal(local, zone);
  if (!r) return undefined;
  if (r.kind === 'exact') return r;
  if (r.kind === 'nonexistent') return r.shifted;
  const pick = occurrence || (modes.ambiguousLocalTime === 'AssumeStandard' ? 'later' : 'earlier');
  return pick === 'later' ? r.later : r.earlier;
}

export interface ActTimeCheck {
  field: 'when' | 'whenChoice' | 'reason';
  message: string;
}

/** What is wrong with a time typed, which may not be in the future; undefined when it can be sent, or is blank. */
export function checkPastTime(
  local: string,
  occurrence: Occurrence,
  zone: string,
  modes: TimeModes,
  now: number = Date.now(),
): ActTimeCheck | undefined {
  if (!local) return undefined;
  const r = resolveLocal(local, zone);
  if (!r) return { field: 'when', message: 'Enter a date and time.' };
  if (r.kind === 'nonexistent' && (modes.nonexistentLocalTime ?? 'Reject') === 'Reject')
    return {
      field: 'when',
      message: `That time does not exist in ${zone}: the clocks went forward. Did you mean ${toLocalInput(r.shifted.instant, zone).replace('T', ' ')}?`,
    };
  if (r.kind === 'ambiguous' && (modes.ambiguousLocalTime ?? 'Ask') === 'Ask' && !occurrence)
    return { field: 'whenChoice', message: 'Choose which of the two times you mean.' };
  const instant = instantOf(local, occurrence, zone, modes)?.instant;
  if (instant === undefined) return { field: 'when', message: 'Enter a date and time.' };
  // The field is to the minute: the current minute is not in the future.
  if (instant > Math.floor(now / 60_000) * 60_000 + 59_999)
    return { field: 'when', message: 'It cannot be in the future.' };
  return undefined;
}

/** What is wrong with the time typed and the reason given, for their fields; undefined when they can be sent. */
export function checkActTime(
  local: string,
  occurrence: Occurrence,
  reason: string,
  zone: string,
  modes: TimeModes,
  now: number = Date.now(),
): ActTimeCheck | undefined {
  if (!local) return undefined;
  if (!resolveLocal(local, zone))
    return { field: 'when', message: 'Enter a date and time, or leave both blank for now.' };
  const wrong = checkPastTime(local, occurrence, zone, modes, now);
  if (wrong) return wrong;
  const instant = instantOf(local, occurrence, zone, modes)?.instant ?? now;
  if (now - instant > lateEntryMinutes * 60_000 && !reason.trim())
    return {
      field: 'reason',
      message: `It is recorded more than ${lateEntryMinutes} minutes after it happened: say why.`,
    };
  return undefined;
}

/** The instant the time typed means, with its offset ("2026-12-19T14:30:00-06:00"); undefined for now (left blank). */
export function occurredAtIso(
  local: string,
  occurrence: Occurrence,
  zone: string,
  modes: TimeModes,
): string | undefined {
  if (!local) return undefined;
  const chosen = instantOf(local, occurrence, zone, modes);
  return chosen ? toOffsetIso(chosen.instant, chosen.offset) : undefined;
}

/** Today's date on the agency's clock ("2026-12-19"): the earliest a due date may be. */
export const todayIn = (zone: string, now: number = Date.now()) => toLocalInput(now, zone).slice(0, 10);

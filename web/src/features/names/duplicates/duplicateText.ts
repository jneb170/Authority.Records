// The words of the possible duplicate queue (classic retirement B9), as the Blazor NameDuplicates page said them: a
// name, a date of birth, when the scan last ran and what a scan did, and the range a page shows.
import type { DuplicatePage, DuplicateSide, ScanResult } from './duplicatesApi';
import { duplicatePageSize } from './duplicatesApi';

/** What an action on the queue did, to say above it. */
export type QueueOutcome =
  { kind: 'success' | 'info'; text: string } | { kind: 'error'; error: unknown; action: string };

/** "Smith, John A." or the business name, as the Blazor page formatted it (MatchStrengthDisplay.FormatName). */
export function displayName(side: Pick<DuplicateSide, 'lastOrBusinessName' | 'firstName' | 'middleName'>): string {
  const given = [side.firstName, side.middleName].filter(Boolean).join(' ');
  return [side.lastOrBusinessName, given].filter(Boolean).join(', ') || '(no name)';
}

/** A stored date of birth ("1994-03-12T00:00:00") as MM/DD/YYYY: a calendar date, never moved by a time zone. */
export function birthDate(value: string | null | undefined): string | undefined {
  const m = value ? /^(\d{4})-(\d{2})-(\d{2})/.exec(value) : null;
  return m ? `${m[2]}/${m[3]}/${m[1]}` : undefined;
}

/**
 * When the scan last ran and what it did. Its counts are of the whole index: when the server withholds them from this
 * reviewer (the index holds a name hidden from them, roadmap 1.3, D15), only when it ran.
 */
export function lastScanText(page: DuplicatePage, when: (utc: string) => string): string {
  if (!page.lastScanCompletedAtUtc)
    return 'The scan has not run yet. It runs in the background every hour, or now with "Scan now".';
  const at = `Last scan ${when(page.lastScanCompletedAtUtc)}`;
  if (page.lastScanCountsWithheld) return `${at}.`;
  return `${at}: ${count(page.lastNamesScanned, 'name')} checked, ${count(page.lastPairsFound, 'pair')} added, ${page.lastPairsClosed.toLocaleString()} taken off.`;
}

/** What "Scan now" did; its counts are already of what the reviewer may see (ScanNameDuplicatesHandler, D15). */
export function scanText(result: ScanResult): QueueOutcome {
  return result.alreadyRunning
    ? { kind: 'info', text: 'A scan is already running. Try again in a moment.' }
    : {
        kind: 'success',
        text: `Scan finished: ${count(result.namesScanned, 'name')} checked, ${count(result.pairsFound, 'pair')} added, ${result.pairsClosed.toLocaleString()} taken off.`,
      };
}

/** "26–50 of 61". */
export function rangeText(page: number, total: number): string {
  const first = (page - 1) * duplicatePageSize + 1;
  const last = Math.min(total, page * duplicatePageSize);
  return `${first.toLocaleString()}–${last.toLocaleString()} of ${total.toLocaleString()}`;
}

function count(n: number, one: string): string {
  return `${n.toLocaleString()} ${n === 1 ? one : `${one}s`}`;
}

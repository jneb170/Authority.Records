// The custody clocks of one arrest as they stand now, for its Custody part and its header (roadmap 4.13): one way of
// counting on from the same read, so the two never say different things.
import { useNow } from '../../time/useNow';
import type { ArrestCustodyRecord } from './api';
import { anyRuns, clockLines, mostPressingLine, type ClockLine } from './custodyClocks';
import { officeFrom } from './JuvenileCustody';

export function useCustodyClocks(
  record: ArrestCustodyRecord | undefined,
  /** When the record was read, by the browser's clock. */
  readAt: number,
  timeDisplayFormat: string,
): { lines: ClockLine[]; mostPressing: ClockLine | undefined } {
  const clocks = record ? [...record.clocks, ...(record.juvenile?.clocks ?? [])] : [];
  const context = { officeFrom: record && officeFrom(record) };
  const now = useNow(readAt, anyRuns(clocks));
  return {
    lines: clockLines(clocks, now, timeDisplayFormat, context),
    mostPressing: mostPressingLine(clocks, now, timeDisplayFormat, context),
  };
}

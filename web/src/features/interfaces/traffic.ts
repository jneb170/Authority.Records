// The days of a connection's counts (TrafficScreen.tsx): the server leaves out a day without a message, and the page lists it.
import type { TrafficRow } from './messages';

/** GetInterfaceTrafficValidator.MaxDays. */
export const mostDays = 31;

/** A row of the counts; one of a day without a message has no kind. */
export type TrafficLine = Omit<TrafficRow, 'messageType'> & { messageType: string | null };

/** The calendar date so many days on (`yyyy-MM-dd`), whatever the browser's zone. */
export function addDays(date: string, days: number): string {
  return new Date(Date.parse(`${date}T00:00:00Z`) + days * 86_400_000).toISOString().slice(0, 10);
}

/** Every day from the last back to the first, those to come left out, one with no message as a line of zeros. */
export function everyDay(rows: readonly TrafficRow[], from: string, to: string, today: string): TrafficLine[] {
  const lines: TrafficLine[] = [];
  // Dates of this form are in order as text.
  for (let day = to < today ? to : today; day >= from; day = addDays(day, -1)) {
    const ofDay = rows.filter((r) => r.day === day);
    if (ofDay.length > 0) lines.push(...ofDay);
    else
      lines.push({
        day,
        hourStartUtc: null,
        messageType: null,
        received: 0,
        used: 0,
        nothingNew: 0,
        held: 0,
        failed: 0,
        waiting: 0,
      });
  }
  return lines;
}

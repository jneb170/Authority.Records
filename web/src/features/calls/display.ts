// The words the call screens show for dispatch's values. They are dispatch's own, as sent: nothing here corrects one.
import { formatInstant, utcInstant } from '../../time/zonedTime';
import type { Call, CallListItem, ReportNeed } from './api';

export type AgencyTimes = { timeZoneId: string; timeDisplayFormat: string };

export const whenOf = (settings: AgencyTimes) => (utc: string) =>
  formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat);

/** The type dispatch closed the call as, else the one it was received as. */
export const typeOf = (c: Pick<CallListItem, 'typeClosed' | 'typeReceived'>) => c.typeClosed || c.typeReceived;

/** "Collin Creek Mall, 811 N Central Expy, Plano", of what dispatch sent; undefined when it sent none. */
export const whereOf = (c: Pick<CallListItem, 'placeName' | 'address' | 'city'>) =>
  [c.placeName, c.address, c.city].filter(Boolean).join(', ') || undefined;

export const needLabels: Record<ReportNeed, string> = {
  Needed: 'Report needed',
  NotNeeded: 'No report needed',
  NotSaid: 'Dispatch has not said',
};

/** What the list says of a call's reports: how many, else whether dispatch wants one. */
export function reportState(c: Pick<CallListItem, 'reports' | 'reportNeed'>): string {
  if (c.reports > 0) return c.reports === 1 ? '1 report' : `${c.reports} reports`;
  return c.reportNeed === 'Needed' ? 'Needs a report' : c.reportNeed === 'NotNeeded' ? 'None needed' : 'None';
}

/** The call's times in the order they happen, those dispatch sent. */
export function timesOf(c: Call): { label: string; utc: string }[] {
  const times: [string, string | null][] = [
    ['Received', c.callReceivedUtc],
    ['Dispatched', c.dispatchedUtc],
    ['En route', c.enrouteUtc],
    ['Arrived', c.arrivedUtc],
    ['Cleared', c.clearedUtc],
  ];
  return times.flatMap(([label, utc]) => (utc ? [{ label, utc }] : []));
}

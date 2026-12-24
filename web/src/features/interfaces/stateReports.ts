// How the agency's monthly reports to the state (NIBRS submissions, roadmap 1.15) stand, for the message monitor
// (GET /api/v1/interfaces/state-reports, interface.read; Modules.Records.UI/Api/InterfaceDeliveryApiEndpoints.cs, roadmap 1G.0 PR 16).
// They are read from the submissions themselves and name no record. How many reports one holds comes only to who may open it.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';
import { formatDate } from '../admin/dates';
import { monthName, parseMonthKey } from '../nibrs/labels';
import { count } from './messages';

export type StateReports = components['schemas']['StateReportsDto'];
export type StateReport = components['schemas']['StateReportStandingDto'];
export type StateReportCounts = NonNullable<StateReport['reports']>;

export const stateReportsQuery = queryOptions({
  queryKey: ['interface-state-reports'] as const,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/interfaces/state-reports', { signal })),
  // They are worked on elsewhere, so a page opened again reads them again.
  refetchOnMount: 'always',
});

/** What an unfinished one waits for, after its name: "November 2026, submission 5: made, and waits for a person to send it." */
export function whatItWaitsFor(r: StateReport, when: (utc: string) => string): string {
  switch (r.step) {
    case 'Preparing':
      return 'its file is being made.';
    case 'NotPrepared':
      return `its file could not be made, so a person has to make it again.${r.problem ? ` ${r.problem}` : ''}`;
    case 'NothingToSend':
      return 'there is nothing in it to send, so a person has to look at it.';
    case 'ToSend':
      return 'its file is made, and waits for a person to send it to the state.';
    case 'NotRecorded':
      return `its file was taken out${r.fileTakenUtc ? ` ${when(r.fileTakenUtc)}` : ''}, and nobody has recorded that it was sent.`;
    case 'AwaitingState':
      // What has no answer can be the word that there was nothing to report, which is not one of its reports.
      return r.reports && r.reports.noAnswer > 0 && !r.reports.isZeroReport
        ? `sent ${formatDate(r.sentOn)}. The state has not answered ${count(r.reports.noAnswer)} of its reports yet.`
        : `sent ${formatDate(r.sentOn)}. The state has not answered all of it yet.`;
    case 'Answered':
      return `sent ${formatDate(r.sentOn)}. The state has answered all of it.`;
  }
}

/**
 * Whether something is not as it should be, and a person at the agency has to look at it. A file that waits to be sent is in its normal course: the months
 * past due say when one is late.
 */
export const needsALook = (r: StateReport) =>
  r.step === 'NotPrepared' || r.step === 'NothingToSend' || r.step === 'NotRecorded';

const mostMonths = 3;

/** "November 2026, October 2026 and 4 earlier months", from the newest. */
export function monthsPastDue(months: string[]): string {
  const names = months.slice(0, mostMonths).map((key) => {
    const month = parseMonthKey(key);
    return month ? monthName(month.year, month.month) : key;
  });
  const earlier = months.length - names.length;
  if (earlier > 0) names.push(`${count(earlier)} earlier ${earlier === 1 ? 'month' : 'months'}`);
  return [names.slice(0, -1).join(', '), ...names.slice(-1)].filter(Boolean).join(' and ');
}

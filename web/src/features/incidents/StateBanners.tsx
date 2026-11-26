// What the record's state means, above the form, as the classic page's banners say it: deleted (read only until
// restored), voided (when and why), closed, archived, reopened (when and why), and where the report stands in review
// (1.1). Who did it is named once the API answers users' display names (Documents/specs/web-incidents.md, "What the
// API cannot do yet"). The review banners say only what is true under the agency's approval setting, and while the
// API cannot say what that is (review/approval.ts), what is true either way; submitting, and opening a draft where
// review is off, happen in the classic view until 1.1's screens arrive.
import { StatusMessage } from '../../components/StatusMessage';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import type { Incident } from './api';
import type { ApprovalPolicy } from './review/approval';

export function StateBanners({
  incident,
  zone,
  clock,
  approval = 'unknown',
}: {
  incident: Incident;
  zone: string;
  clock: string;
  approval?: ApprovalPolicy;
}) {
  const when = (utc: string | null | undefined) => (utc ? formatInstant(utcInstant(utc), zone, clock) : undefined);
  if (incident.isDeleted)
    return (
      <StatusMessage kind="error" title="Deleted report">
        This report is deleted and read only. Someone who may delete reports can restore it.
      </StatusMessage>
    );
  if (incident.isVoided)
    return (
      <StatusMessage kind="warning" title="Voided report">
        Voided{when(incident.voidedAtUtc) ? ` on ${when(incident.voidedAtUtc)}` : ''}.
        {incident.voidReason ? ` Reason: ${sentence(incident.voidReason)}` : ''} It stays on file and cannot be changed.
      </StatusMessage>
    );
  if (incident.status === 'Closed')
    return (
      <StatusMessage kind="info" title="Closed report">
        Its details and narratives are read only. Follow-up goes in supplements on the case page; someone who may reopen
        reports can reopen it.
      </StatusMessage>
    );
  if (incident.status === 'Archived')
    return (
      <StatusMessage kind="info" title="Archived report">
        Archived reports are final and cannot be reopened or changed.
      </StatusMessage>
    );
  const classic = <a href={`/incidents/${incident.recordNumber}`}>the classic view</a>;
  if (incident.reviewStatus === 'Pending')
    return (
      <StatusMessage kind="info" title="Waiting for review">
        This report is read only until a reviewer approves it or returns it with comments. Review it in {classic}.
      </StatusMessage>
    );
  if (incident.reviewStatus === 'Returned')
    return (
      <StatusMessage kind="warning" title="Returned for changes">
        A reviewer returned this report. Read their comments in {classic}
        {approval === 'off'
          ? '.'
          : approval === 'required'
            ? ' and submit it again there.'
            : ', and submit it again there where your agency reviews reports.'}
      </StatusMessage>
    );
  if (incident.status === 'Draft' && incident.reviewStatus === 'NotSubmitted' && approval === 'required')
    return (
      <StatusMessage kind="info" title="Needs approval">
        Your agency opens a report when a reviewer approves it. Submit it for review in {classic}.
      </StatusMessage>
    );
  if (incident.status === 'Draft' && incident.reviewStatus === 'NotSubmitted' && approval === 'unknown')
    return (
      <StatusMessage kind="info" title="Draft report">
        Where your agency reviews reports, a reviewer&rsquo;s approval opens this one: submit it for review in {classic}
        . Where review is off, open it there.
      </StatusMessage>
    );
  if (incident.status === 'Open' && incident.reviewStatus === 'Reopened' && approval !== 'off')
    return (
      <StatusMessage kind="info" title={approval === 'required' ? 'Reopened: needs approval again' : 'Reopened report'}>
        {incident.reopenReason ? `Reason: ${sentence(incident.reopenReason)} ` : ''}
        {approval === 'required'
          ? 'It is closed again once a reviewer approves it. Submit it for review in '
          : 'Where your agency reviews reports, it is closed again once a reviewer approves it: submit it for review in '}
        {classic}.
      </StatusMessage>
    );
  if (incident.reopenedAtUtc)
    return (
      <StatusMessage kind="info" title="Reopened report">
        Reopened on {when(incident.reopenedAtUtc)}.{incident.reopenReason ? ` Reason: ${incident.reopenReason}` : ''}
      </StatusMessage>
    );
  return null;
}

/** The reason as a sentence of its own, so the text after it does not run on. */
const sentence = (text: string) => (/[.!?]$/.test(text.trim()) ? text.trim() : `${text.trim()}.`);

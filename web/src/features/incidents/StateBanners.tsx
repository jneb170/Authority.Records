// What the record's state means, above the form, as the classic page's banners say it: deleted (read only until
// restored), voided (when and why), closed, archived, reopened (when and why), and where the report stands in review
// (1.1). Who did it is named once the API answers users' display names (Documents/specs/web-incidents.md, "What the
// API cannot do yet"). The review banners say only what is true under the agency's approval setting, and while the
// review has not answered yet (review/approval.ts), only what is true either way. Submitting, approving and returning
// are 1.1's screens (review/ReviewSlot.tsx).
import { StatusMessage } from '../../components/StatusMessage';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import type { Incident, IncidentReview } from './api';
import type { ApprovalPolicy } from './review/approval';

export function StateBanners({
  incident,
  zone,
  clock,
  approval = 'unknown',
  review,
}: {
  incident: Incident;
  zone: string;
  clock: string;
  /** Whether the agency requires approval now (review/approval.ts); `unknown` shows only what is true either way. */
  approval?: ApprovalPolicy;
  /** The report's review, for what this user may do in it. */
  review?: IncidentReview;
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
  // The classic page's Open approves a draft in one step for an author who may approve their own reports
  // (IncidentService.OpenAsync), until 1.1's screens offer that here (review/ReviewSlot.tsx).
  const selfApprove = incident.status === 'Draft' && review?.actions.canApproveNow === true && (
    <>
      {' '}
      You may approve your own reports: Open in <a href={`/incidents/${incident.recordNumber}`}>
        the classic view
      </a>{' '}
      approves and opens it.
    </>
  );
  if (incident.reviewStatus === 'Pending')
    return (
      <StatusMessage kind="info" title="Waiting for review">
        This report is read only until a reviewer approves it or returns it with comments.
      </StatusMessage>
    );
  if (incident.reviewStatus === 'Returned')
    return (
      <StatusMessage kind="warning" title="Returned for changes">
        {approval === 'off'
          ? 'A reviewer returned this report before your agency turned review off; it no longer needs approval.'
          : 'A reviewer returned this report for changes.'}
        {approval === 'required' && selfApprove}
      </StatusMessage>
    );
  if (incident.status === 'Draft' && incident.reviewStatus === 'NotSubmitted' && approval === 'required')
    return (
      <StatusMessage kind="info" title="Needs approval">
        Your agency opens a report when a reviewer approves it.
        {selfApprove || ' Submitting a report for review is still to come on these screens.'}
      </StatusMessage>
    );
  if (incident.status === 'Open' && incident.reviewStatus === 'Reopened' && approval === 'required')
    return (
      <StatusMessage kind="info" title="Reopened: needs approval again">
        {incident.reopenReason ? `Reason: ${sentence(incident.reopenReason)} ` : ''}It closes again once a reviewer
        approves it.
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

// Reopen on request (roadmap 1.1 PR 8) on the incident editor. Someone who wrote a closed report and may not reopen
// reports asks for it to be reopened, with a reason; someone who may reopen reports approves the request, which reopens
// the report with that reason, or declines it with a reason the requester is shown. The review read
// (GET /incidents/{id}/review) says which of these this user may do and, where a decider is held back, why; every step is
// a reopen-request route, so the server decides and its refusal is shown as it words it. The one-step Reopen stays on
// the lifecycle bar for those who may reopen reports.
import { useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { api, unwrap } from '../../../api/client';
import { ApiProblem, ProblemCodes } from '../../../api/problems';
import { Permissions } from '../../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../../auth/session';
import { Button } from '../../../components/Button';
import { ConfirmDialog } from '../../../components/ConfirmDialog';
import { ProblemMessage } from '../../../components/ProblemMessage';
import { ReturnReviewDialog } from '../../../components/ReturnReviewDialog';
import { StatusMessage } from '../../../components/StatusMessage';
import { focusAfterDialog } from '../../../components/focusAfterDialog';
import { isTransient } from '../../../locks/useRecordLock';
import { formatInstant, utcInstant } from '../../../time/zonedTime';
import { unlessDeleted } from '../../../api/deletedRecords';
import { incidentKeys, incidentReviewQuery, type Incident, type IncidentReview } from '../api';
import { reasonMax } from '../lifecycle';
import styles from '../incidents.module.css';

export type ReopenStep = 'request' | 'withdraw' | 'approve' | 'decline';

/** The steps the review read allows this user, in the order the slot shows them. */
export function reopenSteps(review: IncidentReview | undefined): ReopenStep[] {
  if (!review) return [];
  const a = review.actions;
  const steps: ReopenStep[] = [];
  if (a.canRequestReopen) steps.push('request');
  if (a.canApproveReopenRequest) steps.push('approve');
  if (a.canDeclineReopenRequest) steps.push('decline');
  if (a.canWithdrawReopenRequest) steps.push('withdraw');
  return steps;
}

/**
 * Why someone who may reopen reports is not offered the decision on a waiting request (their own request, someone
 * editing the report), as the review read words it. Nothing for anyone else: they are not the ones to decide.
 */
export function withheldDecision(review: IncidentReview, mayReopen: boolean): string | undefined {
  const a = review.actions;
  if (!review.pendingReopenRequestId || !mayReopen) return undefined;
  if (!a.canApproveReopenRequest) return a.cannotApproveReopenRequestReason ?? undefined;
  return undefined;
}

/** Sends one step; resolves to the review as it now stands. */
export async function runReopenStep(id: string, step: ReopenStep, requestId?: string | null, reason?: string) {
  const path = { params: { path: { id } } };
  const body = { requestId: requestId ?? null, reason: reason ?? null };
  switch (step) {
    case 'request':
      return unwrap(() =>
        api.POST('/api/v1/incidents/{id}/reopen-request', { ...path, body: { reason: reason ?? '' } }),
      );
    case 'withdraw':
      return unwrap(() => api.POST('/api/v1/incidents/{id}/reopen-request/withdraw', { ...path, body }));
    case 'approve':
      return unwrap(() => api.POST('/api/v1/incidents/{id}/reopen-request/approve', { ...path, body }));
    case 'decline':
      return unwrap(() => api.POST('/api/v1/incidents/{id}/reopen-request/decline', { ...path, body }));
  }
}

const labels: Record<ReopenStep, string> = {
  request: 'Ask to reopen',
  approve: 'Approve and reopen',
  decline: 'Decline request',
  withdraw: 'Withdraw request',
};

const done: Record<ReopenStep, string> = {
  request: 'Request sent. Someone who may reopen reports approves or declines it; the report stays closed until then.',
  approve: 'Request approved. The report is open again, with the request’s reason.',
  decline: 'Request declined. The report stays closed, and the person who asked sees your reason.',
  withdraw: 'Request withdrawn.',
};

export interface ReopenRequestSlotProps {
  incident: Incident;
  zone?: string;
  clock?: string;
}

export function ReopenRequestSlot({ incident, zone, clock }: ReopenRequestSlotProps) {
  const queryClient = useQueryClient();
  const user = useCurrentUser();
  // The same read, with the same options, as the review slot's (shared cache).
  const { data: review } = useQuery({
    ...incidentReviewQuery(incident.id),
    enabled: unlessDeleted(queryClient, incidentKeys.detail(incident.id)),
    retry: false,
  });
  const [asking, setAsking] = useState<ReopenStep>();
  const [busy, setBusy] = useState(false);
  const sending = useRef(false);
  const [problem, setProblem] = useState<unknown>();
  const [message, setMessage] = useState<string>();
  const outcomeRef = useRef<HTMLDivElement>(null);

  // The review slot says when the review can't be read; this slot has nothing of its own to add then.
  if (incident.isDeleted || !review) return null;
  const requests = review.reopenRequests ?? [];
  const steps = reopenSteps(review);
  const pending = requests.find((r) => r.requestId === review.pendingReopenRequestId);
  const why = withheldDecision(review, hasPermission(user, Permissions.incidentReopen));
  if (requests.length === 0 && steps.length === 0 && !message && problem === undefined) return null;

  const when = (utc: string | null | undefined) =>
    utc && zone && clock ? formatInstant(utcInstant(utc), zone, clock) : (utc ?? '');

  const refresh = async () => {
    // An approval reopens the report: its status, review state and the list change; the review read shares the key.
    await queryClient.invalidateQueries({ queryKey: incidentKeys.detail(incident.id) });
    await queryClient.invalidateQueries({ queryKey: ['incidents', 'list'] });
  };

  /**
   * Sends one step, once however often it is pressed. Resolves true when it went through; a refusal that ends the step
   * (not allowed, not found, decided meanwhile) is shown and the report read again, so the actions follow the server.
   * Throws only what a dialog keeps for another try: a validation error, or a failure to get an answer.
   */
  const run = async (step: ReopenStep, reason?: string, keepFailures = false): Promise<boolean> => {
    if (sending.current) return false;
    sending.current = true;
    setBusy(true);
    setProblem(undefined);
    setMessage(undefined);
    try {
      const updated = await runReopenStep(incident.id, step, review.pendingReopenRequestId, reason);
      if (updated) queryClient.setQueryData(incidentKeys.review(incident.id), updated);
      await refresh();
      setMessage(done[step]);
      focusAfterDialog(() => outcomeRef.current);
      return true;
    } catch (error) {
      const ends = error instanceof ApiProblem && !isTransient(error) && error.code !== ProblemCodes.validation;
      if (keepFailures && !ends) throw error;
      setProblem(error);
      if (ends) await refresh();
      focusAfterDialog(() => outcomeRef.current);
      return false;
    } finally {
      sending.current = false;
      setBusy(false);
    }
  };

  const press = (step: ReopenStep) => {
    if (step === 'withdraw') void run(step);
    else setAsking(step);
  };

  return (
    <section className={styles.review} aria-labelledby="incident-reopen-request-heading">
      <h2
        id="incident-reopen-request-heading"
        tabIndex={-1}
        className={`${styles.reviewHeading} ${styles.anchorTarget}`}
      >
        Request to reopen
        {pending ? (
          <>
            : <span className={styles.reviewStatus}>{pending.outcomeLabel}</span>
          </>
        ) : null}
      </h2>
      {pending && (
        <p className={styles.reviewNote}>
          Asked{pending.requestedByName ? ` by ${pending.requestedByName}` : ''} on {when(pending.requestedAtUtc)}.{' '}
          <strong>Reason:</strong> <span className={styles.reviewComments}>{pending.reason}</span>
        </p>
      )}
      {!pending && steps.includes('request') && (
        <p className={styles.reviewNote}>
          You wrote or changed this report and can ask for it to be reopened. Someone who may reopen reports decides.
        </p>
      )}
      {why && <p className={styles.reviewNote}>{why}</p>}
      <div ref={outcomeRef} tabIndex={-1}>
        {message && (
          <StatusMessage kind="success" dismissible onDismiss={() => setMessage(undefined)}>
            {message}
          </StatusMessage>
        )}
        {problem !== undefined && (
          <ProblemMessage
            error={problem}
            action="Could not complete the request step"
            onDismiss={() => setProblem(undefined)}
          />
        )}
      </div>
      {steps.length > 0 && (
        <div role="group" aria-label="Reopen request actions" className={styles.lifecycleActions}>
          {steps.map((step) => (
            <Button
              key={step}
              variant={step === 'request' || step === 'approve' ? 'primary' : 'secondary'}
              isDisabled={busy}
              onPress={() => press(step)}
            >
              {labels[step]}
            </Button>
          ))}
        </div>
      )}
      {requests.length > 0 && (
        <details className={styles.reviewHistory}>
          <summary>Requests to reopen ({requests.length})</summary>
          <table>
            <thead>
              <tr>
                <th scope="col">Asked</th>
                <th scope="col">Reason</th>
                <th scope="col">Outcome</th>
                <th scope="col">Decided</th>
                <th scope="col">Why declined</th>
              </tr>
            </thead>
            <tbody>
              {requests.map((r) => (
                <tr key={r.requestId}>
                  <td>
                    {when(r.requestedAtUtc)} {r.requestedByName ? `by ${r.requestedByName}` : ''}
                  </td>
                  <td>{r.reason}</td>
                  <td>{r.outcomeLabel}</td>
                  <td>
                    {r.decidedAtUtc ? `${when(r.decidedAtUtc)} ${r.decidedByName ? `by ${r.decidedByName}` : ''}` : '—'}
                  </td>
                  <td>
                    {r.declineReason ??
                      (r.declineReasonHidden
                        ? 'Shown to the person who asked and to those who may reopen reports'
                        : '—')}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </details>
      )}

      <ConfirmDialog
        isOpen={asking === 'approve'}
        title="Approve this request and reopen the report?"
        confirmLabel="Reopen the report"
        onConfirm={() => {
          // Closed before sending, so a second press cannot send it again.
          setAsking(undefined);
          void run('approve');
        }}
        onCancel={() => setAsking(undefined)}
      >
        {review.approvalRequired
          ? 'The report goes back to Open with the request’s reason, recorded as reopened by you. It is approved again before it closes.'
          : 'The report goes back to Open with the request’s reason, recorded as reopened by you.'}
      </ConfirmDialog>
      {(asking === 'request' || asking === 'decline') && (
        <ReturnReviewDialog
          busy={busy}
          title={asking === 'request' ? 'Ask to reopen this report?' : 'Decline this request?'}
          lead={
            asking === 'request'
              ? 'Say what needs to change in the report itself. A correction that adds to it goes in a supplement instead.'
              : 'The report stays closed. The person who asked sees your reason with the report.'
          }
          fieldId={asking === 'request' ? 'reopen-request-reason' : 'reopen-decline-reason'}
          fieldLabel={asking === 'request' ? 'Why it should be reopened' : 'Why it stays closed'}
          fieldName="reason"
          requiredMessage={
            asking === 'request' ? 'Say why the report should be reopened.' : 'Say why the report stays closed.'
          }
          maxLength={reasonMax}
          confirmLabel={asking === 'request' ? 'Send request' : 'Decline'}
          busyLabel="Sending…"
          failureAction={asking === 'request' ? 'Could not send the request' : 'Could not decline the request'}
          onCancel={() => setAsking(undefined)}
          onConfirm={async (reason) => {
            // Done, or refused in a way that ends the step (the slot then says why): either way the dialog closes.
            // A validation error or a failure to get an answer is thrown back, and the dialog keeps the text.
            await run(asking === 'request' ? 'request' : 'decline', reason, true);
            setAsking(undefined);
          }}
        />
      )}
    </section>
  );
}

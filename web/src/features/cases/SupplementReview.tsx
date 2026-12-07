// Review of one supplement on the case page (roadmap 1.1 PR 6b; "Supplements" in Documents/specs/1.1-report-approval.md):
// where it stands, what this user may do now, its last return and its history, as the incident editor's review slot
// shows the report's (features/incidents/review/ReviewSlot.tsx) and the classic case page shows it
// (SupplementReviewActions.razor). The review read says which steps are allowed and, where one is withheld, why; each
// step is a supplement review route, so the server decides and its refusal is shown as it words it. A supplement's
// review never changes the report's own.
import { useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import type { Narrative } from '../../api/narratives';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { ReturnReviewDialog } from '../../components/ReturnReviewDialog';
import { StatusMessage } from '../../components/StatusMessage';
import { focusAfterDialog } from '../../components/focusAfterDialog';
import { isTransient } from '../../locks/useRecordLock';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { runSupplementStep, supplementReviewQuery, type SupplementReview, type SupplementReviewStep } from './api';
import styles from './SupplementReview.module.css';

/**
 * Whether the case page shows a review under this narrative: a supplement the agency's setting caught when it was
 * written (`NotRequired` is every other one, and every supplement written before reviews began).
 */
export function showsSupplementReview(n: Pick<Narrative, 'isSupplement' | 'supplementReviewStatus'>): boolean {
  return n.isSupplement && !!n.supplementReviewStatus && n.supplementReviewStatus !== 'NotRequired';
}

/** The steps the review read allows this user, in the order the bar shows them. */
export function supplementSteps(review: SupplementReview | undefined): SupplementReviewStep[] {
  if (!review) return [];
  const a = review.actions;
  const steps: SupplementReviewStep[] = [];
  if (a.canSubmit) steps.push('submit');
  if (a.canApprove) steps.push('approve');
  if (a.canReturn) steps.push('return');
  if (a.canWithdraw) steps.push('withdraw');
  return steps;
}

/**
 * The reason the review read gives for a step this user would expect but is not offered: Approve on a supplement
 * waiting for review, to someone who may approve reports, or else Return (to its author under self-approval); Submit on one that could be submitted, to someone who may
 * write. Nothing where the step is offered or the user could never take it.
 */
export function supplementWithheldReason(
  review: SupplementReview,
  mayApprove: boolean,
  mayWrite: boolean,
): string | undefined {
  const a = review.actions;
  if (review.reviewStatus === 'Pending') {
    if (!mayApprove) return undefined;
    if (!a.canApprove) return a.cannotApproveReason ?? undefined;
    // Approve is offered but Return is not: an author approving their own supplement, where the agency allows it (#499).
    return a.canReturn ? undefined : (a.cannotReturnReason ?? undefined);
  }
  const submittable = review.reviewStatus === 'NotSubmitted' || review.reviewStatus === 'Returned';
  return submittable && mayWrite && !a.canSubmit ? (a.cannotSubmitReason ?? undefined) : undefined;
}

const labels: Record<SupplementReviewStep, string> = {
  submit: 'Submit supplement for review',
  approve: 'Approve supplement',
  return: 'Return supplement',
  withdraw: 'Withdraw submission',
};

const done: Record<SupplementReviewStep, string> = {
  submit: 'Supplement submitted for review. Its text cannot change until it is approved, returned or withdrawn.',
  approve: 'Supplement approved. It is fixed from now on; a correction is a new supplement.',
  return: 'Supplement returned to its writer.',
  withdraw: 'Submission withdrawn. The supplement can be changed again.',
};

export interface SupplementReviewPanelProps {
  incidentId: string;
  narrative: Pick<Narrative, 'id' | 'title' | 'recordNumber'>;
  zone: string;
  clock: string;
  /**
   * A narrative's editor is open on the page: Submit waits until it closes, as on the classic page
   * (SupplementReviewActions' `Editing`), so a supplement is not frozen while its writer is still changing the report.
   */
  editing?: boolean;
}

export function SupplementReviewPanel({
  incidentId,
  narrative,
  zone,
  clock,
  editing = false,
}: SupplementReviewPanelProps) {
  const queryClient = useQueryClient();
  const user = useCurrentUser();
  const query = supplementReviewQuery(incidentId, narrative.id);
  const { data: review, error: readError } = useQuery(query);
  // The decision being asked about, with the submission it was asked on: a dialog left open while the review is read
  // again still names that submission, so the server says what happened (`supplement.review.not-pending` once it was
  // decided or withdrawn, `supplement.review.stale` once it was submitted again), not that an id is missing.
  const [asking, setAsking] = useState<{ step: 'approve' | 'return'; reviewId: string | null }>();
  const [busy, setBusy] = useState(false);
  const sending = useRef(false);
  const [problem, setProblem] = useState<unknown>();
  const [message, setMessage] = useState<string>();
  const outcomeRef = useRef<HTMLDivElement>(null);
  const title = narrative.title || 'Untitled';

  if (!review) {
    // The review couldn't be read: say so, rather than show the supplement as if it needed none.
    return readError ? <ProblemMessage error={readError} action="Could not load this supplement's review" /> : null;
  }
  if (review.reviewStatus === 'NotRequired' && review.history.length === 0) return null;

  const steps = supplementSteps(review).filter((step) => !(editing && step === 'submit'));
  const why = supplementWithheldReason(
    review,
    hasPermission(user, Permissions.incidentApprove),
    hasPermission(user, Permissions.recordsWrite),
  );
  const pending = review.pendingReviewId
    ? review.history.find((h) => h.reviewId === review.pendingReviewId)
    : undefined;
  const lastReturn = review.history.find((h) => h.outcome === 'Returned');
  const when = (utc: string | null | undefined) => (utc ? formatInstant(utcInstant(utc), zone, clock) : '');

  // The list's review state (which narratives may be edited), this review and the report's other reads.
  const refresh = () => queryClient.invalidateQueries({ queryKey: ['incidents', 'detail', incidentId] });

  /**
   * Sends one step, once however often it is pressed. Resolves true when it went through; a refusal that ends the step
   * (not allowed, stale, locked by someone else) is shown and the review read again, so the steps follow the server.
   * Throws only what the caller keeps for another try: a validation error, or a failure to get an answer.
   */
  const run = async (
    step: SupplementReviewStep,
    reviewId: string | null,
    comments?: string,
    keepFailures = false,
  ): Promise<boolean> => {
    if (sending.current) return false;
    sending.current = true;
    setBusy(true);
    setProblem(undefined);
    setMessage(undefined);
    try {
      const updated = await runSupplementStep(incidentId, narrative.id, step, reviewId, comments);
      if (updated) queryClient.setQueryData(query.queryKey, updated);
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

  const press = (step: SupplementReviewStep) => {
    if (step === 'approve' || step === 'return') setAsking({ step, reviewId: review.pendingReviewId });
    else void run(step, review.pendingReviewId);
  };

  return (
    // Named by the supplement's title and number, so two supplements in the same state, even of the same title, are two
    // different regions.
    <section className={styles.review} aria-label={`Supplement review: ${title} (no. ${narrative.recordNumber})`}>
      <h4 className={styles.heading}>
        Supplement review: <span className={styles.status}>{review.reviewStatusLabel}</span>
        {review.approvalWasSelf && review.reviewStatus === 'Approved' ? ' (self-approved)' : ''}
      </h4>
      {pending && (
        <p className={styles.note}>
          Submitted {when(pending.submittedAtUtc)}
          {pending.submittedByName ? ` by ${pending.submittedByName}` : ''}. Its text cannot change until it is
          approved, returned or withdrawn.
        </p>
      )}
      {review.reviewStatus === 'Approved' && review.approvedAtUtc && (
        <p className={styles.note}>
          Approved{review.approvedByName ? ` by ${review.approvedByName}` : ''} on {when(review.approvedAtUtc)}
          {review.approvalWasSelf ? ', by its author, as this agency allows' : ''}. A correction is a new supplement.
        </p>
      )}
      {review.reviewStatus === 'Returned' && lastReturn && (
        <p className={styles.note}>
          Returned{lastReturn.decidedByName ? ` by ${lastReturn.decidedByName}` : ''}
          {lastReturn.decidedAtUtc ? ` on ${when(lastReturn.decidedAtUtc)}` : ''}.
          {/* Shown only where the review read returns them: to the supplement's authors and reviewers. */}
          {lastReturn.comments && (
            <>
              {' '}
              <strong>To fix:</strong> <span className={styles.comments}>{lastReturn.comments}</span>
            </>
          )}
        </p>
      )}
      {editing && review.actions.canSubmit && (
        <p className={styles.note}>
          Save or cancel the narrative being edited before submitting this supplement for review.
        </p>
      )}
      {why && <p className={styles.note}>{why}</p>}
      <div ref={outcomeRef} tabIndex={-1}>
        {message && (
          <StatusMessage kind="success" dismissible onDismiss={() => setMessage(undefined)}>
            {message}
          </StatusMessage>
        )}
        {problem !== undefined && (
          <ProblemMessage
            error={problem}
            action="Could not complete the review step"
            onDismiss={() => setProblem(undefined)}
          />
        )}
      </div>
      {steps.length > 0 && (
        <div role="group" aria-label={`Review actions for ${title}`} className={styles.actions}>
          {steps.map((step) => (
            <Button
              key={step}
              variant={step === 'approve' || step === 'submit' ? 'primary' : 'secondary'}
              isDisabled={busy}
              onPress={() => press(step)}
            >
              {labels[step]}
            </Button>
          ))}
        </div>
      )}
      {review.history.length > 0 && (
        <details className={styles.history}>
          <summary>Review history ({review.history.length})</summary>
          <table>
            <thead>
              <tr>
                <th scope="col">Submitted</th>
                <th scope="col">Outcome</th>
                <th scope="col">Decided</th>
                <th scope="col">Comments</th>
              </tr>
            </thead>
            <tbody>
              {review.history.map((entry) => (
                <tr key={entry.reviewId}>
                  <td>
                    <CellLabel>Submitted</CellLabel>
                    {when(entry.submittedAtUtc)} {entry.submittedByName ? `by ${entry.submittedByName}` : ''}
                  </td>
                  <td>
                    <CellLabel>Outcome</CellLabel>
                    {entry.outcomeLabel}
                    {entry.isSelfApproval ? ' (self)' : ''}
                  </td>
                  <td>
                    <CellLabel>Decided</CellLabel>
                    {entry.decidedAtUtc
                      ? `${when(entry.decidedAtUtc)} ${entry.decidedByName ? `by ${entry.decidedByName}` : ''}`
                      : '—'}
                  </td>
                  <td className={styles.comments}>
                    <CellLabel>Comments</CellLabel>
                    {entry.comments ?? (entry.commentsHidden ? "Shown to the supplement's authors and reviewers" : '—')}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </details>
      )}

      <ConfirmDialog
        isOpen={asking?.step === 'approve'}
        title={review.actions.isAuthor ? 'Approve your own supplement?' : 'Approve this supplement?'}
        confirmLabel="Confirm approval"
        onConfirm={() => {
          // Closed before sending, so a second press cannot send it again.
          const reviewId = asking?.reviewId ?? null;
          setAsking(undefined);
          void run('approve', reviewId);
        }}
        onCancel={() => setAsking(undefined)}
      >
        {review.actions.isAuthor
          ? 'It is recorded as a self-approval, which your agency allows. Once approved it cannot be changed; a correction is a new supplement.'
          : 'Once approved it cannot be changed; a correction is a new supplement.'}
      </ConfirmDialog>
      {asking?.step === 'return' && (
        <ReturnReviewDialog
          busy={busy}
          title="Return this supplement?"
          lead="Its writer sees your comments with the supplement, can change it and submits it again."
          fieldId={`supplement-return-comments-${narrative.id}`}
          failureAction="Could not return the supplement"
          onCancel={() => setAsking(undefined)}
          onConfirm={async (comments) => {
            // Done, or refused in a way that ends the step (the panel then says why): either way the dialog closes.
            // A validation error or a failure to get an answer is thrown back, and the dialog keeps the comments.
            await run('return', asking.reviewId, comments, true);
            setAsking(undefined);
          }}
        />
      )}
    </section>
  );
}

/**
 * A cell's column name, shown only at phone width, where the rows stack and the header row is out of sight. Hidden
 * from assistive technology, which reads the column header.
 */
function CellLabel({ children }: { children: string }) {
  return (
    <span className={styles.cellLabel} aria-hidden="true">
      {children}:{' '}
    </span>
  );
}

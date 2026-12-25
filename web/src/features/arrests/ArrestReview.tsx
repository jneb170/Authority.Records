// Supervisor review of the arrest report (roadmap 1.1 PR 7; "Arrests" in Documents/specs/1.1-report-approval.md), off
// unless the agency adds Arrest to "Reports that need approval". Where it stands, what this user may do now, its last
// return and its history, as the incident editor's review slot (features/incidents/review/ReviewSlot.tsx) and the case
// page's supplement review (features/cases/SupplementReview.tsx) show theirs. The review read says which steps are
// allowed and, where one is withheld, why; each step is an arrest review route, so the server decides and its refusal is
// shown as it words it. Submitting waits while the arrest is being edited or someone else holds it, so it never freezes
// with edits still on screen. Approval governs the arrest report as a record only: booking, criminal-history reporting
// and taking the person before a magistrate never wait for it.
import { useRef, useState, type ToggleEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiProblem, ProblemCodes } from '../../api/problems';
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
import {
  arrestKeys,
  arrestReviewQuery,
  runArrestReviewStep,
  unlessDeleted,
  type Arrest,
  type ArrestReview,
  type ArrestReviewStep,
} from './api';
import { joined, sentByApproval } from './arrestDestinations';
import { SentOnApproval, useArrestSending } from './ArrestSending';
import styles from './ArrestReview.module.css';

/**
 * Whether the screen shows the review at all: the agency reviews arrests, or this arrest has been in review. A draft
 * never submitted is NotSubmitted whatever the setting, so that status alone (review off, the default) shows nothing.
 */
export function showsArrestReview(review: ArrestReview | undefined): review is ArrestReview {
  return (
    !!review &&
    (review.approvalRequired ||
      review.history.length > 0 ||
      (review.reviewStatus !== 'NotRequired' && review.reviewStatus !== 'NotSubmitted'))
  );
}

/** The steps the review read allows this user, in the order the bar shows them; none to submit while `held`. */
export function arrestReviewSteps(review: ArrestReview | undefined, held: boolean): ArrestReviewStep[] {
  if (!review) return [];
  const a = review.actions;
  const steps: ArrestReviewStep[] = [];
  if (a.canSubmit && !held) {
    if (a.canApproveNow) steps.push('approveNow');
    steps.push('submit');
  }
  if (a.canApprove) steps.push('approve');
  if (a.canReturn) steps.push('return');
  if (a.canWithdraw) steps.push('withdraw');
  return steps;
}

/**
 * The reason the review read gives for a step this user would expect but is not offered: Approve on an arrest waiting
 * for review, to someone who may approve arrest reports, or else Return (to its author under self-approval); Submit on one that could be submitted, to someone who may
 * write arrests, where the agency reviews them.
 */
export function arrestWithheldReason(review: ArrestReview, mayApprove: boolean, mayWrite: boolean): string | undefined {
  const a = review.actions;
  if (review.reviewStatus === 'Pending') {
    if (!mayApprove) return undefined;
    if (!a.canApprove) return a.cannotApproveReason ?? undefined;
    // Approve is offered but Return is not: an author approving their own arrest report, where the agency allows it (#499).
    return a.canReturn ? undefined : (a.cannotReturnReason ?? undefined);
  }
  const submittable = ['NotSubmitted', 'Returned', 'Amended'].includes(review.reviewStatus);
  return submittable && review.approvalRequired && mayWrite && !a.canSubmit
    ? (a.cannotSubmitReason ?? undefined)
    : undefined;
}

const labels: Record<ArrestReviewStep, string> = {
  approveNow: 'Approve my arrest report',
  submit: 'Submit for review',
  approve: 'Approve',
  return: 'Return to author',
  withdraw: 'Withdraw submission',
};

const done: Record<ArrestReviewStep, string> = {
  submit:
    'Arrest report submitted for review. It is read only until a reviewer approves or returns it, or it is withdrawn.',
  approveNow: 'Arrest report approved, recorded as a self-approval, which your agency allows.',
  approve: 'Arrest report approved.',
  return: 'Arrest report returned to its author.',
  withdraw: 'Submission withdrawn. The arrest can be changed again.',
};

export interface ArrestReviewPanelProps {
  arrest: Pick<Arrest, 'id'>;
  /** The arrest is being edited, has edits on screen, or someone else holds it: Submit waits. */
  held: boolean;
  zone: string;
  clock: string;
  /**
   * Somebody has begun something here: a step, whose question is then open and whose outcome is said here, or a list they
   * opened. Moving the panel would close it, so the screen leaves it where it is (as the incident's ReviewSlot).
   */
  onUse?: () => void;
}

export function ArrestReviewPanel({ arrest, held, zone, clock, onUse }: ArrestReviewPanelProps) {
  const queryClient = useQueryClient();
  const user = useCurrentUser();
  const { data: review, error: readError } = useQuery({
    ...arrestReviewQuery(arrest.id),
    enabled: unlessDeleted(queryClient, arrest.id),
  });
  // What an approval sends to another system (roadmap 1G.0 PR 14). A failure to read it is told on its own card.
  const { data: sendingRules } = useArrestSending(arrest.id);
  // The decision being asked about, with the submission it was asked on, so the server says what happened meanwhile
  // (`arrest.review.not-pending`, `arrest.review.stale`) rather than that an id is missing.
  const [asking, setAsking] = useState<{ step: 'approve' | 'approveNow' | 'return'; reviewId: string | null }>();
  const [busy, setBusy] = useState(false);
  const sending = useRef(false);
  const [problem, setProblem] = useState<unknown>();
  const [message, setMessage] = useState<string>();
  const outcomeRef = useRef<HTMLDivElement>(null);

  if (!review) {
    // The review couldn't be read: say so, rather than show the arrest as if it needed none.
    return readError ? <ProblemMessage error={readError} action="Could not load the arrest report's review" /> : null;
  }
  if (!showsArrestReview(review)) return null;

  const steps = arrestReviewSteps(review, held);
  const approvalSendsTo = sentByApproval(sendingRules);
  const why = arrestWithheldReason(
    review,
    hasPermission(user, Permissions.arrestApprove),
    hasPermission(user, Permissions.arrestWrite),
  );
  const pending = review.pendingReviewId
    ? review.history.find((h) => h.reviewId === review.pendingReviewId)
    : undefined;
  const lastReturn = review.history.find((h) => h.outcome === 'Returned');
  const when = (utc: string | null | undefined) => (utc ? formatInstant(utcInstant(utc), zone, clock) : '');

  // The arrest's status, lock and review change with every step; the linked incidents read its status too.
  const refresh = async () => {
    await queryClient.invalidateQueries({ queryKey: arrestKeys.all });
    await queryClient.invalidateQueries({ queryKey: ['incidents'] });
  };

  /**
   * Sends one step, once however often it is pressed. Resolves true when it went through; a refusal that ends the step
   * (not allowed, stale, locked by someone else) is shown and the arrest read again, so the steps follow the server.
   * Throws only what the caller keeps for another try: a validation error, or a failure to get an answer.
   */
  const run = async (
    step: ArrestReviewStep,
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
      const updated = await runArrestReviewStep(arrest.id, step, reviewId, comments);
      if (updated) queryClient.setQueryData(arrestKeys.review(arrest.id), updated);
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

  const opened = (e: ToggleEvent<HTMLDetailsElement>) => {
    if (e.currentTarget.open) onUse?.();
  };
  const press = (step: ArrestReviewStep) => {
    onUse?.();
    if (step === 'approve' || step === 'approveNow' || step === 'return')
      setAsking({ step, reviewId: review.pendingReviewId });
    else void run(step, review.pendingReviewId);
  };

  return (
    <section className={styles.review} aria-labelledby="arrest-review-heading">
      <h2 id="arrest-review-heading" className={styles.heading}>
        Supervisor review: <span className={styles.status}>{review.reviewStatusLabel}</span>
        {review.approvalWasSelf && review.reviewStatus === 'Approved' ? ' (self-approved)' : ''}
      </h2>
      {pending && (
        <p className={styles.note}>
          Submitted {when(pending.submittedAtUtc)}
          {pending.submittedByName ? ` by ${pending.submittedByName}` : ''}. Nothing about the arrest can change until
          it is approved, returned or withdrawn.
        </p>
      )}
      {review.reviewStatus === 'Approved' && review.approvedAtUtc && (
        <p className={styles.note}>
          Approved{review.approvedByName ? ` by ${review.approvedByName}` : ''} on {when(review.approvedAtUtc)}.
          {review.changedAfterApproval && <strong> Changed after approval in an amendment.</strong>}
          {/* Only for whoever may change it now (#501): not a reader, and not a closed arrest. */}
          {review.actions.canAmend && ' Changing it asks why, and the change is recorded with the reason.'}
          {review.amendmentMode === 'RequiresReapproval' &&
            ' A change to it now sends it back for approval before it is closed or finalized.'}
        </p>
      )}
      {review.reviewStatus === 'Amended' && (
        <p className={styles.note}>Changed after approval: submit it again before it is closed or finalized.</p>
      )}
      {review.reviewStatus === 'Returned' && lastReturn && (
        <p className={styles.note}>
          Returned{lastReturn.decidedByName ? ` by ${lastReturn.decidedByName}` : ''}
          {lastReturn.decidedAtUtc ? ` on ${when(lastReturn.decidedAtUtc)}` : ''}.
          {/* Shown only where the review read returns them: to the arrest's authors and reviewers. */}
          {lastReturn.comments && (
            <>
              {' '}
              <strong>To fix:</strong> <span className={styles.comments}>{lastReturn.comments}</span>
            </>
          )}
        </p>
      )}
      {held && review.actions.canSubmit && (
        <p className={styles.note}>
          Save and release the arrest, or wait until it is released, to submit it for review.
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
      {/* For who is about to approve it, or reads that it waits. */}
      {(review.reviewStatus === 'Pending' || steps.includes('approveNow')) && <SentOnApproval sending={sendingRules} />}
      {steps.length > 0 && (
        <div role="group" aria-label="Arrest review actions" className={styles.actions}>
          {steps.map((step) => (
            <Button
              key={step}
              variant={
                step === 'approveNow' || step === 'approve' || (step === 'submit' && !steps.includes('approveNow'))
                  ? 'primary'
                  : 'secondary'
              }
              isDisabled={busy}
              onPress={() => press(step)}
            >
              {labels[step]}
            </Button>
          ))}
        </div>
      )}
      {review.amendments.length > 0 && (
        <details className={styles.history} onToggle={opened}>
          <summary>Amendments after approval ({review.amendments.length})</summary>
          <ul className={styles.amendments}>
            {review.amendments.map((a) => (
              <li key={a.amendmentId}>
                {when(a.startedAtUtc)}
                {a.userName ? `, ${a.userName}` : ''}: <span className={styles.comments}>{a.reason}</span>{' '}
                <span className={styles.note}>
                  ({a.isOpen ? 'being changed now' : a.firstChangedAtUtc ? 'changed' : 'nothing changed'})
                </span>
              </li>
            ))}
          </ul>
        </details>
      )}
      {review.history.length > 0 && (
        <details className={styles.history} onToggle={opened}>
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
                    {entry.comments ?? (entry.commentsHidden ? "Shown to the arrest's authors and reviewers" : '—')}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </details>
      )}

      <ConfirmDialog
        isOpen={asking?.step === 'approve' || asking?.step === 'approveNow'}
        title={asking?.step === 'approveNow' ? 'Approve your own arrest report?' : 'Approve this arrest report?'}
        confirmLabel="Confirm approval"
        onConfirm={() => {
          // Closed before sending, so a second press cannot send it again.
          const step = asking?.step ?? 'approve';
          const reviewId = asking?.reviewId ?? null;
          setAsking(undefined);
          void run(step, reviewId);
        }}
        onCancel={() => setAsking(undefined)}
      >
        {asking?.step === 'approveNow'
          ? 'It is recorded as a self-approval, which your agency allows. A draft arrest opens. It is not finalized.'
          : 'A draft arrest is opened by the approval. It is not finalized: that stays the officer’s step.'}
        {approvalSendsTo.length > 0 && ` It is then sent to ${joined(approvalSendsTo)}.`}
      </ConfirmDialog>
      {asking?.step === 'return' && (
        <ReturnReviewDialog
          busy={busy}
          title="Return this arrest report?"
          lead="The author sees your comments with the arrest, can change it and submits it again."
          fieldId="arrest-review-return-comments"
          failureAction="Could not return the arrest report"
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

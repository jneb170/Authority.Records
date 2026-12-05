// Report approval (1.1) on the incident editor: where the report stands in review, what this user may do now, and the
// history. The review read (GET /incidents/{id}/review) says which actions are allowed and, where one is withheld, why;
// every action is a review route, so the server decides and its refusal is shown as it words it. The banners above say
// what the state means (StateBanners.tsx); this slot holds the actions and the history. Submitting is offered only in
// read mode with nothing unsaved on screen, and not while someone else holds the record, so a report never freezes
// with edits the author meant to send still outside it.
import { useRef, useState, type FormEvent } from 'react';
import { Dialog, Heading, Modal, ModalOverlay } from 'react-aria-components';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { api, unwrap } from '../../../api/client';
import { ApiProblem, ProblemCodes } from '../../../api/problems';
import { Permissions } from '../../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../../auth/session';
import { Button } from '../../../components/Button';
import { ConfirmDialog } from '../../../components/ConfirmDialog';
import { ProblemMessage } from '../../../components/ProblemMessage';
import { StatusMessage } from '../../../components/StatusMessage';
import { TextField } from '../../../components/fields';
import dialogStyles from '../../../components/ConfirmDialog.module.css';
import { isTransient } from '../../../locks/useRecordLock';
import { formatInstant, utcInstant } from '../../../time/zonedTime';
import { unlessDeleted } from '../../../api/deletedRecords';
import {
  incidentKeys,
  incidentReadinessQuery,
  incidentReviewQuery,
  type Incident,
  type IncidentReadiness,
  type IncidentReview,
} from '../api';
import { focusAfterDialog } from '../../../components/focusAfterDialog';
import styles from '../incidents.module.css';

/** The domain's limit on return comments (ReportReviewRules.MaxCommentsLength). */
export const commentsMax = 2000;

/** Why this user cannot submit from here right now, though the review read would let them. */
export type SubmitHold = 'editing' | 'lapsed' | 'heldByOther' | 'adding';

export interface ReviewSlotProps {
  incident: Incident;
  /**
   * Why submitting waits: the user is editing, taking the lock, or has unsaved values handed over (`editing`); the lock
   * lapsed or was lost with the edit still on screen (`lapsed`); someone else holds the record (`heldByOther`); or a
   * person, property or NIBRS form on the screen holds unsaved input (`adding`). Undefined when nothing holds it back.
   */
  hold?: SubmitHold;
  zone?: string;
  clock?: string;
}

type ReviewStep = 'submit' | 'approveNow' | 'approve' | 'return' | 'withdraw';

const done: Record<ReviewStep, string> = {
  submit: 'Report submitted for review. It is read only until a reviewer approves or returns it, or it is withdrawn.',
  approveNow: 'Report approved, recorded as a self-approval, which your agency allows.',
  approve: 'Report approved.',
  return: 'Report returned to its author.',
  withdraw: 'Submission withdrawn. The report can be changed again.',
};

/** Sends one review step; resolves to the review as it now stands. */
export async function runReviewStep(id: string, step: ReviewStep, reviewId?: string | null, comments?: string) {
  const path = { params: { path: { id } } };
  switch (step) {
    case 'submit':
      return unwrap(() => api.POST('/api/v1/incidents/{id}/review/submit', { ...path, body: { approveNow: false } }));
    case 'approveNow':
      return unwrap(() => api.POST('/api/v1/incidents/{id}/review/submit', { ...path, body: { approveNow: true } }));
    case 'approve':
      return unwrap(() =>
        api.POST('/api/v1/incidents/{id}/review/approve', {
          ...path,
          body: { reviewId: reviewId ?? null, note: null },
        }),
      );
    case 'return':
      return unwrap(() =>
        api.POST('/api/v1/incidents/{id}/review/return', {
          ...path,
          body: { reviewId: reviewId ?? null, comments: comments ?? '' },
        }),
      );
    case 'withdraw':
      return unwrap(() =>
        api.POST('/api/v1/incidents/{id}/review/withdraw', {
          ...path,
          body: { reviewId: reviewId ?? null, note: null },
        }),
      );
  }
}

/** The actions the review read allows this user, in the order the bar shows them. */
export function reviewSteps(review: IncidentReview | undefined, hold: SubmitHold | undefined): ReviewStep[] {
  if (!review) return [];
  const a = review.actions;
  const steps: ReviewStep[] = [];
  if (a.canSubmit && !hold) {
    if (a.canApproveNow) steps.push('approveNow');
    steps.push('submit');
  }
  if (a.canApprove) steps.push('approve');
  if (a.canReturn) steps.push('return');
  if (a.canWithdraw) steps.push('withdraw');
  return steps;
}

/**
 * The reason the review read gives for a step this user would expect but is not offered: Approve on a report waiting
 * for review, to someone who may approve reports; Submit on a report that could be submitted, to someone who may write.
 */
export function withheldReason(review: IncidentReview, mayApprove: boolean, mayWrite: boolean): string | undefined {
  const a = review.actions;
  if (review.reviewStatus === 'Pending')
    return mayApprove && !a.canApprove ? (a.cannotApproveReason ?? undefined) : undefined;
  const submittable = ['NotSubmitted', 'Returned', 'Reopened', 'Amended'].includes(review.reviewStatus);
  return submittable && review.approvalRequired && mayWrite && !a.canSubmit
    ? (a.cannotSubmitReason ?? undefined)
    : undefined;
}

const missingLabels: Record<string, string> = {
  OccurredOn: 'the occurred date and time',
  Location: 'a location',
  Description: 'a description',
  Narrative: 'a narrative',
  Charge: 'an offense',
};

/**
 * Why submitting cannot work yet, when the readiness read already lists what the agency requires and the report lacks
 * (the readiness panel below says the same, with links, while the report is a Draft or Open and can be changed). The server still checks: this only keeps the button from a refusal the
 * page has already announced.
 */
export function submitBlockedReason(readiness: IncidentReadiness | undefined): string | undefined {
  if (!readiness || readiness.isComplete || readiness.missing.length === 0) return undefined;
  const list = readiness.missing.map((code) => missingLabels[code] ?? code);
  const joined = list.length > 1 ? `${list.slice(0, -1).join(', ')} and ${list[list.length - 1]}` : list[0];
  return `Add ${joined} before submitting this report for review.`;
}

const labels: Record<ReviewStep, string> = {
  approveNow: 'Approve my report',
  submit: 'Submit for review',
  approve: 'Approve',
  return: 'Return to author',
  withdraw: 'Withdraw submission',
};

export function ReviewSlot({ incident, hold, zone, clock }: ReviewSlotProps) {
  const queryClient = useQueryClient();
  const user = useCurrentUser();
  // The same read, with the same options, as the editor's (IncidentScreen.tsx), so neither observer fetches what the
  // other would not.
  const { data: review, error: readError } = useQuery({
    ...incidentReviewQuery(incident.id),
    enabled: unlessDeleted(queryClient, incidentKeys.detail(incident.id)),
    retry: false,
  });
  // The same read as the readiness panel's (shared cache), to hold Submit back while the panel lists what is missing.
  const { data: readiness } = useQuery({
    ...incidentReadinessQuery(incident.id),
    enabled: unlessDeleted(queryClient, incidentKeys.detail(incident.id)),
    retry: false,
  });
  const [asking, setAsking] = useState<ReviewStep>();
  const [busy, setBusy] = useState(false);
  const sending = useRef(false);
  const [problem, setProblem] = useState<unknown>();
  const [message, setMessage] = useState<string>();
  const outcomeRef = useRef<HTMLDivElement>(null);

  if (incident.isDeleted) return null;
  if (!review) {
    // The review couldn't be read: say so, rather than show the report as if it needed none.
    return readError ? <ProblemMessage error={readError} action="Could not load the report's review" /> : null;
  }
  const shown = review.approvalRequired || review.history.length > 0 || review.reviewStatus !== 'NotRequired';
  if (!shown) return null;

  const steps = reviewSteps(review, hold);
  const blocked = steps.some((s) => s === 'submit' || s === 'approveNow') ? submitBlockedReason(readiness) : undefined;
  const why = withheldReason(
    review,
    hasPermission(user, Permissions.incidentApprove),
    hasPermission(user, Permissions.incidentWrite),
  );
  const lastReturn = review.history.find((h) => h.outcome === 'Returned');
  const when = (utc: string | null | undefined) =>
    utc && zone && clock ? formatInstant(utcInstant(utc), zone, clock) : (utc ?? '');

  const refresh = async () => {
    // The report's status, review state and lock change with every step; the review read shares the detail key.
    await queryClient.invalidateQueries({ queryKey: incidentKeys.detail(incident.id) });
    await queryClient.invalidateQueries({ queryKey: ['incidents', 'list'] });
  };

  /**
   * Sends one step, once however often it is pressed. Resolves true when it went through; a refusal that ends the step
   * (not allowed, not found, changed meanwhile) is shown and the report read again, so the actions follow the server.
   * Throws only what the caller keeps for another try: a validation error, or a failure to get an answer.
   */
  const run = async (step: ReviewStep, comments?: string, keepFailures = false): Promise<boolean> => {
    if (sending.current) return false;
    sending.current = true;
    setBusy(true);
    setProblem(undefined);
    setMessage(undefined);
    try {
      const updated = await runReviewStep(incident.id, step, review.pendingReviewId, comments);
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

  const press = (step: ReviewStep) => {
    if (step === 'submit' || step === 'withdraw') void run(step);
    else setAsking(step);
  };

  return (
    <section className={styles.review} aria-labelledby="incident-review-heading">
      <h2 id="incident-review-heading" className={styles.reviewHeading}>
        Supervisor review: <span className={styles.reviewStatus}>{review.reviewStatusLabel}</span>
        {review.approvalWasSelf && review.reviewStatus === 'Approved' ? ' (self-approved)' : ''}
      </h2>
      {review.reviewStatus === 'Approved' && review.approvedAtUtc && (
        <p className={styles.reviewNote}>
          Approved{review.approvedByName ? ` by ${review.approvedByName}` : ''} on {when(review.approvedAtUtc)}.
          {review.changedAfterApproval && <strong> Changed after approval in an amendment.</strong>}
          {/* Only for whoever may change it now: not a reader, and not a closed report. */}
          {review.actions.canAmend && ' Changing it asks why, and the change is recorded with the reason.'}
        </p>
      )}
      {review.reviewStatus === 'Returned' && lastReturn && (
        <p className={styles.reviewNote}>
          Returned{lastReturn.decidedByName ? ` by ${lastReturn.decidedByName}` : ''}
          {lastReturn.decidedAtUtc ? ` on ${when(lastReturn.decidedAtUtc)}` : ''}.
          {/* Shown only where the review read returns them: to the report's authors and reviewers. */}
          {lastReturn.comments && (
            <>
              {' '}
              <strong>To fix:</strong> <span className={styles.reviewComments}>{lastReturn.comments}</span>
            </>
          )}
        </p>
      )}
      {hold && review.actions.canSubmit && (
        <p className={styles.reviewNote}>
          {hold === 'heldByOther'
            ? 'Someone else is editing this report. It can be submitted for review once they release it.'
            : hold === 'adding'
              ? 'Save or cancel the person, property or NIBRS entry open on screen before submitting this report for review.'
              : hold === 'lapsed'
                ? 'Modify again to save your changes, or show the newest version, before submitting it for review.'
                : 'Save and release the report to submit it for review.'}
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
            action="Could not complete the review step"
            onDismiss={() => setProblem(undefined)}
          />
        )}
      </div>
      {blocked && (
        <p id="review-submit-blocked" className={styles.reviewNote}>
          {blocked}
        </p>
      )}
      {steps.length > 0 && (
        <div role="group" aria-label="Review actions" className={styles.lifecycleActions}>
          {steps.map((step) => (
            <Button
              key={step}
              variant={
                step === 'approveNow' || step === 'approve' || (step === 'submit' && !steps.includes('approveNow'))
                  ? 'primary'
                  : 'secondary'
              }
              isDisabled={busy || (blocked !== undefined && (step === 'submit' || step === 'approveNow'))}
              aria-describedby={
                blocked !== undefined && (step === 'submit' || step === 'approveNow')
                  ? 'review-submit-blocked'
                  : undefined
              }
              onPress={() => press(step)}
            >
              {labels[step]}
            </Button>
          ))}
        </div>
      )}
      {review.amendments.length > 0 && (
        <details className={styles.reviewHistory}>
          <summary>Amendments after approval ({review.amendments.length})</summary>
          <ul className={styles.reviewAmendments}>
            {review.amendments.map((a) => (
              <li key={a.amendmentId}>
                {when(a.startedAtUtc)}
                {a.userName ? `, ${a.userName}` : ''}: <span className={styles.reviewComments}>{a.reason}</span>{' '}
                <span className={styles.muted}>
                  ({a.isOpen ? 'being changed now' : a.firstChangedAtUtc ? 'changed' : 'nothing changed'})
                </span>
              </li>
            ))}
          </ul>
        </details>
      )}
      {review.history.length > 0 && (
        <details className={styles.reviewHistory}>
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
                    {when(entry.submittedAtUtc)} {entry.submittedByName ? `by ${entry.submittedByName}` : ''}
                  </td>
                  <td>
                    {entry.outcomeLabel}
                    {entry.isSelfApproval ? ' (self)' : ''}
                  </td>
                  <td>
                    {entry.decidedAtUtc
                      ? `${when(entry.decidedAtUtc)} ${entry.decidedByName ? `by ${entry.decidedByName}` : ''}`
                      : '—'}
                  </td>
                  <td>
                    {entry.comments ?? (entry.commentsHidden ? "Shown to the report's authors and reviewers" : '—')}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </details>
      )}

      <ConfirmDialog
        isOpen={asking === 'approve' || asking === 'approveNow'}
        title={asking === 'approveNow' ? 'Approve your own report?' : 'Approve this report?'}
        confirmLabel="Confirm approval"
        onConfirm={() => {
          // Closed before sending, so a second press cannot send it again.
          const step = asking;
          setAsking(undefined);
          if (step) void run(step);
        }}
        onCancel={() => setAsking(undefined)}
      >
        {asking === 'approveNow'
          ? 'It is recorded as a self-approval, which your agency allows. A draft opens and becomes part of the record.'
          : 'A draft is opened by the approval and becomes part of the record.'}
      </ConfirmDialog>
      {asking === 'return' && (
        <ReturnDialog
          busy={busy}
          onCancel={() => setAsking(undefined)}
          onConfirm={async (comments) => {
            // Done, or refused in a way that ends the step (the slot then says why): either way the dialog closes.
            // A validation error or a failure to get an answer is thrown back, and the dialog keeps the comments.
            await run('return', comments, true);
            setAsking(undefined);
          }}
        />
      )}
    </section>
  );
}

/** The validator's message for the comments (`Comments`), if that is what it refused. */
function commentsError(problem: ApiProblem): string | undefined {
  const errors = problem.problem.errors ?? {};
  const key = Object.keys(errors).find((k) => k.toLowerCase() === 'comments');
  return key ? errors[key]?.[0] : undefined;
}

const commentsRequired = 'Say what the author must fix.';

/**
 * Asks what the author must fix, as TakeOverDialog asks its reason: the field has the focus, Enter in the field does
 * not send (it is several lines), a missing or refused comment is said on the field and focuses it, and a failure to
 * get an answer keeps the dialog and the text so it can be sent again. `onConfirm` throws only that kind of failure.
 */
function ReturnDialog({
  busy,
  onCancel,
  onConfirm,
}: {
  busy: boolean;
  onCancel: () => void;
  onConfirm: (comments: string) => Promise<void>;
}) {
  const [comments, setComments] = useState('');
  const [error, setError] = useState<string>();
  const [failure, setFailure] = useState<unknown>();
  const field = useRef<HTMLInputElement & HTMLTextAreaElement>(null);

  const submit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    event.stopPropagation();
    if (busy) return;
    const trimmed = comments.trim();
    const invalid = !trimmed
      ? commentsRequired
      : trimmed.length > commentsMax
        ? `Must be ${commentsMax} characters or fewer.`
        : undefined;
    if (invalid) {
      setError(invalid);
      field.current?.focus();
      return;
    }
    setError(undefined);
    setFailure(undefined);
    try {
      await onConfirm(trimmed);
    } catch (e) {
      const onComments = e instanceof ApiProblem && e.code === ProblemCodes.validation ? commentsError(e) : undefined;
      if (onComments) {
        setError(onComments);
        field.current?.focus();
      } else {
        // Any other refusal the dialog cannot fix on the field is shown in it as the server words it.
        setFailure(e); // offline, rate limited, the server failing: keep the comments, so they can be sent again
      }
    }
  };

  return (
    <ModalOverlay
      isOpen
      onOpenChange={(open) => !open && !busy && onCancel()}
      isDismissable={!busy}
      isKeyboardDismissDisabled={busy}
      className={dialogStyles.overlay}
    >
      <Modal className={dialogStyles.modal}>
        <Dialog role="alertdialog" className={dialogStyles.dialog}>
          <Heading slot="title" className={dialogStyles.title}>
            Return this report?
          </Heading>
          <form onSubmit={(e) => void submit(e)} noValidate aria-label="Return this report">
            <p className={dialogStyles.body}>The author sees your comments with the report and submits it again.</p>
            <TextField
              id="review-return-comments"
              label="What must be fixed"
              isRequired
              multiline
              rows={4}
              // The dialog opens to ask for the comments: focus starts there (WAI-ARIA APG dialog pattern).
              // eslint-disable-next-line jsx-a11y/no-autofocus
              autoFocus
              inputRef={field}
              value={comments}
              onChange={(v) => {
                setComments(v);
                if (error) setError(undefined);
              }}
              error={error}
              maxLength={commentsMax}
              description={`Up to ${commentsMax} characters.`}
            />
            {failure !== undefined && <ProblemMessage error={failure} action="Could not return the report" />}
            <div className={dialogStyles.actions}>
              <Button onPress={onCancel} isDisabled={busy}>
                Cancel
              </Button>
              <Button type="submit" variant="primary" isDisabled={busy}>
                {busy ? 'Returning…' : 'Return'}
              </Button>
            </div>
          </form>
        </Dialog>
      </Modal>
    </ModalOverlay>
  );
}

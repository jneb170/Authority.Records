// Report approval (1.1) on the incident editor: where the report stands in review, what this user may do now, and the
// history. The review read (GET /incidents/{id}/review) says which actions are allowed; every action is a review route,
// so the server decides and its refusal is shown as it words it. The banners above say what the state means
// (StateBanners.tsx); this slot holds the actions and the history. Submitting is offered in read mode: a report being
// edited is saved and released first, so nothing on screen is left unsaved when it freezes.
import { useState } from 'react';
import { Dialog, Heading, Modal, ModalOverlay } from 'react-aria-components';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { api, unwrap } from '../../../api/client';
import { Button } from '../../../components/Button';
import { ConfirmDialog } from '../../../components/ConfirmDialog';
import { ProblemMessage } from '../../../components/ProblemMessage';
import { StatusMessage } from '../../../components/StatusMessage';
import { TextField } from '../../../components/fields';
import dialogStyles from '../../../components/ConfirmDialog.module.css';
import { formatInstant, utcInstant } from '../../../time/zonedTime';
import { incidentKeys, incidentReviewQuery, type Incident, type IncidentReview } from '../api';
import styles from '../incidents.module.css';

/** The domain's limit on return comments (ReportReviewRules.MaxCommentsLength). */
export const commentsMax = 2000;

export interface ReviewSlotProps {
  incident: Incident;
  /** This user is editing the report: submitting waits until the edits are saved and the report released. */
  editing?: boolean;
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
export function reviewSteps(review: IncidentReview | undefined, editing: boolean): ReviewStep[] {
  if (!review) return [];
  const a = review.actions;
  const steps: ReviewStep[] = [];
  if (a.canSubmit && !editing) {
    if (a.canApproveNow) steps.push('approveNow');
    steps.push('submit');
  }
  if (a.canApprove) steps.push('approve');
  if (a.canReturn) steps.push('return');
  if (a.canWithdraw) steps.push('withdraw');
  return steps;
}

const labels: Record<ReviewStep, string> = {
  approveNow: 'Approve my report',
  submit: 'Submit for review',
  approve: 'Approve',
  return: 'Return to author',
  withdraw: 'Withdraw submission',
};

export function ReviewSlot({ incident, editing = false, zone, clock }: ReviewSlotProps) {
  const queryClient = useQueryClient();
  const { data: review } = useQuery({ ...incidentReviewQuery(incident.id), enabled: !incident.isDeleted });
  const [asking, setAsking] = useState<ReviewStep>();
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const [message, setMessage] = useState<string>();

  if (!review || incident.isDeleted) return null;
  const shown = review.approvalRequired || review.history.length > 0 || review.reviewStatus !== 'NotRequired';
  if (!shown) return null;

  const steps = reviewSteps(review, editing);
  const when = (utc: string | null | undefined) =>
    utc && zone && clock ? formatInstant(utcInstant(utc), zone, clock) : (utc ?? '');

  const run = async (step: ReviewStep, comments?: string) => {
    setBusy(true);
    setProblem(undefined);
    setMessage(undefined);
    try {
      const updated = await runReviewStep(incident.id, step, review.pendingReviewId, comments);
      if (updated) queryClient.setQueryData(incidentKeys.review(incident.id), updated);
      // The report's status, review state and lock change with every step.
      await queryClient.invalidateQueries({ queryKey: incidentKeys.detail(incident.id) });
      await queryClient.invalidateQueries({ queryKey: ['incidents', 'list'] });
      setMessage(done[step]);
    } catch (error) {
      setProblem(error);
    } finally {
      setBusy(false);
      setAsking(undefined);
    }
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
        </p>
      )}
      {editing && review.actions.canSubmit && (
        <p className={styles.reviewNote}>Save and release the report to submit it for review.</p>
      )}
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
              isDisabled={busy}
              onPress={() => (step === 'withdraw' || step === 'submit' ? void run(step) : setAsking(step))}
            >
              {labels[step]}
            </Button>
          ))}
        </div>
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
        confirmLabel="Approve"
        onConfirm={() => asking && void run(asking)}
        onCancel={() => setAsking(undefined)}
      >
        {asking === 'approveNow'
          ? 'It is recorded as a self-approval, which your agency allows. A draft opens and becomes part of the record.'
          : 'A draft is opened by the approval and becomes part of the record.'}
      </ConfirmDialog>
      {asking === 'return' && (
        <ReturnDialog busy={busy} onCancel={() => setAsking(undefined)} onConfirm={(c) => void run('return', c)} />
      )}
    </section>
  );
}

function ReturnDialog({
  busy,
  onCancel,
  onConfirm,
}: {
  busy: boolean;
  onCancel: () => void;
  onConfirm: (comments: string) => void;
}) {
  const [comments, setComments] = useState('');
  const [error, setError] = useState<string>();
  const submit = (event: React.FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    event.stopPropagation();
    const trimmed = comments.trim();
    if (!trimmed) setError('Say what the author must fix.');
    else if (trimmed.length > commentsMax) setError(`Must be ${commentsMax} characters or fewer.`);
    else onConfirm(trimmed);
  };
  return (
    <ModalOverlay
      isOpen
      onOpenChange={(open) => !open && !busy && onCancel()}
      isDismissable
      className={dialogStyles.overlay}
    >
      <Modal className={dialogStyles.modal}>
        <Dialog role="alertdialog" className={dialogStyles.dialog}>
          <Heading slot="title" className={dialogStyles.title}>
            Return this report?
          </Heading>
          <form onSubmit={submit} noValidate aria-label="Return this report">
            <p className={dialogStyles.body}>The author sees your comments with the report and submits it again.</p>
            <TextField
              id="review-return-comments"
              label="What must be fixed"
              isRequired
              multiline
              rows={4}
              value={comments}
              onChange={(v) => {
                setComments(v);
                setError(undefined);
              }}
              error={error}
              maxLength={commentsMax}
            />
            <div className={dialogStyles.actions}>
              {/* The safe choice takes the focus, as in ConfirmDialog. */}
              {/* eslint-disable-next-line jsx-a11y/no-autofocus */}
              <Button autoFocus onPress={onCancel} isDisabled={busy}>
                Cancel
              </Button>
              <Button type="submit" variant="primary" isDisabled={busy}>
                {busy ? 'Working…' : 'Return'}
              </Button>
            </div>
          </form>
        </Dialog>
      </Modal>
    </ModalOverlay>
  );
}

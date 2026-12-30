// The incident's lifecycle actions (lifecycle.ts) and what each asks before it runs. With unsaved edits, Open and
// Close offer "Save and open" in one step (the classic page refuses and sends the officer back); with the agency's
// required fields missing they point at the readiness list instead of failing. The server decides: its refusal is
// shown as it words it.
import { useRef, useState } from 'react';
import { Dialog, Heading, Modal } from 'react-aria-components';
import { ModalOverlay } from '../../layout/actionSlot';
import { useQueryClient } from '@tanstack/react-query';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { TextField } from '../../components/fields';
import { evidenceKeys } from '../evidence/api';
import dialogStyles from '../../components/dialog.module.css';
import { incidentKeys, incidentReadinessQuery, runLifecycle, type Incident } from './api';
import { focusAfterDialog } from '../../components/focusAfterDialog';
import { reasonMax, type LifecycleAction } from './lifecycle';
import { FilledAnswersToCheck, useFilledAnswersCheck } from './nibrs/filledAnswers';
import styles from './incidents.module.css';
import { useReportUnsaved } from '../../components/useUnsavedGuard';

export interface LifecycleBarProps {
  incident: Incident;
  actions: LifecycleAction[];
  /** Unsaved edits on screen. */
  pending: boolean;
  /** Input in a part of the report that is saved by itself ('the family violence section'): closing would strand it. */
  heldBy?: string | undefined;
  /** The form's own save is in flight: no action until it is done (one that saves first would not start). */
  isSaving?: boolean;
  /** Saves the form; resolves true when saved. Its own errors are shown by the form. */
  save: () => Promise<boolean>;
  /** Resolves once what an earlier save set going has answered, so the report opens with it (useFollowFilledAnswers). */
  settled?: (() => Promise<unknown>) | undefined;
  /** After an action that ends editing on the server (close, void, delete). */
  onEditingEnded: (action: LifecycleAction) => Promise<void> | void;
  /** After any action that succeeded. */
  onDone: (action: LifecycleAction) => void;
  /** Moves the focus to the readiness list, when an action needs fields that are missing. */
  showReadiness: () => void;
}

export function LifecycleBar({
  incident,
  actions,
  pending,
  heldBy,
  isSaving = false,
  save,
  settled,
  onEditingEnded,
  onDone,
  showReadiness,
}: LifecycleBarProps) {
  const queryClient = useQueryClient();
  const [asking, setAsking] = useState<LifecycleAction>();
  const [problem, setProblem] = useState<{ action: LifecycleAction; error: unknown }>();
  const [busy, setBusy] = useState(false);
  const problemRef = useRef<HTMLDivElement>(null);
  const [held, setHeld] = useState(false);
  if (held && !heldBy) setHeld(false);
  const filledAnswers = useFilledAnswersCheck(incident.id);
  const [unchecked, setUnchecked] = useState<string>();

  if (actions.length === 0) return null;

  const run = async (action: LifecycleAction, reason?: string) => {
    setBusy(true);
    setProblem(undefined);
    setUnchecked(undefined);
    const shown = filledAnswers.said();
    try {
      if (pending && action.needsReadiness) {
        if (!(await save())) {
          setAsking(undefined);
          return;
        }
      }
      if (action.needsReadiness) {
        await settled?.();
        // Opening is the check of what the question listed (E14, E23): not of an answer that this save, or the one before,
        // changed since, nor of a list it did not show yet.
        const heldBecause =
          action.id === 'open' &&
          (await filledAnswers.heldBecause(shown, pending ? 'Saved, but not opened' : 'Not opened', 'open'));
        if (heldBecause) {
          setAsking(undefined);
          setUnchecked(heldBecause);
          focusAfterDialog(() => problemRef.current);
          return;
        }
        const readiness = await queryClient.fetchQuery({ ...incidentReadinessQuery(incident.id), staleTime: 0 });
        if (!readiness.isComplete) {
          setAsking(undefined);
          showReadiness();
          return;
        }
      }
      const updated = await runLifecycle(incident.id, action.request, reason);
      if (updated) queryClient.setQueryData(incidentKeys.detail(incident.id), updated);
      // A deleted report has no readiness or review (the routes answer 404): show it deleted at once, so the readiness
      // list unmounts and the review query turns off (both are enabled only for a report that is not deleted). They are
      // not removed: removing a query that still has a mounted observer refetches it at once, before the re-render,
      // and that request answers 404. In-flight reads are cancelled, and the invalidation below leaves both alone.
      if (action.id === 'delete') {
        queryClient.setQueryData(incidentKeys.detail(incident.id), (old: Incident | undefined) =>
          old ? { ...old, isDeleted: true } : old,
        );
        await queryClient.cancelQueries({ queryKey: incidentKeys.readiness(incident.id) });
        await queryClient.cancelQueries({ queryKey: incidentKeys.review(incident.id) });
      }
      if (['close', 'void', 'delete'].includes(action.id)) await onEditingEnded(action);
      await queryClient.invalidateQueries({
        queryKey: incidentKeys.all,
        predicate: (q) => !(action.id === 'delete' && (q.queryKey[3] === 'readiness' || q.queryKey[3] === 'review')),
      });
      // Voiding, closing and reopening change what the report holds of its evidence, shown on this page.
      await queryClient.invalidateQueries({ queryKey: evidenceKeys.all });
      setAsking(undefined);
      onDone(action);
    } catch (error) {
      setAsking(undefined);
      setProblem({ action, error });
      // The refusal takes the focus, as a success message does (spec, "Accessibility and keyboard").
      focusAfterDialog(() => problemRef.current);
    } finally {
      setBusy(false);
    }
  };

  const press = (action: LifecycleAction) => {
    if (action.id === 'close' && heldBy) {
      setProblem(undefined);
      setUnchecked(undefined);
      setHeld(true);
      focusAfterDialog(() => problemRef.current);
    } else if (action.skipConfirm) void run(action);
    else setAsking(action);
  };

  const confirmLabel = (a: LifecycleAction) =>
    pending && a.needsReadiness ? `Save and ${a.label.toLowerCase().replace(' report', '')}` : a.confirmLabel;

  return (
    <div className={styles.lifecycle}>
      <div role="group" aria-label="Report status actions" className={styles.lifecycleActions}>
        {actions.map((a) => (
          <Button
            key={a.id}
            variant={a.destructive ? 'danger' : 'secondary'}
            isDisabled={busy || isSaving}
            onPress={() => press(a)}
          >
            {a.label}
          </Button>
        ))}
      </div>
      {held && heldBy && (
        <div ref={problemRef} tabIndex={-1} className={styles.anchorTarget}>
          <StatusMessage kind="warning">
            Save or cancel {heldBy} first: closing the report ends your edit.
          </StatusMessage>
        </div>
      )}
      {unchecked && !held && (
        <div ref={problemRef} tabIndex={-1} className={styles.anchorTarget}>
          <StatusMessage kind="warning" dismissible onDismiss={() => setUnchecked(undefined)}>
            {unchecked}
          </StatusMessage>
        </div>
      )}
      {problem && (
        <div ref={problemRef} tabIndex={-1} className={styles.anchorTarget}>
          <ProblemMessage
            error={problem.error}
            action={`Could not ${problem.action.label.toLowerCase()}`}
            onDismiss={() => setProblem(undefined)}
          />
        </div>
      )}

      {asking && !asking.needsReason && (
        <ConfirmDialog
          isOpen
          title={asking.confirmTitle}
          confirmLabel={busy ? 'Working…' : confirmLabel(asking)}
          onCancel={() => !busy && setAsking(undefined)}
          onConfirm={() => !busy && void run(asking)}
        >
          {asking.confirmBody}
          {pending && asking.needsReadiness && <p>Your changes are saved first.</p>}
          {/* Where the agency reviews no reports, opening the draft is the check of what was filled in (E14, E23). */}
          {asking.id === 'open' && <FilledAnswersToCheck incidentId={incident.id} doing="Opening" inDialog />}
        </ConfirmDialog>
      )}
      {asking?.needsReason && (
        <ReasonDialog
          action={asking}
          busy={busy}
          onCancel={() => setAsking(undefined)}
          onConfirm={(reason) => void run(asking, reason)}
        />
      )}
    </div>
  );
}

/** A confirmation that needs a reason (void, reopen): required, at most the domain's length. */
function ReasonDialog({
  action,
  busy,
  onCancel,
  onConfirm,
}: {
  action: LifecycleAction;
  busy: boolean;
  onCancel: () => void;
  onConfirm: (reason: string) => void;
}) {
  const [reason, setReason] = useState('');
  // Open only while shown: the reason counts as unsaved input (classic B0, D17), with no prompt on leaving.
  useReportUnsaved(true);
  const [error, setError] = useState<string>();
  const submit = (event: React.FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    event.stopPropagation();
    const trimmed = reason.trim();
    if (!trimmed) setError('Enter the reason.');
    else if (trimmed.length > reasonMax) setError(`Must be ${reasonMax} characters or fewer.`);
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
            {action.confirmTitle}
          </Heading>
          <form onSubmit={submit} noValidate aria-label={action.confirmTitle}>
            <p className={dialogStyles.body}>{action.confirmBody}</p>
            <TextField
              id={`reason-${action.id}`}
              label="Reason"
              isRequired
              multiline
              rows={3}
              value={reason}
              onChange={(v) => {
                setReason(v);
                setError(undefined);
              }}
              error={error}
              maxLength={reasonMax}
            />
            <div className={dialogStyles.actions}>
              {/* The safe choice takes the focus, as in ConfirmDialog. */}
              {/* eslint-disable-next-line jsx-a11y/no-autofocus */}
              <Button autoFocus onPress={onCancel} isDisabled={busy}>
                Cancel
              </Button>
              <Button type="submit" variant={action.destructive ? 'danger' : 'primary'} isDisabled={busy}>
                {busy ? 'Working…' : action.confirmLabel}
              </Button>
            </div>
          </form>
        </Dialog>
      </Modal>
    </ModalOverlay>
  );
}

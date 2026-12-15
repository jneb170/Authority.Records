// The record's lifecycle actions (lifecycle.ts): a button each, a confirmation in the classic page's words, the
// server's refusal shown as it words it, and the arrest read again after each. A delete leads to the list, which says
// so and offers Undo. After a delete nothing about the arrest is read again (each read would answer 404: api.ts,
// unlessDeleted); the list is.
import { useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { Archive, CheckCheck, FolderOpen, Lock, Trash2 } from 'lucide-react';
import type { CurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import {
  ArrestPicklists,
  arrestKeys,
  arrestReviewQuery,
  markArrestDeleted,
  picklistSettingQuery,
  unlessDeleted,
  type Arrest,
} from './api';
import { arrestActions, runArrestAction, type ArrestAction } from './lifecycle';
import styles from './arrests.module.css';
import { focusWhenPresent } from '../../components/focusAfterDialog';

const icons = { open: FolderOpen, finalize: CheckCheck, close: Lock, archive: Archive, delete: Trash2 } as const;
const messageId = 'arrest-action-result';

export function ArrestActions({
  arrest,
  user,
  editing,
  heldByOther,
}: {
  arrest: Arrest;
  user: CurrentUser;
  editing: boolean;
  heldByOther: boolean;
}) {
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  // The same read as the review panel's (shared cache): where the agency reviews arrest reports, Open, Close and Finalize
  // wait for the approval the server would ask for (roadmap 1.1 PR 7).
  const { data: review } = useQuery({
    ...arrestReviewQuery(arrest.id),
    enabled: unlessDeleted(queryClient, arrest.id),
  });
  // Where the agency requires an arrest type, Finalize and Close wait for one, as the server does (usability item 7); the
  // readiness checklist says so.
  const { data: typeSetting } = useQuery(picklistSettingQuery(ArrestPicklists.arrestType));
  const typeMissing = (typeSetting?.isRequired ?? false) && !arrest.arrestTypeId;
  const actions = arrestActions(
    arrest,
    user,
    editing,
    heldByOther,
    review && {
      openNeedsApproval: review.actions.openNeedsApproval,
      closeNeedsApproval: review.actions.closeNeedsApproval,
      pending: review.reviewStatus === 'Pending',
    },
    typeMissing,
  );
  const [asking, setAsking] = useState<ArrestAction>();
  const [busy, setBusy] = useState(false);
  const [result, setResult] = useState<{ done: string } | { problem: unknown; label: string }>();

  // Focus goes to what the action said, since the button pressed may be gone with the new status.
  const focusResult = () => focusWhenPresent(() => document.getElementById(messageId));

  const run = async (a: ArrestAction) => {
    let navigatedAway = false;
    setBusy(true);
    setResult(undefined);
    try {
      await runArrestAction(arrest.id, a.id);
      if (a.id === 'delete') {
        // The list says so and offers Undo. Marked before anything can refetch, so no read of it runs again.
        markArrestDeleted(queryClient, arrest.id);
        // The list is read afresh when it opens, so the deleted row is never shown there to click.
        queryClient.removeQueries({ queryKey: ['arrests', 'list'] });
        navigatedAway = true;
        await navigate({
          to: '/arrests',
          search: {},
          state: { arrestDeleted: { id: arrest.id, recordNumber: arrest.recordNumber } },
        });
        // Its cached record goes too, so Back to it answers as not found (ArrestScreen) rather than a live Draft.
        queryClient.removeQueries({ queryKey: arrestKeys.detail(arrest.id) });
        void queryClient.invalidateQueries({ queryKey: ['incidents'] });
        return;
      }
      // The linked incidents read the arrest's status (their readiness to close, their arrests column).
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: arrestKeys.all }),
        queryClient.invalidateQueries({ queryKey: ['incidents'] }),
      ]);
      setResult({ done: a.done });
    } catch (e) {
      setResult({ problem: e, label: a.label });
      // A refusal often means the arrest changed (another user's lock, a status moved elsewhere): read it again, so
      // the buttons and the lock banner follow the server.
      void queryClient.invalidateQueries({ queryKey: arrestKeys.all });
    } finally {
      setBusy(false);
      // Not after a delete: it has left for the list, whose heading takes the focus.
      if (!navigatedAway) focusResult();
    }
  };

  if (actions.length === 0 && !result) return null;
  return (
    <section className={styles.card} aria-labelledby="arrest-sec-actions">
      <h2 id="arrest-sec-actions" className={styles.cardTitle} tabIndex={-1}>
        Status
      </h2>
      <div id={messageId} tabIndex={-1}>
        {result && 'done' in result && (
          <StatusMessage kind="success" dismissible onDismiss={() => setResult(undefined)}>
            {result.done}
          </StatusMessage>
        )}
        {result && 'problem' in result && (
          <ProblemMessage
            error={result.problem}
            action={`Could not ${result.label.toLowerCase()} the arrest`}
            onDismiss={() => setResult(undefined)}
          />
        )}
      </div>
      {actions.length > 0 && (
        <div className={styles.linkRow}>
          {actions.map((a) => {
            const Icon = icons[a.id];
            return (
              <Button
                key={a.id}
                variant={a.destructive ? 'danger' : 'secondary'}
                isDisabled={busy}
                onPress={() => setAsking(a)}
              >
                <Icon aria-hidden="true" />
                {a.label}
              </Button>
            );
          })}
        </div>
      )}
      <ConfirmDialog
        isOpen={asking !== undefined}
        title={asking?.confirmTitle ?? ''}
        confirmLabel={asking?.confirmLabel ?? ''}
        onCancel={() => setAsking(undefined)}
        onConfirm={() => {
          const a = asking;
          setAsking(undefined);
          if (a) void run(a);
        }}
      >
        {asking?.confirmBody}
      </ConfirmDialog>
    </section>
  );
}

// Issue and Delete on the citation's record (Documents/specs/web-citations.md, "Issue and delete (PR 7)"), after the
// arrest's lifecycle actions. No allowed-actions route exists yet (API gaps, 6), so this screen decides when they are
// offered, from whether the citation is issued, its lock and the user's permissions; the server still decides.
//
// Issue (citation.write, a pending citation, in Modify: the server issues only under the caller's own lock). Unsaved
// changes are saved first, through the same save as Save, keeping the lock; a save that fails sends no Issue and its
// error shows, the edit kept. Then the issue check is read again and the confirmation lists that fresh check's problems,
// never the ones from before the save. The server decides: its 422 `citation.issue.incomplete` puts its problems in
// the checklist, in its words, with focus there. Issued, the lock is let go and the record and checklist read again.
//
// Delete (citation.delete, a pending citation, not while another user holds the lock). The server leaves a lock in
// place on delete, and a deleted citation's lock cannot be let go (it reads as 404), so this user's own lock goes first;
// while editing, the delete is sent only once the lock has left edit mode (as the location screen does: until then the
// lock holds back every other write about the record). From the moment it is sent no read of the citation runs again
// (api.ts, unlessDeleted); the list then says so and offers Undo.
import { useEffect, useRef, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { FileCheck2, Trash2 } from 'lucide-react';
import { ApiProblem } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { focusWhenPresent } from '../../components/focusAfterDialog';
import {
  citationKeys,
  citationLockRoutes,
  clearCitationDeleted,
  deleteCitation,
  issueCheckQuery,
  issueCitation,
  markCitationDeleted,
  type Citation,
} from './api';
import type { CitationEditing } from './CitationEditing';
import styles from './citations.module.css';

export type IssueProblem = { code: string; message: string };

const messageId = 'citation-action-result';

export function CitationActions({
  citation,
  user,
  edit,
  onIssueRefused,
}: {
  citation: Citation;
  user: CurrentUser;
  edit: CitationEditing;
  /** The server's 422 `citation.issue.incomplete`: its problems, for the checklist, which takes the focus. */
  onIssueRefused: (problems: IssueProblem[]) => void;
}) {
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const heldByOther = citation.isLocked && citation.lockedByUserId !== user.userId;
  const canIssue = hasPermission(user, Permissions.citationWrite) && !citation.isIssued && edit.editing;
  const canDelete = hasPermission(user, Permissions.citationDelete) && !citation.isIssued && !heldByOther;
  const label = citation.citationNum || `#${citation.recordNumber}`;

  const [asking, setAsking] = useState<{ kind: 'issue'; problems: IssueProblem[] } | { kind: 'delete' }>();
  const [busy, setBusy] = useState(false);
  const [result, setResult] = useState<{ done: string } | { problem: unknown; action: string }>();
  const focusResult = () => focusWhenPresent(() => document.getElementById(messageId));
  // The edit ended while Issue was being asked (the lock lapsed or was taken over behind the dialog): the question goes,
  // so the lapse shows and nothing is issued without this user's lock.
  // Adjusted while rendering, as React advises for state that follows a prop, rather than in an effect.
  if (asking?.kind === 'issue' && !canIssue) setAsking(undefined);

  // Issue, step 1: save what is unsaved (keeping the lock), then ask with the fresh check's problems.
  const startIssue = async () => {
    setBusy(true);
    setResult(undefined);
    try {
      if ((edit.dirty || edit.typedCharge()) && !(await edit.saveForIssue())) return;
      try {
        const check = await queryClient.fetchQuery({ ...issueCheckQuery(citation.id), staleTime: 0 });
        setAsking({ kind: 'issue', problems: check.problems ?? [] });
      } catch (e) {
        setResult({ problem: e, action: 'Could not check the citation before issuing it' });
        focusResult();
      }
    } finally {
      setBusy(false);
    }
  };

  // Issue, step 2: the user said yes. Nothing is issued until the server says so.
  const issue = async () => {
    setBusy(true);
    setResult(undefined);
    let refused = false;
    try {
      await issueCitation(citation.id);
      // The lock's release reads the record again; the checklist and the rest follow.
      await edit.lock.stopEditing().catch(() => undefined);
      await queryClient.invalidateQueries({ queryKey: citationKeys.all });
      setResult({ done: 'Issued.' });
    } catch (e) {
      // With its problems for the checklist; one without any is shown here like any other refusal.
      if (e instanceof ApiProblem && e.code === 'citation.issue.incomplete' && e.problem.problems?.length) {
        refused = true;
        onIssueRefused(e.problem.problems ?? []);
      } else {
        setResult({ problem: e, action: 'Could not issue the citation' });
      }
      // A refusal often means the citation changed (another user's lock, issued elsewhere): read it again, so the
      // actions and the lock banner follow the server. The checklist keeps the refusal's words until a newer check.
      void queryClient.invalidateQueries({ queryKey: citationKeys.detail(citation.id), exact: true });
    } finally {
      setBusy(false);
      if (!refused) focusResult();
    }
  };

  // Delete. While editing, the lock goes first and the delete waits for it (the effect below).
  const deleteOnceReleased = useRef(false);
  const remove = async () => {
    setBusy(true);
    setResult(undefined);
    // The user confirmed the delete, which drops what is on screen with the citation: typed while editing, or still
    // shown after an edit that ended unsaved (lapsed, a conflict), which would otherwise ask before the list opens.
    if (edit.unsaved) edit.discard();
    if (edit.editing) {
      deleteOnceReleased.current = true;
      await edit.lock.stopEditing().catch(() => undefined);
      return;
    }
    // Held by this user in another tab (the record says so): it is still this user's lock to let go.
    if (citation.isLocked && citation.lockedByUserId === user.userId)
      await citationLockRoutes(citation.id)
        .release()
        .catch(() => undefined);
    await sendDelete();
  };
  const sendDelete = async () => {
    // From here no read of this citation starts, and one already on its way (the lock's release re-reads the record)
    // is cancelled, so none reaches the server after the delete.
    markCitationDeleted(queryClient, citation.id);
    await queryClient.cancelQueries({ queryKey: citationKeys.detail(citation.id) });
    try {
      await deleteCitation(citation.id);
    } catch (e) {
      // Refused (another user took the lock meanwhile, issued elsewhere, a changed role, no connection): said as a
      // failed delete, and the citation read again so its lock and actions show as they now are.
      clearCitationDeleted(queryClient, citation.id);
      setResult({ problem: e, action: 'Could not delete the citation' });
      setBusy(false);
      void queryClient.invalidateQueries({ queryKey: citationKeys.detail(citation.id) });
      focusResult();
      return;
    }
    // The list is read afresh when it opens, so the deleted row is never shown there to click.
    queryClient.removeQueries({ queryKey: ['citations', 'list'] });
    await navigate({
      to: '/citations',
      search: {},
      state: { citationDeleted: { id: citation.id, recordNumber: citation.recordNumber } },
    });
    // Its cached record goes too, so Back to it answers as not found rather than a live pending citation.
    queryClient.removeQueries({ queryKey: citationKeys.detail(citation.id) });
    // The incidents list their citations.
    void queryClient.invalidateQueries({ queryKey: ['incidents'] });
  };
  const sendDeleteRef = useRef(sendDelete);
  useEffect(() => {
    sendDeleteRef.current = sendDelete;
  });
  // The lock's hold on other writes ends in its own effect's cleanup, which runs before this effect in the same commit.
  const mode = edit.lock.mode;
  useEffect(() => {
    if (!deleteOnceReleased.current || mode === 'editing') return;
    deleteOnceReleased.current = false;
    void sendDeleteRef.current();
  }, [mode]);

  if (!canIssue && !canDelete && !result) return null;
  return (
    <section className={styles.card} aria-labelledby="citation-actions-title">
      <h2 id="citation-actions-title" className={styles.cardTitle} tabIndex={-1}>
        Status
      </h2>
      <div id={messageId} tabIndex={-1}>
        {result && 'done' in result && (
          <StatusMessage kind="success" dismissible onDismiss={() => setResult(undefined)}>
            {result.done}
          </StatusMessage>
        )}
        {result && 'problem' in result && (
          <ProblemMessage error={result.problem} action={result.action} onDismiss={() => setResult(undefined)} />
        )}
      </div>
      {(canIssue || canDelete) && (
        <div className={styles.linkRow}>
          {canIssue && (
            <Button variant="primary" isDisabled={busy || edit.saving} onPress={() => void startIssue()}>
              <FileCheck2 aria-hidden="true" />
              {/* One name whether or not it saves first: a name starting "Save" would read as the form's Save. */}
              Issue…
            </Button>
          )}
          {canDelete && (
            <Button variant="danger" isDisabled={busy || edit.saving} onPress={() => setAsking({ kind: 'delete' })}>
              <Trash2 aria-hidden="true" />
              Delete…
            </Button>
          )}
        </div>
      )}
      <ConfirmDialog
        isOpen={asking?.kind === 'issue'}
        title={`Issue citation ${label}?`}
        confirmLabel="Issue"
        onCancel={() => setAsking(undefined)}
        onConfirm={() => {
          setAsking(undefined);
          void issue();
        }}
      >
        An issued citation is the document the defendant holds, and it cannot be set back to pending.
        {asking?.kind === 'issue' && asking.problems.length > 0 && (
          <>
            {' '}
            The latest check says it still lacks:
            <ul className={styles.checklist}>
              {asking.problems.map((p) => (
                <li key={p.code}>{p.message}</li>
              ))}
            </ul>
          </>
        )}
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={asking?.kind === 'delete'}
        title="Delete this pending citation?"
        confirmLabel="Delete"
        onCancel={() => setAsking(undefined)}
        onConfirm={() => {
          setAsking(undefined);
          void remove();
        }}
      >
        It leaves the citations list. You can undo this from the message that follows.
        {edit.unsaved && ' Your unsaved changes are discarded.'}
      </ConfirmDialog>
    </section>
  );
}

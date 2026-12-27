// The merges a name took part in (classic retirement B8c; the Blazor NameMergeHistory, LEITSC section 2, phase 2c):
// which record survived, who merged them and when, why and on what evidence, and whether it was undone. Shown on either
// name's profile, the retired one's too, once there is a merge. A reviewer (name.merge) undoes the latest merge of a
// retired record from here, with a reason kept with the merge; not while editing the name, since the undo may put back
// the name's own fields under the edit (the Blazor page reloaded its form; here the edit is saved or released first).
import { useRef, useState, type FormEvent, type ReactNode, type RefObject } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { Undo2, X } from 'lucide-react';
import { Permissions } from '../../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../../auth/session';
import { Button } from '../../../components/Button';
import { TextField } from '../../../components/fields';
import { focusWhenPresent } from '../../../components/focusAfterDialog';
import { FormDialog } from '../../../components/FormDialog';
import { ProblemMessage } from '../../../components/ProblemMessage';
import { StatusMessage } from '../../../components/StatusMessage';
import { displayNamesQuery, unlessDeleted } from '../api';
import {
  nameMergesQuery,
  reasonMaxLength,
  unmergeName,
  unmergeText,
  validationMessages,
  type NameMerge,
} from './mergesApi';
import styles from '../names.module.css';
import { Dd } from '../../../components/Value';

export function NameMergeHistory({
  nameId,
  editing,
  when,
}: {
  nameId: string;
  /** The user edits the name (holds its lock or has changes not saved): an undo waits until they save or release. */
  editing: boolean;
  /** An instant in the agency's zone and clock. */
  when: (utc: string) => string;
}) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const { data: merges, error } = useQuery({ ...nameMergesQuery(nameId), enabled: unlessDeleted(queryClient, nameId) });
  // Who merged and who undid, by name, for a user who may read display names (records.read), as the record card does.
  const people =
    hasPermission(user, Permissions.recordsRead) && merges
      ? [
          ...new Set(
            merges.flatMap((m) => [m.mergedByUserId, m.unmergedByUserId]).filter((id): id is string => Boolean(id)),
          ),
        ].sort()
      : [];
  const { data: names } = useQuery(displayNamesQuery(people));
  const canReview = hasPermission(user, Permissions.nameMerge);
  const [undoing, setUndoing] = useState<NameMerge>();
  const [done, setDone] = useState<string>();
  // An undo under way: Escape and a press outside do not close the dialog then, so its answer, a refusal above all,
  // is shown (its Cancel waits too).
  const sendingRef = useRef(false);
  // Editing withdraws an open undo for good: the dialog must not come back by itself once the name is saved.
  const [wasEditing, setWasEditing] = useState(editing);
  if (editing !== wasEditing) {
    setWasEditing(editing);
    if (editing) setUndoing(undefined);
  }

  // A failed first read is said; a failed read again (the window refocused) keeps the history and any open undo.
  if (error && !merges) return <ProblemMessage error={error} action="Could not load the name's merge history" />;
  // As the Blazor page: nothing at all until there is a merge.
  if (!merges || merges.length === 0) return null;

  const by = (id: string | null | undefined) => (id && names?.[id] ? ` by ${names[id]}` : '');
  return (
    <section className={styles.card} aria-labelledby="name-merges">
      <h2 id="name-merges" className={styles.cardTitle} tabIndex={-1}>
        Merge history
      </h2>
      {error && <ProblemMessage error={error} action="Could not read the name's merge history again" />}
      {done && (
        <StatusMessage kind="success" dismissible onDismiss={() => setDone(undefined)}>
          {done}
        </StatusMessage>
      )}
      <ul className={styles.entries} aria-labelledby="name-merges">
        {merges.map((m) => (
          <li key={m.mergeId} className={styles.entry}>
            <p className={styles.entryTitle}>
              <span>
                <NameRef recordNumber={m.retiredRecordNumber} /> merged into{' '}
                <NameRef recordNumber={m.survivorRecordNumber} />
              </span>
              {m.isUndone && <span className={styles.badge}>Undone</span>}
            </p>
            <dl className={styles.facts}>
              <Fact label="Merged">
                {when(m.mergedAtUtc)}
                {by(m.mergedByUserId)}
              </Fact>
              <Fact label="Reason">
                <span className={styles.prewrap}>{m.reason}</span>
              </Fact>
              {m.evidence.length > 0 && <Fact label="Evidence">{m.evidence.map((e) => e.description).join('; ')}</Fact>}
              {m.isUndone && m.unmergedAtUtc && (
                <Fact label="Undone">
                  {when(m.unmergedAtUtc)}
                  {by(m.unmergedByUserId)}
                  {m.unmergeReason && (
                    <>
                      : <span className={styles.prewrap}>{m.unmergeReason}</span>
                    </>
                  )}
                </Fact>
              )}
            </dl>
            {!m.isUndone &&
              m.canUndo &&
              canReview &&
              (editing ? (
                <p className={styles.muted}>Save or release the name to undo this merge.</p>
              ) : (
                <div className={styles.formActions}>
                  <Button
                    variant="danger"
                    onPress={() => {
                      setDone(undefined);
                      setUndoing(m);
                    }}
                    aria-label={`Undo merge of ${numbered(m.retiredRecordNumber)} into ${numbered(m.survivorRecordNumber)}`}
                  >
                    <Undo2 aria-hidden="true" />
                    Undo merge
                  </Button>
                </div>
              ))}
          </li>
        ))}
      </ul>
      <FormDialog
        isOpen={undoing !== undefined && !editing}
        title="Undo this merge?"
        onCancel={() => {
          if (!sendingRef.current) setUndoing(undefined);
        }}
      >
        {undoing && (
          <UndoForm
            merge={undoing}
            sendingRef={sendingRef}
            onCancel={() => setUndoing(undefined)}
            onDone={async (text) => {
              // Records, details and fields moved between the two names: everything shown may have changed (this
              // name, its photos and details, the other areas' sections, the lists). Read before the dialog closes,
              // so the merge just undone is never offered again meanwhile.
              await queryClient.invalidateQueries();
              setUndoing(undefined);
              setDone(text);
              focusWhenPresent(() => document.getElementById('name-merges'));
            }}
          />
        )}
      </FormDialog>
    </section>
  );
}

function UndoForm({
  merge,
  sendingRef,
  onCancel,
  onDone,
}: {
  merge: NameMerge;
  sendingRef: RefObject<boolean>;
  onCancel: () => void;
  onDone: (text: string) => Promise<void>;
}) {
  const [reason, setReason] = useState('');
  const [reasonError, setReasonError] = useState<string>();
  const [problem, setProblem] = useState<unknown>();
  const [sending, setSending] = useState(false);
  const submit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    event.stopPropagation();
    if (sending) return;
    if (!reason.trim()) {
      setReasonError('Give a reason for undoing the merge.');
      document.getElementById('unmerge-reason')?.focus();
      return;
    }
    setSending(true);
    sendingRef.current = true;
    setProblem(undefined);
    let result;
    try {
      result = await unmergeName(merge.mergeId, reason.trim());
    } catch (e) {
      sendingRef.current = false;
      const messages = validationMessages(e);
      if (messages?.reason) {
        setReasonError(messages.reason);
        document.getElementById('unmerge-reason')?.focus();
      }
      if (!messages?.reason || messages.other) setProblem(e);
      setSending(false);
      return;
    }
    // Done: the dialog stays, "Undoing…", until everything is read again, then closes.
    try {
      await onDone(unmergeText(result));
    } finally {
      sendingRef.current = false;
    }
  };
  return (
    <form noValidate onSubmit={(e) => void submit(e)} className={styles.dialogForm}>
      <p>
        {capitalise(numbered(merge.retiredRecordNumber))} comes back with what came from it. Anything changed or added
        on {numbered(merge.survivorRecordNumber)} since the merge stays there.
      </p>
      <TextField
        id="unmerge-reason"
        label="Reason for undoing the merge"
        isRequired
        multiline
        rows={3}
        maxLength={reasonMaxLength}
        value={reason}
        onChange={(value) => {
          setReason(value);
          setReasonError(undefined);
        }}
        error={reasonError}
        description="Kept with the merge."
        // The dialog opens to ask for the reason (the dialog pattern), so the field takes the focus.
        // eslint-disable-next-line jsx-a11y/no-autofocus
        autoFocus
      />
      {problem !== undefined && (
        <ProblemMessage error={problem} action="Could not undo the merge" onDismiss={() => setProblem(undefined)} />
      )}
      <div className={styles.dialogActions}>
        <Button onPress={onCancel} isDisabled={sending}>
          <X aria-hidden="true" />
          Cancel
        </Button>
        <Button type="submit" variant="danger" isDisabled={sending}>
          <Undo2 aria-hidden="true" />
          {sending ? 'Undoing…' : 'Undo merge'}
        </Button>
      </div>
    </form>
  );
}

/** "No. 10002", linked to the name; a name no longer in the index (deleted since) has no number to show. */
function NameRef({ recordNumber }: { recordNumber: number | null | undefined }) {
  if (recordNumber === null || recordNumber === undefined) return <>a name no longer in the index</>;
  return (
    <>
      No.{' '}
      <Link to="/names/by-number/$recordNumber" params={{ recordNumber: String(recordNumber) }}>
        {recordNumber}
      </Link>
    </>
  );
}

/** "No. 10002", or "the other name" when the merge no longer names it. */
const numbered = (recordNumber: number | null | undefined) =>
  recordNumber === null || recordNumber === undefined ? 'the other name' : `No. ${recordNumber}`;

function Fact({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className={styles.fact}>
      <dt>{label}</dt>
      <Dd>{children}</Dd>
    </div>
  );
}

const capitalise = (text: string) => text.charAt(0).toUpperCase() + text.slice(1);

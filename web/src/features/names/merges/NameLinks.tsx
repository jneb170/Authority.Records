// For reviewers (name.merge): the user's agency's records that point at this name (classic retirement B8c; the Blazor
// NameLinksPanel, LEITSC section 2, phase 2c), of the types they may read, each of which can be moved to another name
// when the wrong person was chosen. The record keeps its snapshot of the person; only its link to the name index moves
// (a NIBRS victim's or offender's age, sex, race and ethnicity take the new person's, which needs edit rights on the
// incident). A link the server withholds (a victim's pseudonym) names no record and cannot be moved. Not on a name
// merged away: its records moved to the survivor.
import { useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link as AriaLink } from 'react-aria-components';
import { ArrowRightLeft, UserPlus, X } from 'lucide-react';
import { Permissions } from '../../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../../auth/session';
import { Button } from '../../../components/Button';
import { TextField } from '../../../components/fields';
import { ProblemMessage } from '../../../components/ProblemMessage';
import { StatusMessage } from '../../../components/StatusMessage';
import { NameSearch } from '../../arrests/ArresteePicker';
import { NewNameDialog } from '../../arrests/NewNameDialog';
import { unlessDeleted } from '../api';
import { calendarDate, formatDate } from '../nameDisplay';
import { reasonMaxLength } from './NameMergeHistory';
import { emptyId, nameLinksQuery, relinkNameRecord, validationMessages, type NameLink } from './mergesApi';
import styles from '../names.module.css';

export function NameLinks({ nameId }: { nameId: string }) {
  const queryClient = useQueryClient();
  const { data: links, error } = useQuery({ ...nameLinksQuery(nameId), enabled: unlessDeleted(queryClient, nameId) });
  const [moving, setMoving] = useState<NameLink>();
  const [done, setDone] = useState<string>();

  return (
    <section className={styles.card} aria-labelledby="name-links">
      <h2 id="name-links" className={styles.cardTitle} tabIndex={-1}>
        Linked records
      </h2>
      <p className={styles.muted}>
        Your agency’s records that point at this name. Move one when it names the wrong person.
      </p>
      {done && (
        <StatusMessage kind="success" dismissible onDismiss={() => setDone(undefined)}>
          {done}
        </StatusMessage>
      )}
      {error ? (
        <ProblemMessage error={error} action="Could not load the linked records" />
      ) : !links ? (
        <p aria-busy="true">Loading the linked records…</p>
      ) : links.length === 0 ? (
        <p className={styles.empty}>None of your agency’s records that you may read point at this name.</p>
      ) : (
        <ul className={styles.entries} aria-labelledby="name-links">
          {links.map((link, i) => {
            const movable = link.recordId !== emptyId && link.recordId !== '';
            const isMoving =
              moving !== undefined && moving.recordId === link.recordId && moving.recordType === link.recordType;
            return (
              <li key={movable ? `${link.recordType}:${link.recordId}` : `withheld:${i}`} className={styles.entry}>
                <p className={styles.entryTitle}>
                  {/* An address under /app opens in this app; an arrest's is its classic page until classic B11. */}
                  {link.url ? <AriaLink href={link.url}>{link.description}</AriaLink> : <span>{link.description}</span>}
                </p>
                <dl className={styles.facts}>
                  <div className={styles.fact}>
                    <dt>Date</dt>
                    {/* The record's own date, shown as the Blazor panel showed it: the calendar date it holds. */}
                    <dd>{formatDate(calendarDate(link.date)) ?? 'Not recorded'}</dd>
                  </div>
                </dl>
                {movable &&
                  (isMoving ? (
                    <MoveForm
                      link={link}
                      nameId={nameId}
                      onCancel={() => setMoving(undefined)}
                      onMoved={async (text) => {
                        setMoving(undefined);
                        setDone(text);
                        // The record now names another person: this list, that name's and the record's own screens.
                        await queryClient.invalidateQueries();
                        document.getElementById('name-links')?.focus();
                      }}
                    />
                  ) : (
                    <div className={styles.formActions}>
                      <Button
                        onPress={() => {
                          setDone(undefined);
                          setMoving(link);
                        }}
                        aria-label={`Move ${link.description} to another name`}
                      >
                        <ArrowRightLeft aria-hidden="true" />
                        Move to another name
                      </Button>
                    </div>
                  ))}
              </li>
            );
          })}
        </ul>
      )}
    </section>
  );
}

function MoveForm({
  link,
  nameId,
  onCancel,
  onMoved,
}: {
  link: NameLink;
  nameId: string;
  onCancel: () => void;
  onMoved: (text: string) => Promise<void>;
}) {
  const user = useCurrentUser();
  const formId = `move-${link.recordType}-${link.recordId}`;
  const [target, setTarget] = useState<{ id: string; label: string; recordNumber?: number }>();
  const [typed, setTyped] = useState('');
  const [creating, setCreating] = useState(false);
  const [reason, setReason] = useState('');
  const [errors, setErrors] = useState<{ target?: string; reason?: string }>({});
  const [problem, setProblem] = useState<unknown>();
  const [sending, setSending] = useState(false);

  const choose = (name: { id: string; label: string; recordNumber?: number }) => {
    if (name.id === nameId) {
      setErrors((e) => ({ ...e, target: 'Choose a different name from this one.' }));
      return;
    }
    setTarget(name);
    setErrors((e) => ({ ...e, target: undefined }));
  };

  const submit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    event.stopPropagation();
    if (sending) return;
    const found = {
      target: target ? undefined : 'Choose the name to move the record to.',
      reason: reason.trim() ? undefined : 'Give a reason for moving the record.',
    };
    setErrors(found);
    if (found.target || found.reason || !target) {
      document.getElementById(found.target ? `${formId}-search` : `${formId}-reason`)?.focus();
      return;
    }
    setSending(true);
    setProblem(undefined);
    try {
      const result = await relinkNameRecord(link, nameId, target.id, reason.trim());
      await onMoved(`${link.description} now points at name No. ${result.toRecordNumber}.`);
    } catch (e) {
      const messages = validationMessages(e);
      if (messages) setErrors({ target: messages.target, reason: messages.reason });
      if (!messages || messages.other) setProblem(e);
      setSending(false);
    }
  };

  return (
    <>
      <form
        noValidate
        aria-label={`Move ${link.description} to another name`}
        onSubmit={(e) => void submit(e)}
        className={styles.moveForm}
      >
        {target && (
          <p className={styles.chosenLine}>
            <span>
              Move to: <strong>{target.label}</strong>
              {target.recordNumber !== undefined && <span className={styles.muted}> · No. {target.recordNumber}</span>}
            </span>
          </p>
        )}
        <NameSearch
          id={`${formId}-search`}
          label={target ? 'Choose another name' : 'Move to (a person in the name index)'}
          onTyped={setTyped}
          onChoose={choose}
          fieldError={errors.target}
        />
        {hasPermission(user, Permissions.nameWrite) && (
          <div className={styles.formActions}>
            <Button variant="quiet" onPress={() => setCreating(true)} isDisabled={sending}>
              <UserPlus aria-hidden="true" />
              New name…
            </Button>
          </div>
        )}
        <TextField
          id={`${formId}-reason`}
          label="Reason"
          isRequired
          multiline
          rows={3}
          maxLength={reasonMaxLength}
          value={reason}
          onChange={(value) => {
            setReason(value);
            setErrors((e) => ({ ...e, reason: undefined }));
          }}
          error={errors.reason}
          placeholder="e.g. Wrong John Smith chosen; DOB on the report is 04/12/1988."
          description="The record keeps what it recorded about the person at the time; only its link to the name index changes."
        />
        {problem !== undefined && (
          <ProblemMessage error={problem} action="Could not move the record" onDismiss={() => setProblem(undefined)} />
        )}
        <div className={styles.formActions}>
          <Button type="submit" variant="primary" isDisabled={sending}>
            <ArrowRightLeft aria-hidden="true" />
            {sending ? 'Moving…' : 'Move'}
          </Button>
          <Button onPress={onCancel} isDisabled={sending}>
            <X aria-hidden="true" />
            Cancel
          </Button>
        </div>
      </form>
      {/* Beside the form, not in it: the dialog's own form must not submit this one. */}
      {creating && (
        <NewNameDialog
          typed={typed}
          onCancel={() => setCreating(false)}
          onChosen={(n) => {
            setCreating(false);
            choose(n);
          }}
        />
      )}
    </>
  );
}

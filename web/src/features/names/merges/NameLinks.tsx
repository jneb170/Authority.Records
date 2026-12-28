// For reviewers (name.merge): the user's agency's records that point at this name (classic retirement B8c; the Blazor
// NameLinksPanel, LEITSC section 2, phase 2c), of the types they may read, each of which can be moved to another name
// when the wrong person was chosen. The record keeps its snapshot of the person; only its link to the name index moves
// (a NIBRS victim's or offender's age, sex, race and ethnicity take the new person's, which needs edit rights on the
// incident). A closed evidence disposition request cannot be moved any more (isFixed). A link the server withholds (a victim's pseudonym) names no record and cannot be moved. Not on a name
// merged away: its records moved to the survivor. On an organization's page a NIBRS victim's link moves only to another
// organization (roadmap 1.13, D17): the search there finds organizations, and no new person is offered.
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link as AriaLink } from 'react-aria-components';
import { ArrowRightLeft, UserPlus, X } from 'lucide-react';
import { useAgencySettings } from '../../../api/agency';
import { Permissions } from '../../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../../auth/session';
import { Button } from '../../../components/Button';
import { ConfirmDialog } from '../../../components/ConfirmDialog';
import { TextField } from '../../../components/fields';
import { focusWhenPresent } from '../../../components/focusAfterDialog';
import { ProblemMessage } from '../../../components/ProblemMessage';
import { StatusMessage } from '../../../components/StatusMessage';
import { useUnsavedGuard } from '../../../components/useUnsavedGuard';
import { useContainHotkeys } from '../../../layout/containHotkeys';
import { NameSearch } from '../../arrests/ArresteePicker';
import { NewNameDialog } from '../../arrests/NewNameDialog';
import { unlessDeleted } from '../api';
import { BusinessPicker } from '../profile/BusinessPicker';
import { calendarDate, formatDate } from '../nameDisplay';
import {
  emptyId,
  nameLinksQuery,
  reasonMaxLength,
  relinkNameRecord,
  validationMessages,
  type NameLink,
} from './mergesApi';
import styles from '../names.module.css';
import { Dd } from '../../../components/Value';

/**
 * A record whose move needs its own area's write permission besides name.merge (RelinkNameRecordHandler): the server
 * refuses it whatever name is chosen, so the screen says so instead of offering the move.
 */
const moveNeeds: Record<string, { permission: string; what: string }> = {
  ProtectionOrderParty: { permission: Permissions.protectionOrderWrite, what: 'protection orders' },
  WarrantSubject: { permission: Permissions.warrantWrite, what: 'warrants' },
  FieldContactPerson: { permission: Permissions.fieldContactWrite, what: 'field contacts' },
  EvidenceRecipient: { permission: Permissions.evidenceCustody, what: 'evidence disposition requests' },
};

/** The links an organization's page moves to another organization only (RelinkNameRecordHandler, name.link.organization). */
const organizationLinks = new Set(['IncidentVictim']);

export function NameLinks({ nameId, isOrganization = false }: { nameId: string; isOrganization?: boolean }) {
  const user = useCurrentUser();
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
      {/* A failed read again (the window refocused) keeps the list, and any move being typed, below the problem. */}
      {error !== null && <ProblemMessage error={error} action="Could not load the linked records" />}
      {!links ? (
        error === null && <p aria-busy="true">Loading the linked records…</p>
      ) : links.length === 0 ? (
        <p className={styles.empty}>None of your agency’s records that you may read point at this name.</p>
      ) : (
        <ul className={styles.entries} aria-labelledby="name-links">
          {links.map((link, i) => {
            const movable = link.recordId !== emptyId && link.recordId !== '';
            const needs = moveNeeds[link.recordType];
            const mayMove = !link.isFixed && (!needs || hasPermission(user, needs.permission));
            const isMoving =
              moving !== undefined && moving.recordId === link.recordId && moving.recordType === link.recordType;
            const moveButtonId = `move-${link.recordType}-${link.recordId}-open`;
            return (
              <li key={movable ? `${link.recordType}:${link.recordId}` : `withheld:${i}`} className={styles.entry}>
                <p className={styles.entryTitle}>
                  {/* An address under /app opens in this app; every record's is since classic B11. */}
                  {link.url ? (
                    <AriaLink href={link.url} className="standaloneLink">
                      {link.description}
                    </AriaLink>
                  ) : (
                    <span>{link.description}</span>
                  )}
                </p>
                <dl className={styles.facts}>
                  <div className={styles.fact}>
                    <dt>Date</dt>
                    {/* The record's own date, shown as the Blazor panel showed it: the calendar date it holds. */}
                    <Dd>{formatDate(calendarDate(link.date)) ?? 'Not recorded'}</Dd>
                  </div>
                </dl>
                {movable && link.isFixed && (
                  <p className={styles.muted}>It says what was asked and done, so it can no longer be moved to another name.</p>
                )}
                {movable && !link.isFixed && !mayMove && needs && (
                  <p className={styles.muted}>Moving it to another name needs permission to change {needs.what}.</p>
                )}
                {movable &&
                  mayMove &&
                  (isMoving ? (
                    <MoveForm
                      link={link}
                      nameId={nameId}
                      toOrganization={isOrganization && organizationLinks.has(link.recordType)}
                      onCancel={() => {
                        setMoving(undefined);
                        // Back to the button that opened the form, as a dialog's Cancel returns focus.
                        focusWhenPresent(() => document.getElementById(moveButtonId));
                      }}
                      onMoved={async (text) => {
                        // The record now names another person: this list, that name's and the record's own screens.
                        // Read before the form closes, so the moved record is never offered to move again meanwhile.
                        await queryClient.invalidateQueries();
                        setMoving(undefined);
                        setDone(text);
                        focusWhenPresent(() => document.getElementById('name-links'));
                      }}
                    />
                  ) : (
                    <div className={styles.formActions}>
                      <Button
                        id={moveButtonId}
                        onPress={() => {
                          setDone(undefined);
                          setMoving(link);
                        }}
                        // Starts with the visible label (WCAG 2.5.3), then names the record.
                        aria-label={`Move to another name: ${link.description}`}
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
  toOrganization,
  onCancel,
  onMoved,
}: {
  link: NameLink;
  nameId: string;
  /** The record links an organization and can name only another one: the search finds organizations. */
  toOrganization: boolean;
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
  const formRef = useRef<HTMLFormElement>(null);
  const { data: settings } = useAgencySettings();

  // A chosen name or a typed reason is unsaved work: leaving asks first (not while the move is being sent).
  const unsaved = target !== undefined || reason.trim() !== '';
  const asks = unsaved && !sending;
  const guard = useUnsavedGuard(unsaved, { shouldBlock: () => asks, beforeUnload: () => asks });
  // The name screen's Save, Release, New and Modify keys stop here: Save moves the record, and Escape (Release by
  // default) never releases the name's lock while a reason is being typed.
  useContainHotkeys(formRef, settings?.hotkeys, () => formRef.current?.requestSubmit());
  // Opening the form puts the user in its first field.
  useEffect(() => {
    focusWhenPresent(() => document.getElementById(`${formId}-search`));
  }, [formId]);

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
      if (messages) {
        setErrors({ target: messages.target, reason: messages.reason });
        if (messages.target || messages.reason)
          document.getElementById(messages.target ? `${formId}-search` : `${formId}-reason`)?.focus();
      }
      // Anything not said on a field is said beside the form.
      if (!messages || messages.other || !(messages.target || messages.reason)) setProblem(e);
      setSending(false);
    }
  };

  return (
    <>
      <form
        ref={formRef}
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
        {toOrganization ? (
          <BusinessPicker
            id={`${formId}-search`}
            label={target ? 'Choose another organization' : 'Move to (an organization in the name index)'}
            noun="organization"
            excludeId={nameId}
            onChoose={(o) => choose({ id: o.id, label: o.name, recordNumber: o.recordNumber })}
            fieldError={errors.target}
          />
        ) : (
          <NameSearch
            id={`${formId}-search`}
            label={target ? 'Choose another name' : 'Move to (a person in the name index)'}
            onTyped={setTyped}
            onChoose={choose}
            fieldError={errors.target}
          />
        )}
        {!toOrganization && hasPermission(user, Permissions.nameWrite) && (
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
      {guard.status === 'blocked' && (
        <ConfirmDialog
          isOpen
          title="Leave without moving the record?"
          confirmLabel="Leave"
          cancelLabel="Stay"
          onConfirm={() => guard.proceed()}
          onCancel={() => guard.reset()}
        >
          {link.description} has not been moved: the name and reason you entered are lost.
        </ConfirmDialog>
      )}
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

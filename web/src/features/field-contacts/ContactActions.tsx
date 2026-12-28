// What can happen to a field contact from its page (roadmap 1.17, PR 8a): submit, review, return, delete and restore, and
// the reports it is tied to. The server says which steps are open to this user (`steps`) and whether one needs a reason;
// the page offers those and nothing else, and the server checks each again. A step on the contact takes its lock for as
// long as it lasts (underLock); deleting and restoring need none.
import { useRef, useState, type ReactNode } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { CheckCheck, Link2, RotateCcw, Send, Trash2, Undo2, Unlink } from 'lucide-react';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { FormDialog } from '../../components/FormDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { ReturnReviewDialog } from '../../components/ReturnReviewDialog';
import { StatusMessage } from '../../components/StatusMessage';
import { SelectField, TextField } from '../../components/fields';
import { arrestByNumberQuery } from '../arrests/api';
import { IncidentSearch } from '../arrests/IncidentLinks';
import { citationByNumberQuery } from '../citations/api';
import {
  contactCalls,
  contactsChanged,
  underLock,
  type FieldContact,
  type FieldContactLink,
  type LinkedRecordType,
  type StopDataOptions,
} from './api';
import { limits } from './fieldContactForm';
import styles from './field-contacts.module.css';

/** Sends one step, says how it went, and reads the contact again. */
function useStep(contact: FieldContact) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const [busy, setBusy] = useState(false);
  const busyRef = useRef(false);
  const [problem, setProblem] = useState<{ action: string; error: unknown }>();
  const [done, setDone] = useState<ReactNode>();
  // This user's lock from another tab stays theirs: the step does not let it go.
  const keepLock = Boolean(contact.isLocked) && contact.lockedByUserId === user.userId;

  /** Throws what was refused when `ask` is set (a dialog keeps it on screen); else the page shows it. */
  const run = async (
    step: () => Promise<unknown>,
    said: ReactNode,
    action: string,
    { lock = true, ask = false }: { lock?: boolean; ask?: boolean } = {},
  ): Promise<boolean> => {
    if (busyRef.current) return false;
    busyRef.current = true;
    setBusy(true);
    setProblem(undefined);
    setDone(undefined);
    try {
      await (lock ? underLock(contact.id, keepLock, step) : step());
      setDone(said);
      return true;
    } catch (error) {
      if (ask) throw error;
      setProblem({ action, error });
      return false;
    } finally {
      busyRef.current = false;
      setBusy(false);
      // Read again after a refusal too: the contact may have moved on under someone else.
      await contactsChanged(queryClient);
    }
  };
  const messages = (
    <>
      {done && (
        <StatusMessage kind="success" dismissible onDismiss={() => setDone(undefined)}>
          {done}
        </StatusMessage>
      )}
      {problem && (
        <ProblemMessage error={problem.error} action={problem.action} onDismiss={() => setProblem(undefined)} />
      )}
    </>
  );
  return { run, busy, messages };
}

export function ContactActions({ contact }: { contact: FieldContact }) {
  const { run, busy, messages } = useStep(contact);
  const [asking, setAsking] = useState<'return' | 'delete'>();
  const { steps } = contact;
  const none = !steps.submit && !steps.review && !steps.return && !steps.delete && !steps.restore;
  return (
    <>
      {messages}
      {!none && (
        <div className={styles.actions}>
          {steps.submit && (
            <Button
              variant="primary"
              isDisabled={busy}
              onPress={() =>
                void run(
                  () => contactCalls.submit(contact.id, contact.version),
                  'Submitted.',
                  'Could not submit the field contact',
                )
              }
            >
              <Send aria-hidden="true" />
              Submit
            </Button>
          )}
          {steps.review && (
            <Button
              variant="primary"
              isDisabled={busy}
              onPress={() =>
                void run(
                  () => contactCalls.review(contact.id, contact.version),
                  <>
                    Marked reviewed. <Link to="/field-contacts/review">See what else waits for a review</Link>
                  </>,
                  'Could not mark the field contact reviewed',
                )
              }
            >
              <CheckCheck aria-hidden="true" />
              Mark reviewed
            </Button>
          )}
          {steps.return && (
            <Button isDisabled={busy} onPress={() => setAsking('return')}>
              <Undo2 aria-hidden="true" />
              Return to the officer…
            </Button>
          )}
          {steps.restore && (
            <Button
              isDisabled={busy}
              onPress={() =>
                void run(() => contactCalls.restore(contact.id), 'Restored.', 'Could not restore the field contact', {
                  lock: false,
                })
              }
            >
              <RotateCcw aria-hidden="true" />
              Restore
            </Button>
          )}
          {steps.delete && (
            <Button isDisabled={busy} onPress={() => setAsking('delete')}>
              <Trash2 aria-hidden="true" />
              Delete…
            </Button>
          )}
        </div>
      )}
      {asking === 'return' && (
        <ReturnReviewDialog
          busy={busy}
          title="Return this field contact?"
          lead="It goes back to its officer as a draft, with what you write here at the top."
          fieldId="contact-return-reason"
          fieldName="reason"
          maxLength={limits.reason}
          requiredMessage="Say what the officer must fix."
          failureAction="Could not return the field contact"
          onCancel={() => setAsking(undefined)}
          onConfirm={async (reason) => {
            await run(
              () => contactCalls.returnToOfficer(contact.id, reason, contact.version),
              'Returned to its officer.',
              '',
              { ask: true },
            );
            setAsking(undefined);
          }}
        />
      )}
      {asking === 'delete' && (
        <ReturnReviewDialog
          busy={busy}
          title="Delete this field contact?"
          lead="It leaves the list and every person's and vehicle's page. Those who may see deleted contacts can restore it."
          fieldId="contact-delete-reason"
          fieldLabel="Why it is deleted"
          fieldName="reason"
          maxLength={limits.reason}
          requiredMessage="Say why it is deleted."
          confirmLabel="Delete"
          busyLabel="Deleting…"
          failureAction="Could not delete the field contact"
          onCancel={() => setAsking(undefined)}
          onConfirm={async (reason) => {
            await run(() => contactCalls.remove(contact.id, reason), 'Deleted.', '', { lock: false, ask: true });
            setAsking(undefined);
          }}
        />
      )}
    </>
  );
}

const linkWord: Record<string, string> = { Incident: 'Incident', Arrest: 'Arrest', Citation: 'Citation' };

function LinkedRecord({ link }: { link: FieldContactLink }) {
  const text = `${linkWord[link.recordType] ?? link.recordType} ${link.number ?? (link.recordNumber == null ? '' : `#${link.recordNumber}`)}`;
  const id = link.recordId;
  if (link.isDeleted) return <span>{text} (deleted)</span>;
  if (link.recordType === 'Incident')
    return (
      <Link className="standaloneLink" to="/incidents/$incidentId" params={{ incidentId: id }}>
        {text}
      </Link>
    );
  if (link.recordType === 'Arrest')
    return (
      <Link className="standaloneLink" to="/arrests/$arrestId" params={{ arrestId: id }}>
        {text}
      </Link>
    );
  return (
    <Link className="standaloneLink" to="/citations/$citationId" params={{ citationId: id }}>
      {text}
    </Link>
  );
}

/** The reports the contact is tied to: the incident it belongs with, and the citation or arrest a stop led to. */
export function ContactLinks({ contact, stopData }: { contact: FieldContact; stopData: StopDataOptions | null }) {
  const user = useCurrentUser();
  const { run, busy, messages } = useStep(contact);
  const { linkIncident, linkCitationOrArrest } = contact.steps;
  const stepFor = (type: string) => (type === 'Incident' ? linkIncident : linkCitationOrArrest);
  const [removing, setRemoving] = useState<FieldContactLink>();
  const [adding, setAdding] = useState(false);
  // A stop is tied to a citation or an arrest its result agrees with (A8), so the others are not offered.
  const result = stopData?.results.find((r) => r.code === contact.stopData?.answers.result);
  const agrees = (type: LinkedRecordType) =>
    !result || type === 'Incident' || (type === 'Citation' ? result.includesCitation : result.includesArrest);
  const types = (
    [
      ['Citation', Permissions.citationRead],
      ['Arrest', Permissions.arrestRead],
      ['Incident', Permissions.incidentRead],
    ] as const
  )
    .filter(([type, read]) => stepFor(type)?.allowed && agrees(type) && hasPermission(user, read))
    .map(([type]) => type);
  const name = (l: FieldContactLink) =>
    `${(linkWord[l.recordType] ?? l.recordType).toLowerCase()} ${l.number ?? `#${l.recordNumber ?? ''}`}`;
  // The last report off a contact past its period, and it is gone from every list at once (PR 6a). Whoever answers for retention
  // is told when that is so; anybody else, that it may be.
  const { retention } = contact;
  // A deleted report keeps nothing, so taking one off changes nothing.
  const mayExpire =
    removing !== undefined && !removing.isDeleted && contact.links.filter((l) => !l.isDeleted).length === 1;
  const expiryNote = !mayExpire
    ? undefined
    : !retention
      ? 'If the contact is older than your agency keeps them, a report is what keeps it: without one it may leave every list.'
      : retention.periodIsPast && !retention.holds?.some((h) => h.isInForce)
        ? 'Its retention period is past. Unless something else keeps it, it leaves every list at once, and only the retention queue shows it.'
        : undefined;
  const unlink = (l: FieldContactLink, reason: string | null, ask: boolean) =>
    run(
      () => contactCalls.unlink(contact.id, l.recordType, l.recordId, reason),
      `The ${name(l)} is no longer linked.`,
      `Could not take the ${name(l)} off`,
      { ask },
    );
  if (contact.links.length === 0 && types.length === 0) return null;

  return (
    <section className={styles.card} aria-labelledby="contact-links">
      <h2 id="contact-links" className={styles.cardTitle}>
        Linked reports
      </h2>
      {messages}
      {contact.links.length === 0 ? (
        <p className={styles.note}>None yet.</p>
      ) : (
        <ul className={styles.list}>
          {contact.links.map((l) => (
            <li key={`${l.recordType}-${l.recordId}`} className={styles.chosen}>
              <LinkedRecord link={l} />
              {stepFor(l.recordType)?.allowed && !l.heldByPseudonym && (
                <Button variant="quiet" isDisabled={busy} onPress={() => setRemoving(l)}>
                  <Unlink aria-hidden="true" />
                  Unlink {name(l)}
                </Button>
              )}
              {l.heldByPseudonym && <span className={styles.muted}>Kept: it protects someone’s name or details.</span>}
            </li>
          ))}
        </ul>
      )}
      {types.length > 0 && !contact.isDeleted && (
        <div className={styles.actions}>
          <Button isDisabled={busy} onPress={() => setAdding(true)}>
            <Link2 aria-hidden="true" />
            Link a report…
          </Button>
        </div>
      )}
      {adding && (
        <LinkDialog
          types={types}
          needsReason={(type) => stepFor(type)?.needsReason ?? false}
          isLinked={(id) => contact.links.some((l) => l.recordId === id)}
          busy={busy}
          onCancel={() => setAdding(false)}
          onLink={async (type, id, reason) => {
            await run(() => contactCalls.link(contact.id, type, id, reason), 'Linked.', '', { ask: true });
            setAdding(false);
          }}
        />
      )}
      {removing && stepFor(removing.recordType)?.needsReason && (
        <ReturnReviewDialog
          busy={busy}
          title={`Unlink ${name(removing)}?`}
          lead={['The change needs a reason, which the contact’s history keeps.', expiryNote].filter(Boolean).join(' ')}
          fieldId="contact-unlink-reason"
          fieldLabel="Reason"
          fieldName="reason"
          maxLength={limits.reason}
          requiredMessage="Give a reason."
          confirmLabel="Unlink"
          busyLabel="Unlinking…"
          failureAction="Could not unlink it"
          onCancel={() => setRemoving(undefined)}
          onConfirm={async (reason) => {
            await unlink(removing, reason, true);
            setRemoving(undefined);
          }}
        />
      )}
      <ConfirmDialog
        isOpen={removing !== undefined && !stepFor(removing.recordType)?.needsReason}
        title={removing ? `Unlink ${name(removing)}?` : ''}
        confirmLabel="Unlink"
        onCancel={() => setRemoving(undefined)}
        onConfirm={() => {
          const link = removing;
          setRemoving(undefined);
          if (link) void unlink(link, null, false);
        }}
      >
        {expiryNote ?? 'Neither record changes otherwise, and it can be linked again.'}
      </ConfirmDialog>
    </section>
  );
}

/** Chooses the report to link: an incident by search, an arrest or a citation by its record number. */
function LinkDialog({
  types,
  needsReason,
  isLinked,
  busy,
  onCancel,
  onLink,
}: {
  types: LinkedRecordType[];
  needsReason: (type: LinkedRecordType) => boolean;
  isLinked: (id: string) => boolean;
  busy: boolean;
  onCancel: () => void;
  onLink: (type: LinkedRecordType, id: string, reason: string | null) => Promise<void>;
}) {
  const queryClient = useQueryClient();
  const [type, setType] = useState<LinkedRecordType>(types[0] ?? 'Incident');
  const [incident, setIncident] = useState<{ id: string; label: string }>();
  const [number, setNumber] = useState('');
  const [reason, setReason] = useState('');
  const [errors, setErrors] = useState<{ record?: string; reason?: string }>({});
  const [failure, setFailure] = useState<unknown>();
  const wantsReason = needsReason(type);

  const find = async (): Promise<string | undefined> => {
    if (type === 'Incident') return incident?.id;
    const n = Number(number.trim().replace(/^#/, ''));
    if (!Number.isSafeInteger(n) || n <= 0) return undefined;
    const found =
      type === 'Arrest'
        ? await queryClient.fetchQuery(arrestByNumberQuery(n))
        : await queryClient.fetchQuery(citationByNumberQuery(n));
    return found.id;
  };
  const submit = async () => {
    setFailure(undefined);
    const word = (linkWord[type] ?? type).toLowerCase();
    const next: typeof errors = {};
    if (type === 'Incident' ? !incident : !/^#?\d{1,15}$/.test(number.trim()))
      next.record = type === 'Incident' ? 'Choose the incident.' : `Enter the ${word}’s record number.`;
    if (wantsReason && !reason.trim()) next.reason = 'Give a reason.';
    setErrors(next);
    if (next.record || next.reason) return;
    let id: string | undefined;
    try {
      id = await find();
    } catch (e) {
      if (e instanceof ApiProblem && e.code === ProblemCodes.notFound)
        setErrors({ record: `There is no ${word} with that number that you can see.` });
      else setFailure(e);
      return;
    }
    if (!id) return;
    try {
      if (isLinked(id)) {
        setErrors({ record: `This ${word} is linked already.` });
        return;
      }
      await onLink(type, id, wantsReason ? reason.trim() : null);
    } catch (e) {
      setFailure(e);
    }
  };

  return (
    <FormDialog isOpen title="Link a report" onCancel={onCancel}>
      <form
        noValidate
        aria-label="Link a report"
        className={styles.stack}
        onSubmit={(e) => {
          e.preventDefault();
          e.stopPropagation();
          if (!busy) void submit();
        }}
      >
        <SelectField
          label="Kind of report"
          options={types.map((t) => ({ id: t, label: linkWord[t] ?? t }))}
          selectedKey={type}
          onSelectionChange={(t) => {
            setType(t as LinkedRecordType);
            setErrors({});
          }}
        />
        {type === 'Incident' ? (
          <>
            {incident ? (
              <p className={styles.chosen}>
                Incident <strong>{incident.label}</strong>
                <Button variant="quiet" onPress={() => setIncident(undefined)}>
                  Choose another
                </Button>
              </p>
            ) : (
              <IncidentSearch
                id="contact-link-incident"
                isOnArrest={isLinked}
                onChoose={(i) => setIncident({ id: i.id, label: i.incidentNum || `ID ${i.recordNumber}` })}
              />
            )}
            {errors.record && (
              <p role="alert" className={styles.fieldError}>
                {errors.record}
              </p>
            )}
          </>
        ) : (
          <TextField
            label={`${linkWord[type]} record number`}
            description="The number on its page, such as 1042."
            inputMode="numeric"
            value={number}
            onChange={setNumber}
            maxLength={16}
            error={errors.record}
          />
        )}
        {wantsReason && (
          <TextField
            label="Reason"
            description="The contact’s history keeps why its links changed."
            isRequired
            value={reason}
            onChange={setReason}
            maxLength={limits.reason}
            error={errors.reason}
          />
        )}
        {failure !== undefined && <ProblemMessage error={failure} action="Could not link it" />}
        <div className={styles.actions}>
          <Button onPress={onCancel} isDisabled={busy}>
            Cancel
          </Button>
          <Button type="submit" variant="primary" isDisabled={busy}>
            Link
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}

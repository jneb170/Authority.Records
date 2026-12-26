// How long a contact is kept and what keeps it (roadmap 1.17 PRs 6a and 8b, D19), for whoever answers for that
// (fieldcontact.manage: the view's `retention` is null for anybody else): the last day of its period, and its holds, each with a
// reason and a day by which somebody decides again. Placing and releasing one takes no edit lock. Said on the contact's page and on
// the one the retention queue opens.
import { useRef, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Button } from '../../components/Button';
import { FormDialog } from '../../components/FormDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { ReturnReviewDialog } from '../../components/ReturnReviewDialog';
import { StatusMessage } from '../../components/StatusMessage';
import { TextField } from '../../components/fields';
import { focusIfDialogLostIt } from '../../components/focusAfterDialog';
import { useFocusFirstInvalid } from '../../components/useFocusFirstInvalid';
import { todayIn } from '../evidence/actTime';
import { formatDate } from '../evidence/display';
import type { Errors } from '../evidence/formErrors';
import { useFormSend } from '../evidence/useFormSend';
import { useFormValues } from '../evidence/useFormValues';
import { contactsChanged, retentionCalls, type FieldContactHold, type FieldContactRetention } from './api';
import { when, type Clock } from './contactSections';
import { limits } from './fieldContactForm';
import styles from './field-contacts.module.css';

/** How far ahead a hold's review date may be (FieldContact.HoldReviewMaxMonths). */
const holdMonths = 12;

/** The same day of the month some months on, or that month's last day, as DateOnly.AddMonths counts it. */
export function monthsAfter(date: string, months: number): string {
  const [y = 0, m = 1, d = 1] = date.split('-').map(Number);
  const last = new Date(Date.UTC(y, m - 1 + months + 1, 0)).getUTCDate();
  return new Date(Date.UTC(y, m - 1 + months, Math.min(d, last))).toISOString().slice(0, 10);
}

/** What keeps the contact, in a sentence. */
export function keptBy(r: FieldContactRetention): string {
  const day = formatDate(r.periodEndsOn);
  if (r.isExpired) return `Its period ended on ${day} and nothing keeps it, so only the retention queue shows it.`;
  if (!r.periodIsPast) return `Kept until ${day}, the last day of its period, and after that while something keeps it.`;
  if (r.holds?.some((h) => h.isInForce)) return `Its period ended on ${day}. A hold keeps it.`;
  return r.keptOtherwise
    ? `Its period ended on ${day}. A report it is tied to, or a court order, keeps it; you may not be able to see which.`
    : `Its period ended on ${day}.`;
}

export function ContactRetention({
  contactId,
  retention,
  clock,
  onExpired,
  onReleased,
}: {
  contactId: string;
  retention: FieldContactRetention;
  clock: Clock;
  /** A release left nothing that keeps the contact: its own page no longer opens it. */
  onExpired?: (() => Promise<unknown>) | undefined;
  /** A hold is released and the contact still kept: the retention queue may not have it any more. */
  onReleased?: (() => void) | undefined;
}) {
  const queryClient = useQueryClient();
  const [open, setOpen] = useState<'place' | FieldContactHold>();
  const [done, setDone] = useState<string>();
  const [busy, setBusy] = useState(false);
  const heading = useRef<HTMLHeadingElement>(null);
  const holds = retention.holds ?? [];
  const current = holds.filter((h) => !h.releasedAtUtc);
  const released = holds.filter((h) => h.releasedAtUtc);

  const release = async (hold: FieldContactHold, reason: string) => {
    setBusy(true);
    try {
      const { isExpired } = await retentionCalls.release(contactId, hold.id, reason);
      // First to where it can still be read: its own page would say that it is not found.
      if (isExpired) await onExpired?.();
      else onReleased?.();
      setOpen(undefined);
      setDone(isExpired ? 'The hold is released, and nothing keeps the contact now.' : 'The hold is released.');
      await contactsChanged(queryClient);
      // Its Release button went with the hold.
      focusIfDialogLostIt(() => heading.current);
    } catch (e) {
      // Somebody else may have released it, or the contact moved on: the page behind the dialog says how it stands.
      if (!(e instanceof ApiProblem && e.code === ProblemCodes.validation)) void contactsChanged(queryClient);
      throw e;
    } finally {
      setBusy(false);
    }
  };

  return (
    <section className={styles.card} aria-labelledby="contact-retention">
      <h2 ref={heading} id="contact-retention" tabIndex={-1} className={styles.cardTitle}>
        Retention
      </h2>
      {done && (
        <StatusMessage kind="success" dismissible onDismiss={() => setDone(undefined)}>
          {done}
        </StatusMessage>
      )}
      <p className={styles.kept}>{keptBy(retention)}</p>
      {current.length > 0 && (
        <ul className={styles.list} aria-label="Holds">
          {current.map((h) => (
            <li key={h.id} className={styles.hold}>
              <p>
                <strong>
                  {h.isInForce
                    ? `On hold until ${formatDate(h.reviewOn)}`
                    : `Hold past its review date, ${formatDate(h.reviewOn)}: it keeps nothing any more`}
                </strong>
              </p>
              <p className={styles.prose}>{h.reason}</p>
              <p className={styles.muted}>
                Placed {when(h.placedAtUtc, clock)}
                {h.placedBy && ` by ${h.placedBy}`}
              </p>
              <Button
                onPress={() => setOpen(h)}
                aria-label={`Release the hold until ${formatDate(h.reviewOn)}, placed ${when(h.placedAtUtc, clock)}`}
              >
                Release…
              </Button>
            </li>
          ))}
        </ul>
      )}
      {released.length > 0 && (
        <details>
          <summary>
            {released.length} released {released.length === 1 ? 'hold' : 'holds'}
          </summary>
          <ul className={styles.list}>
            {released.map((h) => (
              <li key={h.id}>
                <p className={styles.prose}>{h.reason}</p>
                <p className={styles.muted}>
                  Placed {when(h.placedAtUtc, clock)}
                  {h.placedBy && ` by ${h.placedBy}`}, released {h.releasedAtUtc && when(h.releasedAtUtc, clock)}
                  {h.releasedBy && ` by ${h.releasedBy}`}
                  {h.releaseReason && `: ${h.releaseReason}`}
                </p>
              </li>
            ))}
          </ul>
        </details>
      )}
      <div className={styles.actions}>
        <Button onPress={() => setOpen('place')}>Place a hold…</Button>
      </div>
      {open === 'place' && (
        <PlaceHoldDialog
          contactId={contactId}
          today={todayIn(clock.timeZoneId)}
          onCancel={() => setOpen(undefined)}
          onPlaced={async () => {
            setOpen(undefined);
            setDone('The hold is placed.');
            await contactsChanged(queryClient);
          }}
        />
      )}
      {open !== undefined && open !== 'place' && (
        <ReturnReviewDialog
          busy={busy}
          title="Release this hold?"
          lead={
            retention.periodIsPast
              ? 'The contact’s period is past. If nothing else keeps it, it leaves every list at once and only the retention queue shows it.'
              : 'The contact stays until its period ends. The hold and its end stay on file.'
          }
          fieldId="contact-release-reason"
          fieldLabel="Why the hold is released"
          fieldName="reason"
          maxLength={limits.reason}
          requiredMessage="Give the reason to release this hold."
          confirmLabel="Release"
          busyLabel="Releasing…"
          failureAction="Could not release the hold"
          onCancel={() => setOpen(undefined)}
          onConfirm={(reason) => release(open, reason)}
        />
      )}
    </section>
  );
}

function PlaceHoldDialog({
  contactId,
  today,
  onCancel,
  onPlaced,
}: {
  contactId: string;
  today: string;
  onCancel: () => void;
  onPlaced: () => Promise<void>;
}) {
  const queryClient = useQueryClient();
  const form = useFormSend((key) => ({ reason: 'reason', reviewon: 'reviewOn' })[key]);
  const values = useFormValues({}, form.clear);
  const element = useRef<HTMLFormElement>(null);
  const focusFirstInvalid = useFocusFirstInvalid(element);
  const latest = monthsAfter(today, holdMonths);
  const submit = async () => {
    const found: Errors = {};
    const reviewOn = values.text('reviewOn');
    if (!values.text('reason')) found.reason = 'Give the reason to hold this field contact.';
    if (!reviewOn) found.reviewOn = 'Choose the day by which the hold is reviewed.';
    else if (reviewOn < today) found.reviewOn = 'The day is already past.';
    else if (reviewOn > latest) found.reviewOn = `Choose a day no later than ${formatDate(latest)}.`;
    if (await form.send(found, () => retentionCalls.hold(contactId, values.text('reason'), reviewOn), onPlaced)) return;
    focusFirstInvalid();
    // Refused by the server: the contact may have moved on, and the page behind the dialog says how it stands.
    if (Object.keys(found).length === 0) await contactsChanged(queryClient);
  };
  return (
    <FormDialog isOpen title="Place a hold" onCancel={onCancel}>
      <form
        ref={element}
        noValidate
        aria-label="Place a hold"
        className={styles.stack}
        onSubmit={(e) => {
          e.preventDefault();
          e.stopPropagation();
          if (!form.busy) void submit();
        }}
      >
        <TextField
          label="Why it is held"
          isRequired
          multiline
          rows={3}
          value={values.v('reason')}
          onChange={values.set('reason')}
          maxLength={limits.reason}
          error={form.errors.reason}
        />
        <TextField
          label="Decide again by"
          type="date"
          isRequired
          description={`It holds through that day, ${formatDate(latest)} at the latest.`}
          value={values.v('reviewOn')}
          onChange={values.set('reviewOn')}
          error={form.errors.reviewOn}
        />
        {form.other.length > 0 && <StatusMessage kind="error">{form.other.join(' ')}</StatusMessage>}
        {form.problem !== undefined && <ProblemMessage error={form.problem} action="The hold was not placed" />}
        <div className={styles.actions}>
          <Button onPress={onCancel} isDisabled={form.busy}>
            Cancel
          </Button>
          <Button type="submit" variant="primary" isDisabled={form.busy}>
            Place the hold
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}

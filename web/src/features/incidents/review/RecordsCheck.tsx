// Records' check of an approved report (post-MVP item 14; Documents/specs/records-review.md) on the incident page: the
// plain mark ("Not yet checked by Records", "Sent back Jan 3, with the officer"), what is new since Records last looked,
// and the steps the read allows this user: Records checks the report or sends it back with a note, and the officer of a
// report sent back answers "Nothing to change" or "Fixed". The report stays approved throughout and nothing waits for the
// check. Shown only while the agency has the check on, and never on a print or a copy.
//
// The read (GET /incidents/{id}/records-check) says what this user may do and, where not, why; every step is its own
// route, so the server decides and its refusal is shown as it words it. A step carries what the page read back unchanged
// (`basisUtc` and the latest step's id): when something newer is on the report, or somebody took a step since, the server
// refuses it (`records-review.changed`) and the report is read again, with the note typed kept for the next try.
import { useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useAgencySettings } from '../../../api/agency';
import { unlessDeleted } from '../../../api/deletedRecords';
import { ApiProblem, ProblemCodes } from '../../../api/problems';
import { Button } from '../../../components/Button';
import { ProblemMessage } from '../../../components/ProblemMessage';
import { ReturnReviewDialog } from '../../../components/ReturnReviewDialog';
import { StatusMessage } from '../../../components/StatusMessage';
import { focusAfterDialog } from '../../../components/focusAfterDialog';
import { isTransient } from '../../../locks/useRecordLock';
import { formatInstant, formatInstantDate, utcInstant } from '../../../time/zonedTime';
import { incidentKeys, type Incident } from '../api';
import {
  recordsCheckKeys,
  recordsCheckMark,
  recordsCheckQuery,
  recordsCheckSteps,
  type RecordsCheck as RecordsCheckRead,
  type RecordsCheckAnswer,
  type RecordsCheckChange,
  type RecordsCheckEntry,
  type RecordsCheckReading,
} from './recordsCheckApi';
import styles from '../incidents.module.css';

/** The domain's limit on a note (`RecordsCheckOutcomes.MaxNoteLength`). */
export const recordsNoteMax = 2000;

type Step = 'check' | 'sendBack' | RecordsCheckAnswer;

const done: Record<Step, string> = {
  check: 'Marked as checked by Records. It returns to the list if a supplement or a change is added later.',
  sendBack:
    'Sent back. The report stays approved; its officer sees your note, and it returns to Records once it is corrected or the officer answers.',
  NothingToChange: 'Answer sent. The report is back with Records.',
  Fixed: 'Answer sent. The report is back with Records.',
};

/** What a change is called in "New since Records last looked". */
export const changeLabels: Record<string, string> = {
  Approved: 'Approved',
  SupplementApproved: 'A supplement was approved',
  SupplementAdded: 'A supplement was added',
  SupplementChanged: 'A supplement’s text was changed',
  Amended: 'Changed after approval',
};

/** The heading's words for where the report stands. */
export function standingText(check: RecordsCheckRead, dateOf: (utc: string) => string): string | undefined {
  if (check.state === 'Checked' && check.last)
    return `Checked ${dateOf(check.last.atUtc)}${check.last.byName ? ` by ${check.last.byName}` : ''}`;
  return recordsCheckMark(
    check.state,
    check.state === 'WithOfficer' && check.last ? dateOf(check.last.atUtc) : undefined,
  );
}

export interface RecordsCheckProps {
  incident: Incident;
  zone?: string | undefined;
  clock?: string | undefined;
  /** The user is editing the report, or values typed in it are unsaved: no step is offered until that is over. */
  editing?: boolean;
}

export function RecordsCheck({ incident, zone, clock, editing = false }: RecordsCheckProps) {
  const queryClient = useQueryClient();
  const { data: settings } = useAgencySettings();
  const on = settings?.recordsReviewOn === true;
  const { data: check, error } = useQuery({
    ...recordsCheckQuery(incident.id),
    // Off means off: nothing is asked. A deleted report has no check to read.
    enabled: () => on && unlessDeleted(queryClient, incidentKeys.detail(incident.id))(),
    retry: false,
  });
  const [asking, setAsking] = useState<Exclude<Step, 'check'>>();
  const [busy, setBusy] = useState(false);
  const sending = useRef(false);
  const [problem, setProblem] = useState<unknown>();
  const [message, setMessage] = useState<string>();
  // What the page showed when a dialog was opened, which is what the user decides on: the check is read again behind an
  // open dialog (on focus), and a step sent with that newer reading would pass over what they never saw.
  const shown = useRef<RecordsCheckReading>({ basisUtc: null, latestStepId: null });
  // Words typed for a step the server refused because something newer stands: read that first, then send them again.
  const [kept, setKept] = useState<{ sendBack?: string; answer?: string }>({});
  const outcomeRef = useRef<HTMLDivElement>(null);

  // An open dialog stays, with the words typed in it, whatever is read behind it: the server refuses a step that no longer
  // applies, and the box then says why and keeps the note.
  if ((!on && asking === undefined && problem === undefined) || incident.isDeleted) return null;
  if (!check)
    return error ? <ProblemMessage error={error} action="Could not load Records’ check of this report" /> : null;
  const correcting = check.on && check.beingCorrected;
  // A report the check does not cover (not approved, or approved before the agency began) says nothing, unless Records
  // sent it back and it was taken back for the correction, or a step just taken here has something to say.
  if (
    (!check.on || check.state === 'NotCovered') &&
    !correcting &&
    !message &&
    problem === undefined &&
    asking === undefined
  )
    return null;

  const when = (utc: string) => (zone && clock ? formatInstant(utcInstant(utc), zone, clock) : utc);
  const dateOf = (utc: string) => (zone ? formatInstantDate(utcInstant(utc), zone) : utc);
  const a = check.actions;
  const last = check.last ?? undefined;
  const standing = standingText(check, dateOf);

  const refresh = async () => {
    // The check lives under the report's key; the lists and the Home cards count it.
    await queryClient.invalidateQueries({ queryKey: recordsCheckKeys.one(incident.id) });
    await queryClient.invalidateQueries({ queryKey: recordsCheckKeys.all });
    await queryClient.invalidateQueries({ queryKey: ['nibrs'] });
  };

  /**
   * Sends one step, once however often it is pressed. A refusal that ends the step (not allowed, changed meanwhile,
   * already checked) is shown and the report read again, so the page follows the server. Throws only what a dialog keeps
   * for another try: a validation error, or a failure to get an answer.
   */
  const run = async (
    step: Step,
    reading: RecordsCheckReading,
    note?: string,
    keepFailures = false,
  ): Promise<boolean> => {
    if (sending.current) return false;
    sending.current = true;
    setBusy(true);
    setProblem(undefined);
    setMessage(undefined);
    try {
      const updated =
        step === 'check'
          ? await recordsCheckSteps.check(incident.id, reading)
          : step === 'sendBack'
            ? await recordsCheckSteps.sendBack(incident.id, reading, note ?? '')
            : await recordsCheckSteps.answer(incident.id, reading, step, note ?? '');
      if (updated) queryClient.setQueryData(recordsCheckKeys.one(incident.id), updated);
      await refresh();
      setMessage(done[step]);
      focusAfterDialog(() => outcomeRef.current);
      return true;
    } catch (failure) {
      const ends = failure instanceof ApiProblem && !isTransient(failure) && failure.code !== ProblemCodes.validation;
      if (keepFailures && !ends) throw failure;
      setProblem(failure);
      if (ends) {
        // Something newer is on the report, or somebody else took the step: read both again.
        await queryClient.invalidateQueries({ queryKey: incidentKeys.detail(incident.id) });
        await refresh();
      }
      focusAfterDialog(() => outcomeRef.current);
      return false;
    } finally {
      sending.current = false;
      setBusy(false);
    }
  };

  const reading: RecordsCheckReading = { basisUtc: check.basisUtc ?? null, latestStepId: check.last?.id ?? null };
  const ask = (step: Exclude<Step, 'check'>) => {
    shown.current = reading;
    setAsking(step);
  };

  /** Sends a step with its words, then closes the dialog: done, or refused in a way that ends the step (the box says why). */
  const send = async (step: Exclude<Step, 'check'>, note: string) => {
    const sent = await run(step, shown.current, note, true);
    setKept((k) => ({ ...k, [step === 'sendBack' ? 'sendBack' : 'answer']: sent ? undefined : note }));
    setAsking(undefined);
  };

  const covered = check.on && check.state !== 'NotCovered';
  const noteKept = problem !== undefined && ((a.canSendBack && kept.sendBack) || (a.canAnswer && kept.answer));
  const reason =
    !covered || editing
      ? undefined
      : check.state === 'Due'
        ? (a.cannotCheckReason ?? undefined)
        : check.state === 'WithOfficer'
          ? (a.cannotAnswerReason ?? undefined)
          : undefined;

  return (
    <section className={styles.review} aria-labelledby="incident-records-check-heading">
      <h2
        id="incident-records-check-heading"
        tabIndex={-1}
        className={`${styles.reviewHeading} ${styles.anchorTarget}`}
      >
        Records check
        {(covered && standing) || correcting ? (
          <>
            : <span className={styles.reviewStatus}>{correcting ? 'Being corrected' : standing}</span>
          </>
        ) : null}
      </h2>

      {correcting && last && (
        <p className={styles.reviewNote}>
          Sent back{last.byName ? ` by ${last.byName}` : ''} on {when(last.atUtc)}. The report returns to Records once
          it is approved again. <NoteOf entry={last} lead="What to correct:" />
        </p>
      )}

      {covered && check.state === 'WithOfficer' && last && (
        <p className={styles.reviewNote}>
          Sent back{last.byName ? ` by ${last.byName}` : ''} on {when(last.atUtc)}. The report stays approved.{' '}
          <NoteOf entry={last} lead="What to correct:" />
        </p>
      )}
      {covered && check.state === 'WithOfficer' && a.howToCorrect && (
        <p className={styles.reviewNote}>
          {a.howToCorrect} If nothing needs to change, or it is already fixed, answer Records below.
        </p>
      )}
      {covered && check.state === 'Due' && last?.outcome === 'Answered' && (
        <p className={styles.reviewNote}>
          {last.byName ?? 'The officer'} answered on {when(last.atUtc)}:{' '}
          <strong>{last.answerLabel ?? last.outcomeLabel}.</strong> <NoteOf entry={last} />
        </p>
      )}
      {covered && check.state === 'Due' && last && check.newSinceLast.length > 0 && (
        <div className={styles.reviewNote}>
          New since Records last looked ({when(last.atUtc)}):
          <ChangeList changes={check.newSinceLast} when={when} />
        </div>
      )}
      {covered && check.beingChanged && !editing && (
        <p className={styles.reviewNote}>Somebody is changing this report now. It can be checked when they finish.</p>
      )}
      {reason && !check.beingChanged && <p className={styles.reviewNote}>{reason}</p>}

      <div ref={outcomeRef} tabIndex={-1}>
        {message && (
          <StatusMessage kind="success" dismissible onDismiss={() => setMessage(undefined)}>
            {message}
          </StatusMessage>
        )}
        {problem !== undefined && (
          <ProblemMessage
            error={problem}
            action="Could not complete the step"
            onDismiss={() => setProblem(undefined)}
          />
        )}
        {noteKept && <p className={styles.reviewNote}>Your note is kept: open the step again to send it.</p>}
      </div>

      {/* Switched off behind an open dialog: the refusal stands above, and no step is offered on the last reading. */}
      {on && covered && !editing && (a.canCheck || a.canSendBack || a.canAnswer) && (
        <div role="group" aria-label="Records check actions" className={styles.lifecycleActions}>
          {a.canCheck && (
            <Button variant="primary" isPending={busy} onPress={() => void run('check', reading)}>
              Records checked
            </Button>
          )}
          {a.canSendBack && (
            <Button variant="secondary" isDisabled={busy} onPress={() => ask('sendBack')}>
              Send back for a correction…
            </Button>
          )}
          {a.canAnswer && (
            <>
              <Button variant="primary" isDisabled={busy} onPress={() => ask('Fixed')}>
                Fixed…
              </Button>
              <Button variant="secondary" isDisabled={busy} onPress={() => ask('NothingToChange')}>
                Nothing to change…
              </Button>
            </>
          )}
        </div>
      )}

      {check.history.length > 0 && (
        <details className={styles.reviewHistory}>
          <summary>Records check steps ({check.history.length})</summary>
          <table>
            <thead>
              <tr>
                <th scope="col">When</th>
                <th scope="col">Step</th>
                <th scope="col">By</th>
                <th scope="col">Note</th>
              </tr>
            </thead>
            <tbody>
              {check.history.map((entry) => (
                <tr key={entry.id}>
                  <td>{when(entry.atUtc)}</td>
                  <td>
                    {entry.outcomeLabel}
                    {entry.answerLabel ? `: ${entry.answerLabel}` : ''}
                  </td>
                  <td>{entry.byName ?? '—'}</td>
                  <td>
                    <NoteOf entry={entry} empty="—" />
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </details>
      )}

      {asking === 'sendBack' && (
        <ReturnReviewDialog
          busy={busy}
          title="Send this report back for a correction?"
          lead="The report stays approved. Its officer sees your note on their home page, and the report returns to Records once it is corrected or the officer answers."
          fieldId="records-send-back-note"
          fieldLabel="What to correct"
          fieldName="note"
          requiredMessage="Say what the officer should correct."
          maxLength={recordsNoteMax}
          confirmLabel="Send back"
          busyLabel="Sending…"
          failureAction="Could not send the report back"
          onCancel={() => setAsking(undefined)}
          initialText={kept.sendBack ?? ''}
          onConfirm={(note) => send('sendBack', note)}
        />
      )}
      {(asking === 'Fixed' || asking === 'NothingToChange') && (
        <ReturnReviewDialog
          busy={busy}
          title={asking === 'Fixed' ? 'Tell Records it is fixed?' : 'Tell Records nothing needs to change?'}
          lead="Your answer returns the report to Records’ list with these words."
          fieldId="records-answer-note"
          fieldLabel="A few words for Records"
          fieldName="note"
          requiredMessage="Add a few words for Records."
          maxLength={recordsNoteMax}
          confirmLabel="Send answer"
          busyLabel="Sending…"
          failureAction="Could not send the answer"
          onCancel={() => setAsking(undefined)}
          initialText={kept.answer ?? ''}
          onConfirm={(note) => send(asking, note)}
        />
      )}
    </section>
  );
}

/** A step's note as this reader may see it: the text, or that it is shown to those who act on it. */
function NoteOf({ entry, lead, empty }: { entry: RecordsCheckEntry; lead?: string; empty?: string }) {
  if (entry.note)
    return (
      <>
        {lead ? <strong>{lead} </strong> : null}
        <span className={styles.reviewComments}>{entry.note}</span>
      </>
    );
  if (entry.noteHidden) return <>The note is shown to Records and to the report’s officer.</>;
  return <>{empty ?? null}</>;
}

function ChangeList({ changes, when }: { changes: RecordsCheckChange[]; when: (utc: string) => string }) {
  return (
    <ul>
      {changes.map((change, n) => (
        <li key={`${change.kind}-${change.atUtc}-${n}`}>
          {changeLabels[change.kind] ?? change.kind}
          {change.byName ? ` by ${change.byName}` : ''}, {when(change.atUtc)}
          {change.reason ? (
            <>
              : <span className={styles.reviewComments}>{change.reason}</span>
            </>
          ) : null}
        </li>
      ))}
    </ul>
  );
}

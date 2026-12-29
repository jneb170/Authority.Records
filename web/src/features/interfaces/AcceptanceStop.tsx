// What stops a connection's automatic acceptance and how a person starts it again (roadmap 1G.0 PR 23, automatic acceptance):
// the stopped line with what stopped it and "Start again", and the two limits a connection stops itself at. The connection keeps
// running while acceptance is stopped: what it brings waits for a person in Incoming review.
import { useState, type FormEvent } from 'react';
import { Link } from '@tanstack/react-router';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { SelectField, TextField } from '../../components/fields';
import { StatusMessage } from '../../components/StatusMessage';
import { useReportUnsaved } from '../../components/useUnsavedGuard';
import type { Acceptance } from './api';
import styles from './interfaces.module.css';

type Stop = NonNullable<Acceptance['stop']>;
type Limits = Acceptance['limits'];

/** What stopped it, in a sentence. A word a later version stored says nothing here: the stop holds all the same. */
const stoppedBy: Record<string, string> = {
  TooMany: 'More changes arrived within an hour than this connection may accept automatically.',
  OftenOverruled: 'People undid or overruled too many of its latest automatic changes.',
  OurErrors: 'Several tries to accept a change failed on our side, one after another.',
  MappingChanged: 'A new version of its field matching was put live, and nobody said that acceptance goes on under it.',
  AgreementDue: 'The review date of the agreement this connection runs under has passed.',
};

const sentence = (words: string) => words.charAt(0).toUpperCase() + words.slice(1);

export function StoppedNotice({
  stop,
  stoppedUtc,
  canChange,
  readsIncoming,
  isBusy,
  when,
  onResume,
}: {
  /** Null from a server that says only that it is stopped. */
  stop: Stop | null;
  stoppedUtc: string | null;
  canChange: boolean;
  /** Whether this person may open Incoming review, where the latest automatic changes are read. */
  readsIncoming: boolean;
  isBusy: boolean;
  when: (utc: string) => string;
  onResume: (reason: string) => void;
}) {
  const [asking, setAsking] = useState(false);
  const [reason, setReason] = useState<string>();
  const [asked, setAsked] = useState(false);
  const reasons = stop?.resumeReasons ?? [];
  const left = stop?.leftWaiting ?? 0;
  // Each reason is a statement the person makes under their own name, so none is chosen for them.
  const ask = () => {
    setReason(undefined);
    setAsked(false);
    setAsking(true);
  };
  return (
    <>
      <StatusMessage
        kind="warning"
        title="Automatic acceptance is stopped"
        actions={
          canChange && stop && !stop.agreementDue ? (
            <Button variant="primary" isDisabled={isBusy} onPress={ask}>
              Start again
            </Button>
          ) : undefined
        }
      >
        <p>
          {stop?.reason && stoppedBy[stop.reason] ? `${stoppedBy[stop.reason]} ` : ''}
          {stoppedUtc ? `Since ${when(stoppedUtc)} nothing` : 'Nothing'} this connection brings is accepted
          automatically, whatever is set below. Each one waits for a person in Incoming review.
        </p>
        {left > 0 && (
          <p>
            <strong>{left}</strong> that would have been accepted {left === 1 ? 'waits' : 'wait'} there now.
          </p>
        )}
        {stop?.matchingChangedSince && <p>A new version of its field matching was put live since.</p>}
        {readsIncoming && stop && stop.latest.length > 0 && (
          <>
            <p>The latest it accepted:</p>
            <ul className={styles.latest}>
              {stop.latest.map((s) => (
                <li key={s.suggestionId}>
                  <Link
                    className="standaloneLink"
                    to="/incoming"
                    search={{ view: s.undone ? 'Undone' : 'Accepted', item: s.suggestionId }}
                  >
                    {s.kind === 'NewReport' ? 'Draft report' : 'Correction of a report'}, {when(s.acceptedUtc)}
                  </Link>
                  {s.undone && ', undone since'}
                </li>
              ))}
            </ul>
            <Link className="standaloneLink" to="/incoming" search={{ view: 'Accepted' }}>
              Read all that was accepted in Incoming review
            </Link>
          </>
        )}
        {stop?.agreementDue && (
          <p>Record the agreement’s review and its next date under Agreement. Then acceptance can be started again.</p>
        )}
      </StatusMessage>
      <ConfirmDialog
        isOpen={asking}
        title="Start automatic acceptance again?"
        confirmLabel="Start again"
        cancelLabel="Keep it stopped"
        confirmVariant="primary"
        onCancel={() => setAsking(false)}
        onConfirm={() => {
          setAsked(true);
          if (!reason) return;
          setAsking(false);
          onResume(reason);
        }}
      >
        <p>
          From now, clean ones are accepted automatically again, by the kinds that are on. The limits count from now.
        </p>
        {stop?.matchingChangedSince && (
          <p>
            <strong>A new version of its field matching was put live since it stopped.</strong> A new version can shift
            a field: check it against real messages first.
          </p>
        )}
        <p>
          {left > 0
            ? 'What waited while it was stopped is not accepted by this. You are shown next how many can be accepted together, to confirm that count or to leave them to a person.'
            : 'What waits in Incoming review now stays there until a person answers it.'}
        </p>
        <SelectField
          label="Why it is started again"
          description="It is kept in the connection’s history, with your name."
          isRequired
          placeholder="Choose a reason"
          error={asked && !reason ? 'Choose why it is started again.' : undefined}
          options={reasons.map((r) => ({ id: r.key, label: sentence(r.words) }))}
          selectedKey={reason ?? null}
          onSelectionChange={setReason}
        />
      </ConfirmDialog>
    </>
  );
}

/** What was typed as a whole number within the bounds, or nothing. */
export const whole = (text: string, minimum: number, maximum: number) => {
  const typed = /^\d+$/.test(text.trim()) ? Number(text.trim()) : undefined;
  return typed !== undefined && typed >= minimum && typed <= maximum ? typed : undefined;
};

export function LimitsPart({
  limits,
  secondPersonRequired,
  canChange,
  isBusy,
  when,
  onSave,
  onConfirm,
  onTakeBack,
}: {
  limits: Limits;
  secondPersonRequired: boolean;
  canChange: boolean;
  isBusy: boolean;
  when: (utc: string) => string;
  onSave: (hourlyLimit: number, overruledLimit: number) => void;
  onConfirm: () => void;
  onTakeBack: () => void;
}) {
  const [hourlyText, setHourlyText] = useState(String(limits.hourlyLimit));
  const [overruledText, setOverruledText] = useState(String(limits.overruledLimit));
  const hourly = whole(hourlyText, limits.hourlyMinimum, limits.hourlyMaximum);
  const overruled = whole(overruledText, limits.overruledMinimum, limits.overruledMaximum);
  const changed =
    hourlyText.trim() !== String(limits.hourlyLimit) || overruledText.trim() !== String(limits.overruledLimit);
  useReportUnsaved(canChange && changed);
  const waiting = limits.proposal;
  const raises =
    (hourly !== undefined && hourly > limits.hourlyLimit) ||
    (overruled !== undefined && overruled > limits.overruledLimit);
  const submit = (event: FormEvent) => {
    event.preventDefault();
    if (!isBusy && changed && hourly !== undefined && overruled !== undefined) onSave(hourly, overruled);
  };
  const also = (
    <p className={styles.note}>
      It also stops after {limits.errorsInARow} tries in a row that fail on our side, when a new version of the field
      matching goes live without saying that acceptance goes on, and when the agreement’s review date has passed. A stop
      changes no record and holds no message: incoming data waits for a person until someone starts acceptance again.
    </p>
  );
  return (
    <div className={styles.rule}>
      <div className={styles.ruleHead}>
        <h3>When acceptance stops by itself</h3>
      </div>
      {canChange ? (
        <form aria-label="Limits of automatic acceptance" className={styles.ruleOption} onSubmit={submit} noValidate>
          <TextField
            label="Most automatic changes in an hour"
            description={`${limits.hourlyMinimum} to ${limits.hourlyMaximum.toLocaleString('en-US')}. ${limits.hourlyDefault} unless changed. One more than this within 60 minutes stops acceptance. Only what the connected system sends counts, not a file a person uploads.`}
            value={hourlyText}
            onChange={setHourlyText}
            inputMode="numeric"
            maxLength={5}
            spellCheck={false}
            error={
              hourly === undefined
                ? `Enter a whole number from ${limits.hourlyMinimum} to ${limits.hourlyMaximum.toLocaleString('en-US')}.`
                : undefined
            }
          />
          <TextField
            label={`Undone or overruled, of the latest ${limits.overruledOfLatest}`}
            description={`${limits.overruledMinimum} to ${limits.overruledMaximum}. ${limits.overruledDefault} unless changed. This many of the latest ${limits.overruledOfLatest} automatic changes stop acceptance when a person undid them within 7 days, typed another value over them or deleted the draft.`}
            value={overruledText}
            onChange={setOverruledText}
            inputMode="numeric"
            maxLength={2}
            spellCheck={false}
            error={
              overruled === undefined
                ? `Enter a whole number from ${limits.overruledMinimum} to ${limits.overruledMaximum}.`
                : undefined
            }
          />
          {secondPersonRequired && raises && (
            <p className={styles.note}>A higher limit waits for a second person. A lower one holds at once.</p>
          )}
          <Button type="submit" isDisabled={isBusy || !changed || hourly === undefined || overruled === undefined}>
            {secondPersonRequired && raises ? 'Propose the limits' : 'Save the limits'}
          </Button>
        </form>
      ) : (
        <p>
          More than <strong>{limits.hourlyLimit}</strong> automatic changes in an hour, or{' '}
          <strong>{limits.overruledLimit}</strong> of the latest {limits.overruledOfLatest} undone or overruled by a
          person.
        </p>
      )}
      {also}
      {waiting && (
        <StatusMessage
          kind="info"
          title={`Waiting for a second person: more than ${waiting.hourlyLimit} in an hour, or ${waiting.overruledLimit} of the latest ${limits.overruledOfLatest} undone or overruled`}
          actions={
            canChange ? (
              <>
                {!waiting.proposedByMe && (
                  <Button variant="primary" isDisabled={isBusy} onPress={onConfirm} aria-label="Confirm the limits">
                    Confirm
                  </Button>
                )}
                <Button isDisabled={isBusy} onPress={onTakeBack} aria-label="Take back the limits">
                  Take back
                </Button>
              </>
            ) : undefined
          }
        >
          <p>
            Proposed by <strong>{waiting.proposedBy}</strong> on {when(waiting.proposedAtUtc)}. Until someone else
            confirms them the limits stay as they are. Unconfirmed, they lapse on {when(waiting.lapsesUtc)}.
          </p>
          {waiting.proposedByMe && canChange && <p>You proposed them, so someone else confirms them.</p>}
        </StatusMessage>
      )}
    </div>
  );
}

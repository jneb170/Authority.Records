// The report's status with the state (roadmap 1.2, section 5), as the classic NibrsReportStatusPanel: not accepted yet,
// accepted, changed since acceptance (with what changed), deletion needed, or deleted; and, for a holder of nibrs.report,
// recording by hand what the state answered. The status is recomputed by the server on each read. The acceptance is
// recorded against the report as shown (the status's `currentFingerprint`, which the server gives only to a reader who
// may open every record the report draws on): a report changed since is refused, and the panel reads it again. Neither
// answer takes the record's lock (the incident's, or the citation's since classic B6a), so they are offered whether or
// not the record is being edited.
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { CheckSquare, Trash2 } from 'lucide-react';
import type { AgencySettings } from '../../../api/agency';
import { ApiProblem, ProblemCodes } from '../../../api/problems';
import { Button } from '../../../components/Button';
import { TextField } from '../../../components/fields';
import { focusWhenPresent } from '../../../components/focusAfterDialog';
import { StatusMessage } from '../../../components/StatusMessage';
import { useContainHotkeys } from '../../../layout/containHotkeys';
import { formatCalendarDate } from '../people';
import type { NibrsReportStatus } from './api';
import { SaveProblem } from './NibrsFields';
import { useHold, type HoldReporter } from './NibrsPart';
import styles from './nibrs.module.css';
import incidentStyles from '../incidents.module.css';

/** A report the state has not accepted as it stands now, whose fingerprint this reader was given. */
export const offersAcceptance = (status: NibrsReportStatus) =>
  status.isReported && status.currentFingerprint != null && status.status !== 'Accepted';

/** A report the state holds: accepted, changed since, or no longer made. */
export const offersDeletion = (status: NibrsReportStatus) =>
  status.status === 'Accepted' || status.status === 'ChangedSinceAcceptance' || status.status === 'DeletionNeeded';

const date = (value: string | null | undefined) => formatCalendarDate(value) ?? 'an unrecorded date';
const reference = (status: NibrsReportStatus) =>
  status.acceptedReference ? ` (confirmation ${status.acceptedReference})` : '';

/** The record whose report the panel shows: an incident's Group A report, or an arrest's or citation's Group B one. */
export type ReportRecord = 'incident' | 'arrest' | 'citation';

/** The status as a badge and a sentence that says what it means and what to do. */
export function reportStatusLine(
  status: NibrsReportStatus,
  record: ReportRecord = 'incident',
): {
  badge?: string;
  tone?: string;
  /** The status in a few words, where it has no badge. */
  brief?: string;
  text: string;
} {
  switch (status.status) {
    case 'Accepted':
      return {
        badge: 'Accepted',
        tone: styles.tagSuccess,
        text: `The state accepted this report on ${date(status.acceptedOn)}${reference(status)}.`,
      };
    case 'ChangedSinceAcceptance':
      return {
        badge: 'Changed since acceptance',
        tone: styles.tagWarning,
        text:
          // The summary is the server's own sentence: "Changed since the state accepted it: Offense." (NibrsReportState.cs).
          `The state accepted it on ${date(status.acceptedOn)}${reference(status)}. ` +
          `${status.changeSummary || 'It has changed since.'} Resubmit it, then record the new acceptance.`,
      };
    case 'DeletionNeeded':
      return {
        badge: 'Deletion needed',
        tone: styles.tagDanger,
        text:
          `The state holds a report of this ${record} that is no longer made` +
          `${status.notReportedReason ? ` (${status.notReportedReason.replace(/\.+$/, '')})` : ''}. ` +
          'Ask the state to delete it, then record the deletion.',
      };
    case 'Deleted':
      return {
        badge: 'Deleted',
        text:
          `The state deleted its report of this ${record} on ${date(status.deletedOn)}.` +
          (status.isReported ? " It is reported again now: submit it, then record the state's acceptance." : ''),
      };
    default:
      if (status.isReported) return { text: 'Not recorded as accepted by the state yet.' };
      return {
        brief: 'Not reported to NIBRS now.',
        text: `Not reported to NIBRS now${status.notReportedReason ? `: ${status.notReportedReason}` : '.'}`,
      };
  }
}

/**
 * The badge alone does not say enough: the status asks somebody to do something at the state, or "Deleted" could be read
 * of the record and not of the state's report of it.
 */
export const needsItsSentence = (status: NibrsReportStatus) =>
  status.status === 'ChangedSinceAcceptance' || status.status === 'DeletionNeeded' || status.status === 'Deleted';

/** An acceptance holds the fingerprint of the report shown when it was opened: that is the report it records. */
type Form =
  { kind: 'acceptance'; on: string; reference: string; fingerprint: string } | { kind: 'deletion'; on: string };

export interface ReportStatusPanelProps {
  status: NibrsReportStatus;
  /** Whose report it is, for the wording; an incident's when left out. */
  record?: ReportRecord;
  /** nibrs.report: the state's answers are recorded here. */
  canRecord: boolean;
  /** The agency's date today, yyyy-mm-dd: the default, and the latest the state's answer can be dated. */
  today: string;
  hotkeys: AgencySettings['hotkeys'] | undefined;
  /** Sends the acceptance against the fingerprint the form opened on; rejects when refused. */
  recordAcceptance: (expectedFingerprint: string, acceptedOn: string, reference: string | null) => Promise<void>;
  recordDeletion: (deletedOn: string) => Promise<void>;
  /** Reads the report again (after a refusal that says it changed). */
  reread: () => Promise<unknown>;
  /** Whether a form holds input: leaving asks first. */
  onDraft: (hasInput: boolean) => void;
  /** Whether the panel holds a form, a refusal or a message: the incident's section then stays open. */
  onHold?: HoldReporter | undefined;
  /** A save the panel made: the section says so, and its message takes the focus. */
  onRecorded: (text: string) => void;
}

export function ReportStatusPanel(props: ReportStatusPanelProps) {
  const { status, canRecord, today, onDraft } = props;
  const record = props.record ?? 'incident';
  const [form, setForm] = useState<Form>();
  const [problem, setProblem] = useState<unknown>();
  const [changed, setChanged] = useState(false);
  const [saving, setSaving] = useState(false);
  const lineRef = useRef<HTMLParagraphElement>(null);
  const problemRef = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (problem !== undefined || changed) focusWhenPresent(() => problemRef.current);
  }, [problem, changed]);
  // A form with something typed counts as unsaved input, as the clearance's does; one left at its defaults does not.
  const typed = form !== undefined && (form.on !== today || (form.kind === 'acceptance' && form.reference !== ''));
  useEffect(() => {
    onDraft(typed);
    return () => onDraft(false);
  }, [typed, onDraft]);
  useHold(props.onHold, 'report-status', form !== undefined || problem !== undefined || changed);
  // Another record's status (the same section reused): no form and no message carried over.
  const source = `${status.sourceKind}:${status.sourceId}`;
  const [shownFor, setShownFor] = useState(source);
  if (shownFor !== source) {
    setShownFor(source);
    setForm(undefined);
    setProblem(undefined);
    setChanged(false);
  }
  // The report shown changed while the acceptance was being entered (a read on returning to the window, an edit saved
  // meanwhile): the acceptance asked about the report as it was, so it is closed and asked about anew, as on a 409.
  if (form?.kind === 'acceptance' && !saving && status.currentFingerprint !== form.fingerprint) {
    setForm(undefined);
    setProblem(undefined);
    setChanged(true);
  }

  const line = reportStatusLine(status, record);
  const open = (next: Form) => {
    setProblem(undefined);
    setChanged(false);
    setForm(next);
    focusWhenPresent(() => document.querySelector<HTMLElement>('#nibrs-report-status-form input'));
  };
  const close = () => {
    setForm(undefined);
    setProblem(undefined);
    focusWhenPresent(() => lineRef.current);
  };
  // The agency's dates are ISO calendar dates, so they compare as text.
  const future = form !== undefined && form.on > today;
  const send = async () => {
    if (!form || saving || !form.on || future) return;
    setSaving(true);
    setProblem(undefined);
    setChanged(false);
    try {
      if (form.kind === 'acceptance') {
        await props.recordAcceptance(form.fingerprint, form.on, form.reference.trim() ? form.reference.trim() : null);
        props.onRecorded("The state's acceptance is recorded.");
      } else {
        await props.recordDeletion(form.on);
        props.onRecorded("The state's deletion is recorded.");
      }
      setForm(undefined);
    } catch (e) {
      if (e instanceof ApiProblem && e.code === ProblemCodes.concurrency) {
        // The report changed since it was read (or another clerk recorded an answer): read it again, so the status
        // shown is current and a retry is checked against the report as it is now.
        setForm(undefined);
        setChanged(true);
        await props.reread().catch(() => undefined);
      } else setProblem(e);
    } finally {
      setSaving(false);
    }
  };

  return (
    <section className={styles.block} aria-labelledby="nibrs-report-status">
      <h3 id="nibrs-report-status" tabIndex={-1} className={[styles.blockTitle, incidentStyles.anchorTarget].join(' ')}>
        Report status
      </h3>
      <p ref={lineRef} tabIndex={-1} className={styles.chosen}>
        {line.badge && <span className={[styles.tag, line.tone ?? ''].join(' ')}>{line.badge}</span>}
        <span>{line.text}</span>
      </p>
      {(problem !== undefined || changed) && (
        <div ref={problemRef} tabIndex={-1}>
          {changed ? (
            <StatusMessage kind="error" dismissible onDismiss={() => setChanged(false)}>
              The report changed since you opened it, so it has been read again. Check it, then record the state's
              answer again.
            </StatusMessage>
          ) : (
            <SaveProblem
              error={problem}
              action="Could not record the state's answer"
              onDismiss={() => setProblem(undefined)}
            />
          )}
        </div>
      )}
      {canRecord && !form && (
        <>
          {(offersAcceptance(status) || offersDeletion(status)) && (
            <div className={styles.actions}>
              {offersAcceptance(status) && status.currentFingerprint != null && (
                <Button
                  onPress={() =>
                    status.currentFingerprint != null &&
                    open({ kind: 'acceptance', on: today, reference: '', fingerprint: status.currentFingerprint })
                  }
                >
                  <CheckSquare aria-hidden="true" />
                  Record acceptance
                </Button>
              )}
              {offersDeletion(status) && (
                <Button variant="danger" onPress={() => open({ kind: 'deletion', on: today })}>
                  <Trash2 aria-hidden="true" />
                  Record deletion
                </Button>
              )}
            </div>
          )}
          {status.isReported && status.currentFingerprint == null && status.status !== 'Accepted' && (
            <p className={styles.muted}>
              {record === 'incident'
                ? "Recording the state's acceptance needs your NIBRS reporting access to reach this incident, and you to be able to open every arrest and citation it draws on and to read its property."
                : `Recording the state's acceptance needs your NIBRS reporting access to reach this ${record}, and you to be able to open every record of its apprehension.`}
            </p>
          )}
        </>
      )}
      {form && (
        <AnswerFrame hotkeys={props.hotkeys} onSave={() => void send()}>
          <h4 id="nibrs-report-status-title">
            {form.kind === 'acceptance' ? "Record the state's acceptance" : "Record the state's deletion"}
          </h4>
          <div className={styles.fieldGrid}>
            <TextField
              id="nibrs-report-status-on"
              label={form.kind === 'acceptance' ? 'Accepted on' : 'Deleted on'}
              type="date"
              isRequired
              value={form.on}
              onChange={(on) => setForm((f) => (f ? { ...f, on } : f))}
              description={`The agency's date, not after ${formatCalendarDate(today) ?? today}.`}
              error={future ? 'The date cannot be after today.' : undefined}
            />
            {form.kind === 'acceptance' && (
              <TextField
                id="nibrs-report-status-reference"
                label="The state's confirmation number"
                value={form.reference}
                onChange={(value) => setForm((f) => (f?.kind === 'acceptance' ? { ...f, reference: value } : f))}
                maxLength={50}
                spellCheck={false}
                description="Optional."
              />
            )}
          </div>
          <p className={styles.muted}>
            {form.kind === 'acceptance'
              ? 'This records that the state accepted the report as it is shown now.'
              : `This records that the state deleted its report of this ${record}.`}
          </p>
          <div className={styles.actions}>
            <Button
              variant={form.kind === 'deletion' ? 'danger' : 'primary'}
              onPress={() => void send()}
              isDisabled={saving || !form.on || future}
            >
              {saving ? 'Saving…' : form.kind === 'acceptance' ? 'Record acceptance' : 'Record deletion'}
            </Button>
            <Button onPress={close} isDisabled={saving}>
              Cancel
            </Button>
          </div>
        </AnswerFrame>
      )}
    </section>
  );
}

/** The answer's form: the report's hotkeys stay out of it, as they do in the clearance form. */
function AnswerFrame({
  hotkeys,
  onSave,
  children,
}: {
  hotkeys: AgencySettings['hotkeys'] | undefined;
  onSave: () => void;
  children: ReactNode;
}) {
  const ref = useRef<HTMLElement>(null);
  useContainHotkeys(ref, hotkeys, onSave);
  return (
    <section
      ref={ref}
      id="nibrs-report-status-form"
      className={styles.subform}
      aria-labelledby="nibrs-report-status-title"
    >
      {children}
    </section>
  );
}

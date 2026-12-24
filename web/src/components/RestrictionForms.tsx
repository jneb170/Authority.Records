// The forms inside the restrictions dialog (RestrictionsPanel.tsx): mark a record, lift a mark, set the access list. The
// server decides each: a refusal about a field is said on it and focuses it, and any other stays in the form with what was
// typed, so it can be sent again.
import { useEffect, useRef, useState, type FormEvent, type ReactNode } from 'react';
import { useQuery } from '@tanstack/react-query';
import { X } from 'lucide-react';
import { ApiProblem, ProblemCodes, isProblem } from '../api/problems';
import {
  accessListChoicesQuery,
  liftMark,
  markRecord,
  outdatedCodes,
  setAccessList,
  type AccessListChoices,
  type RecordRestrictions,
} from '../api/restrictions';
import { Button } from './Button';
import { ChoiceField } from './ChoiceField';
import { serverFieldKey } from './form';
import { TextField } from './fields';
import { ProblemMessage } from './ProblemMessage';
import type { RestrictedRecord } from './RestrictionsPanel';
import { courtNote, isByHand, limitsReaders, markLabel, markNames } from './restrictionText';
import { SearchComboBox } from './SearchComboBox';
import { StatusMessage } from './StatusMessage';
import { useReportUnsaved } from './useUnsavedGuard';
import dialogStyles from './dialog.module.css';
import styles from './RestrictionsPanel.module.css';

/** RecordRestriction.ReasonMaxLength (Modules.Records.Domain/Entities/RecordRestriction.cs). */
export const restrictionReasonMaxLength = 500;

interface FormProps {
  record: RestrictedRecord;
  onCancel: () => void;
  /** Once the change is saved, with what it did: reads the record's restrictions again and shows them. */
  onDone: (done: string) => Promise<void>;
  /**
   * The change was refused because the record is no longer what this dialog shows: reads it again and shows that, with the
   * server's reason. Undefined where the record is gone, which the dialog says itself.
   */
  onOutdated: (why: string | undefined) => Promise<void>;
  /** While a change is on its way, and while something typed is not sent: the dialog does not close by itself then. */
  onBusy: (busy: boolean) => void;
  onTyping: (typing: boolean) => void;
}

/** What the server said about each field, by the field's name in lower case; undefined for a refusal about none. */
function fieldErrors(error: unknown): Record<string, string[]> | undefined {
  if (!(error instanceof ApiProblem) || error.code !== ProblemCodes.validation) return undefined;
  const byField: Record<string, string[]> = {};
  for (const [name, messages] of Object.entries(error.problem.errors ?? {}))
    byField[serverFieldKey(name)] = [...(byField[serverFieldKey(name)] ?? []), ...messages];
  return byField;
}

const choiceId = 'restriction-category';

/** Sends one change at a time, and tells the dialog while it is out and while something is typed. */
function useSend({ onBusy, onTyping, onDone, onOutdated }: FormProps, typed: boolean) {
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<unknown>();
  useReportUnsaved(typed);
  useEffect(() => {
    onTyping(typed);
    return () => onTyping(false);
  }, [onTyping, typed]);
  const send = async (change: () => Promise<unknown>, done: string) => {
    if (busy) return;
    setBusy(true);
    onBusy(true);
    setFailure(undefined);
    try {
      await change();
      await onDone(done);
    } catch (e) {
      if (isProblem(e, ProblemCodes.notFound)) await onOutdated(undefined);
      else if (e instanceof ApiProblem && outdatedCodes.has(e.code)) await onOutdated(e.message);
      else setFailure(e);
    } finally {
      setBusy(false);
      onBusy(false);
    }
  };
  return { busy, failure, send };
}

/** A reason, required, and the row of buttons: what marking and lifting both ask for. */
function ReasonForm({
  form,
  reasonLabel,
  reasonHint,
  submitLabel,
  sendingLabel,
  cancelLabel = 'Back',
  action,
  before,
  after,
  startsHere = true,
  canSend = () => true,
  onSend,
}: {
  form: FormProps;
  reasonLabel: string;
  reasonHint?: string;
  submitLabel: string;
  sendingLabel: string;
  cancelLabel?: string;
  /** What is being done, for the title of an unexpected error. */
  action: string;
  before?: ReactNode;
  after?: ReactNode;
  /** False where the form asks for something else first. */
  startsHere?: boolean;
  /** Says what else is missing, on its own field; false holds the change back. */
  canSend?: () => boolean;
  onSend: (reason: string) => { change: () => Promise<unknown>; done: string };
}) {
  const [reason, setReason] = useState('');
  const [missing, setMissing] = useState<string>();
  const field = useRef<HTMLInputElement & HTMLTextAreaElement>(null);
  const { busy, failure, send } = useSend(form, reason.trim() !== '');
  const refused = fieldErrors(failure);
  const reasonError = missing ?? refused?.reason?.[0];
  // A refusal about something else than the reason is said in full above the buttons.
  const other = failure !== undefined && !refused?.reason;
  useEffect(() => {
    if (refused?.reason) field.current?.focus();
    // eslint-disable-next-line react-hooks/exhaustive-deps -- once for each answer
  }, [failure]);

  const submit = (event: FormEvent) => {
    event.preventDefault();
    // Rendered in a portal: a submit must not reach the form of the screen behind.
    event.stopPropagation();
    const ready = canSend();
    const trimmed = reason.trim();
    setMissing(trimmed ? undefined : 'Give the reason.');
    if (!ready) return;
    if (!trimmed) {
      field.current?.focus();
      return;
    }
    const { change, done } = onSend(trimmed);
    void send(change, done);
  };

  return (
    <form className={styles.form} onSubmit={submit} noValidate>
      {before}
      <TextField
        label={reasonLabel}
        isRequired
        multiline
        rows={2}
        // The dialog opens to ask for this: focus starts there (WAI-ARIA APG dialog pattern).
        // eslint-disable-next-line jsx-a11y/no-autofocus
        autoFocus={startsHere}
        inputRef={field}
        value={reason}
        onChange={(value) => {
          setReason(value);
          setMissing(undefined);
        }}
        maxLength={restrictionReasonMaxLength}
        error={reasonError}
        description={reasonHint}
      />
      {other && <ProblemMessage error={failure} action={action} />}
      {after}
      <div className={dialogStyles.actions}>
        <Button onPress={form.onCancel} isDisabled={busy}>
          {cancelLabel}
        </Button>
        <Button variant="primary" type="submit" isDisabled={busy}>
          {busy ? sendingLabel : submitLabel}
        </Button>
      </div>
    </form>
  );
}

export function MarkForm({
  choices,
  carried,
  opensByRole,
  cancelLabel,
  children,
  ...form
}: FormProps & {
  /** The marks the record does not carry yet, of those a person puts on. */
  choices: readonly string[];
  /** Every mark the record carries now. */
  carried: readonly string[];
  /** The marks this reader's role opens on the record, as the server says. */
  opensByRole: readonly string[];
  cancelLabel: string;
  children?: ReactNode;
}) {
  const { record } = form;
  const only = choices.length === 1 ? choices[0] : undefined;
  const [chosen, setChosen] = useState('');
  const [unanswered, setUnanswered] = useState(false);
  const category = only ?? chosen;
  // Whoever marks a record keeps sight of it, and no more than that: a mark their own role does not open is out of their
  // hands once it is on.
  const outOfReach = category !== '' && !opensByRole.includes(category);
  // The form asks which mark first, so the focus starts there, as it starts on the reason where only one is left.
  useEffect(() => {
    if (only === undefined) document.getElementById(choiceId)?.focus();
  }, [only]);
  return (
    <ReasonForm
      form={form}
      cancelLabel={cancelLabel}
      action={`Could not mark this ${record.noun}`}
      startsHere={only !== undefined}
      before={
        <>
          <p>
            Only people whose role opens marked records, whoever wrote or worked on it, and the people and units{' '}
            {outOfReach ? 'on its list' : 'you list next'} will be able to open it. Nobody else will find it.
          </p>
          <CourtNote carried={carried} />
          {only === undefined && (
            <ChoiceField
              id={choiceId}
              label="Mark it"
              isRequired
              options={choices.map((c) => ({ id: c, label: markLabel(c) }))}
              value={chosen}
              onChange={(c) => {
                setChosen(c);
                setUnanswered(false);
              }}
              description="Internal is for a record about somebody who works here."
              error={unanswered ? 'Choose one.' : undefined}
            />
          )}
          {outOfReach && (
            <StatusMessage kind="warning">
              Your role does not open {markLabel(category)} records. You will still be able to open this {record.noun},
              but not to lift the mark or change who else can open it.
            </StatusMessage>
          )}
        </>
      }
      after={children}
      reasonLabel="Why?"
      reasonHint="Only people whose role opens such records can read this."
      submitLabel={category ? `Mark it ${markLabel(category)}` : 'Mark it'}
      sendingLabel="Marking…"
      canSend={() => {
        if (category) return true;
        setUnanswered(true);
        document.getElementById(choiceId)?.focus();
        return false;
      }}
      onSend={(reason) => ({
        change: () => markRecord(record.type, record.id, category, reason),
        done: `Marked ${markLabel(category)}.`,
      })}
    />
  );
}

/** Where a court's order decides as well: what the form says of a role, a part and the list is not all of it. */
function CourtNote({ carried }: { carried: readonly string[] }) {
  const note = courtNote(carried);
  return note === undefined ? null : <p>{note}</p>;
}

export function LiftForm({
  category,
  carried,
  ...form
}: FormProps & {
  category: string;
  /** Every mark the record carries now, this one included. */
  carried: readonly string[];
}) {
  const { record } = form;
  const label = markLabel(category);
  const left = carried.filter((c) => c !== category && limitsReaders(c));
  return (
    <ReasonForm
      form={form}
      action={`Could not lift ${label}`}
      before={
        <p>
          {left.length === 0
            ? `Everybody at your agency who can open ${record.noun}s will be able to open this one again${
                carried.includes('Nondisclosed')
                  ? ', unless your agency limits who opens records under a court order'
                  : ''
              }.`
            : `It stays ${markNames(left)}, so who can open it is still limited.`}
          {!left.some(isByHand) && ' Its list of people and units ends.'}
        </p>
      }
      reasonLabel="Why is it lifted?"
      submitLabel={`Lift ${label}`}
      sendingLabel="Lifting…"
      onSend={(reason) => ({
        change: () => liftMark(record.type, record.id, category, reason),
        done: `${label} is lifted.`,
      })}
    />
  );
}

/** Somebody, or a unit, on the list or to be put on it. */
interface Listed {
  key: string;
  id: string;
  isUnit: boolean;
  name: string;
  /** A badge number or the unit it is within: what tells two of one name apart. */
  detail?: string | undefined;
  limitedTo?: readonly string[] | null | undefined;
}

const choicesOf = (choices: AccessListChoices | undefined): Listed[] => [
  ...(choices?.users ?? []).map((u) => ({
    key: `user:${u.userId}`,
    id: u.userId,
    isUnit: false,
    name: u.name,
    detail: u.badgeNumber ? `badge ${u.badgeNumber}` : undefined,
  })),
  ...(choices?.units ?? []).map((u) => ({
    key: `unit:${u.unitId}`,
    id: u.unitId,
    isUnit: true,
    name: u.name,
    detail: u.within ? `unit in ${u.within}` : 'unit',
  })),
];

/** How many matches the box offers: more is a sign to type more. */
const offered = 12;

export function AccessListForm({
  carried,
  users,
  units,
  ...form
}: FormProps & Pick<RecordRestrictions, 'users' | 'units'> & { carried: readonly string[] }) {
  const { record } = form;
  const choices = useQuery(accessListChoicesQuery);
  const known = choicesOf(choices.data);
  const [before] = useState<Listed[]>(() => [
    ...users.map((u) => ({
      key: `user:${u.userId}`,
      id: u.userId,
      isUnit: false,
      name: u.name,
      limitedTo: u.limitedTo,
    })),
    ...units.map((u) => ({
      key: `unit:${u.unitId}`,
      id: u.unitId,
      isUnit: true,
      name: u.name,
      limitedTo: u.limitedTo,
    })),
  ]);
  const [listed, setListed] = useState(before);
  const [text, setText] = useState('');
  const [unchosen, setUnchosen] = useState(false);
  const box = useRef<HTMLDivElement>(null);
  const changed = listed.length !== before.length || listed.some((l) => !before.some((b) => b.key === l.key));
  const { busy, failure, send } = useSend(form, changed || text.trim() !== '');
  const refused = fieldErrors(failure);
  const named = refused && [...(refused.userids ?? []), ...(refused.unitids ?? [])].join(' ');

  const typed = text.trim().toLowerCase();
  const matches = typed
    ? known
        .filter((c) => !listed.some((l) => l.key === c.key))
        .filter((c) => `${c.name} ${c.detail ?? ''}`.toLowerCase().includes(typed))
        .slice(0, offered)
    : [];

  const focusBox = () => box.current?.querySelector('input')?.focus();
  const submit = (event: FormEvent) => {
    event.preventDefault();
    event.stopPropagation(); // rendered in a portal, as the reason's form
    // A name typed and not chosen is on no list: saving, or going back, would drop it without a word.
    if (text.trim()) {
      setUnchosen(true);
      focusBox();
      return;
    }
    if (!changed) {
      form.onCancel();
      return;
    }
    void send(
      () =>
        setAccessList(
          record.type,
          record.id,
          listed.filter((l) => !l.isUnit).map((l) => l.id),
          listed.filter((l) => l.isUnit).map((l) => l.id),
          // What the changes were made to, not the record's list of now: a read that came in under the open form is one
          // its reader has not seen.
          {
            users: before.filter((l) => !l.isUnit).map((l) => l.id),
            units: before.filter((l) => l.isUnit).map((l) => l.id),
          },
        ),
      'The list is saved.',
    );
  };

  return (
    <form className={styles.form} onSubmit={submit} noValidate>
      <p>
        The marks do not keep them out of this {record.noun}. Each still needs a role that opens {record.noun}s. A unit
        stands for everybody assigned to it or to a unit beneath it.
        {before.some((l) => l.limitedTo) && ' Where the list names a mark, they get past that mark only.'}
      </p>
      <CourtNote carried={carried} />
      {choices.error ? (
        <ProblemMessage
          error={choices.error}
          action="Could not read your agency's people and units"
          actions={<Button onPress={() => void choices.refetch()}>Try again</Button>}
        />
      ) : (
        <div ref={box}>
          <SearchComboBox<Listed>
            label="Add a person or unit"
            placeholder="Name, badge number or unit"
            inputValue={text}
            onInputChange={(value) => {
              setText(value);
              setUnchosen(false);
            }}
            error={unchosen ? 'Choose somebody from the matches, or clear the box.' : undefined}
            items={matches}
            getKey={(c) => c.key}
            textValue={(c) => (c.detail ? `${c.name}, ${c.detail}` : c.name)}
            renderItem={(c) => (
              <span>
                <strong>{c.name}</strong>
                {c.detail && <span className={styles.muted}> · {c.detail}</span>}
              </span>
            )}
            onChoose={(c) => {
              // Taken off and put back before saving: the entry it was, with what it is limited to.
              setListed([...listed, { ...(before.find((b) => b.key === c.key) ?? {}), ...c }]);
              setText('');
            }}
            isLoading={choices.isPending}
            emptyText="Nobody and no unit matches."
            minLength={1}
          />
        </div>
      )}
      {listed.length === 0 ? (
        <p className={styles.muted}>Nobody is on the list.</p>
      ) : (
        <ul className={styles.listed} aria-label="On the list">
          {listed.map((l) => {
            const detail = l.detail ?? known.find((c) => c.key === l.key)?.detail ?? (l.isUnit ? 'unit' : undefined);
            return (
              <li key={l.key}>
                <span>
                  {l.name}
                  {detail && <span className={styles.muted}> · {detail}</span>}
                  {l.limitedTo && <span className={styles.muted}> · {markNames(l.limitedTo)} only</span>}
                </span>
                <Button
                  variant="quiet"
                  aria-label={`Take ${l.name}${detail ? ` (${detail})` : ''} off the list`}
                  onPress={() => {
                    setListed(listed.filter((other) => other.key !== l.key));
                    focusBox();
                  }}
                >
                  <X aria-hidden="true" />
                </Button>
              </li>
            );
          })}
        </ul>
      )}
      {named ? (
        <StatusMessage kind="error" title="The list was not saved">
          {named}
        </StatusMessage>
      ) : (
        failure !== undefined && <ProblemMessage error={failure} action="Could not save the list" />
      )}
      <div className={dialogStyles.actions}>
        <Button onPress={form.onCancel} isDisabled={busy}>
          Back
        </Button>
        <Button variant="primary" type="submit" isDisabled={busy}>
          {busy ? 'Saving…' : 'Save the list'}
        </Button>
      </div>
    </form>
  );
}

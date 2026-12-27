// One suggestion beside the queue (roadmap 1G.0 PR 8; the approved "Review queue" design): what dispatch says beside what
// the report holds, whose value is saved for each field, and exactly what accepting will do. A place is always a stored
// one the reviewer picks (D14). Accept runs the report's own commands as the reviewer, so its refusals are the report's.
import { useEffect, useId, useImperativeHandle, useRef, useState, type ReactNode, type Ref } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { Label, Radio, RadioGroup } from 'react-aria-components';
import { Check, ExternalLink, SkipForward, Undo2, X } from 'lucide-react';
import { incomingKeys } from '../../api/incoming';
import { useAgencySettings, type AgencySettings } from '../../api/agency';
import { ApiProblem, isProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { DateTimeField } from '../../components/DateTimeField';
import { SelectField, TextField } from '../../components/fields';
import { focusWhenPresent } from '../../components/focusAfterDialog';
import { FormDialog } from '../../components/FormDialog';
import { LocationPicker } from '../../components/LocationPicker';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusBadge } from '../../components/StatusBadge';
import { StatusMessage } from '../../components/StatusMessage';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import { formatInstant, resolveLocal, utcInstant } from '../../time/zonedTime';
import { linkCall } from '../calls/api';
import { linkable, LinkableReports } from '../calls/LinkReport';
import { occurredOnChoices } from '../incidents/incidentForm';
import {
  acceptRequest,
  isDirty,
  partsOf,
  problemsOf,
  startingForm,
  theirNumber,
  theirPlace,
  theirReceived,
  valueOf,
  type AcceptForm,
  type FormField,
  type FormProblems,
  type Whose,
} from './accept';
import {
  acceptSuggestion,
  queueChanged,
  rejectSuggestion,
  suggestionQuery,
  undoSuggestion,
  type Accepted,
  type Rejection,
  type Suggestion,
} from './api';
import {
  fieldNames,
  isAutomatic,
  kindLabels,
  leftReason,
  refusalLabels,
  rejectionLabels,
  reportName,
  statusLabels,
  titleOf,
} from './labels';
import styles from './incoming.module.css';
import { Dd } from '../../components/Value';

/** What was done about a suggestion, for the queue to say and to go on from. */
export type Answer =
  | { kind: 'accepted'; accepted: Accepted; title: string }
  | { kind: 'rejected'; title: string }
  | { kind: 'linked'; title: string; report: string }
  | { kind: 'undone'; title: string; madeReport: boolean };

/** What the queue's keys do to the suggestion on screen. */
export interface PanelActions {
  accept: () => void;
  reject: () => void;
  edit: () => void;
  /** Whether an answer is on its way: leaving now would lose what the server says to it. */
  isAnswering: () => boolean;
}

interface PanelProps {
  id: string;
  actions: Ref<PanelActions>;
  /** The queue goes on from here; the panel has nothing unsaved by then. */
  onAnswered: (answer: Answer) => void;
  onSkip: (() => void) | undefined;
  backToQueue: ReactNode;
}

export function SuggestionPanel(props: PanelProps) {
  const suggestion = useQuery(suggestionQuery(props.id));
  const { data: settings, error: settingsError } = useAgencySettings();
  if (suggestion.error && isProblem(suggestion.error, ProblemCodes.notFound))
    return (
      <PanelFrame title="Not here any more" back={props.backToQueue}>
        <p>There is no such suggestion, or it is one you may not see.</p>
      </PanelFrame>
    );
  const error = suggestion.error ?? settingsError;
  if (error)
    return (
      <PanelFrame title="Could not open it" back={props.backToQueue}>
        <ProblemMessage error={error} action="Could not open the suggestion" />
        <div className={styles.actions}>
          <Button onPress={() => void suggestion.refetch()}>Try again</Button>
        </div>
      </PanelFrame>
    );
  if (!suggestion.data || !settings) return <p role="status">Opening it…</p>;
  const { suggestion: item, report } = suggestion.data;
  return (
    // Dispatch changed it, or the report changed: what was chosen was chosen of something else, so it starts again.
    <Panel
      key={`${item.revision} ${item.status} ${report?.version ?? ''}`}
      suggestion={suggestion.data}
      settings={settings}
      {...props}
    />
  );
}

/** The panel's heading takes the focus when it opens, so the keys act on it and a screen reader says what it is. */
function PanelFrame({ title, back, children }: { title: ReactNode; back: ReactNode; children: ReactNode }) {
  const heading = useRef<HTMLHeadingElement>(null);
  useEffect(() => heading.current?.focus(), []);
  return (
    <div className={styles.panel}>
      {back}
      <h2 ref={heading} tabIndex={-1} className={styles.panelTitle}>
        {title}
      </h2>
      {children}
    </div>
  );
}

function Panel({
  suggestion: s,
  settings,
  id,
  actions,
  onAnswered,
  onSkip,
  backToQueue,
}: PanelProps & { suggestion: Suggestion; settings: AgencySettings }) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const formId = useId();
  const item = s.suggestion;
  const isNew = item.kind === 'NewReport';
  // What the engine answered by itself (D17): nobody accepted it, and it is undone as an accept is.
  const automatic = isAutomatic(item);
  const automaticName = isNew ? 'draft' : 'change';
  const left = leftReason(item);
  const parts = partsOf(s);
  const zone = settings.timeZoneId;
  const when = (utc: string) => formatInstant(utcInstant(utc), zone, settings.timeDisplayFormat);
  const canWrite = hasPermission(user, Permissions.incidentWrite);
  // A change is compared with its report: a reviewer who may not read it cannot accept it (the server refuses too).
  const canAccept = item.canAnswer && canWrite && (isNew || s.report !== null);

  const [started] = useState(() => startingForm(s, zone));
  const [form, setForm] = useState<AcceptForm>(started);
  const [problems, setProblems] = useState<FormProblems>({});
  const [refused, setRefused] = useState<{ error: unknown; action: string }>();
  const [busy, setBusy] = useState<'accept' | 'reject' | 'undo' | 'link'>();
  const [asking, setAsking] = useState<'duplicates' | 'reject' | 'undo'>();
  const [answer, setAnswer] = useState<Answer>();
  const root = useRef<HTMLDivElement>(null);
  const inFlight = useRef(false);
  const gone = useRef(false);
  useEffect(() => {
    gone.current = false;
    return () => {
      gone.current = true;
    };
  }, []);
  const locked = busy !== undefined || answer !== undefined;

  const blocker = useUnsavedGuard(item.canAnswer && isDirty(form, started) && !answer);
  // After the guard's own effect, so going on to the next one never asks about what was just saved.
  useEffect(() => {
    if (answer) onAnswered(answer);
    // Once per answer: the queue's handler is new on every render.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [answer]);

  const run = async (what: 'accept' | 'reject' | 'undo' | 'link', action: string, send: () => Promise<Answer>) => {
    if (inFlight.current || answer) return;
    inFlight.current = true;
    setBusy(what);
    setRefused(undefined);
    try {
      const answered = await send();
      setAnswer(answered);
      // Left meanwhile (another view, another page): nobody is here to go on, but the queue and its count have changed.
      if (gone.current) void queueChanged(queryClient);
    } catch (error) {
      setRefused({ error, action });
      // Changed, answered or being answered by someone else meanwhile: the page shows it as it now stands. The message
      // stays with it (`stale`), because the panel starts again with what is read.
      if (isStale(error)) void queryClient.invalidateQueries({ queryKey: incomingKeys.lists });
    } finally {
      inFlight.current = false;
      setBusy(undefined);
    }
  };

  const firstProblem = (found: FormProblems) =>
    (['callNumber', 'reportedOn', 'place', 'form'] as const).find((f) => found[f] !== undefined);

  const send = () =>
    void run('accept', 'Could not accept it', async () => ({
      kind: 'accepted',
      accepted: await acceptSuggestion(id, acceptRequest(s, form, settings)),
      title: titleOf(item),
    }));

  const accept = () => {
    if (!canAccept || busy || answer) return;
    const found = problemsOf(s, form, settings);
    setProblems(found);
    const first = firstProblem(found);
    if (first) {
      focusIn(root.current, first);
      return;
    }
    if (isNew && s.possibleReports.length > 0) setAsking('duplicates');
    else send();
  };
  const reject = () => {
    if (item.canAnswer && !busy && !answer) setAsking('reject');
  };
  useImperativeHandle(actions, () => ({
    accept,
    reject,
    edit: () => canAccept && focusIn(root.current),
    isAnswering: () => inFlight.current,
  }));

  const change = <F extends FormField>(field: F, value: AcceptForm[F]) => {
    setForm((f) => ({ ...f, [field]: value }));
    // What was wrong with it, and with the whole, is judged again when it is sent.
    setProblems((found) => ({ ...found, [field]: undefined, form: undefined }));
  };

  const stale = refused && isStale(refused.error);
  const readAgain = async () => {
    // Asked for, so the choices are dropped: what is read may be about something else.
    setForm(started);
    setRefused(undefined);
    await queryClient.invalidateQueries({ queryKey: incomingKeys.detail(id) });
  };
  const toLink = linkable(s.possibleReports);

  return (
    <PanelFrame title={titleOf(item)} back={backToQueue}>
      <div ref={root}>
        <p className={styles.panelMeta}>
          <strong>{kindLabels[item.kind]}</strong> from {item.connectionName}. Dispatch received the call{' '}
          {when(item.callReceivedUtc)}.{' '}
          {hasPermission(user, Permissions.callRead) && (
            <a href={`/app/calls/${item.callId}`} target="_blank" rel="noopener noreferrer">
              See the call
              <NewTab />
            </a>
          )}
        </p>
        {item.refreshedUtc && item.canAnswer && (
          <p className={styles.note}>Dispatch changed it {when(item.refreshedUtc)}. This is what it says now.</p>
        )}
        {refused && (
          <Refused
            error={refused.error}
            action={refused.action}
            onReadAgain={stale ? () => void readAgain() : undefined}
          />
        )}
        {!refused && item.canAnswer && item.lastRefusal && (
          <StatusMessage kind="warning" title={`Not accepted last time: ${refusalLabels[item.lastRefusal]}`}>
            {item.lastRefusedBy && item.lastRefusedUtc && (
              <p>
                Tried by {item.lastRefusedBy}, {when(item.lastRefusedUtc)}.
              </p>
            )}
          </StatusMessage>
        )}
        {!refused && item.canAnswer && !item.lastRefusal && left && (
          <StatusMessage kind="info" title={left.title}>
            <p>{left.text}</p>
          </StatusMessage>
        )}
        {!item.canAnswer && <Answered suggestion={s} when={when} />}

        {s.report && (
          <p className={styles.reportLine}>
            <a
              className="standaloneLink"
              href={`/app/incidents/${s.report.incidentId}`}
              target="_blank"
              rel="noopener noreferrer"
            >
              Incident {reportName(s.report)}
              <NewTab />
            </a>{' '}
            <StatusBadge status={s.report.status} />
          </p>
        )}
        {!isNew && !s.report && item.canAnswer && (
          <StatusMessage kind="info" title="You cannot read the report this would change">
            <p>Someone who may read and change it has to accept this. You can still reject it.</p>
          </StatusMessage>
        )}

        {canAccept ? (
          <div className={styles.fields}>
            {parts.callNumber && <NumberField s={s} form={form} problem={problems.callNumber} change={change} />}
            {parts.reportedOn && (
              <ReportedOnField
                s={s}
                form={form}
                problem={problems.reportedOn}
                change={change}
                settings={settings}
                when={when}
              />
            )}
            {parts.place && (
              <PlaceField
                s={s}
                form={form}
                problem={problems.place}
                change={change}
                settings={settings}
                pickerId={`${formId}-place`}
              />
            )}
          </div>
        ) : (
          <Proposed s={s} when={when} />
        )}

        {isNew && item.canAnswer && s.possibleReports.length > 0 && (
          <section className={styles.maybe} aria-labelledby={`${formId}-maybe`}>
            <h3 id={`${formId}-maybe`}>A report may cover it already</h3>
            {toLink.length > 0 && canWrite ? (
              <>
                <p className={styles.note}>
                  {toLink.length === 1 ? 'This report has' : 'These reports have'} the call’s number. If one is of this
                  call, link it, and nothing waits any more.
                </p>
                <LinkableReports
                  callNumber={item.callNumber}
                  reports={toLink}
                  isBusy={locked}
                  onLink={(r) =>
                    void run('link', 'Could not link the report', async () => {
                      await linkCall(item.callId, r.incidentId);
                      return { kind: 'linked', title: titleOf(item), report: reportName(r) };
                    })
                  }
                />
              </>
            ) : (
              <ul className={styles.reports}>
                {s.possibleReports.map((r) => (
                  <li key={r.incidentId}>
                    <a href={`/app/incidents/${r.incidentId}`} target="_blank" rel="noopener noreferrer">
                      Incident {reportName(r)}
                      <NewTab />
                    </a>{' '}
                    <StatusBadge status={r.status} />
                  </li>
                ))}
              </ul>
            )}
          </section>
        )}

        {item.canAnswer && (
          <>
            {canAccept ? (
              <p className={styles.summary} id={`${formId}-will`}>
                {isNew
                  ? 'Accepting starts a draft report with these values, linked to the call. The officer writes the rest.'
                  : 'Accepting saves these values to the report, as you.'}{' '}
                It can be undone.
              </p>
            ) : (
              !canWrite && (
                <p className={styles.summary}>
                  Your role may not write reports, so you can reject this but not accept it.
                </p>
              )
            )}
            {problems.form && (
              <p role="alert" tabIndex={-1} data-field="form" className={styles.formProblem}>
                {problems.form}
              </p>
            )}
            <div className={styles.answerBar}>
              <Button isDisabled={locked} onPress={reject}>
                <X aria-hidden="true" />
                Reject… <kbd aria-hidden="true">R</kbd>
              </Button>
              {onSkip && (
                <Button isDisabled={locked} onPress={onSkip}>
                  <SkipForward aria-hidden="true" />
                  Skip <kbd aria-hidden="true">S</kbd>
                </Button>
              )}
              {canAccept && (
                <Button
                  variant="primary"
                  isPending={busy === 'accept'}
                  isDisabled={locked}
                  onPress={accept}
                  aria-describedby={`${formId}-will`}
                >
                  <Check aria-hidden="true" />
                  {onSkip ? 'Accept and next' : 'Accept'} <kbd aria-hidden="true">A</kbd>
                </Button>
              )}
            </div>
          </>
        )}
        {item.status === 'Accepted' &&
          hasPermission(user, isNew ? Permissions.incidentDelete : Permissions.incidentWrite) && (
            <div className={styles.answerBar}>
              <Button isPending={busy === 'undo'} isDisabled={locked} onPress={() => setAsking('undo')}>
                <Undo2 aria-hidden="true" />
                {automatic ? `Undo the ${automaticName}…` : 'Undo the accept…'}
              </Button>
            </div>
          )}
      </div>

      <ConfirmDialog
        isOpen={asking === 'duplicates'}
        title="Start a new report anyway?"
        confirmLabel="Start a new report"
        confirmVariant="primary"
        onCancel={() => setAsking(undefined)}
        onConfirm={() => {
          setAsking(undefined);
          send();
        }}
      >
        <p>
          {s.possibleReports.length === 1 ? 'Incident ' : 'Incidents '}
          {s.possibleReports.map(reportName).join(', ')} may cover this call already. Check before starting another.
        </p>
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={asking === 'undo'}
        title={automatic ? `Undo the ${automaticName}?` : 'Undo the accept?'}
        confirmLabel="Undo it"
        onCancel={() => setAsking(undefined)}
        onConfirm={() => {
          setAsking(undefined);
          void run('undo', 'Could not undo it', async () => {
            await undoSuggestion(id);
            return { kind: 'undone', title: titleOf(item), madeReport: isNew };
          });
        }}
      >
        <p>
          {isNew
            ? 'The draft report it started is deleted, unless something was added to it since.'
            : 'The report gets back what it held before, unless one of those fields was changed since.'}
        </p>
        <p>It does not come back to the queue. What dispatch sends later can still suggest something.</p>
      </ConfirmDialog>
      {asking === 'reject' && (
        <RejectDialog
          title={titleOf(item)}
          reasons={s.rejectionReasons.flatMap((r) => r ?? [])}
          onCancel={() => setAsking(undefined)}
          onReject={(reason) => {
            setAsking(undefined);
            void run('reject', 'Could not reject it', async () => {
              await rejectSuggestion(id, item.revision, reason);
              return { kind: 'rejected', title: titleOf(item) };
            });
          }}
        />
      )}
      <ConfirmDialog
        isOpen={blocker.status === 'blocked'}
        title="Leave this one without saving your choices?"
        confirmLabel="Leave it"
        onCancel={() => blocker.reset?.()}
        onConfirm={() => blocker.proceed?.()}
      >
        It stays in the queue as it was.
      </ConfirmDialog>
    </PanelFrame>
  );
}

const NewTab = () => (
  <>
    <ExternalLink aria-hidden="true" className={styles.inlineIcon} />
    <span className="sr-only"> (opens in a new tab)</span>
  </>
);

/** Someone else, or dispatch, got there first: what is on screen is no longer what waits. */
const isStale = (error: unknown) => error instanceof ApiProblem && error.status === 409 && !error.isLockConflict;

/** The box for a value of the reviewer's own while there is one, else the chosen value, else the first. */
const controlsInOrder = ['input:not([type="radio"])', 'input[type="radio"]:checked', 'input[type="radio"]'];

/** The first control of the field a problem is about, or of the first field there is. */
function focusIn(root: HTMLElement | null, field?: FormField | 'form') {
  requestAnimationFrame(() => {
    const part = root?.querySelector<HTMLElement>(field ? `[data-field="${field}"]` : '[data-field]');
    const control = controlsInOrder.map((c) => part?.querySelector<HTMLElement>(c)).find(Boolean);
    (control ?? part)?.focus();
  });
}

/** A refusal in the server's words, each value's own among them. */
function Refused({
  error,
  action,
  onReadAgain,
}: {
  error: unknown;
  action: string;
  onReadAgain: (() => void) | undefined;
}) {
  const box = useRef<HTMLDivElement>(null);
  useEffect(() => box.current?.focus(), []);
  const lines = error instanceof ApiProblem ? Object.values(error.problem.errors ?? {}).flat() : [];
  return (
    <div ref={box} tabIndex={-1}>
      {lines.length > 0 ? (
        <StatusMessage kind="error" title={action}>
          {lines.map((l) => (
            <p key={l}>{l}</p>
          ))}
        </StatusMessage>
      ) : (
        <ProblemMessage
          error={error}
          action={action}
          actions={onReadAgain && <Button onPress={onReadAgain}>Show it as it is now</Button>}
        />
      )}
    </div>
  );
}

/** What became of one that no longer waits. */
function Answered({
  suggestion: { suggestion: item },
  when,
}: {
  suggestion: Suggestion;
  when: (utc: string) => string;
}) {
  const by = (who: string | null, at: string | null) =>
    who && at ? `By ${who}, ${when(at)}.` : who ? `By ${who}.` : undefined;
  const lines: ReactNode[] = [];
  if (item.answeredBy) lines.push(by(item.answeredBy, item.answeredUtc));
  else if (isAutomatic(item)) {
    const at = item.answeredUtc ? `, ${when(item.answeredUtc)}` : '';
    lines.push(
      item.draftedFor
        ? `The draft was started automatically for ${item.draftedFor}${at}. Nobody accepted it.`
        : `The report was changed automatically${at}. Nobody accepted it.`,
    );
  }
  if (item.rejection) lines.push(`${rejectionLabels[item.rejection]}.`);
  if (item.undoneBy) lines.push(`Undone by ${item.undoneBy}${item.undoneUtc ? `, ${when(item.undoneUtc)}` : ''}.`);
  if (item.status === 'BeingAccepted') lines.push('Someone is accepting it now. Look again in a moment.');
  if (item.status === 'Waiting' || item.status === 'Withdrawn')
    lines.push(
      item.kind === 'NewReport'
        ? 'Dispatch took it back, or a report already covers it.'
        : item.status === 'Withdrawn'
          ? 'Dispatch took it back, the report already says so, or the report was voided.'
          : 'The report it would change was deleted or voided.',
    );
  return (
    <StatusMessage kind="info" title={item.status === 'Waiting' ? statusLabels.Withdrawn : statusLabels[item.status]}>
      {lines.map((line, i) => (
        <p key={i}>{line}</p>
      ))}
      {item.status === 'Accepted' && item.incidentId && (
        <Link
          className="standaloneLink"
          to="/incidents/$incidentId"
          params={{ incidentId: item.incidentId }}
          search={{}}
        >
          Open incident {reportName(item)}
        </Link>
      )}
    </StatusMessage>
  );
}

/** What it proposes, to read only: for who may not accept it, and once it is answered. */
function Proposed({ s, when }: { s: Suggestion; when: (utc: string) => string }) {
  const parts = partsOf(s);
  const received = theirReceived(s);
  const earlierReceived = valueOf(s, fieldNames.received)?.earlier;
  const rows: [string, ReactNode, ReactNode][] = [];
  if (parts.callNumber) rows.push(['Call number', theirNumber(s), valueOf(s, fieldNames.callNumber)?.earlier]);
  if (parts.reportedOn)
    rows.push(['Reported on', received ? when(received) : 'Not sent', earlierReceived && when(earlierReceived)]);
  if (parts.place) rows.push(['Place', theirPlace(s) ?? 'Not sent', theirPlace(s, 'earlier')]);
  return (
    <dl className={styles.proposed}>
      {rows.map(([label, value, earlier]) => (
        <div key={label}>
          <dt>{label}</dt>
          <Dd>
            {value}
            {earlier && <span className={styles.earlier}>Dispatch said before: {earlier}</span>}
          </Dd>
        </div>
      ))}
    </dl>
  );
}

interface FieldProps<F extends FormField> {
  s: Suggestion;
  form: AcceptForm;
  problem: string | undefined;
  change: (field: F, value: AcceptForm[F]) => void;
}

interface Option {
  value: string;
  /** Whose value it is. */
  from: string;
  text: ReactNode;
  note?: ReactNode;
}

/** One field: each value there is to save as a choice, the chosen one marked, so what is compared is what is chosen. */
function Choice({
  field,
  label,
  options,
  value,
  onChange,
  problem,
  children,
}: {
  field: FormField;
  label: string;
  options: Option[];
  value: string;
  onChange: (value: string) => void;
  problem: string | undefined;
  /** The box for a value of the reviewer's own, while that is chosen. */
  children?: ReactNode;
}) {
  const problemId = useId();
  return (
    <div data-field={field} className={styles.field}>
      <RadioGroup
        value={value}
        onChange={onChange}
        isInvalid={problem !== undefined}
        aria-describedby={problem ? problemId : undefined}
      >
        <Label className={styles.fieldLabel}>{label}</Label>
        <div className={styles.choices}>
          {options.map((o) => (
            <Radio key={o.value} value={o.value} className={styles.choice}>
              <span className={styles.radioDot} aria-hidden="true" />
              <span className={styles.choiceText}>
                <span className={styles.from}>{o.from}</span>
                <span className={styles.value}>{o.text}</span>
                {o.note && <span className={styles.earlier}>{o.note}</span>}
              </span>
            </Radio>
          ))}
        </div>
      </RadioGroup>
      {children}
      {problem && (
        <p id={problemId} role="alert" className={styles.fieldProblem}>
          {problem}
        </p>
      )}
    </div>
  );
}

const Blank = () => <span className={styles.blank}>Nothing</span>;

function NumberField({ s, form, problem, change }: FieldProps<'callNumber'>) {
  const isNew = s.suggestion.kind === 'NewReport';
  const { whose, own } = form.callNumber;
  const ours = s.report?.callNumber;
  const earlier = valueOf(s, fieldNames.callNumber)?.earlier;
  return (
    <Choice
      field="callNumber"
      label="Call number"
      value={whose}
      onChange={(v) => change('callNumber', { ...form.callNumber, whose: v as Whose })}
      problem={problem}
      options={[
        {
          value: 'theirs',
          from: 'From dispatch',
          text: theirNumber(s),
          note: !isNew && earlier && `Dispatch said before: ${earlier}`,
        },
        // A report with no number cannot keep "none": an accept takes a number, and rejecting leaves it as it is.
        ...(ours ? [{ value: 'ours', from: 'In the report now', text: ours }] : []),
        { value: 'own', from: 'Another number', text: null },
      ]}
    >
      {whose === 'own' && (
        <TextField
          label="Call number to save"
          value={own}
          onChange={(v) => change('callNumber', { whose, own: v })}
          maxLength={30}
          mono
          className={styles.ownBox}
        />
      )}
    </Choice>
  );
}

function ReportedOnField({
  s,
  form,
  problem,
  change,
  settings,
  when,
}: FieldProps<'reportedOn'> & { settings: AgencySettings; when: (utc: string) => string }) {
  const { whose, own, ownTwice } = form.reportedOn;
  const theirs = theirReceived(s);
  const ours = s.report?.reportedOnUtc;
  const earlier = valueOf(s, fieldNames.received)?.earlier;
  const asks =
    ownTwice !== undefined ||
    (settings.ambiguousLocalTime === 'Ask' && resolveLocal(own, settings.timeZoneId)?.kind === 'ambiguous');
  return (
    <Choice
      field="reportedOn"
      label="Reported on"
      value={whose}
      onChange={(v) => change('reportedOn', { ...form.reportedOn, whose: v as Whose })}
      problem={problem}
      options={[
        {
          value: 'theirs',
          from: 'When dispatch received it',
          text: theirs ? when(theirs) : <Blank />,
          note: earlier && s.report ? `Dispatch said before: ${when(earlier)}` : undefined,
        },
        ...(ours ? [{ value: 'ours', from: 'In the report now', text: when(ours) }] : []),
        { value: 'own', from: 'Another time', text: null },
      ]}
    >
      {whose === 'own' && (
        <div className={styles.ownBox}>
          <DateTimeField
            label="Reported on to save"
            value={own}
            onChange={(v) => change('reportedOn', { whose, own: v, ownTwice: undefined })}
            timeZone={settings.timeZoneId}
          />
          {asks && (
            <SelectField
              label="That time happens twice (the clocks went back). Which one?"
              options={occurredOnChoices}
              selectedKey={ownTwice ?? ''}
              onSelectionChange={(k) =>
                change('reportedOn', { whose, own, ownTwice: (k || undefined) as typeof ownTwice })
              }
            />
          )}
        </div>
      )}
    </Choice>
  );
}

function PlaceField({
  s,
  form,
  problem,
  change,
  settings,
  pickerId,
}: FieldProps<'place'> & { settings: AgencySettings; pickerId: string }) {
  const user = useCurrentUser();
  const { place } = form;
  const theirs = theirPlace(s);
  const earlier = theirPlace(s, 'earlier');
  const isNew = s.suggestion.kind === 'NewReport';
  const canRead = hasPermission(user, Permissions.locationRead);
  const suggested = s.possiblePlaces.filter((p) => p.locationId !== s.report?.locationId);
  const value = place.kind === 'suggested' ? place.locationId : place.kind;
  return (
    <Choice
      field="place"
      label="Place"
      value={value === 'unset' ? '' : value}
      onChange={(v) =>
        change(
          'place',
          v === 'keep'
            ? { kind: 'keep' }
            : v === 'other'
              ? { kind: 'other', locationId: null }
              : { kind: 'suggested', locationId: v },
        )
      }
      problem={problem}
      options={[
        ...suggested.map((p) => ({
          value: p.locationId,
          from: 'In your locations, at that address',
          text: p.address,
          note: [p.commonPlaceName, `ID ${p.recordNumber}`].filter(Boolean).join(', '),
        })),
        isNew
          ? { value: 'keep', from: 'No place yet', text: null, note: 'The officer adds it to the report.' }
          : { value: 'keep', from: 'Keep what the report has', text: s.report?.address || <Blank /> },
        ...(canRead ? [{ value: 'other', from: 'Another place', text: null }] : []),
      ]}
    >
      {place.kind === 'other' && (
        <div className={styles.ownBox}>
          <LocationPicker
            id={pickerId}
            label="Place to save"
            value={place.locationId}
            initialText={place.locationId ? undefined : (valueOf(s, fieldNames.address)?.value ?? undefined)}
            onChange={(locationId) => change('place', { kind: 'other', locationId })}
            canRead={canRead}
            canCreate={hasPermission(user, Permissions.locationWrite)}
            canReadPicklists={hasPermission(user, Permissions.picklistRead)}
            agencyState={settings.state}
          />
        </div>
      )}
      <p className={styles.theirPlace}>
        <span className={styles.from}>Dispatch says</span> {theirs ?? <Blank />}
        {!isNew && earlier && <span className={styles.earlier}>It said before: {earlier}</span>}
      </p>
    </Choice>
  );
}

/** Why it is rejected, from the server's own short list. */
function RejectDialog({
  title,
  reasons,
  onCancel,
  onReject,
}: {
  title: string;
  reasons: Rejection[];
  onCancel: () => void;
  onReject: (reason: Rejection) => void;
}) {
  const [reason, setReason] = useState<Rejection>();
  const [missing, setMissing] = useState(false);
  const problemId = useId();
  const box = useRef<HTMLFormElement>(null);
  useEffect(() => focusWhenPresent(() => box.current?.querySelector('input')), []);
  return (
    <FormDialog isOpen title={`Reject ${title}?`} onCancel={onCancel}>
      <form
        ref={box}
        onSubmit={(e) => {
          e.preventDefault();
          if (reason) onReject(reason);
          else setMissing(true);
        }}
        className={styles.dialogForm}
      >
        <RadioGroup
          value={reason ?? ''}
          onChange={(v) => {
            setReason(v as Rejection);
            setMissing(false);
          }}
          isInvalid={missing}
          aria-describedby={missing ? problemId : undefined}
        >
          <Label className={styles.fieldLabel}>Why?</Label>
          <div className={styles.reasons}>
            {reasons.map((r) => (
              <Radio key={r} value={r} className={styles.choice}>
                <span className={styles.radioDot} aria-hidden="true" />
                <span>{rejectionLabels[r]}</span>
              </Radio>
            ))}
          </div>
        </RadioGroup>
        {missing && (
          <p id={problemId} role="alert" className={styles.fieldProblem}>
            Choose why.
          </p>
        )}
        <p className={styles.note}>Your reports stay as they are. A rejection cannot be undone.</p>
        <div className={styles.dialogActions}>
          <Button onPress={onCancel}>Cancel</Button>
          <Button type="submit" variant="primary">
            Reject it
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}

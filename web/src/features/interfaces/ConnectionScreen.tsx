// One connection's page (roadmap 1G.0 PR 6; GET /api/v1/interfaces/connections/{id}), the home of everything about it: its
// status and which way data goes, the on and off switch (here and nowhere else), its traffic in counts, its set-up as
// steps with the state of each, its agreement, and its history. While it is in set-up or test the page says so above its
// heading. Each change sends the version on screen; a refusal is shown in the server's words and the page is read again.
// Its fields, its codes, the sample test (PR 7) and a test file (PR 8) are pages of their own, opened from the steps; a live
// connection that takes files links to the import screen. The keys its system calls in with (PR 11) have a page too, and a live
// key that is about to end is told here. One we call has a section for that (PR 13), and its signing secret's end is told the same way.
// Whether what it brings is accepted without a person (D17) is set by kind in a section of its own, off by default.
// The rule that says what is sent (PR 14) is a page too. Its messages, and their counts by day (PR 9), open from the counts.
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { CheckCircle2, CircleArrowRight, CircleDashed, Pause, Power } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { isProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { focusAfterDialog } from '../../components/focusAfterDialog';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { OtherAgencyHint } from '../../layout/NotFoundScreen';
import { formatInstant, toLocalInput, utcInstant } from '../../time/zonedTime';
import { formatDate, todayIn } from '../admin/dates';
import { AcceptingSection, type AcceptanceSend } from './AcceptingSection';
import { AgreementDialog } from './AgreementDialog';
import { agreementLabels, hasAgreement } from './agreementForm';
import {
  acceptanceChanged,
  acceptanceQuery,
  activityQuery,
  changeStatus,
  connectionChanged,
  connectionQuery,
  historyQuery,
  interfaceKeys,
  mappingsQuery,
  renameConnection,
  type Connection,
  type ConnectionActivity,
  type ConnectionChange,
  type ConnectionStatus,
  type StatusChange,
} from './api';
import { connectionKeysQuery } from './connectionKeys';
import { ConnectionNameDialog } from './ConnectionNameDialog';
import { ConnectionStatusMark, DirectionLine, TestModeBanner } from './InterfaceParts';
import {
  callForService,
  destinationLabels,
  inTestMode,
  hasEnded,
  otherSystem,
  reviewIsComing,
  takesFiles,
} from './labels';
import { callsLeftOut } from './messages';
import { rulesQuery, sendsByRule } from './rules';
import { sendingQuery, signs } from './sending';
import { SendingSection } from './SendingSection';
import { setUpSteps, type StepKey } from './steps';
import styles from './interfaces.module.css';
import { Dd } from '../../components/Value';

type AgencyTimes = { timeZoneId: string; timeDisplayFormat: string };

export function ConnectionScreen({ connectionId }: { connectionId: string }) {
  const connection = useQuery(connectionQuery(connectionId));
  const { data: settings, error: settingsError } = useAgencySettings();

  if (connection.data && settings) return <Overview connection={connection.data} settings={settings} />;
  if (isProblem(connection.error, ProblemCodes.notFound)) return <ConnectionNotFound />;
  if (connection.error) return <ProblemMessage error={connection.error} action="Could not load the connection" />;
  if (settingsError) return <ProblemMessage error={settingsError} action="Could not load your agency's settings" />;
  return <p role="status">Loading the connection…</p>;
}

export function ConnectionNotFound() {
  useEffect(() => {
    document.title = 'Connection not found — Authority Records';
  }, []);
  return (
    <>
      <PageHeader
        eyebrow="Interfaces"
        title="Connection not found"
        meta="Your agency has no connection at this address"
      />
      <OtherAgencyHint />
      <Link className="standaloneLink" to="/admin/interfaces" search={{}}>
        Back to Interfaces
      </Link>
    </>
  );
}

const doneNotices: Record<StatusChange, (name: string) => string> = {
  'start-testing': (name) => `${name} is in test. Its messages add nothing to your records.`,
  activate: (name) => `${name} is on.`,
  pause: (name) => `${name} is paused.`,
  retire: (name) => `${name} is retired.`,
};

const refusals: Record<StatusChange, string> = {
  'start-testing': 'Could not start testing',
  activate: 'Could not turn it on',
  pause: 'Could not pause it',
  retire: 'Could not retire it',
};

function Overview({ connection, settings }: { connection: Connection; settings: AgencyTimes }) {
  const user = useCurrentUser();
  const canConfigure = hasPermission(user, Permissions.interfaceConfigure);
  const canActivate = hasPermission(user, Permissions.interfaceActivate);
  const queryClient = useQueryClient();
  const activity = useQuery(activityQuery);
  const mapped = connection.connector?.mapped === true;
  const mappings = useQuery({ ...mappingsQuery(connection.id), enabled: mapped });
  const takesKeys = connection.connector?.takesKeys === true;
  const keys = useQuery({ ...connectionKeysQuery(connection.id), enabled: takesKeys });
  const sending = useQuery({
    ...sendingQuery(connection.id),
    enabled: signs(connection) && connection.status !== 'Retired',
  });
  const rules = useQuery({
    ...rulesQuery(connection.id),
    enabled: sendsByRule(connection) && connection.status !== 'Retired',
  });
  // What it accepts without a person (PR 22): the question before it is turned on says so.
  const acceptance = useQuery({ ...acceptanceQuery(connection.id), enabled: connection.status !== 'Retired' });
  // Undefined until it is read: the question then says that, never that nothing is accepted.
  const accepted = acceptance.data?.stopped
    ? []
    : acceptance.data?.kinds.filter((k) => k.position === 'On').map((k) => k.name.toLowerCase());
  // A question and the name box keep the version they were opened on: coming back to the window reads the connection again,
  // and a change made meanwhile must be refused, never confirmed or overwritten unseen.
  const [asking, setAsking] = useState<{ to: Exclude<StatusChange, 'start-testing'>; version: number }>();
  const [editing, setEditing] = useState<{ what: 'name' | 'agreement'; version: number }>();
  const [busy, setBusy] = useState<StatusChange | 'accepting'>();
  const [notice, setNotice] = useState<string>();
  const [problem, setProblem] = useState<{ error: unknown; action: string }>();

  useEffect(() => {
    document.title = `${connection.name} — Authority Records`;
  }, [connection.name]);

  // What became of a change takes the focus: the button that asked for it is often gone with the status it changed.
  const outcomeRef = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (notice || problem) focusAfterDialog(() => outcomeRef.current);
  }, [notice, problem]);

  const { status } = connection;
  const retired = status === 'Retired';
  const other = otherSystem(connection);
  const traffic = activity.data?.find((a) => a.connectionId === connection.id);
  const keyEndsUtc = traffic?.keyEndsUtc;
  const secretEndsUtc = traffic?.secretEndsUtc;
  const dateOf = (utc: string) => toLocalInput(utcInstant(utc), settings.timeZoneId).slice(0, 10);
  const readAgain = () => void queryClient.invalidateQueries({ queryKey: interfaceKeys.detail(connection.id) });

  const start = (what: () => void) => {
    setNotice(undefined);
    setProblem(undefined);
    what();
  };

  const ask = (to: Exclude<StatusChange, 'start-testing'>) =>
    start(() => setAsking({ to, version: connection.version }));
  const edit = (what: 'name' | 'agreement') => start(() => setEditing({ what, version: connection.version }));

  const run = async (
    what: NonNullable<typeof busy>,
    send: () => Promise<Connection>,
    done: string,
    refused: string,
  ) => {
    if (busy) return;
    setBusy(what);
    setNotice(undefined);
    setProblem(undefined);
    try {
      await connectionChanged(queryClient, await send());
      setNotice(done);
    } catch (error) {
      setProblem({ error, action: refused });
      readAgain();
    } finally {
      setBusy(undefined);
    }
  };

  const change = async (to: StatusChange, version: number) => {
    setAsking(undefined);
    await run(to, () => changeStatus(connection.id, to, version), doneNotices[to](connection.name), refusals[to]);
  };

  // A change of what it accepts automatically: the rules as answered, and the connection (its history, its version) read again.
  const accept = async (send: AcceptanceSend, refused: string) => {
    if (busy) return;
    setBusy('accepting');
    setNotice(undefined);
    setProblem(undefined);
    try {
      const answer = await send();
      await acceptanceChanged(queryClient, answer.acceptance);
      setNotice(answer.notice);
    } catch (error) {
      setProblem({ error, action: refused });
      void queryClient.invalidateQueries({ queryKey: interfaceKeys.acceptance(connection.id) });
      readAgain();
    } finally {
      setBusy(undefined);
    }
  };

  const saved = async (next: Connection, message: string) => {
    await connectionChanged(queryClient, next);
    setEditing(undefined);
    setNotice(message);
  };

  const canTurnOn = canActivate && (status === 'Test' || status === 'Paused') && connection.beforeLive.length === 0;
  const coming =
    !retired && !connection.agreementReviewIsDue && reviewIsComing(connection.agreement, todayIn(settings.timeZoneId));

  return (
    <>
      {inTestMode(status) && <TestModeBanner />}
      <nav aria-label="Breadcrumb" className={styles.breadcrumb}>
        <Link to="/admin/interfaces" search={{}}>
          Interfaces
        </Link>
      </nav>
      <PageHeader
        eyebrow="Interface connection"
        title={connection.name}
        meta={
          <div className={styles.strip}>
            <ConnectionStatusMark status={status} />
            <DirectionLine direction={connection.connector?.direction ?? 'Unspecified'} otherSystem={other} />
          </div>
        }
        actions={
          <>
            {canConfigure && !retired && <Button onPress={() => edit('name')}>Rename</Button>}
            {canActivate && !retired && (
              <Button isDisabled={busy !== undefined} onPress={() => ask('retire')}>
                Retire
              </Button>
            )}
            {canActivate && status === 'Live' && (
              <Button isPending={busy === 'pause'} onPress={() => ask('pause')}>
                <Pause aria-hidden="true" />
                Pause
              </Button>
            )}
            {canTurnOn && (
              <Button variant="primary" isPending={busy === 'activate'} onPress={() => ask('activate')}>
                <Power aria-hidden="true" />
                Turn on
              </Button>
            )}
            {status === 'Live' && takesFiles(connection) && hasPermission(user, Permissions.interfaceReview) && (
              <Link className={styles.secondaryLink} to="/calls/import" search={{}}>
                Import a file
              </Link>
            )}
          </>
        }
      />
      {(notice || problem) && (
        <div ref={outcomeRef} tabIndex={-1}>
          {notice && <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)} />}
          {problem && (
            <ProblemMessage error={problem.error} action={problem.action} onDismiss={() => setProblem(undefined)} />
          )}
        </div>
      )}
      {!connection.connectorAvailable && !retired && (
        <StatusMessage kind="warning" title="Its connector is not available to your agency">
          <p>
            It is not in this release, or it belongs to another state. The connection cannot be tested or turned on.
          </p>
        </StatusMessage>
      )}
      {connection.agreementReviewIsDue && (
        <StatusMessage
          kind="warning"
          title={`The agreement was due for review on ${formatDate(connection.agreement.reviewDue)}`}
        >
          <p>Review it with the other party, then record the new review date. A connection that is on keeps running.</p>
        </StatusMessage>
      )}
      {coming && (
        <StatusMessage
          kind="info"
          title={`The agreement is due for review by ${formatDate(connection.agreement.reviewDue)}`}
        />
      )}
      {keyEndsUtc && (
        <StatusMessage
          kind="warning"
          title={`${hasEnded(keyEndsUtc) ? 'Its live key stopped' : 'Its live key stops'} on ${formatDate(dateOf(keyEndsUtc))}`}
        >
          <p>
            {hasEnded(keyEndsUtc) ? 'Nothing' : 'From then on nothing'} {other} sends is let in. Make a new key and give
            it to them.{' '}
            <Link to="/admin/interfaces/connections/$connectionId/keys" params={{ connectionId: connection.id }}>
              See its keys
            </Link>
          </p>
        </StatusMessage>
      )}
      {secretEndsUtc && (
        <StatusMessage
          kind="warning"
          title={`Its signing secret ${hasEnded(secretEndsUtc) ? 'expired' : 'expires'} on ${formatDate(dateOf(secretEndsUtc))}`}
        >
          <p>
            {hasEnded(secretEndsUtc) ? 'Nothing' : 'From then on nothing'} is sent to {other}. Ask them for a new one
            and store it below.
          </p>
        </StatusMessage>
      )}
      {status === 'Paused' && connection.beforeLive.length > 0 && (
        <StatusMessage kind="info" title={`Before it can be turned on again: ${connection.beforeLive.join('; ')}`} />
      )}
      {connection.secondPersonRequired && (inTestMode(status) || status === 'Paused') && (
        <p className={styles.note}>
          Your agency requires a second person to turn a connection on: not the one who last changed it.
        </p>
      )}

      {activity.error ? (
        <ProblemMessage error={activity.error} action="Could not count its messages" />
      ) : (
        <Traffic traffic={traffic} connectionId={connection.id} status={status} settings={settings} />
      )}

      {!retired && (
        <SetUp
          steps={setUpSteps(connection, mappings.data, traffic, keys.data, sending.data, rules.data, dateOf)}
          problems={[
            { error: mappings.error, action: 'Could not load the field matching' },
            { error: keys.error, action: 'Could not load its keys' },
            { error: rules.error, action: 'Could not load the rule for what is sent' },
          ]}
          canChangeKeys={hasPermission(user, Permissions.interfaceKeys)}
          matching={{
            connectionId: connection.id,
            canChange: canConfigure && connection.connectorAvailable,
            canTest:
              canConfigure &&
              hasPermission(user, Permissions.interfaceContent) &&
              mappings.data?.some((v) => v.status === 'Draft') === true,
          }}
          testAction={
            canConfigure &&
            status === 'Setup' &&
            connection.connectorAvailable &&
            connection.outstandingSteps.length === 0 ? (
              <Button
                isPending={busy === 'start-testing'}
                onPress={() => void change('start-testing', connection.version)}
              >
                Start testing
              </Button>
            ) : canConfigure && status === 'Test' && takesFiles(connection) ? (
              <div className={styles.actions}>
                <Link
                  className={styles.secondaryLink}
                  to="/admin/interfaces/connections/$connectionId/test-file"
                  params={{ connectionId: connection.id }}
                  search={{}}
                >
                  Test with a file
                </Link>
              </div>
            ) : undefined
          }
        />
      )}

      {/* It shows nothing for a connection that brings in nothing to accept. */}
      {!retired && (
        <AcceptingSection
          connection={connection}
          isBusy={busy !== undefined}
          when={(utc) => formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat)}
          onChange={(send, refused) => void accept(send, refused)}
        />
      )}

      {!retired && signs(connection) && <SendingSection connection={connection} dateOf={dateOf} />}

      {retired && mapped && connection.connector?.messageTypes.some((t) => t.key === callForService) && (
        <p className={styles.note}>
          Who sees the calls it brought still follows the answers to its codes.{' '}
          <Link to="/admin/interfaces/connections/$connectionId/codes" params={{ connectionId: connection.id }}>
            Match codes
          </Link>
        </p>
      )}

      <AgreementSection
        connection={connection}
        onEdit={canConfigure && !retired ? () => edit('agreement') : undefined}
      />
      <History connectionId={connection.id} settings={settings} />

      <StatusQuestion
        asking={asking?.to}
        connection={connection}
        other={other}
        accepted={accepted}
        onCancel={() => setAsking(undefined)}
        onConfirm={(to) => asking && void change(to, asking.version)}
      />
      {editing?.what === 'name' && (
        <ConnectionNameDialog
          title="Rename the connection"
          initialName={connection.name}
          submitLabel="Rename"
          action="Could not rename the connection"
          onCancel={() => setEditing(undefined)}
          onSubmit={async (name) => {
            try {
              const next = await renameConnection(connection.id, name, editing.version);
              await saved(next, `The connection is now called ${next.name}.`);
            } catch (e) {
              readAgain();
              throw e;
            }
          }}
        />
      )}
      {editing?.what === 'agreement' && (
        <AgreementDialog
          connection={connection}
          onCancel={() => setEditing(undefined)}
          onRefused={readAgain}
          onSaved={(next) => saved(next, 'The agreement is recorded.')}
        />
      )}
    </>
  );
}

/** The question before each change of the switch: what will happen, to what, and how to undo it. */
function StatusQuestion({
  asking,
  connection,
  other,
  accepted,
  onCancel,
  onConfirm,
}: {
  asking: Exclude<StatusChange, 'start-testing'> | undefined;
  connection: Connection;
  other: string;
  /** The kinds of incoming data it is set to accept automatically, by name; none while that is stopped. */
  accepted: string[] | undefined;
  onCancel: () => void;
  onConfirm: (to: StatusChange) => void;
}) {
  const direction = connection.connector?.direction;
  const practice = connection.connector?.systemKind === 'TestBench';
  const questions: Record<
    NonNullable<typeof asking>,
    { title: string; confirm: string; cancel: string; body: ReactNode }
  > = {
    activate: {
      title: `Turn on ${connection.name}?`,
      confirm: 'Turn on',
      cancel: 'Leave it off',
      body: (
        <>
          {practice && <p>It reaches no other system: its messages stay inside this server and change no record.</p>}
          {!practice && direction !== 'Outbound' && (
            <p>
              What arrives from {other} is then real, not a test.{' '}
              {connection.connector?.systemKind === 'Jail'
                ? 'It is shown on the arrest beside the jail’s name, and changes nothing in the report.'
                : accepted === undefined
                  ? 'What it accepts automatically has not loaded. Check Incoming data on this page before you turn it on.'
                  : accepted.length > 0
                    ? `It is set to accept these automatically, with no one checking first: ${accepted.join('; ')}. Anything else waits for a person.`
                    : 'Nothing it brings changes a report until a person accepts it.'}
            </p>
          )}
          {!practice && direction !== 'Inbound' && <p>What is sent to {other} is then real, not a test.</p>}
          <p>You can pause it at any time.</p>
        </>
      ),
    },
    pause: {
      title: `Pause ${connection.name}?`,
      confirm: 'Pause',
      cancel: 'Keep it on',
      body: (
        <p>
          Nothing new is taken in or sent while it is paused. Messages already received wait, and go on when you turn it
          on again.
        </p>
      ),
    },
    retire: {
      title: `Retire ${connection.name} for good?`,
      confirm: 'Retire',
      cancel: 'Keep it',
      body: (
        <p>
          It cannot be turned on, changed or used again; to connect to {other} later, set up a new connection. Messages
          still waiting are not applied. What it already brought in stays, and so does its history.
        </p>
      ),
    },
  };
  const q = asking && questions[asking];
  return (
    <ConfirmDialog
      isOpen={q !== undefined}
      title={q?.title ?? ''}
      confirmLabel={q?.confirm ?? ''}
      cancelLabel={q?.cancel ?? 'Cancel'}
      confirmVariant={asking === 'retire' ? 'danger' : 'primary'}
      onCancel={onCancel}
      onConfirm={() => asking && onConfirm(asking)}
    >
      {q?.body}
    </ConfirmDialog>
  );
}

/** What becomes of the messages waiting, and of those held or failed: a retired connection's are never applied. */
const waitingNotes: Record<ConnectionStatus, string> = {
  Setup: 'go on once it is testing',
  Test: 'go on by themselves',
  Live: 'go on by themselves',
  Paused: 'go on once it is turned on',
  Retired: 'will not be applied',
};

function Traffic({
  traffic,
  connectionId,
  status,
  settings,
}: {
  traffic: ConnectionActivity | undefined;
  connectionId: string;
  status: ConnectionStatus;
  settings: AgencyTimes;
}) {
  if (!traffic) return <p role="status">Counting its messages…</p>;
  const last = traffic.lastMessageUtc
    ? formatInstant(utcInstant(traffic.lastMessageUtc), settings.timeZoneId, settings.timeDisplayFormat)
    : 'None';
  const stoppedNote = status === 'Retired' ? 'will not be applied' : 'need a person';
  const tiles: [label: string, value: string, note: string][] = [
    ['Last message', last, `in the last ${traffic.days} days`],
    ['Today', traffic.today.toLocaleString('en-US'), 'since midnight'],
    ['Waiting', traffic.waiting.toLocaleString('en-US'), waitingNotes[status]],
    ['Held', traffic.held.toLocaleString('en-US'), stoppedNote],
    ['Failed', traffic.failed.toLocaleString('en-US'), stoppedNote],
  ];
  return (
    <section aria-labelledby="traffic-title" className={styles.section}>
      <h2 id="traffic-title">{traffic.testMode ? 'Test messages' : 'Messages'}</h2>
      <dl className={styles.tiles}>
        {tiles.map(([label, value, note]) => (
          <div key={label} className={styles.tile}>
            <dt>{label}</dt>
            <Dd>
              <span className={label === 'Last message' ? styles.when : styles.figure}>{value}</span>
              <span className={styles.tileNote}>{note}</span>
            </Dd>
          </div>
        ))}
      </dl>
      {traffic.recordCallsLeftOut && <p className={styles.note}>{callsLeftOut}</p>}
      <div className={styles.actions}>
        <Link className={styles.secondaryLink} to="/admin/interfaces/messages" search={{ connection: connectionId }}>
          See its messages
        </Link>
        <Link
          className={styles.secondaryLink}
          to="/admin/interfaces/connections/$connectionId/traffic"
          params={{ connectionId }}
          search={{}}
        >
          Messages by day
        </Link>
      </div>
    </section>
  );
}

function SetUp({
  steps,
  problems,
  canChangeKeys,
  matching,
  testAction,
}: {
  steps: ReturnType<typeof setUpSteps>;
  problems: { error: unknown; action: string }[];
  canChangeKeys: boolean;
  /** What the matching steps and the rule's link to: worded as a change, or only to see it. */
  matching: { connectionId: string; canChange: boolean; canTest: boolean };
  testAction: ReactNode;
}) {
  // A step nothing is known of yet is neither next nor passed over, and the count waits for it.
  const first = steps.find((s) => !s.isDone && !s.isOptional);
  const next = first?.isUnknown ? undefined : first?.key;
  const isKnown = steps.every((s) => !s.isUnknown);
  const params = { connectionId: matching.connectionId };
  const links: Partial<Record<StepKey, ReactNode>> = {
    fields: (
      <>
        <Link className={styles.secondaryLink} to="/admin/interfaces/connections/$connectionId/fields" params={params}>
          {matching.canChange ? 'Match fields' : 'See the fields'}
        </Link>
        {matching.canTest && (
          <Link
            className={styles.secondaryLink}
            to="/admin/interfaces/connections/$connectionId/sample"
            params={params}
          >
            Test with the sample
          </Link>
        )}
      </>
    ),
    codes: (
      <Link className={styles.secondaryLink} to="/admin/interfaces/connections/$connectionId/codes" params={params}>
        {matching.canChange ? 'Match codes' : 'See the codes'}
      </Link>
    ),
    key: (
      <Link className={styles.secondaryLink} to="/admin/interfaces/connections/$connectionId/keys" params={params}>
        {canChangeKeys ? 'Manage its keys' : 'See its keys'}
      </Link>
    ),
    rules: (
      <Link className={styles.secondaryLink} to="/admin/interfaces/connections/$connectionId/rules" params={params}>
        {matching.canChange ? 'Choose what is sent' : 'See what is sent'}
      </Link>
    ),
  };
  return (
    <section aria-labelledby="setup-title" className={styles.section}>
      <h2 id="setup-title">Set-up</h2>
      {isKnown && (
        <p className={styles.note}>
          {steps.filter((s) => s.isDone).length} of {steps.filter((s) => s.isDone || !s.isOptional).length} steps done
        </p>
      )}
      {problems
        .filter((p) => p.error)
        .map((p) => (
          <ProblemMessage key={p.action} error={p.error} action={p.action} />
        ))}
      <ol className={styles.steps}>
        {steps.map((s, i) => {
          const Icon = s.isDone ? CheckCircle2 : s.key === next ? CircleArrowRight : CircleDashed;
          return (
            <li key={s.key} className={`${styles.step} ${s.key === next ? styles.nextStep : ''}`}>
              <Icon aria-hidden="true" className={s.isDone ? styles.stepDone : undefined} />
              <div className={styles.stepBody}>
                <h3>
                  {i + 1}. {s.title}
                </h3>
                {s.details.map((d) => (
                  <p key={d}>{d}</p>
                ))}
                {links[s.key] && <div className={styles.actions}>{links[s.key]}</div>}
                {s.key === 'test' && testAction}
              </div>
              <span className={styles.stepState}>
                {s.isUnknown
                  ? 'Not known yet'
                  : s.isDone
                    ? 'Done'
                    : s.isOptional
                      ? 'Optional'
                      : s.key === next
                        ? 'Next'
                        : 'To do'}
              </span>
            </li>
          );
        })}
      </ol>
    </section>
  );
}

function AgreementSection({ connection, onEdit }: { connection: Connection; onEdit: (() => void) | undefined }) {
  const { agreement: a, connector, agreementMissing } = connection;
  const recorded = hasAgreement(a);
  return (
    <section aria-labelledby="agreement-title" className={styles.section}>
      <h2 id="agreement-title">Agreement</h2>
      {connector && !connector.needsAgreement && !recorded && (
        <p className={styles.note}>
          This connector can be turned on without an agreement. If your agency signed one, you can record it here.
        </p>
      )}
      {agreementMissing.length > 0 && (
        <p className={styles.note}>Needed before it can be turned on: {agreementMissing.join(', ')}.</p>
      )}
      {recorded && (
        <dl className={styles.facts}>
          <dt>{agreementLabels.otherParty}</dt>
          <Dd>{[a.otherParty ?? 'Not recorded', a.otherPartyOri].filter(Boolean).join(', ORI ')}</Dd>
          <dt>{agreementLabels.destinationKind}</dt>
          <Dd>
            {destinationLabels[a.destinationKind]}
            {a.kindConfirmedBy && `, confirmed by ${a.kindConfirmedBy}`}
          </Dd>
          <dt>{agreementLabels.signedOn}</dt>
          <Dd>{formatDate(a.signedOn) || 'Not recorded'}</Dd>
          <dt>{agreementLabels.reviewDue}</dt>
          <Dd>{formatDate(a.reviewDue) || 'Not recorded'}</Dd>
          {a.vendorCloud && (
            <>
              <dt>Vendor’s hosted service</dt>
              <Dd>
                Security Addendum {a.securityAddendumSigned ? 'signed' : 'not signed'};{' '}
                {a.noOtherUseOfData ? 'no other use of the data' : 'other use of the data not ruled out'}
              </Dd>
            </>
          )}
        </dl>
      )}
      {onEdit && (
        <div className={styles.actions}>
          <Button onPress={onEdit}>{recorded ? 'Change the agreement' : 'Record an agreement'}</Button>
        </div>
      )}
    </section>
  );
}

function History({ connectionId, settings }: { connectionId: string; settings: AgencyTimes }) {
  const history = useQuery(historyQuery(connectionId));
  const columns: DataColumn<ConnectionChange>[] = [
    { id: 'what', header: 'Change', cell: (h) => h.summary, isRowHeader: true, phone: 'title', wraps: true, width: 16 },
    { id: 'who', header: 'By', cell: (h) => h.changedBy, width: 10 },
    {
      id: 'when',
      header: 'When',
      cell: (h) => formatInstant(utcInstant(h.changedAtUtc), settings.timeZoneId, settings.timeDisplayFormat),
      width: 11.5,
    },
  ];
  return (
    <section aria-labelledby="history-title" className={styles.section}>
      <h2 id="history-title">History</h2>
      {history.error ? (
        <ProblemMessage error={history.error} action="Could not load its history" />
      ) : (
        <DataTable
          label="Changes to this connection, newest first"
          columns={columns}
          rows={history.data ?? []}
          rowKey={(h) => `${h.changedAtUtc} ${h.kind} ${h.summary}`}
          isLoading={!history.data}
          empty="No change yet."
        />
      )}
    </section>
  );
}

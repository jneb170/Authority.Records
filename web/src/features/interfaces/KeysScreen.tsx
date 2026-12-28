// The keys a connection's system calls in with (roadmap 1G.0 PR 11, D25, D28; /api/v1/interfaces/connections/{id}/keys):
// which there are and what each is good for, a new one, and the change of one. A key is shown once, on this page, to the
// person who made it: it is in no cache, no address and no storage, and is gone with Done or with the page. Below the keys is what
// the other system's engineers need besides one: the addresses. Reading takes interface.read, the rest interface.keys.
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useAgencySettings } from '../../api/agency';
import { isProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { TextField } from '../../components/fields';
import { focusAfterDialog, focusWhenPresent } from '../../components/focusAfterDialog';
import { FormDialog } from '../../components/FormDialog';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useReportUnsaved } from '../../components/useUnsavedGuard';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { connectionQuery, type Connection } from './api';
import {
  connectionKeysQuery,
  currentKey,
  keyModeLabels,
  keyName,
  keysChanged,
  makeKey,
  neededMode,
  networksMax,
  onReplacing,
  practiceDispatch,
  replacedKey,
  replaceKey,
  revokeKey,
  sentBack,
  typedNetworks,
  type ConnectionKey,
  type ConnectionKeys,
  type KeyMode,
  type MadeKey,
} from './connectionKeys';
import { ConnectionNotFound } from './ConnectionScreen';
import { UnderConnection } from './InterfaceParts';
import { callForService, custodyStatus, otherSystem } from './labels';
import styles from './interfaces.module.css';
import { Dd } from '../../components/Value';

export function KeysScreen({ connectionId }: { connectionId: string }) {
  const connection = useQuery(connectionQuery(connectionId));
  const keys = useQuery(connectionKeysQuery(connectionId));
  const { data: settings, error: settingsError } = useAgencySettings();

  if (connection.data && keys.data && settings)
    return (
      <Keys
        connection={connection.data}
        keys={keys.data}
        when={(utc) => formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat)}
      />
    );
  if (isProblem(connection.error, ProblemCodes.notFound)) return <ConnectionNotFound />;
  if (connection.error) return <ProblemMessage error={connection.error} action="Could not load the connection" />;
  if (keys.error) return <ProblemMessage error={keys.error} action="Could not load its keys" />;
  if (settingsError) return <ProblemMessage error={settingsError} action="Could not load your agency's settings" />;
  return <p role="status">Loading its keys…</p>;
}

/** The form that asks for a key: a first one of a mode, or one in another's place. */
type Asking = { mode: KeyMode; replaces?: ConnectionKey };

function Keys({
  connection,
  keys,
  when,
}: {
  connection: Connection;
  keys: ConnectionKeys;
  when: (utc: string) => string;
}) {
  const user = useCurrentUser();
  const mayChange = hasPermission(user, Permissions.interfaceKeys);
  const queryClient = useQueryClient();
  const [asking, setAsking] = useState<Asking>();
  const [revoking, setRevoking] = useState<ConnectionKey>();
  const [made, setMade] = useState<MadeKey>();
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState<string>();
  const [problem, setProblem] = useState<unknown>();
  const other = otherSystem(connection);
  const practice = connection.connectorKey === practiceDispatch;
  const inside = runsInside(connection);

  useEffect(() => {
    document.title = `Keys: ${connection.name} — Authority Records`;
  }, [connection.name]);

  // The key just made, or what became of a change, takes the focus: the button that asked is often gone.
  const outcome = useRef<HTMLDivElement>(null);
  const list = useRef<HTMLHeadingElement>(null);
  useEffect(() => {
    if (made || notice || problem) focusAfterDialog(() => outcome.current);
  }, [made, notice, problem]);

  const start = (what: () => void) => {
    setNotice(undefined);
    setProblem(undefined);
    what();
  };

  const submit = async ({ mode, replaces }: Asking, networks: string[]) => {
    try {
      const answer = replaces
        ? await replaceKey(connection.id, replaces.id, networks)
        : await makeKey(connection.id, mode, networks);
      // Shown before the list is read again: whatever becomes of that, this is the only time the key is here.
      setMade(answer);
      setAsking(undefined);
    } finally {
      // After a failure too: where only the answer was lost, the key is made, and the list is what says so.
      void keysChanged(queryClient, connection.id);
    }
  };

  const revoke = async (key: ConnectionKey) => {
    setRevoking(undefined);
    if (busy) return;
    setBusy(true);
    try {
      await revokeKey(connection.id, key.id);
      setMade((shown) => (shown?.key.id === key.id ? undefined : shown)); // nobody is to be given a key that is stopped
      setNotice(`The ${key.mode === 'Live' ? 'live' : 'test'} key ending ${key.lastFour} is stopped.`);
    } catch (error) {
      setProblem(error);
    } finally {
      setBusy(false);
      void keysChanged(queryClient, connection.id);
    }
  };

  const columns: DataColumn<ConnectionKey>[] = [
    {
      id: 'key',
      header: 'Key',
      cell: (k) => <code>{keyName(k)}</code>,
      isRowHeader: true,
      phone: 'title',
      wraps: true,
      width: 15,
    },
    { id: 'for', header: 'For', cell: (k) => keyModeLabels[k.mode], width: 4 },
    { id: 'state', header: 'State', cell: (k) => k.stateLabel, wraps: true, width: 9 },
    {
      id: 'ends',
      header: 'Good until',
      phoneLabel: 'Good until, or stopped',
      cell: (k) => when(k.stopsUtc ?? k.expiresUtc),
      width: 11.5,
    },
    { id: 'used', header: 'Last used', cell: (k) => (k.lastUsedUtc ? when(k.lastUsedUtc) : 'Never'), width: 11.5 },
    {
      id: 'made',
      header: 'Made',
      cell: (k) => (
        <>
          {when(k.madeUtc)}
          <br />
          {k.madeBy}
        </>
      ),
      wraps: true,
      width: 11.5,
    },
    {
      id: 'networks',
      header: 'Calls from',
      cell: (k) => (k.networks.length ? k.networks.join(', ') : inside ? 'This server' : 'Anywhere'),
      wraps: true,
      width: 9,
    },
  ];
  if (mayChange && keys.keys.some((k) => k.canReplace || k.canRevoke))
    columns.push({
      id: 'change',
      header: 'Change',
      cell: (k) => (
        <span className={styles.actions}>
          {k.canReplace && (
            <Button isDisabled={busy || !!made} onPress={() => start(() => setAsking({ mode: k.mode, replaces: k }))}>
              Replace <span className="sr-only">the key ending {k.lastFour}</span>
            </Button>
          )}
          {k.canRevoke && (
            <Button isDisabled={busy} onPress={() => start(() => setRevoking(k))}>
              Revoke <span className="sr-only">the key ending {k.lastFour}</span>
            </Button>
          )}
        </span>
      ),
      wraps: true,
      width: 12,
    });

  const missing = currentKey(keys, neededMode(connection.status)) === undefined;
  const old = replacedKey(keys, neededMode(connection.status));
  return (
    <UnderConnection connection={connection}>
      <PageHeader
        eyebrow={connection.name}
        title="Keys"
        meta={`What ${other} calls Authority Records with`}
        actions={
          mayChange &&
          keys.canMake.map((mode) => (
            <Button
              key={mode}
              variant={mode === neededMode(connection.status) ? 'primary' : 'secondary'}
              // Another would take the place of the one on screen, which is shown nowhere else and never again.
              isDisabled={!!made}
              onPress={() => start(() => setAsking({ mode }))}
            >
              Make a {mode === 'Live' ? 'live' : 'test'} key
            </Button>
          ))
        }
      />
      <div ref={outcome} tabIndex={-1}>
        {made && (
          <NewKey
            key={made.key.id}
            made={made}
            other={other}
            practice={practice}
            inside={inside}
            onDone={() => {
              setMade(undefined);
              focusWhenPresent(() => list.current); // Done goes with the key
            }}
          />
        )}
        {notice && <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)} />}
        {problem !== undefined && (
          <ProblemMessage error={problem} action="Could not stop the key" onDismiss={() => setProblem(undefined)} />
        )}
      </div>

      {!keys.takesKeys ? (
        <StatusMessage kind="info" title="This connection takes no keys">
          <p>
            {connection.connectorAvailable
              ? 'Its system does not call Authority Records.'
              : 'Its connector is not available to your agency.'}
          </p>
        </StatusMessage>
      ) : connection.connector?.canGoLive === false ? (
        <StatusMessage kind="info" title="This server allows no real traffic with other systems">
          <p>A key for {other} can be made once whoever runs the server allows it.</p>
        </StatusMessage>
      ) : (
        missing &&
        connection.status === 'Live' &&
        (connection.connector?.needsKey === false && !keys.keys.some((k) => k.mode === 'Live') ? (
          <StatusMessage kind="info" title="It has no live key, and works without one">
            <p>
              What you send does not need one. Make a key if {other} is to send back: {sentBack(connection)}.
            </p>
          </StatusMessage>
        ) : old ? (
          <StatusMessage
            kind="warning"
            title={`Only its replaced live key still works, until ${when(old.stopsUtc ?? old.expiresUtc)}`}
          >
            <p>
              What {other} sends with the key ending {old.lastFour} is let in until then, and nothing after. Make a new
              key before it stops. If somebody may have seen the old one, revoke it now.
            </p>
          </StatusMessage>
        ) : (
          <StatusMessage kind="warning" title="It has no live key that works">
            <p>Nothing {other} sends is let in until it has one.</p>
          </StatusMessage>
        ))
      )}

      <section aria-labelledby="keys-title" className={styles.section}>
        <h2 id="keys-title" ref={list} tabIndex={-1}>
          Its keys
        </h2>
        <p className={styles.note}>
          A test key works while the connection is in test, and stops for good when it is turned on. A live key works
          from then on. A key also stops when nothing has called with it for 90 days.
        </p>
        <DataTable
          label="Keys of this connection, newest first"
          columns={columns}
          rows={keys.keys}
          rowKey={(k) => k.id}
          empty="No key has been made."
        />
      </section>

      {keys.takesKeys && <WhereItCalls connection={connection} />}

      {asking && (
        <KeyDialog
          asking={asking}
          keys={keys}
          other={other}
          practice={practice}
          inside={inside}
          onCancel={() => setAsking(undefined)}
          onSubmit={(networks) => submit(asking, networks)}
        />
      )}
      <ConfirmDialog
        isOpen={revoking !== undefined}
        title={`Stop the ${revoking?.mode === 'Live' ? 'live' : 'test'} key ending ${revoking?.lastFour ?? ''}?`}
        confirmLabel="Revoke"
        cancelLabel="Keep it"
        onCancel={() => setRevoking(undefined)}
        onConfirm={() => revoking && void revoke(revoking)}
      >
        <p>
          It stops at once and for good: nothing sent with it is let in. Do this when somebody may have seen it. To
          change it without a break, replace it instead.
        </p>
      </ConfirmDialog>
    </UnderConnection>
  );
}

/** The key just made, this once (D28; CJIS IA-5 e): Copy, then Done forgets it. */
function NewKey({
  made,
  other,
  practice,
  inside,
  onDone,
}: {
  made: MadeKey;
  other: string;
  practice: boolean;
  inside: boolean;
  onDone: () => void;
}) {
  // Leaving loses it for good, which another agency's tab or a switch of agency must not do unasked.
  useReportUnsaved(true);
  const [copied, setCopied] = useState<string>();
  const copy = async () => {
    try {
      await navigator.clipboard.writeText(made.secret);
      setCopied('Copied.');
    } catch {
      setCopied('This browser did not allow copying. Select the key and copy it.');
    }
  };
  return (
    <section className={styles.newKey} aria-labelledby="new-key-title">
      <h2 id="new-key-title">The new {made.key.mode === 'Live' ? 'live' : 'test'} key</h2>
      <p>
        <strong>It is shown only now.</strong>{' '}
        {practice
          ? 'The practice dispatch system on this server has it already; nobody needs to copy it.'
          : inside
            ? 'It is for practice: it works for a program on this server, and from nowhere else.'
            : `Give it to the people who run ${other} in a way only they can read, never in an open e-mail. If it is lost, replace it.`}{' '}
        Another key can be made after Done.
      </p>
      <div className={styles.newKeyRow}>
        {/* A code element cannot be named (ARIA 1.2): the group around it carries the name. */}
        <span role="group" aria-label="The new key" className={styles.newKeyText}>
          <code>{made.secret}</code>
        </span>
        <Button onPress={() => void copy()}>Copy</Button>
        <span role="status">{copied}</span>
      </div>
      <div className={styles.actions}>
        <Button variant="primary" onPress={onDone}>
          Done
        </Button>
      </div>
    </section>
  );
}

function KeyDialog({
  asking: { mode, replaces },
  keys,
  other,
  practice,
  inside,
  onSubmit,
  onCancel,
}: {
  asking: Asking;
  keys: ConnectionKeys;
  other: string;
  practice: boolean;
  inside: boolean;
  /** Makes the key and leaves the dialog; a refusal is shown here with what was typed kept. */
  onSubmit: (networks: string[]) => Promise<void>;
  onCancel: () => void;
}) {
  const [networks, setNetworks] = useState(inside ? '' : (replaces?.networks.join('\n') ?? ''));
  const [problem, setProblem] = useState<unknown>();
  const [busy, setBusy] = useState(false);
  const what = mode === 'Live' ? 'live' : 'test';

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (busy) return;
    setBusy(true);
    setProblem(undefined);
    try {
      await onSubmit(typedNetworks(networks));
    } catch (error) {
      setProblem(error);
      setBusy(false);
    }
  };

  return (
    <FormDialog
      isOpen
      title={replaces ? `Replace the ${what} key ending ${replaces.lastFour}` : `Make a ${what} key`}
      // A key on its way is only ever in the answer: the dialog waits for it.
      onCancel={() => !busy && onCancel()}
    >
      <form onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        <p className={styles.note}>
          {replaces
            ? onReplacing(keys, replaces, other)
            : mode === 'Live'
              ? `Whoever holds it can send real calls as ${other}, from the day the connection is turned on.`
              : 'It works while the connection is in test. What comes in with it adds nothing to your records.'}
          {practice && ' The practice dispatch system on this server is handed the key by itself.'}
        </p>
        {problem !== undefined && (
          <ProblemMessage error={problem} action={replaces ? 'Could not replace the key' : 'Could not make the key'} />
        )}
        {/* A key for practice works from this server alone: any network named would only shut its own system out. */}
        {inside ? (
          <p className={styles.note}>It works from this server alone.</p>
        ) : (
          <TextField
            label="Networks it may call from"
            multiline
            rows={3}
            spellCheck={false}
            placeholder="203.0.113.0/24"
            description={`One a line, at most ${networksMax}. Left blank, it works from anywhere.`}
            help={`The public address or range ${other} calls from. Ask whoever runs its network. A key somebody copies is then of no use elsewhere.`}
            value={networks}
            onChange={setNetworks}
          />
        )}
        <div className={styles.dialogActions}>
          <Button onPress={onCancel} isDisabled={busy}>
            Cancel
          </Button>
          <Button type="submit" variant="primary" isPending={busy}>
            {replaces ? 'Replace the key' : 'Make the key'}
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}

/** Its other end is a program on this server, the only place its key works from (InterfaceKeyRefusalReason.NotThisServer). */
const runsInside = (connection: Connection) => connection.connector?.transport === 'InProcess';

/** What the other system's engineers need besides the key. The contract itself is the document, which a key opens. */
function WhereItCalls({ connection }: { connection: Connection }) {
  const systems = `${window.location.origin}/api/v1/systems`;
  const types = connection.connector?.messageTypes.filter((t) => t.direction !== 'Outbound') ?? [];
  return (
    <section aria-labelledby="where-title" className={styles.section}>
      <h2 id="where-title">What to tell the people who run it</h2>
      {runsInside(connection) && (
        <p className={styles.note}>
          This connection is for practice inside this server: its key is refused to anything that calls from outside it.
          A real system needs a connection of its own.
        </p>
      )}
      <p className={styles.note}>
        They send the key with every call, as <code>Authorization: Bearer</code> and the key, and always to an{' '}
        <code>https://</code> address.
      </p>
      <dl className={styles.facts}>
        <dt>To try the key</dt>
        <Dd>
          <code>GET {systems}/ping</code>
        </Dd>
        {types.map((t) => (
          <FactOf key={t.key} name={`To send: ${t.name}`} value={`POST ${systems}/messages/${t.key}`} />
        ))}
        <FactOf name="To ask what became of one" value={`GET ${systems}/messages/{id}`} />
        <FactOf name="The full description" value={`GET ${systems}/openapi.json`} />
      </dl>
      {types.some((t) => t.key === custodyStatus) && (
        <p className={styles.note}>
          Each message is about one arrest, by the name you sent it under (<code>Interface-Record</code>), and has an
          identifier of its own (<code>Idempotency-Key</code>). What it says is shown on the arrest with whose word it
          is, and nothing else of the message is kept.
        </p>
      )}
      {types.some((t) => t.key === callForService) && (
        <p className={styles.note}>
          Each message has an identifier of its own (<code>Idempotency-Key</code>), so sending one again after a lost
          answer is safe. A change to a call is a new message with the same call number: it updates the call and never
          makes a second one.
        </p>
      )}
    </section>
  );
}

function FactOf({ name, value }: { name: string; value: string }) {
  return (
    <>
      <dt>{name}</dt>
      <Dd>
        <code>{value}</code>
      </Dd>
    </>
  );
}

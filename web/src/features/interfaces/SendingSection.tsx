// How a connection calls its other system, on the connection's own page (roadmap 1G.0 PR 13): the address, which only whoever runs
// the server can enter; the signing secret, which is typed here, stored and never shown again; and "Check the connection", which
// asks the other system whether it answers and tells it of no record. What the check found stays on the page until the next one.
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { TextField } from '../../components/fields';
import { focusAfterDialog } from '../../components/focusAfterDialog';
import { FormDialog } from '../../components/FormDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import type { Connection } from './api';
import { otherSystem } from './labels';
import {
  checkConnection,
  secretLength,
  secretLine,
  sendingChanged,
  sendingQuery,
  storeSecret,
  type CheckAnswer,
} from './sending';
import styles from './interfaces.module.css';
import { Dd } from '../../components/Value';

type Outcome = { check: CheckAnswer } | { stored: string } | { error: unknown; action: string };

export function SendingSection({
  connection,
  dateOf,
}: {
  connection: Connection;
  /** The agency's calendar date (`yyyy-MM-dd`) of an instant the API gave. */
  dateOf: (utc: string) => string;
}) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const query = useQuery(sendingQuery(connection.id));
  const [asking, setAsking] = useState(false);
  const [checking, setChecking] = useState(false);
  const [outcome, setOutcome] = useState<Outcome>();
  const other = otherSystem(connection);

  const outcomeRef = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (outcome) focusAfterDialog(() => outcomeRef.current);
  }, [outcome]);

  const check = async () => {
    if (checking) return;
    setChecking(true);
    setOutcome(undefined);
    try {
      setOutcome({ check: await checkConnection(connection.id) });
    } catch (error) {
      setOutcome({ error, action: 'Could not check the connection' });
    } finally {
      setChecking(false);
      void sendingChanged(queryClient, connection.id);
    }
  };

  const store = async (secret: string) => {
    const replaces = query.data?.hasSecret === true;
    try {
      const answer = await storeSecret(connection.id, secret);
      queryClient.setQueryData(sendingQuery(connection.id).queryKey, answer);
      setAsking(false);
      setOutcome({
        stored: replaces
          ? 'The new secret is stored. What is sent is signed with it from now on.'
          : 'The signing secret is stored.',
      });
    } finally {
      // After a failure too: where only the answer was lost, the secret is stored, and the page is what says so.
      void sendingChanged(queryClient, connection.id);
    }
  };

  const sending = query.data;
  // On a server that allows no real traffic a real system's secret is not taken (D5).
  const mayStore = hasPermission(user, Permissions.interfaceKeys) && connection.connector?.canGoLive !== false;
  const mayCheck = hasPermission(user, Permissions.interfaceConfigure);
  return (
    <section aria-labelledby="sending-title" className={styles.section}>
      <h2 id="sending-title">How records are sent</h2>
      {query.error && <ProblemMessage error={query.error} action="Could not load how it sends" />}
      {!sending && !query.error && <p role="status">Loading how it sends…</p>}
      {sending && (
        <>
          <div ref={outcomeRef} tabIndex={-1}>
            {outcome && <Told outcome={outcome} other={other} onDismiss={() => setOutcome(undefined)} />}
          </div>
          {sending.needs.length > 0 && connection.status === 'Live' && (
            <StatusMessage kind="warning" title={`Nothing can be sent now: ${sending.needs.join('; ')}`}>
              <p>What is due waits, and goes by itself once that is put right.</p>
            </StatusMessage>
          )}
          <dl className={styles.facts}>
            <dt>Address</dt>
            <Dd>
              {!sending.callsOut ? (
                'Inside this server: it is a simulator, and nothing leaves it'
              ) : sending.address ? (
                <code>{sending.address}</code>
              ) : (
                'None approved yet. Only whoever runs this server can enter it'
              )}
            </Dd>
            <dt>Signing secret</dt>
            <Dd>{secretLine(sending, dateOf)}</Dd>
          </dl>
          {mayCheck && sending.checkRefusal && (
            <p className={styles.note}>It cannot be checked now. {sending.checkRefusal}</p>
          )}
          {(mayStore || mayCheck) && (
            <div className={styles.actions}>
              {mayCheck && (
                <Button isPending={checking} isDisabled={sending.checkRefusal !== null} onPress={() => void check()}>
                  Check the connection
                </Button>
              )}
              {mayStore && (
                <Button
                  onPress={() => {
                    setOutcome(undefined);
                    setAsking(true);
                  }}
                >
                  {sending.hasSecret ? 'Replace the secret' : 'Store the secret'}
                </Button>
              )}
            </div>
          )}
          {asking && (
            <SecretDialog
              replaces={sending.hasSecret}
              other={other}
              onCancel={() => setAsking(false)}
              onSubmit={store}
            />
          )}
        </>
      )}
    </section>
  );
}

function Told({ outcome, other, onDismiss }: { outcome: Outcome; other: string; onDismiss: () => void }) {
  if ('error' in outcome) return <ProblemMessage error={outcome.error} action={outcome.action} onDismiss={onDismiss} />;
  if ('stored' in outcome)
    return <StatusMessage kind="success" title={outcome.stored} dismissible onDismiss={onDismiss} />;
  return outcome.check.answered ? (
    <StatusMessage kind="success" title="It answered, and takes our signature" dismissible onDismiss={onDismiss}>
      <p>The check told {other} of no record.</p>
    </StatusMessage>
  ) : (
    <StatusMessage kind="warning" title="The check did not get through" dismissible onDismiss={onDismiss}>
      <p>{outcome.check.reason}</p>
    </StatusMessage>
  );
}

function SecretDialog({
  replaces,
  other,
  onSubmit,
  onCancel,
}: {
  replaces: boolean;
  other: string;
  /** Stores it and leaves the dialog; a refusal is shown here with what was typed kept. */
  onSubmit: (secret: string) => Promise<void>;
  onCancel: () => void;
}) {
  const [secret, setSecret] = useState('');
  const [problem, setProblem] = useState<unknown>();
  const [busy, setBusy] = useState(false);

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (busy) return;
    setBusy(true);
    setProblem(undefined);
    try {
      await onSubmit(secret);
    } catch (error) {
      setProblem(error);
      setBusy(false);
    }
  };

  return (
    <FormDialog
      isOpen
      title={replaces ? 'Replace the signing secret' : 'Store the signing secret'}
      onCancel={() => !busy && onCancel()}
    >
      <form onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        <p className={styles.note}>
          Whoever runs {other} gives it to you. Each record is signed with it, so they know that it comes from your
          agency and arrived unchanged. Nobody can read it here again. It works for as many days as your agency lets a
          key work, and this page says when it ends.
          {replaces &&
            ' It takes the place of the old one at once: agree on the moment with them, or what is sent is refused until they change too.'}
        </p>
        {problem !== undefined && <ProblemMessage error={problem} action="Could not store the secret" />}
        <TextField
          label="Signing secret"
          type="password"
          autoComplete="new-password" // so no browser fills in the reader's own
          description={`${secretLength.min} to ${secretLength.max} letters, digits and signs, with no space`}
          isRequired
          value={secret}
          onChange={setSecret}
        />
        <div className={styles.dialogActions}>
          <Button onPress={onCancel} isDisabled={busy}>
            Cancel
          </Button>
          <Button type="submit" variant="primary" isPending={busy} isDisabled={secret.trim() === ''}>
            {replaces ? 'Replace the secret' : 'Store the secret'}
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}

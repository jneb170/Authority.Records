// What the monitor says of sending (roadmap 1G.0 PR 12b): one card per connection that sends records by a rule, with its other
// system's trouble, what waits and what failed by cause, and "send again" for a cause. It never says which records they are, and
// tells a reader who may not know of court orders that it does not tell them everything. Who carries them out and reads the register
// gets the way to the records themselves and "send a period again" (PR 14), and to what was sent against what is due (PR 15b).
import { useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { AlertTriangle, CalendarDays, CheckCircle2, Clock, RotateCcw } from 'lucide-react';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { focusAfterDialog } from '../../components/focusAfterDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import {
  cannotSend,
  deliveriesChanged,
  deliveriesQuery,
  mostAtOnce,
  needsAttention,
  recordCount,
  sendFailuresAgain,
  sentAgain,
  type Delivery,
  type FailureOf,
  type SendFailure,
} from './deliveries';
import { periodSentAgain } from './ledger';
import { count } from './messages';
import { PeriodAgainDialog } from './PeriodAgainDialog';
import { ReadProblem } from './ReadProblem';
import shared from './interfaces.module.css';
import styles from './messages.module.css';

export function DeliveriesSection({
  connection,
  mayReplay,
  mayAudit,
  when,
}: {
  connection: string | undefined;
  mayReplay: boolean;
  /** They may read what was sent (interface.audit). */
  mayAudit: boolean;
  when: (utc: string) => string;
}) {
  const queryClient = useQueryClient();
  const deliveries = useQuery(deliveriesQuery(connection));
  const [asking, setAsking] = useState<FailureOf>();
  const [period, setPeriod] = useState<Delivery>();
  const [sending, setSending] = useState<SendFailure>();
  const [ended, setEnded] = useState<{ title: string; text?: string } | { error: unknown }>();
  const outcome = useRef<HTMLDivElement>(null);
  const section = useRef<HTMLElement>(null);

  const send = async (asked: FailureOf) => {
    setAsking(undefined);
    if (sending) return;
    setSending(asked.failure);
    setEnded(undefined);
    try {
      const { records, left } = await sendFailuresAgain(asked);
      setEnded(sentAgain(records, left));
    } catch (error) {
      setEnded({ error });
    } finally {
      setSending(undefined);
      void deliveriesChanged(queryClient);
      focusAfterDialog(() => outcome.current);
    }
  };

  const shown = deliveries.data?.connections ?? [];
  // An agency that sends nothing by rule has nothing to read here.
  if (!deliveries.error && !ended && shown.length === 0) return null;
  return (
    <section ref={section} tabIndex={-1} aria-labelledby="sending-title" className={styles.causes}>
      <h2 id="sending-title">Sent to other systems</h2>
      <ReadProblem
        key={connection ?? ''}
        query={deliveries}
        action="Could not load what is sent"
        focusAfter={() => section.current}
      />
      <div ref={outcome} tabIndex={-1} className={styles.notices}>
        {ended && 'error' in ended && (
          <ProblemMessage
            error={ended.error}
            action="Could not send them again"
            onDismiss={() => setEnded(undefined)}
          />
        )}
        {ended && 'title' in ended && (
          <StatusMessage kind="success" title={ended.title} dismissible onDismiss={() => setEnded(undefined)}>
            {ended.text && <p>{ended.text}</p>}
          </StatusMessage>
        )}
      </div>
      {deliveries.data?.allHeldUpSinceUtc && shown.length > 0 && (
        <StatusMessage
          kind="warning"
          title={`Nothing is sent to any system now, since ${when(deliveries.data.allHeldUpSinceUtc)}`}
        >
          <p>
            Each time the server starts, it checks whether a restored backup brought back records that were removed.
            That check has not ended well yet. What is due waits and goes by itself once it has. If this lasts more than
            a few minutes, tell your administrator or whoever runs the server: they can see what it found.
          </p>
        </StatusMessage>
      )}
      {deliveries.data?.courtOrdersLeftOut && shown.length > 0 && (
        <p className={styles.note}>
          Records under a court order are not all told of here, whether or not there are any: only who carries orders
          out and reads the register of them is told.
        </p>
      )}
      <ul className={styles.groups} aria-busy={deliveries.isPlaceholderData}>
        {shown.map((d) => (
          <DeliveryCard
            key={d.connectionId}
            delivery={d}
            when={when}
            mayReplay={mayReplay}
            mayAudit={mayAudit}
            mayListRecords={deliveries.data?.mayListRecords === true}
            sending={sending}
            onPeriod={() => setPeriod(d)}
            onAsk={(failure) => setAsking({ connectionId: d.connectionId, connectionName: d.connectionName, failure })}
          />
        ))}
      </ul>
      {period && (
        <PeriodAgainDialog
          delivery={period}
          onCancel={() => setPeriod(undefined)}
          onSent={(records) => {
            setPeriod(undefined);
            setEnded(periodSentAgain(records));
            void deliveriesChanged(queryClient);
            focusAfterDialog(() => outcome.current);
          }}
        />
      )}
      <ConfirmDialog
        isOpen={asking !== undefined}
        title={asking ? `Send ${recordCount(Math.min(asking.failure.records, mostAtOnce))} again?` : ''}
        confirmLabel="Send again"
        cancelLabel="Not now"
        confirmVariant="primary"
        onCancel={() => setAsking(undefined)}
        onConfirm={() => asking && void send(asking)}
      >
        <p>
          They go to {asking?.connectionName} as they are now. What the other system still refuses fails again, and what
          may not leave is held back.
        </p>
        {asking && asking.failure.records > mostAtOnce && (
          <p>
            {count(mostAtOnce)} go at once. Those left for the next time: {count(asking.failure.records - mostAtOnce)}.
          </p>
        )}
      </ConfirmDialog>
    </section>
  );
}

/** Who may not know of court orders is told neither when the next record goes nor whether any waits (the API leaves both null). */
function whatWaits(d: Delivery, problem: NonNullable<Delivery['problem']>, when: (utc: string) => string): string {
  if (d.waiting === 0) return 'Nothing waits for it now. The next record to go shows whether it takes them again.';
  const next = problem.nextTryUtc === null ? 'from time to time' : `after ${when(problem.nextTryUtc)}`;
  return `Its records wait, and one is sent ${next} to see whether it takes them again.`;
}

function DeliveryCard({
  delivery: d,
  when,
  mayReplay,
  mayAudit,
  mayListRecords,
  sending,
  onPeriod,
  onAsk,
}: {
  delivery: Delivery;
  when: (utc: string) => string;
  mayReplay: boolean;
  mayAudit: boolean;
  /** They may be told which records wait and failed, and may send named ones again. */
  mayListRecords: boolean;
  sending: SendFailure | undefined;
  onPeriod: () => void;
  onAsk: (failure: SendFailure) => void;
}) {
  const isBad = needsAttention(d);
  const waiting = d.waiting ?? 0;
  const waits = d.status === 'Paused' || waiting > 0;
  const Icon = isBad ? AlertTriangle : waits ? Clock : CheckCircle2;
  return (
    <li className={`${styles.group} ${isBad ? styles.groupFailed : ''}`}>
      <Icon aria-hidden="true" />
      <div className={styles.groupText}>
        <h3>{d.connectionName}</h3>
        {d.status === 'Paused' && <p>The connection is paused. What is due goes when it is turned on.</p>}
        {d.problem && d.status !== 'Paused' && (
          <p>
            {d.problem.label}, since {when(d.problem.sinceUtc)}. {!cannotSend(d) && whatWaits(d, d.problem, when)}
          </p>
        )}
        {cannotSend(d) && (
          <p>
            Nothing can be sent now: {d.needs.join('; ')}.{' '}
            <Link to="/admin/interfaces/connections/$connectionId" params={{ connectionId: d.connectionId }}>
              Open the connection
            </Link>
          </p>
        )}
        {waiting > 0 && (
          <p>
            {recordCount(waiting)} {waiting === 1 ? 'waits' : 'wait'} to be sent.
            {mayListRecords && (
              <>
                {' '}
                <Link
                  to="/admin/interfaces/connections/$connectionId/records"
                  params={{ connectionId: d.connectionId }}
                  search={{ view: 'Waiting' }}
                  aria-label={`Which records wait for ${d.connectionName}`}
                >
                  Which records
                </Link>
              </>
            )}
          </p>
        )}
        {d.late > 0 && (
          <p>
            {count(d.late)} should have been sent by now. The part of the server that does it may have stopped: tell
            your administrator.
          </p>
        )}
        {d.failures.map((f) => (
          <Failure
            key={`${f.cause} ${f.reasonKey}`}
            failure={f}
            when={when}
            sendable={mayReplay && d.sendAgainRefusal === null}
            goesByItself={d.sendAgainRefusal === null}
            isSending={sending === f}
            isBusy={sending !== undefined}
            connectionId={d.connectionId}
            connectionName={d.connectionName}
            mayListRecords={mayListRecords}
            onAsk={() => onAsk(f)}
          />
        ))}
        {d.failures.length > 0 && mayReplay && d.sendAgainRefusal && (
          <p className={styles.note}>
            They cannot be sent again now. {/* said above */ cannotSend(d) ? '' : d.sendAgainRefusal}
          </p>
        )}
        <p className={styles.note}>
          {d.lastSentUtc ? `The last record arrived ${when(d.lastSentUtc)}.` : 'No record has arrived yet.'}
        </p>
        {mayListRecords && (mayAudit || (mayReplay && d.sendAgainRefusal === null)) && (
          <div className={styles.actions}>
            {mayAudit && (
              <Link
                className={shared.secondaryLink}
                to="/admin/interfaces/connections/$connectionId/check"
                params={{ connectionId: d.connectionId }}
                search={{}}
                aria-label={`Check what was sent to ${d.connectionName}`}
              >
                Check what was sent
              </Link>
            )}
            {mayReplay && d.sendAgainRefusal === null && (
              <Button aria-label={`Send a period again to ${d.connectionName}`} onPress={onPeriod}>
                <CalendarDays aria-hidden="true" />
                Send a period again
              </Button>
            )}
          </div>
        )}
      </div>
    </li>
  );
}

function Failure({
  failure: f,
  when,
  sendable,
  goesByItself,
  isSending,
  isBusy,
  connectionId,
  connectionName,
  mayListRecords,
  onAsk,
}: {
  failure: SendFailure;
  when: (utc: string) => string;
  sendable: boolean;
  /** The connection is live with a live rule: a record that changes is due there. */
  goesByItself: boolean;
  isSending: boolean;
  isBusy: boolean;
  connectionId: string;
  connectionName: string;
  mayListRecords: boolean;
  onAsk: () => void;
}) {
  return (
    <div className={styles.failure}>
      <p>
        <strong>
          {recordCount(f.records)} could not be sent: {f.label.charAt(0).toLowerCase() + f.label.slice(1)}.
        </strong>
      </p>
      {f.reason && <p className={styles.reason}>{f.reason}</p>}
      <p className={styles.note}>
        {f.records === 1 ? `Failed ${when(f.lastUtc)}` : `The first ${when(f.firstUtc)}, the last ${when(f.lastUtc)}`}.
        {goesByItself && ' One that changes is sent again by itself.'}
      </p>
      {mayListRecords && (
        <p>
          <Link
            to="/admin/interfaces/connections/$connectionId/records"
            params={{ connectionId }}
            search={{ cause: f.cause && f.cause !== 'None' ? f.cause : undefined, reason: f.reasonKey ?? undefined }}
            className="standaloneLink"
            aria-label={`Which records could not be sent to ${connectionName}: ${f.reason ?? f.label}`}
          >
            Which records
          </Link>
        </p>
      )}
      {sendable && (
        <div className={styles.actions}>
          <Button
            isPending={isSending}
            isDisabled={isBusy && !isSending}
            aria-label={`Send ${count(Math.min(f.records, mostAtOnce))} again to ${connectionName}: ${f.reason ?? f.label}`}
            onPress={onAsk}
          >
            <RotateCcw aria-hidden="true" />
            Send {count(Math.min(f.records, mostAtOnce))} again
          </Button>
        </div>
      )}
    </div>
  );
}

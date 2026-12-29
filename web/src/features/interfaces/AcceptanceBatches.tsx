// What came to a connection together and is accepted together (roadmap 1G.0 PR 23, second part, automatic acceptance): how many
// draft reports it would start and corrections it would write, a person's confirmation of that count, and how far the engine has
// come with it. Shown where its sender is: on the upload's page, under "Messages" once some are processed again, and on the
// connection's page after it is turned on again or acceptance is started again.
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { focusIfDialogLostIt, focusIfLost } from '../../components/focusAfterDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { interfaceKeys } from './api';
import {
  acceptanceBatchesQuery,
  acceptanceBatchQuery,
  acceptancePolls,
  batchMadeBy,
  batchTitle,
  confirmBatch,
  inBoth,
  isWorking,
  type AcceptanceBatch,
} from './batches';
import styles from './interfaces.module.css';

/** Where it stands. */
const stateWords: Record<AcceptanceBatch['state'], string> = {
  Counting: 'Counting what can be accepted automatically',
  WaitsForConfirmation: 'Waits for someone to confirm the count',
  NothingToAccept: 'Nothing of it can be accepted automatically',
  Accepting: 'Being accepted automatically',
  Done: 'Worked through',
};

/** The figures, which are the only thing on it that anybody has to read. */
function Figures({ batch }: { batch: AcceptanceBatch }): ReactNode {
  const made = <strong>{inBoth(batch.reportsMade, batch.correctionsMade)}</strong>;
  const left = <strong>{batch.toDo.toLocaleString('en-US')}</strong>;
  switch (batch.state) {
    case 'Counting':
      return <>{left} still to look at. Nothing of it is accepted yet.</>;
    case 'WaitsForConfirmation':
      return (
        <>
          <strong>{inBoth(batch.reports ?? 0, batch.corrections ?? 0)}</strong> can be accepted automatically. Until the
          count is confirmed, a person can answer each one in Incoming review.
        </>
      );
    case 'NothingToAccept':
      return null;
    case 'Accepting':
      return (
        <>
          {made} accepted so far, {left} to go.
        </>
      );
    case 'Done':
      return <>{made} accepted automatically.</>;
  }
}

/** Who confirms a count: whoever holds the permission that sends such a batch. */
const confirmedBySomeone = (origin: string) =>
  origin === 'File'
    ? 'Someone who may import files confirms the count.'
    : origin === 'ProcessedAgain'
      ? 'Someone who may process messages again confirms the count.'
      : 'Someone who may turn connections on confirms the count.';

export function BatchCard({
  connectionId,
  batch,
  when,
  children,
  onConfirmed,
}: {
  connectionId: string;
  batch: AcceptanceBatch;
  when: (utc: string) => string;
  /** Beside its state: "Check again", when the page has stopped looking by itself. */
  children?: ReactNode;
  /** The count is confirmed, or was refused: read it again. It resolves once that is read. */
  onConfirmed: () => Promise<unknown>;
}) {
  const isDemoUser = useCurrentUser().isDemoUser;
  const queryClient = useQueryClient();
  const [asking, setAsking] = useState<AcceptanceBatch>();
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const card = useRef<HTMLLIElement>(null);
  const waits = batch.state === 'WaitsForConfirmation';
  const offered = waits && batch.mayConfirm && batch.connectionLive && !batch.acceptanceStopped;
  const what = asking ? inBoth(asking.reports ?? 0, asking.corrections ?? 0) : '';

  const confirm = async (read: AcceptanceBatch) => {
    setAsking(undefined);
    if (busy) return;
    setBusy(true);
    setProblem(undefined);
    try {
      await confirmBatch(connectionId, read);
    } catch (error) {
      setProblem(error);
    }
    // What came of it is read before the button is let go, so that the count confirmed is not offered again meanwhile.
    await onConfirmed().catch(() => undefined);
    // The confirmation is a change of the connection: its page would send a pause or a new name with a version that is no longer the latest.
    for (const queryKey of [interfaceKeys.detail(connectionId), interfaceKeys.history(connectionId)])
      void queryClient.invalidateQueries({ queryKey, exact: true });
    setBusy(false);
    focusIfDialogLostIt(() => card.current);
    focusIfLost(() => card.current);
  };

  return (
    <li ref={card} tabIndex={-1} className={styles.rule}>
      <div className={styles.ruleHead}>
        <h3>{batchTitle(batch)}</h3>
        <span className={styles.ruleOff}>
          {batchMadeBy[batch.origin] ?? 'By'} {batch.madeBy}, {when(batch.madeUtc)}
        </span>
      </div>
      {/* Announced when it changes state, not at each count. */}
      <p role="status" className={styles.ruleOn}>
        {stateWords[batch.state]}
      </p>
      {(batch.state !== 'NothingToAccept' || batch.forAPerson > 0) && (
        <p>
          <Figures batch={batch} />
          {batch.forAPerson > 0 && (
            <>
              {' '}
              <strong>{batch.forAPerson.toLocaleString('en-US')}</strong> {batch.forAPerson === 1 ? 'is' : 'are'} left
              to a person: Incoming review has those that still need an answer.
            </>
          )}
        </p>
      )}
      {batch.confirmedBy && batch.letThroughUtc && (
        <p className={styles.note}>
          The count, {inBoth(batch.reports ?? 0, batch.corrections ?? 0)}, was confirmed by{' '}
          <strong>{batch.confirmedBy}</strong> on {when(batch.letThroughUtc)}.
        </p>
      )}
      {/* One that came while acceptance was stopped was accepted by nobody's size: nothing of it was, and nothing is to come. */}
      {batch.letThrough === 'NoPersonNeeded' &&
        !batch.acceptanceStopped &&
        (batch.state === 'Accepting' || batch.reportsMade + batch.correctionsMade > 0) && (
          <p className={styles.note}>Nobody was asked: this connection accepts files of any size.</p>
        )}
      {!batch.connectionLive && (waits || batch.toDo > 0) && (
        <p>The connection is not turned on. It goes on, and a count can be confirmed, once it is.</p>
      )}
      {batch.connectionLive && batch.acceptanceStopped && (waits || batch.state === 'Accepting') && (
        <p>
          Automatic acceptance is stopped on this connection, so nothing more is accepted
          {waits ? ' and a count cannot be confirmed until it is started again' : ''}.
        </p>
      )}
      {problem !== undefined && <ProblemMessage error={problem} action="Could not confirm the count" />}
      {(offered || children) && (
        <div className={styles.actions}>
          {offered && (
            <Button
              variant="primary"
              isPending={busy}
              onPress={() => {
                setProblem(undefined);
                setAsking(batch);
              }}
            >
              Accept {inBoth(batch.reports ?? 0, batch.corrections ?? 0)}
            </Button>
          )}
          {children}
        </div>
      )}
      {waits && !batch.mayConfirm && (
        <p className={styles.note}>
          {isDemoUser ? 'Visitors to the demo cannot confirm a count.' : confirmedBySomeone(batch.origin)}
        </p>
      )}
      <ConfirmDialog
        isOpen={asking !== undefined}
        title={`Accept ${what} automatically?`}
        confirmLabel="Accept them"
        cancelLabel="Not now"
        confirmVariant="primary"
        announceBody
        onCancel={() => setAsking(undefined)}
        onConfirm={() => asking && void confirm(asking)}
      >
        <p>
          {asking && batchTitle(asking)}. The engine found these clean. No one checks them one by one, and no report is
          approved by this.
        </p>
        <p>
          Each is looked at once more as it is accepted, so one whose report changed meanwhile waits for a person. If
          people undo several of the latest, or several tries in a row fail on our side, acceptance stops by itself.
        </p>
      </ConfirmDialog>
    </li>
  );
}

/** Whether this person may open Incoming review, where what waits for a person is answered. */
const useReadsIncoming = () => hasPermission(useCurrentUser(), Permissions.interfaceReview);

/** A connection's: those that wait for a person or are being worked on, and the latest of the others folded away. */
export function AcceptanceBatches({
  connectionId,
  stopped,
  when,
}: {
  connectionId: string;
  /** Whether the page says that acceptance is stopped. */
  stopped: boolean;
  when: (utc: string) => string;
}) {
  const queryClient = useQueryClient();
  const [from, setFrom] = useState(0);
  const { data, error, isFetching, refetch, dataUpdatedAt } = useQuery(acceptanceBatchesQuery(connectionId, from));
  const reads = useReads(interfaceKeys.batches(connectionId), dataUpdatedAt);
  const readsIncoming = useReadsIncoming();

  // The stop, and the week's numbers above, are another read: it is made again when these say that something came of it.
  const working = data?.filter(isWorking).length ?? 0;
  const stoppedNow = data?.some((b) => b.acceptanceStopped) ?? stopped;
  const seen = useRef(working);
  useEffect(() => {
    if (working < seen.current || stoppedNow !== stopped)
      void queryClient.invalidateQueries({ queryKey: interfaceKeys.acceptance(connectionId), exact: true });
    seen.current = working;
  }, [working, stoppedNow, stopped, queryClient, connectionId]);

  if (error && !data)
    return (
      <ProblemMessage
        error={error}
        action="Could not load what came together"
        actions={
          <Button isPending={isFetching} onPress={() => void refetch()}>
            Try again
          </Button>
        }
      />
    );
  if (!data || data.length === 0) return null;
  const open = data.filter(
    (b) => b.state === 'WaitsForConfirmation' || b.state === 'Counting' || b.state === 'Accepting',
  );
  const others = data.filter((b) => !open.includes(b));
  const again = async () => {
    setFrom(reads);
    await refetch();
  };
  const card = (batch: AcceptanceBatch) => (
    <BatchCard key={batch.id} connectionId={connectionId} batch={batch} when={when} onConfirmed={again}>
      {isWorking(batch) && (error || reads >= from + acceptancePolls) && (
        <Button isPending={isFetching} onPress={() => void again()}>
          Check again
        </Button>
      )}
    </BatchCard>
  );
  return (
    <>
      {open.length > 0 && <ul className={styles.rules}>{open.map(card)}</ul>}
      {readsIncoming && open.some((b) => b.state === 'WaitsForConfirmation') && (
        <Link className="standaloneLink" to="/incoming" search={{}}>
          Answer them one by one in Incoming review
        </Link>
      )}
      {others.length > 0 && (
        <details className={styles.earlier}>
          <summary>Earlier files and groups of messages ({others.length})</summary>
          <ul className={styles.rules}>{others.map(card)}</ul>
        </details>
      )}
    </>
  );
}

/** The reads made of a query, which `refetchInterval` counts by too; `updatedAt` renders this again at each. */
function useReads(queryKey: readonly unknown[], updatedAt: number): number {
  const queryClient = useQueryClient();
  return updatedAt ? (queryClient.getQueryState(queryKey)?.dataUpdateCount ?? 0) : 0;
}

/** Messages just processed again: what is accepted of them, once there is a count to confirm or it was let through unasked. */
export function FollowedBatch({
  connectionId,
  batchId,
  when,
}: {
  connectionId: string;
  batchId: string;
  when: (utc: string) => string;
}) {
  const [from, setFrom] = useState(0);
  const query = acceptanceBatchQuery(connectionId, batchId, from);
  const { data: batch, error, isFetching, refetch, dataUpdatedAt } = useQuery(query);
  const reads = useReads(query.queryKey, dataUpdatedAt);
  // A few messages go through as they always did, with nothing to confirm.
  if (!batch || batch.letThrough === 'Small' || batch.state === 'NothingToAccept') return null;
  const again = async () => {
    setFrom(reads);
    await refetch();
  };
  return (
    <ul className={styles.rules}>
      <BatchCard connectionId={connectionId} batch={batch} when={when} onConfirmed={again}>
        {isWorking(batch) && (error || reads >= from + acceptancePolls) && (
          <Button isPending={isFetching} onPress={() => void again()}>
            Check again
          </Button>
        )}
      </BatchCard>
    </ul>
  );
}

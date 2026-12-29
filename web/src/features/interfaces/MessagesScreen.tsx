// The message monitor (roadmap 1G.0 PR 9): what other systems sent that needs a person, by cause, however many messages one
// cause holds up, with the way to put it right and to have the messages processed again; how sending stands on each connection
// (PR 12b, DeliveriesSection.tsx) and the monthly reports to the state (PR 16, StateReportsSection.tsx); then the messages that came in themselves, and the one that is open beside them. For holders of interface.read; processing again takes interface.replay. Codes, a day,
// the page and the open one are in the URL. Nothing a message carries is on the page or in the URL.
import { useEffect, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { AlertTriangle, CheckCircle2, Clock, RotateCcw, X } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { SelectField } from '../../components/fields';
import { focusAfterDialog, focusIfLost } from '../../components/focusAfterDialog';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { Tabs } from '../../components/Tabs';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { formatDate } from '../admin/dates';
import { FollowedBatch } from './AcceptanceBatches';
import { connectionsQuery } from './api';
import { DayField } from './DayField';
import { DeliveriesSection } from './DeliveriesSection';
import { batchPollMs, batchPolls } from './fileImportQueries';
import { TestModeBanner } from './InterfaceParts';
import { inTestMode } from './labels';
import type { MessagesSearch } from './listSearch';
import { MessageDrawer } from './MessageDrawer';
import { FixLink, OutcomeMark } from './MessageParts';
import {
  count,
  groupKey,
  groupTitle,
  messageCount,
  mostAtOnce,
  callsLeftOut,
  messageGroupsQuery,
  messageListQuery,
  messageQuery,
  messagesChanged,
  nextStep,
  processGroupAgain,
  processMessageAgain,
  viewLabels,
  whatHappened,
  type Message,
  type MessageGroup,
  type MessageItem,
  type MessageListParams,
  type MessageView,
} from './messages';
import { ReadProblem } from './ReadProblem';
import { StateReportsSection } from './StateReportsSection';
import shared from './interfaces.module.css';
import styles from './messages.module.css';

const views = Object.keys(viewLabels) as MessageView[];
const pageSize = 50;

interface Notice {
  title: string;
  text?: string | undefined;
}

/** Messages sent back, followed until none of the connection's waits. */
interface Following {
  connectionId: string;
  text: string;
}

export function MessagesScreen({ search }: { search: MessagesSearch }) {
  const user = useCurrentUser();
  const mayReplay = hasPermission(user, Permissions.interfaceReplay);
  const navigate = useNavigate({ from: '/admin/interfaces/messages' });
  const queryClient = useQueryClient();
  const { data: settings, error: settingsError } = useAgencySettings();
  const connections = useQuery(connectionsQuery(true));
  const [following, setFollowing] = useState<Following>();
  const [notice, setNotice] = useState<Notice>();
  // What was sent back last, which is accepted together or waits for its count (batches.ts).
  const [sentBack, setSentBack] = useState<{ connectionId: string; batchId: string }>();
  const [asking, setAsking] = useState<MessageGroup>();
  const [sending, setSending] = useState<string>();
  const [problem, setProblem] = useState<{ error: unknown }>();
  const outcome = useRef<HTMLDivElement>(null);
  const causes = useRef<HTMLElement>(null);
  const listSection = useRef<HTMLElement>(null);

  const groups = useQuery(messageGroupsQuery(search.connection));

  const params: MessageListParams = {
    connection: search.connection,
    view: search.view ?? 'NeedsPerson',
    outcome: search.outcome,
    cause: search.cause,
    reason: search.reason,
    day: search.day,
    page: search.page ?? 1,
    size: search.size ?? pageSize,
  };
  const list = useQuery(messageListQuery(params));
  const when = (utc: string) =>
    settings ? formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat) : '…';

  useEffect(() => {
    document.title = 'Messages — Authority Records';
  }, []);
  useEffect(() => {
    if (problem) focusAfterDialog(() => outcome.current);
  }, [problem]);

  // Which messages are followed now: following later ones ends an earlier's, and leaving the page ends any.
  const followed = useRef(0);
  useEffect(
    () => () => {
      followed.current++;
    },
    [],
  );

  const go = (change: Partial<MessagesSearch>) =>
    void navigate({ search: (prev: MessagesSearch) => ({ ...prev, ...change }), resetScroll: false });
  /** Another list: what one cause or one day narrowed is let go with the page. */
  const everything = { outcome: undefined, cause: undefined, reason: undefined, page: undefined, item: undefined };

  /**
   * The messages have gone back: the page looks every two seconds, as for an upload, until `look` says how it ended, a read
   * fails or it has looked long enough.
   */
  const follow = async (connectionId: string, text: string, look: () => Promise<Notice | undefined>) => {
    const mine = ++followed.current;
    const isOver = () => followed.current !== mine;
    setNotice(undefined);
    setFollowing({ connectionId, text });
    void messagesChanged(queryClient);
    let ended: Notice | undefined;
    for (let looks = 0; looks < batchPolls && !ended; looks++) {
      await new Promise((r) => setTimeout(r, batchPollMs));
      if (isOver()) return;
      ended = await look().catch(() => ({
        title: 'They may still be going through.',
        text: 'The page could not look again.',
      }));
      if (isOver()) return;
    }
    setFollowing(undefined);
    setNotice(ended ?? { title: 'They are still going through.', text: 'Look again in a while.' });
    void messagesChanged(queryClient);
  };

  /** A cause: done when none of the connection's that a person sent back is left to go through, whatever else arrives. */
  const lookAtCause = (connectionId: string, key: string) => async (): Promise<Notice | undefined> => {
    const read = await queryClient.fetchQuery({ ...messageGroupsQuery(search.connection), staleTime: 0 });
    const waiting = read.find((g) => g.connectionId === connectionId && g.outcome === 'Waiting');
    if (waiting && waiting.sentBack > 0) return undefined;
    const left = read.find((g) => groupKey(g) === key)?.messages ?? 0;
    const same =
      left > 0
        ? `${messageCount(left)} with this cause ${left === 1 ? 'is' : 'are'} left.`
        : 'None is left with this cause.';
    return waiting && waiting.retrying > 0
      ? {
          title: 'They have been tried.',
          text: `${messageCount(waiting.retrying)} met a problem on our side and ${waiting.retrying === 1 ? 'is' : 'are'} tried again later. ${same}`,
        }
      : { title: 'They have been worked through.', text: same };
  };

  /** One message: its own page follows with this one, since both show the same read. */
  const lookAtMessage = (id: string) => async (): Promise<Notice | undefined> => {
    const { message } = await queryClient.fetchQuery({ ...messageQuery(id), staleTime: 0 });
    if (message.outcome === 'Waiting' && !message.retrying) return undefined;
    return {
      title: message.outcome === 'Waiting' ? 'The message has been tried.' : 'The message has been worked through.',
      text: whatHappened(message),
    };
  };

  const processAll = async (group: MessageGroup) => {
    setAsking(undefined);
    if (sending) return;
    setSending(groupKey(group));
    setProblem(undefined);
    try {
      const { messages, left, acceptanceBatchId } = await processGroupAgain(group);
      setSentBack(acceptanceBatchId ? { connectionId: group.connectionId, batchId: acceptanceBatchId } : undefined);
      if (messages === 0) {
        setNotice({ title: 'None of them was left to process again.', text: 'Someone else may have done it already.' });
        await messagesChanged(queryClient);
      } else {
        void follow(
          group.connectionId,
          `${messageCount(messages)} ${messages === 1 ? 'is' : 'are'} being processed again.` +
            (left > 0
              ? ` ${count(left)} more ${left === 1 ? 'is' : 'are'} left: process ${left === 1 ? 'it' : 'them'} once these are through.`
              : ''),
          lookAtCause(group.connectionId, groupKey(group)),
        );
      }
      focusAfterDialog(() => outcome.current);
    } catch (error) {
      setProblem({ error });
      void messagesChanged(queryClient);
    } finally {
      setSending(undefined);
    }
  };

  const processOne = async ({ message }: Message) => {
    await processMessageAgain(message.id);
    void follow(message.connectionId, 'The message is being processed again.', lookAtMessage(message.id));
  };

  const chosen = connections.data?.find((c) => c.id === search.connection);
  const shown = chosen ? [chosen] : (connections.data ?? []).filter((c) => c.status !== 'Retired');
  const isTesting = shown.length > 0 && shown.every((c) => inTestMode(c.status));
  const shownGroups = groups.data ?? [];
  const cause = shownGroups.find((g) => g.reasonKey === search.reason && g.heldCause === (search.cause ?? null));
  const narrowed = [
    search.reason !== undefined || search.cause !== undefined || search.outcome !== undefined
      ? cause
        ? `one cause: ${cause.reason ?? groupTitle(cause)}`
        : 'one cause, which no message has now'
      : undefined,
    search.day && `received on ${formatDate(search.day)}`,
  ].filter((n) => n !== undefined);

  const columns: DataColumn<MessageItem>[] = [
    {
      id: 'received',
      header: 'Received',
      cell: (m) => (
        <Link
          to="/admin/interfaces/messages"
          search={{ ...search, item: m.id }}
          resetScroll={false}
          className={styles.open}
        >
          {when(m.receivedUtc)}
          {m.batchPosition !== null && `, no. ${count(m.batchPosition)}`}
        </Link>
      ),
      isRowHeader: true,
      phone: 'title',
      wraps: true,
      width: 13,
    },
    {
      id: 'outcome',
      header: 'Outcome',
      cell: (m) => <OutcomeMark outcome={m.outcome} messageTypeKey={m.messageTypeKey} />,
      phone: 'badge',
      width: 10,
    },
    ...(search.connection
      ? []
      : [{ id: 'connection', header: 'Connection', cell: (m: MessageItem) => m.connectionName, width: 10 }]),
    { id: 'reason', header: 'Why', cell: (m) => m.reason ?? '—', wraps: true, width: 16 },
    {
      id: 'call',
      header: 'Call',
      cell: (m) => m.callNumber ?? (m.recordWithheld ? 'One you may not see' : '—'),
      wraps: true,
      width: 8,
    },
    { id: 'tries', header: 'Tries', cell: (m) => count(m.tries), align: 'end', width: 4 },
  ];

  return (
    <>
      {chosen && inTestMode(chosen.status) && <TestModeBanner />}
      <nav aria-label="Breadcrumb" className={shared.breadcrumb}>
        <Link to="/admin/interfaces" search={{}}>
          Interfaces
        </Link>
        {chosen && (
          <>
            {' '}
            /{' '}
            <Link to="/admin/interfaces/connections/$connectionId" params={{ connectionId: chosen.id }}>
              {chosen.name}
            </Link>
          </>
        )}
      </nav>
      <PageHeader
        eyebrow="Interfaces"
        title="Messages"
        meta={`What ${chosen ? chosen.name : 'other systems'} sent, what goes there, and what became of it`}
        actions={
          <>
            {hasPermission(user, Permissions.interfaceAudit) && (
              <Link
                className={shared.secondaryLink}
                to="/admin/interfaces/ledger"
                search={chosen ? { connection: chosen.id } : {}}
              >
                What was sent
              </Link>
            )}
            {chosen && (
              <Link
                className={shared.secondaryLink}
                to="/admin/interfaces/connections/$connectionId/traffic"
                params={{ connectionId: chosen.id }}
                search={{}}
              >
                Messages by day
              </Link>
            )}
          </>
        }
      />
      {settingsError && <ProblemMessage error={settingsError} action="Could not load your agency's settings" />}
      {connections.error && <ProblemMessage error={connections.error} action="Could not load the connections" />}
      <div className={styles.filters}>
        <SelectField
          label="Connection"
          options={[
            { id: '', label: 'All that are not retired' },
            ...(connections.data ?? []).map((c) => ({
              id: c.id,
              label: c.status === 'Retired' ? `${c.name} (retired)` : c.name,
            })),
          ]}
          selectedKey={search.connection ?? ''}
          onSelectionChange={(id) => go({ ...everything, connection: id || undefined })}
        />
      </div>

      <div ref={outcome} tabIndex={-1} className={styles.notices}>
        {problem && (
          <ProblemMessage
            error={problem.error}
            action="Could not process them again"
            onDismiss={() => setProblem(undefined)}
          />
        )}
        {following && (
          <StatusMessage kind="info" title={following.text}>
            <p>You can leave this page: the work goes on.</p>
          </StatusMessage>
        )}
        {!following && notice && (
          <StatusMessage
            key={`${notice.title} ${notice.text}`}
            kind="success"
            title={notice.title}
            dismissible
            onDismiss={() => setNotice(undefined)}
          >
            {notice.text && <p>{notice.text}</p>}
          </StatusMessage>
        )}
        {sentBack && <FollowedBatch key={sentBack.batchId} {...sentBack} when={when} />}
      </div>

      <section ref={causes} tabIndex={-1} aria-labelledby="causes-title" className={styles.causes}>
        <h2 id="causes-title">Needs attention</h2>
        <ReadProblem
          key={search.connection ?? ''}
          query={groups}
          action="Could not load what needs attention"
          focusAfter={() => causes.current}
        />
        {!groups.data && !groups.error && <p role="status">Looking at the messages…</p>}
        {groups.data?.length === 0 && (
          <p className={styles.allWell}>
            <CheckCircle2 aria-hidden="true" />
            {list.data?.recordCallsLeftOut
              ? 'Nothing that came in is held or failed, and nothing you are told of waits.'
              : 'Nothing that came in is held, failed or waiting.'}
          </p>
        )}
        {shownGroups.length > 0 && (
          <ul className={styles.groups} aria-busy={groups.isPlaceholderData}>
            {shownGroups.map((g) => (
              <GroupCard
                key={groupKey(g)}
                group={g}
                when={when}
                showConnection={!search.connection}
                mayReplay={mayReplay}
                isSending={sending === groupKey(g)}
                isBusy={sending !== undefined || following?.connectionId === g.connectionId}
                onAsk={() => setAsking(g)}
                onLookAgain={() => void groups.refetch()}
                isLooking={groups.isFetching}
                onSee={() => {
                  go({
                    ...everything,
                    connection: g.connectionId,
                    day: undefined,
                    ...(g.outcome === 'Waiting'
                      ? { view: 'Waiting' }
                      : {
                          view: undefined,
                          outcome: g.outcome as 'Held' | 'Failed',
                          cause: (g.heldCause ?? undefined) as MessagesSearch['cause'],
                          reason: g.reasonKey ?? undefined,
                        }),
                  });
                  // The list is further down the page, and the press said to go there.
                  focusAfterDialog(() => listSection.current);
                }}
              />
            ))}
          </ul>
        )}
      </section>

      <DeliveriesSection
        connection={search.connection}
        mayReplay={mayReplay}
        mayAudit={hasPermission(user, Permissions.interfaceAudit)}
        when={when}
      />

      {!search.connection && <StateReportsSection when={when} />}

      <section ref={listSection} tabIndex={-1} aria-labelledby="list-title" className={styles.listSection}>
        <h2 id="list-title">The messages</h2>
        <Tabs
          label="Messages"
          selectedKey={params.view}
          onSelect={(key) =>
            go({ ...everything, view: key === 'NeedsPerson' ? undefined : (key as MessagesSearch['view']) })
          }
          tabs={views.map((v) => ({ key: v, label: viewLabels[v] }))}
        >
          <div className={styles.filters}>
            <DayField label="Received on" day={search.day} onDay={(day) => go({ day, page: undefined })} />
          </div>
          {narrowed.length > 0 && (
            <div className={styles.narrowed}>
              <p>Only {narrowed.join(', and ')}</p>
              <Button
                variant="quiet"
                onPress={() => {
                  go({ ...everything, day: undefined });
                  focusAfterDialog(() => listSection.current);
                }}
              >
                <X aria-hidden="true" />
                Show them all
              </Button>
            </div>
          )}
          <ReadProblem
            key={JSON.stringify(params)}
            query={list}
            action="Could not load the messages"
            focusAfter={() => listSection.current}
          />
          {!list.error && (
            <DataTable
              label="Messages, the last received first"
              columns={columns}
              rows={list.data?.items ?? []}
              rowKey={(m) => m.id}
              isLoading={!list.data}
              empty={narrowed.length > 0 ? 'No message is like that.' : emptyViews[params.view]}
            />
          )}
          {list.data && list.data.totalCount > 0 && (
            <Pager
              label="Message pages"
              page={list.data.pageNumber}
              pageSize={list.data.pageSize}
              totalCount={list.data.totalCount}
              onPageChange={(page) => go({ page })}
              onPageSizeChange={(size) => go({ size, page: undefined })}
            />
          )}
          {list.data && (
            <p className={styles.note}>
              Messages of the last {list.data.days} days: as long as{' '}
              {isTesting ? 'test messages are kept' : 'your agency keeps what they carried'}.
            </p>
          )}
          {list.data?.recordCallsLeftOut && params.view !== 'NeedsPerson' && (
            <p className={styles.note}>{callsLeftOut}</p>
          )}
        </Tabs>
      </section>

      <ConfirmDialog
        isOpen={asking !== undefined}
        title={asking ? `Process ${messageCount(Math.min(asking.canProcessAgain, mostAtOnce))} again?` : ''}
        confirmLabel="Process again"
        cancelLabel="Not now"
        confirmVariant="primary"
        onCancel={() => setAsking(undefined)}
        onConfirm={() => asking && void processAll(asking)}
      >
        <p>
          They go through with the fields and codes as they are matched now. What still cannot be used is held again,
          and nothing is added twice.
        </p>
        {asking && asking.canProcessAgain > mostAtOnce && (
          <p>
            {count(mostAtOnce)} go at once. Those left for the next time: {count(asking.canProcessAgain - mostAtOnce)}.
          </p>
        )}
        {asking && asking.canProcessAgain < asking.messages && (
          <p>
            {messageCount(asking.messages - asking.canProcessAgain)} cannot go: what they carried is no longer kept.
          </p>
        )}
      </ConfirmDialog>
      {search.item && settings && (
        <MessageDrawer
          key={search.item}
          messageId={search.item}
          when={when}
          onClose={() => {
            // The row it was opened from may have left the list, processed again: the focus has nowhere to go back to then.
            if (!list.data?.items.some((i) => i.id === search.item)) focusIfLost(() => listSection.current);
            go({ item: undefined });
          }}
          onOpen={(item) => go({ item })}
          onProcessAgain={processOne}
        />
      )}
    </>
  );
}

const emptyViews: Record<MessageView, string> = {
  NeedsPerson: 'No message needs a person.',
  Waiting: 'No message is waiting.',
  Done: 'No message has been worked through yet.',
  All: 'No message has been received.',
};

function GroupCard({
  group: g,
  when,
  showConnection,
  mayReplay,
  isSending,
  isBusy,
  onAsk,
  onSee,
  onLookAgain,
  isLooking,
}: {
  group: MessageGroup;
  when: (utc: string) => string;
  showConnection: boolean;
  mayReplay: boolean;
  isSending: boolean;
  isBusy: boolean;
  onAsk: () => void;
  onSee: () => void;
  onLookAgain: () => void;
  isLooking: boolean;
}) {
  const isWaiting = g.outcome === 'Waiting';
  const Icon = isWaiting && g.late === 0 ? Clock : AlertTriangle;
  const step = nextStep(g.outcome, g.heldCause, { isKept: g.isKept });
  const title = groupTitle(g);
  return (
    <li
      className={`${styles.group} ${g.outcome === 'Failed' || g.late > 0 ? styles.groupFailed : isWaiting ? '' : styles.groupHeld}`}
    >
      <Icon aria-hidden="true" />
      <div className={styles.groupText}>
        <h3>
          {title}
          {g.testMode && <span className={styles.testMark}>Test</span>}
        </h3>
        {g.reason && <p className={styles.reason}>{g.reason}</p>}
        {isWaiting && g.whyNot && <p>{g.whyNot} They go on then.</p>}
        {isWaiting && !g.whyNot && g.late === 0 && g.retrying === 0 && <p>They go on by themselves.</p>}
        {g.retrying > 0 && (
          <p>
            {count(g.retrying)} met a problem on our side. {g.retrying === 1 ? 'It is' : 'They are'} tried again by
            themselves, each time after a longer wait.
          </p>
        )}
        {g.late > 0 && (
          <p>
            {count(g.late)} should have been worked through by now. The part of the server that does it may have
            stopped: tell your administrator.
          </p>
        )}
        {step && <p>{step}</p>}
        <p className={styles.note}>
          {showConnection && `${g.connectionName}. `}
          {g.messages === 1
            ? `Received ${when(g.newestUtc)}`
            : `The first received ${when(g.oldestUtc)}, the last ${when(g.newestUtc)}`}
        </p>
        {!isWaiting && mayReplay && g.canProcessAgain === 0 && (
          <p className={styles.note}>
            They cannot be processed again. {g.isKept && g.whyNot ? g.whyNot : 'What they carried is no longer kept.'}
          </p>
        )}
        <div className={styles.actions}>
          {g.isKept && <FixLink connectionId={g.connectionId} outcome={g.outcome} cause={g.heldCause} />}
          {!isWaiting && mayReplay && g.canProcessAgain > 0 && (
            <Button isPending={isSending} isDisabled={isBusy && !isSending} onPress={onAsk}>
              <RotateCcw aria-hidden="true" />
              Process {count(Math.min(g.canProcessAgain, mostAtOnce))} again
            </Button>
          )}
          {isWaiting && !g.whyNot && (
            <Button isPending={isLooking} onPress={onLookAgain}>
              Look again
            </Button>
          )}
          <Button variant="quiet" aria-label={`See the messages: ${title}`} onPress={onSee}>
            See the messages
          </Button>
        </div>
      </div>
    </li>
  );
}

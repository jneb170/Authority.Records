// Incoming review (roadmap 1G.0 PR 8; the approved "Review queue" design): what other systems suggest for the agency's
// reports, the longest waiting first, and the one that is open beside it. Nothing is opened by itself, because opening one
// is an audited view of a call. The view, the kind, the page and the open one are in the URL.
import { useEffect, useRef, useState, type MouseEvent, type ReactNode } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { AlertTriangle, ArrowLeft, Clock } from 'lucide-react';
import { incomingCountsQuery } from '../../api/incoming';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { CheckboxField, SelectField } from '../../components/fields';
import { focusWhenPresent } from '../../components/focusAfterDialog';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { Tabs } from '../../components/Tabs';
import { utcInstant } from '../../time/zonedTime';
import {
  queueChanged,
  queuePageSize,
  queueQuery,
  views,
  type QueueParams,
  type SuggestionItem,
  type SuggestionKind,
  type View,
} from './api';
import { queueKeyOf, setKeysEnabled, useKeysEnabled } from './keys';
import {
  changedText,
  emptyViews,
  isAutomatic,
  kindLabels,
  leftLabel,
  rejectionLabels,
  reportName,
  titleOf,
  viewLabels,
  waitedFor,
  waitedForSpoken,
} from './labels';
import { nextAfter, type QueueSearch } from './listSearch';
import { SuggestionPanel, type Answer, type PanelActions } from './SuggestionPanel';
import styles from './incoming.module.css';

export function QueueScreen({ search }: { search: QueueSearch }) {
  const user = useCurrentUser();
  const navigate = useNavigate({ from: '/incoming' });
  const queryClient = useQueryClient();
  const params: QueueParams = {
    view: search.view ?? 'Open',
    kind: search.kind,
    page: search.page ?? 1,
    size: search.size ?? queuePageSize,
  };
  const { view } = params;
  const list = useQuery(queueQuery(params));
  const counts = useQuery(incomingCountsQuery).data;
  const items = list.data?.items ?? [];
  const openId = search.item;
  const at = items.findIndex((s) => s.id === openId);
  const pages = list.data ? Math.max(1, Math.ceil(list.data.totalCount / params.size)) : 1;

  const [answer, setAnswer] = useState<Answer>();
  const [atEnd, setAtEnd] = useState<'first' | 'last'>();
  const panel = useRef<PanelActions>(null);
  const region = useRef<HTMLDivElement>(null);
  const notice = useRef<HTMLDivElement>(null);
  const keysOn = useKeysEnabled();

  useEffect(() => {
    document.title = 'Incoming review — Authority Records';
  }, []);

  const go = (change: Partial<QueueSearch>, replace = false) =>
    navigate({ search: (prev: QueueSearch) => ({ ...prev, ...change }), replace });

  // Past an end of the page the next page is read first, then its nearest one is opened.
  const pick = useRef<{ page: number; which: 'first' | 'last' }>(undefined);
  /** The reviewer turns to another page, kind or view themselves: a jump they called off opens nothing there. */
  const turnTo = (change: Partial<QueueSearch>) => {
    if (panel.current?.isAnswering()) return;
    pick.current = undefined;
    void go({ ...change, item: undefined });
  };
  /** The router's link follows no prevented click: leaving now would lose what the server says to the open one's answer. */
  const stayWhileAnswering = (event: MouseEvent) => {
    if (panel.current?.isAnswering()) event.preventDefault();
  };
  useEffect(() => {
    const wanted = pick.current;
    if (!wanted || !list.data || list.isPlaceholderData || list.data.pageNumber !== wanted.page) return;
    pick.current = undefined;
    const found = wanted.which === 'first' ? list.data.items[0] : list.data.items.at(-1);
    if (found) void go({ item: found.id }, true);
    // `go` is new on every render; the page that landed is what this waits for.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [list.data, list.isPlaceholderData]);

  const move = (step: 1 | -1) => {
    if (!list.data || list.isPlaceholderData || panel.current?.isAnswering()) return;
    setAnswer(undefined);
    const next = at < 0 ? (step === 1 ? items[0] : items.at(-1)) : items[at + step];
    if (next) {
      setAtEnd(undefined);
      void go({ item: next.id }, openId !== undefined);
      return;
    }
    const page = params.page + step;
    if (items.length > 0 && page >= 1 && page <= pages) {
      pick.current = { page, which: step === 1 ? 'first' : 'last' };
      void go({ page, item: undefined }, true);
      return;
    }
    if (items.length > 0) setAtEnd(step === 1 ? 'last' : 'first');
  };

  // One listener on the page's main part, whose heading has the focus on arrival: the menu and any dialog are outside it,
  // so their keys never reach this.
  const onKey = useRef<(event: KeyboardEvent) => void>(undefined);
  useEffect(() => {
    onKey.current = (event) => {
      const key = keysOn ? queueKeyOf(event) : undefined;
      if (!key) return;
      event.preventDefault();
      if (key === 'next' || key === 'skip') move(1);
      else if (key === 'previous') move(-1);
      else panel.current?.[key]();
    };
  });
  useEffect(() => {
    const element = region.current?.closest('main') ?? region.current;
    const listen = (event: KeyboardEvent) => onKey.current?.(event);
    element?.addEventListener('keydown', listen);
    return () => element?.removeEventListener('keydown', listen);
  }, []);

  // What is on screen now, for an answer that waits for the list: undefined once the queue is left.
  const shown = useRef<QueueSearch>(undefined);
  useEffect(() => {
    shown.current = search;
    return () => {
      shown.current = undefined;
    };
  }, [search]);

  const onAnswered = async (done: Answer) => {
    const before = items;
    const answered = openId;
    setAnswer(done);
    setAtEnd(undefined);
    await queueChanged(queryClient);
    // The reviewer went somewhere else while the list was read (the report, another one, another view): they stay there.
    const now = shown.current;
    if (!now || now.item !== answered || (now.view ?? 'Open') !== view) return;
    const after = queryClient.getQueryData(queueQuery(params).queryKey)?.items ?? [];
    const next = view === 'Open' && answered ? nextAfter(before, answered, after) : undefined;
    // The last of the last page went: the page before it holds what is left.
    if (!next && after.length === 0 && params.page > 1) await go({ page: params.page - 1, item: undefined }, true);
    else await go({ item: next }, true);
    // With one more open its heading has the focus; with none, what was done does.
    if (!next) focusWhenPresent(() => notice.current);
  };

  const withheld = counts?.withheld ?? list.data?.withheld ?? 0;
  const queueLink = (
    <Link to="/incoming" search={{ ...search, item: undefined }} className={styles.back} onClick={stayWhileAnswering}>
      <ArrowLeft aria-hidden="true" />
      Back to the queue
    </Link>
  );

  return (
    <>
      <PageHeader
        eyebrow="Dispatch"
        title="Incoming review"
        meta="What other systems sent, for a person to accept or reject"
        actions={
          <Link className={styles.secondaryLink} to="/calls/import" search={{}} onClick={stayWhileAnswering}>
            Import a file
          </Link>
        }
      />
      {answer && (
        <div ref={notice} tabIndex={-1}>
          <AnswerNotice
            // A second answer in a row is a new message, so it is announced again.
            key={`${answer.kind} ${answer.title}`}
            answer={answer}
            onDismiss={() => setAnswer(undefined)}
            onLeave={stayWhileAnswering}
          />
        </div>
      )}
      <Tabs
        label="Suggestions"
        selectedKey={view}
        onSelect={(key) => {
          setAnswer(undefined);
          setAtEnd(undefined);
          turnTo({ view: key === 'Open' ? undefined : (key as View), page: undefined });
        }}
        tabs={views.map((v) => ({
          key: v,
          label: viewLabels[v],
          ...(v === 'Open' && counts
            ? { count: counts.open, alert: counts.overdue > 0 ? `${counts.overdue} waited too long` : undefined }
            : {}),
        }))}
      >
        {/* Focusable, so a press on its empty space keeps the focus, and with it the keys, in the queue. */}
        <div ref={region} tabIndex={-1} className={styles.queue} data-open={openId !== undefined}>
          <section className={styles.listPane} aria-label={`${viewLabels[view]}: the list`}>
            <SelectField
              label="Show"
              options={[
                { id: '', label: 'Everything' },
                { id: 'NewReport', label: 'New reports' },
                { id: 'ReportChange', label: 'Changes to reports' },
              ]}
              selectedKey={params.kind ?? ''}
              onSelectionChange={(k) =>
                turnTo({ kind: (k || undefined) as Exclude<SuggestionKind, 'Unknown'> | undefined, page: undefined })
              }
            />
            {withheld > 0 && view === 'Open' && (
              <p className={styles.note}>
                {withheld} more {withheld === 1 ? 'waits' : 'wait'} that your role may not see.
              </p>
            )}
            {list.error ? (
              <ProblemMessage error={list.error} action="Could not load the queue" />
            ) : !list.data ? (
              <p role="status">Loading the queue…</p>
            ) : items.length === 0 ? (
              <p className={styles.empty}>{params.kind ? 'None of this kind.' : emptyViews[view]}</p>
            ) : (
              <ol className={styles.list} aria-busy={list.isPlaceholderData}>
                {items.map((s) => (
                  <li key={s.id}>
                    <Link
                      to="/incoming"
                      search={{ ...search, item: s.id }}
                      className={styles.item}
                      aria-current={s.id === openId ? 'true' : undefined}
                      onClick={(event) => {
                        stayWhileAnswering(event);
                        if (event.defaultPrevented) return;
                        setAnswer(undefined);
                        setAtEnd(undefined);
                      }}
                    >
                      <ItemText item={s} view={view} now={list.dataUpdatedAt} />
                    </Link>
                  </li>
                ))}
              </ol>
            )}
            {list.data && list.data.totalCount > queuePageSize && (
              <Pager
                label="Queue pages"
                page={list.data.pageNumber}
                pageSize={list.data.pageSize}
                totalCount={list.data.totalCount}
                onPageChange={(page) => turnTo({ page })}
                onPageSizeChange={(size) => turnTo({ size, page: undefined })}
              />
            )}
            <div className={styles.keys}>
              <CheckboxField label="Single-letter keys" isSelected={keysOn} onChange={setKeysEnabled} />
              {keysOn && (
                <p className={styles.note}>
                  <kbd>J</kbd> next, <kbd>K</kbd> previous, <kbd>A</kbd> accept, <kbd>E</kbd> edit, <kbd>R</kbd> reject,{' '}
                  <kbd>S</kbd> skip. Not while you are typing.
                </p>
              )}
            </div>
          </section>
          <section className={styles.openPane} aria-label="The one that is open">
            {/* Always in the page, so what it comes to say is announced. */}
            <p role="status" className={styles.end}>
              {atEnd === 'last' && 'That was the last one.'}
              {atEnd === 'first' && 'That is the first one.'}
            </p>
            {openId ? (
              <SuggestionPanel
                key={openId}
                id={openId}
                actions={panel}
                onAnswered={(done) => void onAnswered(done)}
                onSkip={view === 'Open' ? () => move(1) : undefined}
                backToQueue={queueLink}
              />
            ) : (
              items.length > 0 && (
                <p className={styles.none}>
                  Choose one to compare it with your records.
                  {keysOn && (
                    <>
                      {' '}
                      <kbd>J</kbd> opens the first.
                    </>
                  )}
                  {!hasPermission(user, Permissions.incidentWrite) && ' Your role can reject, but not accept.'}
                </p>
              )
            )}
          </section>
        </div>
      </Tabs>
    </>
  );
}

function ItemText({ item: s, view, now }: { item: SuggestionItem; view: View; now: number }) {
  const waited = waitedFor(utcInstant(s.madeUtc), now);
  let last: ReactNode;
  if (view === 'Open') last = s.lastRefusal ? 'Tried before, not accepted' : leftLabel(s);
  else if (view === 'Rejected') last = s.rejection ? rejectionLabels[s.rejection] : undefined;
  else if (view === 'Accepted')
    last = s.answeredBy
      ? `By ${s.answeredBy}`
      : !isAutomatic(s)
        ? undefined
        : s.draftedFor
          ? `Draft started automatically for ${s.draftedFor}`
          : 'Changed automatically';
  else if (view === 'Undone') last = s.undoneBy ? `By ${s.undoneBy}` : undefined;
  return (
    <>
      <span className={styles.itemHead}>
        <span>{kindLabels[s.kind]}</span>
        {view === 'Open' && (
          <span className={s.overdue ? styles.overdue : styles.age}>
            {s.overdue ? <AlertTriangle aria-hidden="true" /> : <Clock aria-hidden="true" />}
            <span aria-hidden="true">
              {waited}
              {s.overdue && ', too long'}
            </span>
            <span className="sr-only">
              {' '}
              waiting {waitedForSpoken(waited)}
              {s.overdue && ', too long'}
            </span>
          </span>
        )}
      </span>
      <span className={styles.itemTitle}>{titleOf(s)}</span>
      {s.callAddress && <span className={styles.itemSub}>{s.callAddress}</span>}
      {s.kind === 'ReportChange' && (
        <span className={styles.itemSub}>
          {changedText(s.fields)}
          {(s.incidentNum || s.recordNumber) && `, incident ${reportName(s)}`}
        </span>
      )}
      {last && <span className={styles.itemSub}>{last}</span>}
    </>
  );
}

/** What was done, with the way to the report and to undoing it. */
function AnswerNotice({
  answer,
  onDismiss,
  onLeave,
}: {
  answer: Answer;
  onDismiss: () => void;
  onLeave: (event: MouseEvent) => void;
}) {
  if (answer.kind === 'accepted') {
    const { accepted } = answer;
    const isNew = accepted.kind === 'NewReport';
    return (
      <StatusMessage
        kind="success"
        title={`${answer.title}: ${isNew ? 'a draft report was started' : 'the report was changed'}`}
        dismissible
        onDismiss={onDismiss}
        actions={
          <>
            <Link
              className={styles.secondaryLink}
              to="/incidents/$incidentId"
              params={{ incidentId: accepted.incidentId }}
              search={{}}
              onClick={onLeave}
            >
              Open {accepted.recordNumber ? `incident ID ${accepted.recordNumber}` : 'the report'}
            </Link>
            <Link
              className={styles.secondaryLink}
              to="/incoming"
              search={{ view: 'Accepted', item: accepted.suggestionId }}
              onClick={(event) => {
                onLeave(event);
                if (!event.defaultPrevented) onDismiss();
              }}
            >
              Look at it again or undo it
            </Link>
          </>
        }
      />
    );
  }
  const title =
    answer.kind === 'rejected'
      ? `${answer.title}: rejected`
      : answer.kind === 'linked'
        ? `${answer.title}: linked to incident ${answer.report}`
        : `${answer.title}: undone. ${answer.madeReport ? 'The draft it started is deleted.' : 'The report has its earlier values back.'}`;
  return <StatusMessage kind="success" title={title} dismissible onDismiss={onDismiss} />;
}

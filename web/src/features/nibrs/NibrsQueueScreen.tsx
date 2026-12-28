// The NIBRS work queue (roadmap 1.2 PR 9; Documents/specs/1.2-nibrs-completion.md, "Work queue" and "UI"): the agency's
// reports the state accepted that have changed since, to resubmit, or that need deleting at the state, newest change
// first, a page at a time (GET /api/v1/nibrs/queue). The tab is in the URL (listSearch.ts). The server lists, and counts,
// only reports whose record this reader may read, and for a reader who cannot open every arrest and citation it does
// not say that an Arrestee segment changed; the screen shows what it is given. No acceptance or deletion is recorded
// here: each row opens its record's NIBRS section, which shows the report and records the state's answer (the React
// incident's, arrest's or citation's, labels.ts).
// "Check accepted reports again" re-evaluates the accepted reports this queue reaches (POST /nibrs/reports/recheck,
// roadmap 1.10N, D14 and the owner's ruling of 8 December 2026), correcting their stored status and change summary on
// the server, says what it found, and reads the queue again.
import { useEffect, useRef } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { RefreshCw } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { focusWhenPresent } from '../../components/focusAfterDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { Tabs } from '../../components/Tabs';
import { formatWallDate } from '../../time/wallClock';
import { formatInstant, formatInstantDate, utcInstant } from '../../time/zonedTime';
import { recordsCheckMark } from '../incidents/review/recordsCheckApi';
import {
  nibrsKeys,
  nibrsQueueQuery,
  nibrsSubmittedQueueQuery,
  recheckNibrsReports,
  type NibrsQueueItem,
  type NibrsRecheckResult,
  type NibrsSubmittedQueueItem,
} from './api';
import {
  acceptedNumberLabels,
  queueRowHref,
  emptyText,
  emptyTextOfReadable,
  isQueueStatus,
  reportTypeLabels,
  sourceLabels,
  statusActions,
  monthName,
  statusLabels,
  submissionActionLabels,
  tabLabels,
} from './labels';
import {
  queueTabs,
  toQueueParams,
  toSubmittedParams,
  type NibrsQueueSearch,
  type NibrsQueueView,
  type QueueTab,
} from './listSearch';
import { OutcomeBadge, ResultText } from './SubmissionParts';
import styles from './nibrs.module.css';

export function NibrsQueueScreen({ view }: { view: NibrsQueueView }) {
  const navigate = useNavigate({ from: '/nibrs/queue' });
  const { data: settings, error: settingsError } = useAgencySettings();
  // The first three tabs list accepted reports (GET /nibrs/queue); the others list submitted ones (.../queue/submitted).
  const submittedParams = toSubmittedParams(view);
  const accepted = useQuery({ ...nibrsQueueQuery(toQueueParams(view)), enabled: !submittedParams });
  const submitted = useQuery({
    ...nibrsSubmittedQueueQuery(submittedParams ?? { kind: 'AwaitingResponse', page: 1, size: 50 }),
    enabled: !!submittedParams,
  });
  const active = submittedParams ? submitted : accepted;
  const { data: page, error, isFetching } = active;
  const acceptedPage = accepted.data;
  const submittedPage = submitted.data;
  // The server lists only reports whose record type this reader may read, so an empty queue speaks for those only.
  const user = useCurrentUser();
  const readsEveryType = [Permissions.incidentRead, Permissions.arrestRead, Permissions.citationRead].every((p) =>
    hasPermission(user, p),
  );

  useEffect(() => {
    document.title = 'NIBRS work queue — Authority Records';
  }, []);

  const queryClient = useQueryClient();
  const outcomeRef = useRef<HTMLDivElement>(null);
  const recheck = useMutation({
    mutationFn: recheckNibrsReports,
    // A report it corrected may join or leave the queue: every tab and page is read again, and an incident's NIBRS view
    // already read (its report status) is read again when next shown.
    onSettled: () =>
      Promise.all([
        queryClient.invalidateQueries({ queryKey: nibrsKeys.all }),
        queryClient.invalidateQueries({ predicate: (q) => q.queryKey[0] === 'incidents' && q.queryKey[3] === 'nibrs' }),
      ]),
  });
  // The outcome takes the focus, so a keyboard or screen reader user hears it where the button was pressed.
  useEffect(() => {
    if (recheck.isSuccess || recheck.isError) focusWhenPresent(() => outcomeRef.current);
  }, [recheck.isSuccess, recheck.isError, recheck.submittedAt]);

  const go = (change: NibrsQueueSearch) =>
    void navigate({
      search: (prev: NibrsQueueSearch) => {
        const next = { ...prev, ...change };
        return { queue: next.queue, page: next.page, size: next.size };
      },
    });
  const select = (tab: QueueTab) => go({ queue: tab === 'all' ? undefined : tab, page: undefined });

  // Times in the agency's zone and clock; until the settings are read, none is guessed.
  const when = (utc: string | null | undefined) =>
    !utc ? '—' : settings ? formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat) : '…';

  const recordsMark = (i: NibrsQueueItem) =>
    recordsCheckMark(
      i.recordsCheckState,
      i.recordsSentBackAtUtc && settings
        ? formatInstantDate(utcInstant(i.recordsSentBackAtUtc), settings.timeZoneId)
        : undefined,
    );

  const columns: DataColumn<NibrsQueueItem>[] = [
    {
      id: 'record',
      header: 'Record',
      width: 11,
      wraps: true,
      isRowHeader: true,
      phone: 'title',
      cell: (i) => (
        <span className={styles.stack}>
          <span className={styles.recordLink}>
            {sourceLabels[i.sourceKind]} #{i.sourceRecordNumber}
            <span className="sr-only">, opens its NIBRS section</span>
          </span>
          {/* Records' check after approval (post-MVP item 14): a plain mark. Nothing here waits for the check. */}
          {recordsMark(i) && <span className={styles.muted}>{recordsMark(i)}</span>}
        </span>
      ),
    },
    {
      id: 'status',
      wraps: true,
      header: 'Status',
      width: 8,
      phone: 'badge',
      cell: (i) => <QueueStatus status={i.status} />,
    },
    {
      id: 'report',
      header: 'Report',
      width: 8,
      cell: (i) => (
        <span className={styles.stack}>
          <span>{reportTypeLabels[i.reportType]}</span>
          <span className={styles.muted}>
            <span className="sr-only">{acceptedNumberLabels[i.reportType]}: </span>
            <span className={styles.mono}>{i.acceptedNumber}</span>
          </span>
        </span>
      ),
    },
    {
      id: 'change',
      wraps: true,
      header: 'What changed',
      width: 12,
      cell: (i) => <span className={styles.summary}>{i.changeSummary ?? '—'}</span>,
    },
    { id: 'accepted', header: 'Accepted on', width: 7, cell: (i) => formatWallDate(i.acceptedOn) },
    {
      id: 'changed',
      header: 'Found changed',
      width: 11.5,
      cell: (i) => <span className={styles.when}>{when(i.changedAtUtc)}</span>,
    },
  ];

  // The submitted kinds: the report's item at the state, with its submission's month and sent date, and the state's numbers.
  const submittedColumns: DataColumn<NibrsSubmittedQueueItem>[] = [
    {
      id: 'record',
      header: 'Record',
      width: 8.5,
      isRowHeader: true,
      phone: 'title',
      cell: ({ item }) => (
        <span className={styles.stack}>
          <span>
            {item.sourceKind && item.sourceRecordNumber !== null
              ? `${sourceLabels[item.sourceKind]} #${item.sourceRecordNumber}`
              : submissionActionLabels[item.action]}
          </span>
          {item.reportType && <span className={styles.muted}>{reportTypeLabels[item.reportType]}</span>}
        </span>
      ),
    },
    {
      id: 'outcome',
      header: 'Outcome',
      width: 8,
      phone: 'badge',
      cell: ({ item }) => (
        <span className={styles.stack}>
          <OutcomeBadge outcome={item.outcome} />
          <span className={styles.muted}>{submissionActionLabels[item.action]}</span>
        </span>
      ),
    },
    {
      id: 'submission',
      header: 'Submission',
      width: 10,
      cell: (i) => (
        <span className={styles.stack}>
          <span>{monthName(i.reportingYear, i.reportingMonth)}</span>
          <span className={styles.muted}>
            #{i.sequence}
            {i.sentOn ? `, sent ${formatWallDate(i.sentOn)}` : ''}
          </span>
        </span>
      ),
    },
    {
      id: 'state',
      header: 'What the state said',
      width: 14,
      cell: ({ item }) =>
        item.results.length === 0 && item.resultsWithheld.length === 0 ? (
          <span className={styles.muted}>{item.outcome === 'Pending' ? 'Not answered yet' : '—'}</span>
        ) : (
          <ul className={styles.results}>
            {item.results.map((r, n) => (
              <li key={`${r.kind}-${r.number}-${r.responseLine ?? 'hand'}-${n}`}>
                <ResultText result={r} />
              </li>
            ))}
            {item.resultsWithheld.map((w) => (
              <li key={w} className={styles.muted}>
                {w}
              </li>
            ))}
          </ul>
        ),
    },
  ];

  const total = page?.totalCount;
  return (
    <>
      <PageHeader
        eyebrow="NIBRS"
        title="NIBRS work queue"
        meta={total !== undefined ? countText(total, view.tab) : 'Reports to resubmit or delete at the state'}
        actions={
          <Button onPress={() => recheck.mutate()} isDisabled={recheck.isPending}>
            <RefreshCw aria-hidden="true" />
            {recheck.isPending ? 'Checking accepted reports…' : 'Check accepted reports again'}
          </Button>
        }
      />
      {(recheck.isSuccess || recheck.isError) && (
        <div ref={outcomeRef} tabIndex={-1}>
          {recheck.isSuccess ? (
            <StatusMessage
              kind={recheck.data.failed ? 'warning' : 'success'}
              dismissible
              onDismiss={() => recheck.reset()}
            >
              {recheckText(recheck.data)}
            </StatusMessage>
          ) : (
            <ProblemMessage
              error={recheck.error}
              action="Could not check the accepted reports again"
              onDismiss={() => recheck.reset()}
            />
          )}
        </div>
      )}
      <p className={styles.note}>
        {submittedParams
          ? 'Reports sent to the state that are waiting for its answer, that it rejected, or on which it passed on an error after accepting them. Each opens its submission, where the item is listed with the state’s numbers and messages. Only reports of records you may open are listed.'
          : 'Reports the state accepted that have changed since, to resubmit, or that need deleting at the state, newest change first. Each opens its record’s NIBRS section, which shows the report and records the state’s acceptance or deletion. Only reports of records you may open are listed.'}
      </p>
      {settingsError !== undefined && settingsError !== null && (
        <ProblemMessage error={settingsError} action="Could not load your agency's settings" />
      )}
      <Tabs
        label="NIBRS work queue"
        tabs={queueTabs.map((t) => ({ key: t, label: tabLabels[t] }))}
        selectedKey={view.tab}
        onSelect={(key) => select(key as QueueTab)}
      >
        {error ? (
          <ProblemMessage error={error} action="Could not load the NIBRS work queue" />
        ) : (
          <div className={styles.listCard}>
            {submittedParams ? (
              <DataTable
                label={`NIBRS work queue: ${tabLabels[view.tab]}`}
                columns={submittedColumns}
                rows={submittedPage?.items ?? []}
                rowKey={(i) => i.item.itemId}
                // The row opens its submission's page, where the item is listed with the state's answer.
                rowHref={(i) => `/app/nibrs/submissions/${i.item.submissionId}`}
                isLoading={isFetching}
                empty={
                  page && page.totalCount > 0
                    ? 'No reports on this page.'
                    : (readsEveryType ? emptyText : emptyTextOfReadable)[view.tab]
                }
              />
            ) : (
              <DataTable
                label={`NIBRS work queue: ${tabLabels[view.tab]}`}
                columns={columns}
                rows={acceptedPage?.items ?? []}
                rowKey={(i) => i.reportId}
                // The whole row is the link: one tab stop, named for where it goes.
                rowHref={queueRowHref}
                isLoading={isFetching}
                // The server reads a page past the end as the last one, so this is only a page that emptied between
                // the server's count and its read: never say the queue is empty while the count says otherwise.
                empty={
                  page && page.totalCount > 0
                    ? 'No reports on this page.'
                    : (readsEveryType ? emptyText : emptyTextOfReadable)[view.tab]
                }
              />
            )}
            {page && (
              <Pager
                label="NIBRS work queue pages"
                page={page.pageNumber}
                pageSize={page.pageSize}
                totalCount={page.totalCount}
                onPageChange={(p) => go({ page: p })}
                onPageSizeChange={(size) => go({ size, page: undefined })}
              />
            )}
          </div>
        )}
      </Tabs>
    </>
  );
}

/**
 * "3 reports to resubmit or delete", "1 report to resubmit", "No reports to delete": what to do with the reports the
 * state accepted, never a claim about reports it has not been sent.
 */
function countText(total: number, tab: QueueTab): string {
  if (tab === 'awaiting' || tab === 'rejected' || tab === 'rejectedAfter') {
    const kind = {
      awaiting: 'awaiting the state',
      rejected: 'rejected by the state',
      rejectedAfter: 'rejected after acceptance',
    }[tab];
    return total === 0 ? `No reports ${kind}` : `${total.toLocaleString()} report${total === 1 ? '' : 's'} ${kind}`;
  }
  const what = tab === 'resubmit' ? 'to resubmit' : tab === 'delete' ? 'to delete' : 'to resubmit or delete';
  if (total === 0) return `No reports ${what}`;
  return `${total.toLocaleString()} report${total === 1 ? '' : 's'} ${what}`;
}

/**
 * "12 accepted reports checked, 2 changed." The reports that could not be rebuilt, counted among those checked, are named
 * as failures: they were left as they were and logged.
 */
function recheckText({ checked, changed, failed = 0 }: NibrsRecheckResult): string {
  const counted = `${checked.toLocaleString()} accepted report${checked === 1 ? '' : 's'} checked, ${changed.toLocaleString()} changed.`;
  return failed > 0
    ? `${counted} ${failed.toLocaleString()} of them could not be rebuilt and ${failed === 1 ? 'was' : 'were'} left as ${failed === 1 ? 'it was' : 'they were'}: try again, or report it if it keeps failing.`
    : counted;
}

/** The status as text on a tinted pill, with what to do; the colour only repeats the words. */
function QueueStatus({ status }: { status: string }) {
  if (!isQueueStatus(status)) return <span className={styles.badge}>{status}</span>;
  return (
    <span className={styles.stack}>
      <span className={`${styles.badge} ${status === 'DeletionNeeded' ? styles.deletion : styles.changed}`}>
        {statusLabels[status]}
      </span>
      <span className={styles.muted}>{statusActions[status]}</span>
    </span>
  );
}

// The Cases page: the classic queues as tabs with their counts (GET /cases/counts), one queue a page at a time
// (GET /cases, or POST /cases/search with typed text, which never goes in the URL), "My tasks", the supervisor's open
// caseload and the queue's CSV export (Documents/specs/web-cases.md, "Queues").
import { useEffect, useRef, useState, type FormEvent, type ReactNode } from 'react';
import { useQuery } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { Search, X } from 'lucide-react';
import { useAgencySettings, type AgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { ExportCsvButton } from '../../components/DownloadButtons';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { Tabs } from '../../components/Tabs';
import { TextField } from '../../components/fields';
import {
  caseCountsQuery,
  caseloadQuery,
  caseQueueQuery,
  exportCaseQueue,
  myTasksQuery,
  type CaseCounts,
  type CaseListItem,
  type CaseloadRow,
  type CaseQueueKey,
  type CaseTaskListItem,
} from './api';
import { ageText, dispositionLabel, factorLabel } from './caseCodes';
import { formatAgencyDate, formatInstantDate, daysSince } from './caseTime';
import { CaseStatusBadge } from './CaseStatusBadge';
import type { CaseListSearch } from './listSearch';
import { defaultTab, emptyQueue, queueDescription, queueTabs, tabLabels, type TabKey } from './queues';
import styles from './cases.module.css';

/** GetCasesPageQueryValidator: Search at most 200 characters. */
export const searchMaxLength = 200;

export interface CaseListParams {
  queue: TabKey | undefined;
  page: number;
  size: number;
}

export function CaseListScreen({ params }: { params: CaseListParams }) {
  const navigate = useNavigate({ from: '/cases' });
  const user = useCurrentUser();
  const isSupervisor = hasPermission(user, Permissions.caseSupervise);
  const { data: settings, error: settingsError } = useAgencySettings();
  const counts = useQuery(caseCountsQuery);
  // The typed search lives here, not in the URL (POST /cases/search). It stays as the user moves between tabs, as on
  // the classic page.
  const [search, setSearch] = useState<string | undefined>();

  useEffect(() => {
    document.title = 'Cases — Authority Records';
  }, []);

  // Without a tab in the URL the page chooses one from the counts, and chooses again on reload (decision 7).
  // The default is chosen once, from the first counts: a later refetch (on window focus, after another user's change)
  // must not move the user to another queue under their eyes.
  const [chosen, setChosen] = useState<TabKey>();
  if (!params.queue && !chosen && counts.data) setChosen(defaultTab(counts.data, isSupervisor));
  const tab: TabKey | undefined = params.queue ?? chosen;
  // Any change the user makes writes the tab into the URL with it, so a page or a size is never kept without its queue.
  const update = (change: Partial<CaseListSearch>) =>
    void navigate({ search: (prev: CaseListSearch) => ({ ...prev, queue: tab, ...change }) });

  return (
    <>
      <PageHeader
        eyebrow="Investigations"
        title="Cases"
        meta="Investigative follow-up: who has each case and where it stands"
        actions={
          tab &&
          tab !== 'tasks' && (
            <ExportCsvButton
              user={user}
              readPermission={Permissions.caseRead}
              exportList={exportCaseQueue({ queue: tab, search })}
              fallbackName="cases.csv"
            />
          )
        }
      />
      {settingsError !== undefined && settingsError !== null && (
        <ProblemMessage error={settingsError} action="Could not load your agency's settings" />
      )}
      {counts.error ? (
        <ProblemMessage error={counts.error} action="Could not load the case queues" />
      ) : !counts.data || !tab ? (
        <p className={styles.muted} role="status">
          Loading the case queues…
        </p>
      ) : (
        <Tabs
          label="Case queues"
          tabs={queueTabs(counts.data)}
          selectedKey={tab}
          onSelect={(key) => update({ queue: key as TabKey, page: undefined })}
        >
          <div className={styles.toolbar}>
            <p className={styles.description}>{queueDescription(tab, counts.data)}</p>
          </div>
          <SearchForm
            applied={search}
            onApply={(q) => {
              setSearch(q);
              if (params.page !== 1) update({ page: undefined });
            }}
          />
          {tab === 'tasks' ? (
            <TaskQueue search={search} />
          ) : (
            <CaseQueueTable
              queue={tab}
              page={params.page}
              size={params.size}
              search={search}
              counts={counts.data}
              settings={settings}
              userId={user.userId}
              onPage={(page, size) => update({ page, size })}
            />
          )}
        </Tabs>
      )}
      {isSupervisor && <Caseload />}
    </>
  );
}

/** Applies on Search or Enter, never on each keystroke; Clear puts the focus back in the box. */
function SearchForm({ applied, onApply }: { applied: string | undefined; onApply: (q: string | undefined) => void }) {
  const [value, setValue] = useState(applied ?? '');
  const box = useRef<HTMLInputElement & HTMLTextAreaElement>(null);
  const submit = (event: FormEvent) => {
    event.preventDefault();
    onApply(value.trim() || undefined);
  };
  return (
    <form role="search" aria-label="Search cases" className={styles.search} onSubmit={submit}>
      <TextField
        label="Case number or summary"
        inputRef={box}
        type="search"
        value={value}
        onChange={setValue}
        maxLength={searchMaxLength}
      />
      <Button type="submit">
        <Search aria-hidden="true" />
        Search
      </Button>
      {applied && (
        <Button
          variant="secondary"
          onPress={() => {
            setValue('');
            onApply(undefined);
            box.current?.focus();
          }}
        >
          <X aria-hidden="true" />
          Clear
        </Button>
      )}
    </form>
  );
}

/** The case's incident number as the classic queues show it, "#n" when the incident has none. */
export const caseNumber = (c: { incidentNum: string; incidentRecordNumber: number }) =>
  c.incidentNum.trim() || `#${c.incidentRecordNumber}`;

function Flag({ tone, children }: { tone: 'danger' | 'info' | 'warning' | 'neutral'; children: ReactNode }) {
  const cls = {
    danger: styles.flagDanger,
    info: styles.flagInfo,
    warning: styles.flagWarning,
    neutral: styles.flagNeutral,
  }[tone];
  return <span className={`${styles.flag} ${cls}`}>{children}</span>;
}

function EmptyQueue({ tab, searched }: { tab: TabKey; searched: boolean }) {
  if (searched) return <>No cases in this queue match your search.</>;
  const { message, detail } = emptyQueue(tab);
  return (
    <span className={styles.empty}>
      <span>{message}</span>
      {detail && <span className={styles.muted}>{detail}</span>}
    </span>
  );
}

interface CaseQueueTableProps {
  queue: CaseQueueKey;
  page: number;
  size: number;
  search: string | undefined;
  counts: CaseCounts;
  settings: AgencySettings | undefined;
  userId: string;
  onPage: (page: number, size: number) => void;
}

function CaseQueueTable({ queue, page, size, search, counts, settings, userId, onPage }: CaseQueueTableProps) {
  const { data, error, isFetching } = useQuery(caseQueueQuery({ queue, page, size, search }));
  if (error) return <ProblemMessage error={error} action="Could not load the cases" />;
  const columns = queueColumns(queue, { counts, settings, userId });
  return (
    <div className={styles.listCard}>
      <DataTable
        label={`Cases: ${tabLabels[queue]}`}
        columns={columns}
        rows={data?.items ?? []}
        rowKey={(c) => c.id}
        rowHref={(c) => `/app/cases/${c.id}${queue === 'filing' ? '#filing' : ''}`}
        isLoading={isFetching}
        empty={<EmptyQueue tab={queue} searched={Boolean(search)} />}
      />
      {data && (
        <Pager
          label="Case pages"
          page={data.pageNumber}
          pageSize={data.pageSize}
          totalCount={data.totalCount}
          onPageChange={(p) => onPage(p, size)}
          onPageSizeChange={(s) => onPage(1, s)}
        />
      )}
    </div>
  );
}

interface ColumnContext {
  counts: CaseCounts;
  settings: AgencySettings | undefined;
  userId: string;
}

/** The columns each queue shows, as the classic queue tables (CaseList.razor). */
export function queueColumns(queue: CaseQueueKey, ctx: ColumnContext): DataColumn<CaseListItem>[] {
  const date = (utc: string) => (ctx.settings ? formatInstantDate(utc, ctx.settings.timeZoneId) : '…');
  const caseColumn = (badges: boolean): DataColumn<CaseListItem> => ({
    id: 'case',
    header: 'Case',
    width: 7,
    isRowHeader: true,
    phone: 'title',
    cell: (c) => (
      <>
        <span className={styles.caseNum}>{caseNumber(c)}</span>
        {badges && <CaseBadges row={c} queue={queue} />}
      </>
    ),
  });
  const summary: DataColumn<CaseListItem> = {
    id: 'summary',
    header: 'Summary',
    width: 14,
    cell: (c) => (
      <span className={styles.summary} title={c.incidentSummary}>
        {c.incidentSummary || '—'}
      </span>
    ),
  };
  const investigator: DataColumn<CaseListItem> = {
    id: 'investigator',
    header: 'Investigator',
    width: 9,
    cell: (c) => (
      <span className={styles.stack}>
        {c.primaryInvestigatorName ? (
          <span>{c.primaryInvestigatorName}</span>
        ) : (
          <span className={styles.warn}>Unassigned</span>
        )}
        {c.assignedUnitName && <span className={styles.muted}>{c.assignedUnitName}</span>}
      </span>
    ),
  };

  switch (queue) {
    case 'screening':
      return [
        caseColumn(false),
        summary,
        {
          id: 'offense',
          header: 'Offense',
          width: 10,
          cell: (c) =>
            c.topOffense ? (
              <span className={styles.stack}>
                <span>{c.topOffense}</span>
                {c.isFelony ? (
                  <span>
                    <Flag tone="danger">Felony</Flag>
                  </span>
                ) : (
                  c.topOffenseLevel && <span className={styles.muted}>{c.topOffenseLevel}</span>
                )}
              </span>
            ) : (
              <span className={styles.muted}>No charge linked</span>
            ),
        },
        {
          id: 'solvability',
          header: 'Solvability',
          width: 14,
          cell: (c) =>
            typeof c.solvabilityScore === 'number' ? (
              <span className={styles.stack}>
                <span className={c.belowScreeningThreshold ? styles.warn : styles.strong}>
                  {scoreText(c.solvabilityScore, ctx.counts.solvabilityWeighted)}
                  {c.belowScreeningThreshold && (
                    <>
                      {' '}
                      <Flag tone="neutral">Below threshold</Flag>
                      <span className={styles.muted}> Under the agency's solvability threshold. Advice only.</span>
                    </>
                  )}
                </span>
                {c.solvabilityFactors && c.solvabilityFactors.length > 0 && (
                  <span className={styles.muted}>{c.solvabilityFactors.map(factorLabel).join(', ')}</span>
                )}
              </span>
            ) : (
              <span className={styles.muted}>Not recorded</span>
            ),
        },
        { id: 'waiting', header: 'Waiting', width: 6, cell: (c) => ageText(c.ageDays) },
      ];
    case 'approvals':
      return [
        caseColumn(false),
        summary,
        {
          id: 'askedFor',
          header: 'Asked for',
          width: 8,
          cell: (c) => (
            <span className={styles.stack}>
              <span className={styles.strong}>{c.pendingRequestKind === 'Suspend' ? 'Suspend' : 'Close'}</span>
              <span className={styles.muted}>{dispositionLabel(c.pendingRequestDisposition)}</span>
            </span>
          ),
        },
        {
          id: 'askedBy',
          header: 'Asked by',
          width: 8,
          cell: (c) => (
            <span className={styles.stack}>
              <span>
                {c.pendingRequestedByName ?? 'Unknown user'}
                {(c.pendingRequestedByUserId === ctx.userId || c.primaryInvestigatorUserId === ctx.userId) && (
                  <>
                    {' '}
                    <Flag tone="neutral">{c.pendingRequestedByUserId === ctx.userId ? 'You asked' : 'Your case'}</Flag>
                  </>
                )}
              </span>
              {c.pendingRequestedByUserId !== c.primaryInvestigatorUserId && c.primaryInvestigatorName && (
                <span className={styles.muted}>Investigator: {c.primaryInvestigatorName}</span>
              )}
            </span>
          ),
        },
        {
          id: 'waiting',
          header: 'Waiting',
          width: 6,
          cell: (c) => (c.pendingRequestedAtUtc ? ageText(daysSince(c.pendingRequestedAtUtc)) : '—'),
        },
      ];
    case 'filing':
      return [
        caseColumn(false),
        summary,
        {
          id: 'toFile',
          header: 'To file',
          width: 6,
          cell: (c) => {
            const lines = [
              c.filingDraftCount && c.filingDraftCount > 0 ? 'Draft filing' : undefined,
              c.filingNeedsRefiling ? 'Returned: refile' : undefined,
              c.unfiledArrestAtUtc ? 'Arrest not filed' : undefined,
              c.filingsAwaitingDecision && c.filingsAwaitingDecision > 0
                ? `${c.filingsAwaitingDecision} with the prosecutor`
                : undefined,
            ].filter((x): x is string => Boolean(x));
            // The only reason may be withheld (an unfiled arrest, for a reader who cannot read arrests): say only
            // that it is to file, never that nothing is.
            return lines.length > 0 ? (
              <span className={styles.stack}>
                {lines.map((l) => (
                  <span key={l}>{l}</span>
                ))}
              </span>
            ) : (
              'To file'
            );
          },
        },
        {
          id: 'custody',
          header: 'Custody',
          width: 9,
          cell: (c) =>
            typeof c.daysInCustodyUnfiled === 'number' ? (
              <span className={styles.stack}>
                <span className={c.isInCustodyFilingOverdue === true ? styles.warn : undefined}>
                  In custody {ageText(c.daysInCustodyUnfiled)}
                </span>
                {c.isInCustodyFilingOverdue === true && (
                  <span className={styles.muted}>
                    Past the deadline of {ctx.counts.inCustodyFilingDays} days from the arrest
                  </span>
                )}
              </span>
            ) : c.unfiledArrestAtUtc ? (
              `Arrested ${ageText(daysSince(c.unfiledArrestAtUtc))} ago`
            ) : (
              '—'
            ),
        },
        investigator,
      ];
    default: {
      const ended = queue === 'closed' || queue === 'suspended';
      return [
        caseColumn(true),
        summary,
        {
          id: 'status',
          header: 'Status',
          width: 7,
          phone: 'badge',
          cell: (c) => (
            <span className={styles.stack}>
              <span>
                <CaseStatusBadge status={c.status} />
              </span>
              {c.disposition && <span className={styles.muted}>{dispositionLabel(c.disposition)}</span>}
            </span>
          ),
        },
        investigator,
        {
          id: 'age',
          header: ended ? 'Ended' : 'Age',
          width: 6,
          cell: (c) => (ended ? date(c.statusChangedAtUtc) : ageText(c.ageDays)),
        },
        {
          id: 'inStatus',
          header: queue === 'stalled' ? 'Quiet for' : queue === 'overdue' ? 'Overdue' : 'In status',
          width: 6.5,
          cell: (c) =>
            queue === 'stalled' && typeof c.daysSinceActivity === 'number' ? (
              <span className={styles.warn}>{ageText(c.daysSinceActivity)}</span>
            ) : queue === 'overdue' ? (
              <span className={styles.stack}>
                {c.hasOverdueTask && c.nextTaskDueOn && <span>Task due {formatAgencyDate(c.nextTaskDueOn)}</span>}
                {c.isSupplementOverdue && c.supplementDueOn && (
                  <span>Supplement due {formatAgencyDate(c.supplementDueOn)}</span>
                )}
              </span>
            ) : (
              ageText(c.daysInStatus)
            ),
        },
        {
          id: 'lastActivity',
          header: 'Last activity',
          width: 9,
          cell: (c) =>
            c.lastActivityAtUtc ? (
              <span className={c.isStalled ? styles.warn : undefined}>
                {date(c.lastActivityAtUtc)}
                {c.isStalled && ' (no recent activity)'}
              </span>
            ) : (
              <span className={styles.muted}>None</span>
            ),
        },
      ];
    }
  }
}

function CaseBadges({ row, queue }: { row: CaseListItem; queue: CaseQueueKey }) {
  const overdue = row.isOverdue === true && queue !== 'overdue';
  const awaiting = row.awaitingApproval === true;
  const returned = !awaiting && Boolean(row.requestReturnedAtUtc);
  if (!overdue && !awaiting && !returned) return null;
  return (
    <span className={styles.badges}>
      {overdue && <Flag tone="danger">Overdue</Flag>}
      {awaiting && <Flag tone="info">Awaiting approval</Flag>}
      {returned && <Flag tone="warning">Returned</Flag>}
    </span>
  );
}

/** "3 factors", or "7 points" when the agency weights them (CaseList.razor, ScoreText). */
export function scoreText(score: number, weighted: boolean | undefined) {
  return weighted ? `${score} ${score === 1 ? 'point' : 'points'}` : `${score} ${score === 1 ? 'factor' : 'factors'}`;
}

/** My tasks: every open task given to the user (up to 500), filtered on screen by the search, as the classic tab. */
function TaskQueue({ search }: { search: string | undefined }) {
  const { data, error, isFetching } = useQuery(myTasksQuery);
  if (error) return <ProblemMessage error={error} action="Could not load your tasks" />;
  const rows = filterTasks(data ?? [], search);
  const columns: DataColumn<CaseTaskListItem>[] = [
    {
      id: 'due',
      header: 'Due',
      width: 6,
      cell: (t) => (
        <span className={styles.stack}>
          <span className={t.task.isOverdue ? styles.warn : undefined}>{formatAgencyDate(t.task.dueOn)}</span>
          {t.task.isOverdue && <span className={styles.warn}>{ageText(t.task.daysOverdue)} overdue</span>}
        </span>
      ),
    },
    {
      id: 'task',
      header: 'Task',
      width: 12,
      isRowHeader: true,
      phone: 'title',
      cell: (t) => (
        <span className={styles.stack}>
          <span className={styles.strong}>{t.task.typeLabel}</span>
          <span className={styles.summary} title={t.task.instructions}>
            {t.task.instructions}
          </span>
        </span>
      ),
    },
    { id: 'case', header: 'Case', width: 7, cell: (t) => <span className={styles.caseNum}>{caseNumber(t)}</span> },
    {
      id: 'summary',
      header: 'Summary',
      width: 14,
      cell: (t) => (
        <span className={styles.summary} title={t.incidentSummary}>
          {t.incidentSummary || '—'}
        </span>
      ),
    },
    { id: 'investigator', header: 'Investigator', width: 9, cell: (t) => t.primaryInvestigatorName ?? 'Unassigned' },
  ];
  return (
    <DataTable
      label="My tasks"
      columns={columns}
      rows={rows}
      rowKey={(t) => t.task.id}
      rowHref={(t) => `/app/cases/${t.task.caseId}`}
      isLoading={isFetching}
      empty={<EmptyQueue tab="tasks" searched={Boolean(search)} />}
    />
  );
}

/** The classic tab's filter: the case number, the summary, the task's type or its instructions, ignoring case. */
export function filterTasks(rows: CaseTaskListItem[], search: string | undefined): CaseTaskListItem[] {
  const term = search?.trim().toLowerCase();
  if (!term) return rows;
  return rows.filter((t) =>
    [t.incidentNum, t.incidentSummary, t.task.typeLabel, t.task.instructions].some((v) =>
      v.toLowerCase().includes(term),
    ),
  );
}

/** For a supervisor: each person's open cases (GET /cases/caseload). Counts, not a ranking. */
function Caseload() {
  const { data, error } = useQuery(caseloadQuery);
  const columns: DataColumn<CaseloadRow>[] = [
    { id: 'person', header: 'Person', width: 10, isRowHeader: true, phone: 'title', cell: (r) => r.investigatorName },
    { id: 'active', header: 'Active', align: 'end', cell: (r) => r.active },
    { id: 'pending', header: 'Pending', align: 'end', cell: (r) => r.pending },
    {
      id: 'quiet',
      header: 'Quiet',
      align: 'end',
      cell: (r) => <span className={r.stalled > 0 ? styles.warn : undefined}>{r.stalled}</span>,
    },
    {
      id: 'overdue',
      header: 'Overdue',
      align: 'end',
      cell: (r) => <span className={r.overdue > 0 ? styles.warn : undefined}>{r.overdue}</span>,
    },
    { id: 'oldest', header: 'Oldest', align: 'end', cell: (r) => (r.total > 0 ? `${r.oldestDays}d` : '—') },
  ];
  return (
    <section className={`${styles.card} ${styles.section}`} aria-labelledby="caseload-title">
      <h2 id="caseload-title" className={styles.cardTitle}>
        Open caseload
      </h2>
      <p className={styles.cardLead}>
        Open cases per person who can hold them. Counts, not a ranking: case mix differs between units.
      </p>
      {error ? (
        <ProblemMessage error={error} action="Could not load the caseload" />
      ) : (
        <DataTable
          label="Open caseload"
          columns={columns}
          rows={data ?? []}
          rowKey={(r) => r.investigatorUserId}
          isLoading={!data}
          empty="Nobody in this agency can hold cases yet. Give users the Investigator, Officer or Supervisor role."
        />
      )}
    </section>
  );
}

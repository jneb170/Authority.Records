// Records' list of approved reports to check (post-MVP item 14; Documents/specs/records-review.md): "To check", the
// oldest approval first, and "With the officer", the reports Records sent back that nobody has changed or answered yet.
// By unit, officer and age; the tab and the filters are in the address. The list is worked out by the server from the
// reports as they stand, and it lists, and counts, only reports this reader may open and their incident.records-check
// reaches. A report the reader wrote or approved is listed with why somebody else checks it. Each row opens its report,
// where the check is recorded. The page exists only while the agency has the check on (routes.tsx).
import { useEffect } from 'react';
import { useQuery } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { useAgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { Tabs } from '../../components/Tabs';
import { SelectField } from '../../components/fields';
import { formatInstant, formatInstantDate, utcInstant } from '../../time/zonedTime';
import { unitsQuery } from '../cases/api';
import { toListParams, type RecordsCheckSearch } from './recordsCheckSearch';
import { recordsCheckListQuery, type RecordsCheckListItem, type RecordsCheckTab } from './review/recordsCheckApi';
import styles from './recordsCheck.module.css';

const tabLabels: Record<RecordsCheckTab, string> = { ToCheck: 'To check', WithOfficer: 'With the officer' };

/** The ages the list can be narrowed to: approved at least this many days ago. */
const ages = [3, 7, 14, 30];

/** Why a report is in "To check", in the list's words. */
export function dueText(item: RecordsCheckListItem): string {
  if (item.dueReason === 'Answered')
    return `Officer answered${item.lastAnswerLabel ? `: ${item.lastAnswerLabel}` : ''}`;
  if (item.dueReason === 'Changed') return 'Changed since Records last looked';
  return 'New';
}

export function RecordsCheckScreen({ search }: { search: RecordsCheckSearch }) {
  const navigate = useNavigate({ from: '/incidents/records-check' });
  const user = useCurrentUser();
  const { data: settings, error: settingsError } = useAgencySettings();
  const params = toListParams(search);
  const { data: page, error, isFetching } = useQuery(recordsCheckListQuery(params));
  // The agency's units are read under config.read; without it the list still shows each report's unit.
  const { data: units } = useQuery({ ...unitsQuery, enabled: hasPermission(user, Permissions.configRead) });

  useEffect(() => {
    document.title = 'Reports for Records to check — Authority Records';
  }, []);

  const go = (change: RecordsCheckSearch) =>
    void navigate({
      search: (prev: RecordsCheckSearch) => {
        const next = { ...prev, ...change };
        return {
          list: next.list,
          unit: next.unit,
          officer: next.officer,
          age: next.age,
          page: next.page,
          size: next.size,
        };
      },
    });

  // Times in the agency's zone and clock; until the settings are read, none is guessed.
  const when = (utc: string | null | undefined) =>
    !utc ? '—' : settings ? formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat) : '…';
  const dateOf = (utc: string) => (settings ? formatInstantDate(utcInstant(utc), settings.timeZoneId) : '…');

  const tab = params.list;
  const columns: DataColumn<RecordsCheckListItem>[] = [
    {
      id: 'report',
      header: 'Report',
      width: 8,
      isRowHeader: true,
      phone: 'title',
      cell: (i) => <span className={styles.mono}>{i.incidentNum.trim() || `#${i.recordNumber}`}</span>,
    },
    tab === 'ToCheck'
      ? {
          id: 'why',
          header: 'Why it is here',
          width: 16,
          wraps: true,
          cell: (i) => (
            <span className={styles.stack}>
              <span>{dueText(i)}</span>
              {i.dueReason === 'Answered' && i.lastNote && (
                <span className={`${styles.muted} ${styles.words}`}>{i.lastNote}</span>
              )}
              {i.cannotCheckReason && <span className={styles.muted}>{i.cannotCheckReason}</span>}
            </span>
          ),
        }
      : {
          id: 'sent',
          header: 'Sent back',
          width: 18,
          wraps: true,
          cell: (i) => (
            <span className={styles.stack}>
              <span>
                {i.lastAtUtc ? dateOf(i.lastAtUtc) : '—'}
                {i.lastByName ? ` by ${i.lastByName}` : ''}
              </span>
              {i.lastNote && <span className={`${styles.muted} ${styles.words}`}>{i.lastNote}</span>}
            </span>
          ),
        },
    {
      id: 'description',
      header: 'Description',
      width: 14,
      wraps: true,
      cell: (i) => i.description || '—',
    },
    { id: 'officer', header: 'Officer', width: 9, cell: (i) => i.officerName ?? '—' },
    { id: 'unit', header: 'Unit', width: 8, cell: (i) => i.unitName ?? '—' },
    {
      id: 'approved',
      header: 'Approved',
      width: 11.5,
      cell: (i) => <span className={styles.when}>{when(i.approvedAtUtc)}</span>,
    },
  ];

  // The officers the server names for this list, and the one chosen even when no report of theirs is left in it.
  const officers = page?.officers ?? [];
  const officerOptions = [
    { id: '', label: 'Any officer' },
    ...officers.map((o) => ({ id: o.userId, label: o.name })),
    ...(search.officer && !officers.some((o) => o.userId === search.officer)
      ? [{ id: search.officer, label: 'The officer chosen' }]
      : []),
  ];
  const unitOptions = [
    { id: '', label: 'Any unit' },
    ...(units ?? []).map((u) => ({ id: u.id, label: u.name })),
    ...(search.unit && !(units ?? []).some((u) => u.id === search.unit)
      ? [{ id: search.unit, label: 'The unit chosen' }]
      : []),
  ];

  const total = page?.totalCount;
  const filtered = Boolean(search.unit || search.officer || search.age);
  return (
    <>
      <PageHeader
        eyebrow="Incidents"
        title="Reports for Records to check"
        meta={total === undefined ? 'Approved reports, the oldest approval first' : countText(total, tab)}
      />
      <p className={styles.note}>
        {tab === 'ToCheck'
          ? 'Approved reports Records has not checked as they stand, the oldest approval first. A report returns here when a supplement or a change is added, and when its officer answers. Nothing waits for the check. Only reports you may open are listed.'
          : 'Reports Records sent back for a correction. Each stays approved, and returns to “To check” when it is changed or its officer answers. Only reports you may open are listed.'}
      </p>
      {settingsError !== undefined && settingsError !== null && (
        <ProblemMessage error={settingsError} action="Could not load your agency's settings" />
      )}
      <div className={styles.filters} role="group" aria-label="Narrow the list">
        <SelectField
          label="Unit"
          options={unitOptions}
          selectedKey={search.unit ?? ''}
          onSelectionChange={(unit) => go({ unit: unit ? String(unit) : undefined, page: undefined })}
        />
        <SelectField
          label="Officer"
          options={officerOptions}
          selectedKey={search.officer ?? ''}
          onSelectionChange={(officer) => go({ officer: officer ? String(officer) : undefined, page: undefined })}
        />
        <SelectField
          label="Approved"
          options={[
            { id: '', label: 'Any time' },
            ...ages.map((days) => ({ id: String(days), label: `${days} days ago or more` })),
            ...(search.age && !ages.includes(search.age)
              ? [{ id: String(search.age), label: `${search.age} days ago or more` }]
              : []),
          ]}
          selectedKey={search.age ? String(search.age) : ''}
          onSelectionChange={(age) => go({ age: age ? Number(age) : undefined, page: undefined })}
        />
      </div>
      <Tabs
        label="Records check lists"
        tabs={(['ToCheck', 'WithOfficer'] as const).map((key) => ({
          key,
          label: tabLabels[key],
          count: page ? (key === 'ToCheck' ? page.toCheckCount : page.withOfficerCount) : undefined,
        }))}
        selectedKey={tab}
        onSelect={(key) => go({ list: key === 'WithOfficer' ? 'with-officer' : undefined, page: undefined })}
      >
        {error ? (
          <ProblemMessage error={error} action="Could not load the reports for Records to check" />
        ) : (
          <div className={styles.listCard}>
            <DataTable
              label={`Reports for Records to check: ${tabLabels[tab]}`}
              columns={columns}
              rows={page?.items ?? []}
              rowKey={(i) => i.incidentId}
              // The whole row is the link: one tab stop, named for the report it opens.
              rowHref={(i) => `/app/incidents/${i.incidentId}`}
              isLoading={isFetching}
              empty={
                page && page.totalCount > 0
                  ? 'No reports on this page.'
                  : filtered
                    ? 'No report matches these filters.'
                    : tab === 'ToCheck'
                      ? 'Nothing waits for Records to check.'
                      : 'No report is with its officer for a correction.'
              }
            />
            {page && page.totalCount > 0 && (
              <Pager
                label="Pages of reports for Records to check"
                page={page.pageNumber}
                pageSize={page.pageSize}
                totalCount={page.totalCount}
                onPageChange={(p) => go({ page: p === 1 ? undefined : p })}
                onPageSizeChange={(size) => go({ size: size === 50 ? undefined : size, page: undefined })}
              />
            )}
          </div>
        )}
      </Tabs>
    </>
  );
}

/** "3 reports to check", "1 report with the officer", "No reports to check". */
function countText(total: number, tab: RecordsCheckTab): string {
  const what = tab === 'ToCheck' ? 'to check' : 'with the officer';
  if (total === 0) return `No reports ${what}`;
  return `${total.toLocaleString()} report${total === 1 ? '' : 's'} ${what}`;
}

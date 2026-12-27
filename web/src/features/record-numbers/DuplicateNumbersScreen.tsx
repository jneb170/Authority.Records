// The numbers that two or more incidents, arrests or citations share (roadmap 3.10), for whoever may correct a report's number. They are from before
// the server refused a second use. Nothing is changed here: each record is opened and given another number there. The page is in the URL.
import { useEffect } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { formatWallDate } from '../../time/wallClock';
import { recordRoute, statusText } from '../pins/api';
import { duplicateNumbersQuery, type DuplicateNumber } from './api';
import type { DuplicateNumbersSearch } from './duplicateNumbers';
import styles from './recordNumbers.module.css';

const columns: DataColumn<DuplicateNumber>[] = [
  {
    id: 'number',
    header: 'Number',
    width: 10,
    isRowHeader: true,
    phone: 'title',
    cell: ({ records }) => <span className={styles.number}>{records[0]?.number}</span>,
  },
  { id: 'type', header: 'Kind', width: 7, phone: 'badge', cell: ({ recordType }) => recordType },
  {
    id: 'records',
    header: 'Records that have it',
    width: 24,
    wraps: true,
    cell: ({ recordType, recordCount, records }) => (
      <ul className={styles.records}>
        {records.map((r) => (
          <li key={r.id}>
            <Link className="standaloneLink" to={recordRoute({ recordType, recordId: r.id })}>
              {recordType} record {r.recordNumber}
            </Link>
            <span className={styles.about}>{[r.on && formatWallDate(r.on), statusText(r.status)].filter(Boolean).join(', ')}</span>
          </li>
        ))}
        {recordCount > records.length && (
          <li className={styles.about}>and {(recordCount - records.length).toLocaleString()} more: search for the number to find them</li>
        )}
      </ul>
    ),
  },
];

export function DuplicateNumbersScreen({ search }: { search: DuplicateNumbersSearch }) {
  const navigate = useNavigate({ from: '/record-numbers/duplicates' });
  const { data: page, error, isFetching } = useQuery(duplicateNumbersQuery(search.page ?? 1, search.size ?? 50));

  useEffect(() => {
    document.title = 'Duplicate numbers — Authority Records';
  }, []);

  const go = (change: DuplicateNumbersSearch) =>
    void navigate({ search: (before: DuplicateNumbersSearch) => ({ ...before, ...change }) });

  return (
    <>
      <PageHeader
        eyebrow="Records"
        title="Duplicate numbers"
        meta="Incidents, arrests or citations with the same number. Open a record to give it another. A closed arrest or citation, or a voided or archived report, can’t be changed."
      />
      {error ? (
        <ProblemMessage error={error} action="Could not load the duplicate numbers" />
      ) : (
        <div className={styles.listCard}>
          <DataTable
            label="Duplicate numbers"
            columns={columns}
            rows={page?.items ?? []}
            rowKey={({ records }) => records[0]?.id ?? ''}
            isLoading={isFetching}
            empty="No two records you can open share a number."
          />
          {page && page.totalCount > 0 && (
            <Pager
              label="Duplicate number pages"
              page={page.pageNumber}
              pageSize={page.pageSize}
              totalCount={page.totalCount}
              onPageChange={(p) => go({ page: p })}
              onPageSizeChange={(size) => go({ size, page: undefined })}
            />
          )}
        </div>
      )}
    </>
  );
}

// What waits for this user to review (roadmap 1.17 PR 8b, D11), the longest waiting first, with when each was submitted. The server
// leaves out what the review would refuse: contacts outside the reviewer's scope, and their own unless the agency lets authors
// approve their own reports. What waits for anybody is the list's "Waiting for a review" filter. Each is reviewed or returned on its
// own page.
import { useEffect } from 'react';
import { useQuery } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { useAgencySettings } from '../../api/agency';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { fieldContactOptionsQuery, reviewQueueQuery, type FieldContactListItem } from './api';
import { contactColumns, pickColumns } from './contactColumns';
import { ContactPages } from './ContactPages';
import styles from './field-contacts.module.css';

export function FieldContactReviewScreen({ page, size }: { page: number; size: number }) {
  const navigate = useNavigate({ from: '/field-contacts/review' });
  const { data: settings } = useAgencySettings();
  const { data: options } = useQuery(fieldContactOptionsQuery());
  const { data: queue, error, isFetching } = useQuery(reviewQueueQuery(page, size));

  useEffect(() => {
    document.title = 'Field contacts waiting for a review — Authority Records';
  }, []);

  const when = (at: string) =>
    settings ? formatInstant(utcInstant(at), settings.timeZoneId, settings.timeDisplayFormat) : '…';
  const submitted: DataColumn<FieldContactListItem> = {
    id: 'submitted',
    header: 'Submitted',
    width: 11.5,
    cell: (c) => (c.submittedAtUtc ? when(c.submittedAtUtc) : '—'),
  };
  const total = queue?.totalCount;

  return (
    <>
      <PageHeader
        eyebrow="Field contacts"
        title="Waiting for a review"
        meta={
          total === undefined
            ? 'Submitted contacts for you to review, the longest waiting first'
            : `${total.toLocaleString()} ${total === 1 ? 'contact waits' : 'contacts wait'} for you, the longest first`
        }
      />
      <ContactPages />
      {error ? (
        <ProblemMessage error={error} action="Could not load what waits for a review" />
      ) : (
        <div className={styles.listCard}>
          <DataTable
            label="Field contacts waiting for a review"
            columns={[
              ...pickColumns(
                contactColumns(options, when),
                'recordNumber',
                'when',
                'kind',
                'person',
                'place',
                'officer',
              ),
              submitted,
            ]}
            rows={queue?.items ?? []}
            rowKey={(c) => c.id}
            rowHref={(c) => `/app/field-contacts/${c.id}`}
            isLoading={isFetching}
            empty="Nothing waits for you to review. The list’s “Waiting for a review” filter shows what waits for anybody."
          />
          {queue && queue.totalCount > 0 && (
            <Pager
              label="Pages of contacts waiting for a review"
              page={queue.pageNumber}
              pageSize={queue.pageSize}
              totalCount={queue.totalCount}
              onPageChange={(p) => void navigate({ search: { page: p === 1 ? undefined : p, size: sizeOf(size) } })}
              onPageSizeChange={(s) => void navigate({ search: { size: sizeOf(s) } })}
            />
          )}
        </div>
      )}
    </>
  );
}

/** The usual size is left out of the address. */
const sizeOf = (size: number) => (size === 50 ? undefined : size);

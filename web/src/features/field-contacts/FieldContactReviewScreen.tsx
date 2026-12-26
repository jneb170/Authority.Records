// What waits for a reviewer (roadmap 1.17 PR 8b, D11): the submitted contacts the agency sends to its reviewers and nobody has
// reviewed yet, with when each was submitted. It is the list asked that way, so it shows the same contacts to the same people; each
// is reviewed or returned on its own page, which says whose review it takes.
import { useEffect } from 'react';
import { useQuery } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { useAgencySettings } from '../../api/agency';
import { useCurrentUser } from '../../auth/session';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { fieldContactListQuery, fieldContactOptionsQuery, type FieldContactListItem } from './api';
import { contactColumns, pickColumns } from './contactColumns';
import { ContactPages } from './ContactPages';
import { withDefaults } from './listSearch';
import styles from './field-contacts.module.css';

export function FieldContactReviewScreen({ page, size }: { page: number; size: number }) {
  const navigate = useNavigate({ from: '/field-contacts/review' });
  const user = useCurrentUser();
  const { data: settings } = useAgencySettings();
  const { data: options } = useQuery(fieldContactOptionsQuery());
  const {
    data: queue,
    error,
    isFetching,
  } = useQuery(fieldContactListQuery(withDefaults({ waiting: true, page, size }), user.userId));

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
            ? 'Submitted contacts nobody has reviewed yet'
            : `${total.toLocaleString()} ${total === 1 ? 'contact waits' : 'contacts wait'}`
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
            empty="Nothing waits for a review."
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

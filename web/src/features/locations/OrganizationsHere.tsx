// "Organizations here" on a location (roadmap 1.13 PR 5b; D16): the open organizations whose premises it is today, each
// with its current key holders and emergency contacts and their phones, a contact due for review marked. The dispatcher's
// question "whose is this place, and who has the keys", answered from GET /locations/{id}/organizations, which passes
// every name through the name index's filter and names each one shown in its audit row. Read only: contacts are changed
// on the organization's page.
import { useState } from 'react';
import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { ReviewState } from '../names/organizations/organizationText';
import { personText } from '../names/organizations/peopleApi';
import styles from './locations.module.css';

export type LocationOrganization = components['schemas']['LocationOrganizationDto'];

/** A page holds every organization of nearly any address; a mall or a campus pages. */
export const organizationsHerePageSize = 25;

/** Under `locations` and keyed by the location, so the location's own refresh reads it again too. */
export const locationOrganizationsQuery = (locationId: string, page: number, pageSize: number) => ({
  queryKey: ['locations', 'organizations', locationId, page, pageSize] as const,
  queryFn: ({ signal }: { signal: AbortSignal }) =>
    unwrap(() =>
      api.GET('/api/v1/locations/{id}/organizations', {
        signal,
        params: { path: { id: locationId }, query: { page, pageSize } },
      }),
    ),
  // Read again each time the screen opens: a rename, a premises change or a contact saved on the organization's own
  // screen changes this list without touching the location.
  staleTime: 0,
});

export function OrganizationsHere({ locationId }: { locationId: string }) {
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(organizationsHerePageSize);
  const { data, error, isPlaceholderData } = useQuery({
    ...locationOrganizationsQuery(locationId, page, pageSize),
    placeholderData: keepPreviousData,
  });
  const items = data?.items ?? [];
  const total = data?.totalCount ?? 0;
  // The server answers a page past the end with its last page: the pager follows the page it answered.
  if (data && !isPlaceholderData && data.pageNumber >= 1 && data.pageNumber !== page) setPage(data.pageNumber);
  return (
    <section className={styles.card} aria-labelledby="organizations-here">
      <h2 id="organizations-here" tabIndex={-1} className={styles.cardTitle}>
        Organizations here {data && <span className={styles.muted}>{total}</span>}
      </h2>
      {/* A failed read again keeps the list it had, with the error above it. */}
      {error && <ProblemMessage error={error} action="Could not load the organizations at this location" />}
      {!data ? (
        !error && <p aria-busy="true">Loading the organizations…</p>
      ) : items.length === 0 ? (
        <p className={styles.muted}>No open organization has its premises here.</p>
      ) : (
        <>
          <p className={styles.muted}>
            Open organizations whose premises this is, with whom to call after hours. Contacts are kept on each
            organization’s page.
          </p>
          <ul className={styles.orgList} aria-labelledby="organizations-here">
            {items.map((o) => (
              <li key={o.nameId} className={styles.orgItem}>
                <p className={styles.orgName}>
                  <Link to="/names/$nameId" params={{ nameId: o.nameId }}>
                    {o.name}
                  </Link>
                  <span className={styles.muted}>No. {o.recordNumber}</span>
                  {o.organizationTypeLabel && <span className={styles.muted}>{o.organizationTypeLabel}</span>}
                </p>
                {o.phone && (
                  <p className={styles.orgPhone}>
                    Phone: <span className={styles.mono}>{o.phone}</span>
                  </p>
                )}
                {o.contacts.length === 0 ? (
                  <p className={styles.muted}>No key holder or emergency contact is recorded.</p>
                ) : (
                  <ul className={styles.orgContacts} aria-label={`Key holders and emergency contacts of ${o.name}`}>
                    {o.contacts.map((c) => (
                      <li key={c.contactItemId}>
                        <span className={styles.orgContactHead}>
                          <strong>{c.roleLabel}</strong>{' '}
                          <Link to="/names/$nameId" params={{ nameId: c.nameId }}>
                            {personText(c)}
                          </Link>
                        </span>
                        <span>
                          {c.phone ? (
                            <>
                              After hours: <span className={styles.mono}>{c.phone}</span>
                            </>
                          ) : c.namePhone ? (
                            <>
                              Phone: <span className={styles.mono}>{c.namePhone}</span>
                            </>
                          ) : (
                            'No phone recorded'
                          )}
                        </span>
                        <ReviewState reviewedOn={c.reviewedOn} dueForReviewSince={c.dueForReviewSince} />
                      </li>
                    ))}
                  </ul>
                )}
              </li>
            ))}
          </ul>
          {total > pageSize && (
            <Pager
              label="Organization pages"
              page={page}
              pageSize={pageSize}
              totalCount={total}
              onPageChange={setPage}
              onPageSizeChange={(size) => {
                setPageSize(size);
                setPage(1);
              }}
            />
          )}
        </>
      )}
    </section>
  );
}

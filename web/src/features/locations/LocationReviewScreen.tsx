// The locations to look at (roadmap 1.12, D26 and D28): hazard notes whose review is due, addresses nobody has verified, points that
// cannot be read or lie in no area. The tab and page are in the URL; the server lists (POST /api/v1/locations/review-queue), and each row
// says why it is there and what settles it. Verify is offered on the row where that is all it takes; the rest is done on the location.
import { useEffect, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { BadgeCheck, RefreshCw } from 'lucide-react';
import { useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { focusIfLost } from '../../components/focusAfterDialog';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { Tabs } from '../../components/Tabs';
import {
  locationKeys,
  refreshLocations,
  reviewQueueQuery,
  verifyLocation,
  type Location,
  type ReviewQueueItem,
  type ReviewQueuePage,
} from './api';
import { streetWithUnit } from './address';
import {
  afterVerifying,
  canVerifyFor,
  hasNoteReason,
  reasonsOf,
  reviewReasons,
  reviewTabs,
  type ReviewSearch,
  type ReviewTab,
} from './reviewReasons';
import styles from './locations.module.css';

const nameOf = (l: Location) => streetWithUnit(l) || `Location ${l.recordNumber}`;

export function LocationReviewScreen({ search }: { search: ReviewSearch }) {
  const navigate = useNavigate({ from: '/locations/review' });
  const queryClient = useQueryClient();
  const user = useCurrentUser();
  const tab = search.show ?? 'all';
  const params = {
    reasons: reviewTabs.find((t) => t.key === tab)?.reasons,
    page: search.page ?? 1,
    size: search.size ?? 50,
  };
  const { data: page, error, isFetching, refetch } = useQuery(reviewQueueQuery(params));
  const [sending, setSending] = useState<string>();
  const [problem, setProblem] = useState<{ error: unknown; of: string }>();
  const [said, setSaid] = useState('');
  const list = useRef<HTMLDivElement>(null);

  useEffect(() => {
    document.title = 'Location review — Authority Records';
  }, []);

  const go = (change: ReviewSearch) => void navigate({ search: (before: ReviewSearch) => ({ ...before, ...change }) });
  const select = (key: string) => {
    setProblem(undefined);
    setSaid('');
    go({ show: key === 'all' ? undefined : (key as ReviewTab), page: undefined });
  };

  const verify = async (item: ReviewQueueItem) => {
    if (sending) return;
    const { location } = item;
    setSending(location.id);
    setProblem(undefined);
    setSaid('');
    // Where the next row's button will be, once this row has gone.
    const buttons = () => [...(list.current?.querySelectorAll<HTMLElement>('button[data-verify]') ?? [])];
    const at = Math.max(
      0,
      (page?.items ?? []).filter(canVerifyFor).findIndex((i) => i.location.id === location.id),
    );
    try {
      const verified = (await verifyLocation(location, user.userId)) ?? location;
      const key = locationKeys.reviewQueue(params);
      queryClient.setQueryData<ReviewQueuePage>(
        key,
        (shown) => shown && afterVerifying(shown, verified, params.reasons),
      );
      // Not put in the cache: it was read back under the lock that has since been let go, and would open as locked.
      void queryClient.invalidateQueries({ queryKey: locationKeys.detail(location.id) });
      // The row goes at once; the queue is read again behind it, so that the pages after this one skip nothing.
      void queryClient.invalidateQueries({ queryKey: locationKeys.reviewQueues });
      void queryClient.invalidateQueries({ queryKey: locationKeys.lists });
      setSaid(`${nameOf(location)} verified.`);
      focusIfLost(() => buttons()[at] ?? buttons().at(-1) ?? document.querySelector<HTMLElement>('h1'));
    } catch (e) {
      setProblem({ error: e, of: nameOf(location) });
      await refreshLocations(queryClient);
      // The button was off meanwhile, which can lose the focus.
      focusIfLost(() => buttons()[at] ?? document.querySelector<HTMLElement>('h1'));
    } finally {
      setSending(undefined);
    }
  };

  const columns: DataColumn<ReviewQueueItem>[] = [
    {
      id: 'location',
      header: 'Location',
      width: 14,
      isRowHeader: true,
      phone: 'title',
      cell: ({ location }) => <span className={styles.address}>{nameOf(location)}</span>,
    },
    {
      id: 'why',
      header: 'Why it is here',
      width: 20,
      wraps: true,
      cell: (item) => (
        <ul className={styles.reasons}>
          {reasonsOf(item).map((r) => (
            <li key={r}>
              {reviewReasons[r].label}
              {/* What was typed: it may say enough to find the place without opening each one. */}
              {r === 'CoordinatesUnreadable' && item.location.legacyCoordinatesText && (
                <>
                  , recorded as <q>{item.location.legacyCoordinatesText}</q>
                </>
              )}
              : <span className={styles.muted}>{reviewReasons[r].toDo}</span>
            </li>
          ))}
        </ul>
      ),
    },
    { id: 'city', header: 'City', width: 7, cell: ({ location }) => location.city || '—' },
    {
      id: 'recordNumber',
      header: 'Record #',
      width: 5.5,
      cell: ({ location }) => <span className={styles.mono}>{location.recordNumber}</span>,
    },
    {
      id: 'verify',
      header: 'Verify',
      width: 7,
      wraps: true,
      cell: (item) =>
        canVerifyFor(item) ? (
          <Button
            variant="secondary"
            data-verify=""
            isDisabled={sending !== undefined}
            onPress={() => void verify(item)}
            aria-label={`Verify ${nameOf(item.location)}`}
          >
            <BadgeCheck aria-hidden="true" />
            Verify
          </Button>
        ) : (
          <span className={styles.muted}>Open it</span>
        ),
    },
  ];

  return (
    <>
      <nav aria-label="Breadcrumb" className={styles.breadcrumb}>
        <ol>
          <li>
            <Link to="/locations" search={{}}>
              Locations
            </Link>
          </li>
          <li aria-current="page">Review</li>
        </ol>
      </nav>
      <PageHeader
        eyebrow="Master Location Index"
        title="Location review"
        meta="Places to check: hazard notes due for review first, then the newest location."
        actions={
          <Button variant="secondary" isDisabled={isFetching} onPress={() => void refetch()}>
            <RefreshCw aria-hidden="true" />
            Read again
          </Button>
        }
      />
      <p role="status" className={said ? styles.reviewSaid : 'sr-only'}>
        {said}
      </p>
      {problem && (
        <ProblemMessage
          error={problem.error}
          action={`Could not verify ${problem.of}`}
          onDismiss={() => setProblem(undefined)}
        />
      )}
      <Tabs
        label="What to check"
        tabs={reviewTabs.map(({ key, label }) => ({ key, label }))}
        selectedKey={tab}
        onSelect={select}
      >
        {error ? (
          <ProblemMessage error={error} action="Could not load the locations to review" />
        ) : (
          <div ref={list} className={styles.listCard}>
            <DataTable
              label="Locations to review"
              columns={columns}
              rows={page?.items ?? []}
              rowKey={({ location }) => location.id}
              rowHref={(item) => `/app/locations/${item.location.id}${hasNoteReason(item) ? '?notes=past' : ''}`}
              isLoading={isFetching}
              empty="Nothing to review here."
            />
            {page && page.totalCount > 0 && (
              <Pager
                label="Review pages"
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

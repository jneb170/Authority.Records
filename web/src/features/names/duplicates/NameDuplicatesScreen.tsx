// The possible duplicate queue of the Master Name Index (classic retirement B9; the Blazor NameDuplicates page, LEITSC
// section 2): pairs of names the background scan thinks may be the same person or business, strongest first, with both
// names and the evidence for and against. A reviewer (name.merge) opens a pair on the merge screen, marks it as not the
// same (later scans leave it alone), or puts a pair so marked back on the queue; "Scan now" scans what changed since the
// last scan. The tab and page are in the URL (duplicatesSearch.ts). The server lists only pairs whose two names the
// reviewer may see, and gives the last scan's counts only when the index hides no name from them (roadmap 1.3, D15).
import { useEffect, useRef, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { ChevronLeft, ChevronRight, ExternalLink, GitMerge, RefreshCw, Undo2, X } from 'lucide-react';
import { useAgencySettings } from '../../../api/agency';
import { Permissions } from '../../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../../auth/session';
import { Button } from '../../../components/Button';
import { strengthLabel } from '../../../components/DuplicateReview';
import { focusWhenPresent } from '../../../components/focusAfterDialog';
import { PageHeader } from '../../../components/PageHeader';
import { ProblemMessage } from '../../../components/ProblemMessage';
import { StatusMessage } from '../../../components/StatusMessage';
import { Tabs } from '../../../components/Tabs';
import { formatInstant, utcInstant } from '../../../time/zonedTime';
import { displayNamesQuery } from '../api';
import {
  dismissDuplicate,
  duplicateKeys,
  duplicatePageQuery,
  duplicatePageSize,
  duplicateStatuses,
  reopenDuplicate,
  scanDuplicates,
  type DuplicatePair,
  type DuplicateSide,
  type DuplicateStatus,
} from './duplicatesApi';
import { duplicatesSearchOf, type DuplicatesView } from './duplicatesSearch';
import { birthDate, displayName, lastScanText, rangeText, scanText, type QueueOutcome } from './duplicateText';
import { EvidenceList } from './Evidence';
import styles from './duplicates.module.css';

const tabLabels: Record<DuplicateStatus, string> = {
  Open: 'To review',
  Dismissed: 'Not the same',
  Closed: 'No longer matching',
  Merged: 'Merged',
};

const empty: Record<DuplicateStatus, { title: string; text: string }> = {
  Open: {
    title: 'Nothing to review',
    text: 'The duplicate scan has not found any names that look like the same person or business.',
  },
  Dismissed: { title: 'No pairs marked as not the same', text: 'Pairs appear here once they leave the review queue.' },
  Closed: { title: 'No pairs that stopped matching', text: 'Pairs appear here once they leave the review queue.' },
  Merged: { title: 'No pairs merged', text: 'Pairs appear here once they leave the review queue.' },
};

export function NameDuplicatesScreen({ view }: { view: DuplicatesView }) {
  const navigate = useNavigate({ from: '/names/duplicates' });
  const user = useCurrentUser();
  const canOpenNames = hasPermission(user, Permissions.nameRead);
  const { data: settings, error: settingsError } = useAgencySettings();
  const queryClient = useQueryClient();
  const { data: page, error, isFetching, isPlaceholderData } = useQuery(duplicatePageQuery(view.status, view.page));
  // Who reviewed a pair, by name, for a user who may read display names (records.read), as the merge history does.
  const reviewers =
    hasPermission(user, Permissions.recordsRead) && page
      ? [...new Set(page.items.map((p) => p.reviewedByUserId).filter((id): id is string => Boolean(id)))].sort()
      : [];
  const { data: reviewerNames } = useQuery(displayNamesQuery(reviewers));

  useEffect(() => {
    document.title = 'Possible duplicate names — Authority Records';
  }, []);

  const go = (next: DuplicatesView, replace = false) => void navigate({ search: duplicatesSearchOf(next), replace });

  // A page that emptied (its last pair decided) goes back to the last page there is, without a history entry.
  const lastPage = page ? Math.max(1, Math.ceil(page.totalCount / duplicatePageSize)) : 1;
  useEffect(() => {
    if (page && !isPlaceholderData && page.items.length === 0 && view.page > lastPage)
      go({ ...view, page: lastPage }, true);
    // eslint-disable-next-line react-hooks/exhaustive-deps -- only when the page read changes
  }, [page, isPlaceholderData, lastPage, view.page]);

  // What the last action did: said where it was pressed's card went (the pair leaves the tab), so it takes the focus.
  const [outcome, setOutcome] = useState<QueueOutcome>();
  const [outcomeAt, setOutcomeAt] = useState(0);
  const outcomeRef = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (outcomeAt > 0) focusWhenPresent(() => outcomeRef.current);
  }, [outcomeAt]);
  const tell = (next: QueueOutcome) => {
    setOutcome(next);
    setOutcomeAt((n) => n + 1);
  };
  const readAgain = () => queryClient.invalidateQueries({ queryKey: duplicateKeys.all });

  const scan = useMutation({
    mutationFn: scanDuplicates,
    onMutate: () => setOutcome(undefined),
    onSuccess: (result) => tell(scanText(result)),
    onError: (e) => tell({ kind: 'error', error: e, action: 'Could not scan for possible duplicates' }),
    onSettled: readAgain,
  });

  const [deciding, setDeciding] = useState<string>();
  const decide = useMutation({
    mutationFn: ({ pair, dismiss }: { pair: DuplicatePair; dismiss: boolean }) =>
      dismiss ? dismissDuplicate(pair.id) : reopenDuplicate(pair.id),
    onMutate: ({ pair }) => {
      setOutcome(undefined);
      setDeciding(pair.id);
    },
    onSuccess: (_, { dismiss }) =>
      tell({
        kind: 'success',
        text: dismiss ? 'Marked as not the same. Later scans will leave this pair alone.' : 'Put back on the queue.',
      }),
    onError: (e, { dismiss }) =>
      tell({
        kind: 'error',
        error: e,
        action: dismiss ? 'Could not mark the pair as not the same' : 'Could not put the pair back on the queue',
      }),
    // The pair stays shown, "Saving…", until the queue is read again, so it is never offered twice meanwhile.
    onSettled: async () => {
      await readAgain();
      setDeciding(undefined);
    },
  });

  // Times in the agency's zone and clock; until the settings are read, none is guessed.
  const when = (utc: string) =>
    settings ? formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat) : '…';
  const by = (id: string | null | undefined) => (id && reviewerNames?.[id] ? ` by ${reviewerNames[id]}` : '');

  return (
    <>
      <PageHeader
        eyebrow="Names"
        title="Possible duplicate names"
        meta="Pairs of names the duplicate scan thinks may be the same person or business. Compare them side by side, then merge them or mark them as not the same."
        actions={
          <Button onPress={() => scan.mutate()} isDisabled={scan.isPending}>
            <RefreshCw aria-hidden="true" />
            {scan.isPending ? 'Scanning…' : 'Scan now'}
          </Button>
        }
      />
      {outcome && (
        <div ref={outcomeRef} tabIndex={-1}>
          {outcome.kind === 'error' ? (
            <ProblemMessage error={outcome.error} action={outcome.action} onDismiss={() => setOutcome(undefined)} />
          ) : (
            <StatusMessage kind={outcome.kind} dismissible onDismiss={() => setOutcome(undefined)}>
              {outcome.text}
            </StatusMessage>
          )}
        </div>
      )}
      {settingsError !== undefined && settingsError !== null && (
        <ProblemMessage error={settingsError} action="Could not load your agency's settings" />
      )}
      {page && <p className={styles.muted}>{lastScanText(page, when)}</p>}
      <Tabs
        label="Possible duplicate queues"
        tabs={duplicateStatuses.map((s) => ({
          key: s,
          label: tabLabels[s],
          count: s === 'Open' ? page?.openCount : undefined,
        }))}
        selectedKey={view.status}
        onSelect={(key) => go({ status: key as DuplicateStatus, page: 1 })}
      >
        {error && !page ? (
          <ProblemMessage error={error} action="Could not load the possible duplicates" />
        ) : !page ? (
          <p className={styles.muted} role="status">
            Loading…
          </p>
        ) : (
          <div className={styles.stack}>
            {error && <ProblemMessage error={error} action="Could not read the possible duplicates again" />}
            {page.items.length === 0 ? (
              <div role="status">
                <p>
                  <strong>{page.totalCount > 0 ? 'No pairs on this page' : empty[view.status].title}</strong>
                </p>
                {page.totalCount === 0 && <p className={styles.muted}>{empty[view.status].text}</p>}
              </div>
            ) : (
              <ul className={styles.pairs} aria-label={`Possible duplicates: ${tabLabels[view.status]}`}>
                {page.items.map((pair) => (
                  <PairCard
                    key={pair.id}
                    pair={pair}
                    when={when}
                    by={by}
                    canOpenNames={canOpenNames}
                    busy={deciding === pair.id}
                    // One decision at a time: the queue is read again after each.
                    disabled={deciding !== undefined}
                    onDismiss={() => decide.mutate({ pair, dismiss: true })}
                    onReopen={() => decide.mutate({ pair, dismiss: false })}
                  />
                ))}
              </ul>
            )}
            {page.totalCount > duplicatePageSize && (
              <nav aria-label="Possible duplicate pages" className={styles.pages}>
                <Button
                  aria-label="Previous page"
                  isDisabled={view.page <= 1 || isFetching}
                  onPress={() => go({ ...view, page: view.page - 1 })}
                >
                  <ChevronLeft aria-hidden="true" />
                </Button>
                <span className={styles.muted} aria-live="polite">
                  {rangeText(view.page, page.totalCount)}
                </span>
                <Button
                  aria-label="Next page"
                  isDisabled={view.page >= lastPage || isFetching}
                  onPress={() => go({ ...view, page: view.page + 1 })}
                >
                  <ChevronRight aria-hidden="true" />
                </Button>
              </nav>
            )}
          </div>
        )}
      </Tabs>
    </>
  );
}

function PairCard({
  pair,
  when,
  by,
  canOpenNames,
  busy,
  disabled,
  onDismiss,
  onReopen,
}: {
  pair: DuplicatePair;
  when: (utc: string) => string;
  by: (id: string | null | undefined) => string;
  canOpenNames: boolean;
  busy: boolean;
  disabled: boolean;
  onDismiss: () => void;
  onReopen: () => void;
}) {
  const title = `${sideTitle(pair.first)} and ${sideTitle(pair.second)}`;
  const first = pair.first.recordNumber;
  const second = pair.second.recordNumber;
  const bothThere = pair.first.isAvailable && pair.second.isAvailable && first != null && second != null;
  const found = [
    `Found ${when(pair.firstFoundAtUtc)}`,
    pair.lastFoundAtUtc > pair.firstFoundAtUtc ? `last seen ${when(pair.lastFoundAtUtc)}` : undefined,
  ]
    .filter(Boolean)
    .join(', ');
  return (
    <li className={styles.pair}>
      <div className={styles.pairHead}>
        <h2 className={styles.pairTitle}>{title}</h2>
        <span className={styles.strength}>
          {strengthLabel(pair.strength)} · score {pair.score}
        </span>
      </div>
      <p className={styles.muted}>
        {found}
        {pair.reviewedAtUtc && ` · reviewed ${when(pair.reviewedAtUtc)}${by(pair.reviewedByUserId)}`}
        {pair.closedReason && ` · ${pair.closedReason}`}
      </p>
      <div className={styles.sides}>
        <Side side={pair.first} canOpen={canOpenNames} />
        <Side side={pair.second} canOpen={canOpenNames} />
      </div>
      <EvidenceList evidence={pair.evidence} label={`Evidence for ${title}`} />
      <div className={styles.actions}>
        {pair.status === 'Open' && bothThere && (
          <Link
            to="/names/merge"
            search={{ first, second }}
            className={styles.actionLink}
            aria-label={`Compare and merge No. ${first} and No. ${second}`}
          >
            <GitMerge aria-hidden="true" />
            Compare and merge
          </Link>
        )}
        {pair.status === 'Open' && (
          <Button
            isDisabled={disabled}
            onPress={onDismiss}
            // While it is sent, its name is what it shows ("Saving…").
            aria-label={busy ? undefined : `Not the same: ${title}`}
          >
            <X aria-hidden="true" />
            {busy ? 'Saving…' : 'Not the same'}
          </Button>
        )}
        {pair.status === 'Dismissed' && (
          <Button
            isDisabled={disabled}
            onPress={onReopen}
            aria-label={busy ? undefined : `Put back on the queue: ${title}`}
          >
            <Undo2 aria-hidden="true" />
            {busy ? 'Saving…' : 'Put back on the queue'}
          </Button>
        )}
      </div>
    </li>
  );
}

/** One of the two names: its number, name, kind and date of birth; or that it was deleted since. */
function Side({ side, canOpen }: { side: DuplicateSide; canOpen: boolean }) {
  if (!side.isAvailable || side.recordNumber == null)
    return (
      <div className={styles.sideBox}>
        <span className={styles.muted}>A name that has since been deleted</span>
      </div>
    );
  const name = displayName(side);
  const dob = birthDate(side.dateOfBirth);
  return (
    <div className={styles.sideBox}>
      {canOpen ? (
        // A new tab, as the Blazor page opened it: the reviewer compares without losing the queue.
        <a
          href={`/app/names/by-number/${side.recordNumber}`}
          target="_blank"
          rel="noreferrer"
          className={styles.sideName}
        >
          {name}
          <ExternalLink aria-hidden="true" />
          <span className="sr-only"> (opens in a new tab)</span>
        </a>
      ) : (
        <span className={styles.sideName}>{name}</span>
      )}
      <span className={styles.muted}>
        No. {side.recordNumber} · {side.nameType === 'Business' ? 'Business' : 'Person'}
        {dob ? ` · born ${dob}` : ''}
      </span>
    </div>
  );
}

const sideTitle = (side: DuplicateSide) =>
  side.isAvailable && side.recordNumber != null ? `No. ${side.recordNumber}` : 'a deleted name';

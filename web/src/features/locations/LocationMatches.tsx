// Search before create for the location index (roadmap 1.12, D12):
// - `LocationMatches`: the locations that may be the one being entered (POST /locations/matches), looked for when the user leaves a field
//   and never per keystroke, since each look is a search in the audit log. A hint: it stops nothing.
// - `LocationDuplicateReview` and `locationDuplicates`: the check that stopped a create or a changed address (409
//   location.possible-duplicate). Nothing was saved; the user opens the one that is there, or says these are other places and sends again.
// A location that was deleted is matched too: restoring it keeps its number and what is linked to it.
import { useEffect, useId, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Check, ExternalLink, RotateCcw, X } from 'lucide-react';
import { ApiProblem } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { CheckboxField } from '../../components/fields';
import { ProblemMessage } from '../../components/ProblemMessage';
import {
  locationKeys,
  locationMatchesQuery,
  restoreLocation,
  type FindLocationMatchesRequest,
  type LocationMatch,
} from './api';
import { unitText } from './address';
import styles from './locations.module.css';

export const LocationDuplicateCode = 'location.possible-duplicate';

/** The matches that stopped the save, if this error is the duplicate check's (ApiProblems.PossibleDuplicate). */
export function locationDuplicates(error: unknown): LocationMatch[] | undefined {
  if (!(error instanceof ApiProblem) || error.status !== 409 || error.code !== LocationDuplicateCode) return undefined;
  const { matches } = error.problem as { matches?: unknown };
  return Array.isArray(matches)
    ? (matches as LocationMatch[]).filter((m) => m && typeof m === 'object' && typeof m.locationId === 'string')
    : [];
}

/** MatchStrength (Modules.Records.Domain/Matching/MatchStrength.cs), as words: colour is never the only signal. */
const strengths = ['Conflict', 'Supporting', 'Moderate', 'Strong', 'Very strong', 'Definitive'];

/** How many are shown before "Show all": the likeliest come first. */
const shownFirst = 3;

/** Takes a location found here in place of a new one, where the form is a window over a report ("Use this one"). */
type OnUse = ((locationId: string) => void) | undefined;

export function LocationMatches({
  request,
  onUse,
}: {
  request: FindLocationMatchesRequest | undefined;
  onUse?: OnUse;
}) {
  const titleId = useId();
  const { data: matches, error, isPending } = useQuery(locationMatchesQuery(request));
  // Nothing to look for yet, or the check is refused (a role that may create but not read): no panel at all.
  if (!request || error) return null;
  const found = matches?.length ?? 0;
  // One status line throughout, whose words change: a screen reader passes over one that is put on the page with its words in it.
  return (
    <section className={found > 0 ? styles.matches : undefined} aria-labelledby={found > 0 ? titleId : undefined}>
      {found > 0 && (
        <h2 id={titleId} className={styles.matchesTitle}>
          May already be in the index
        </h2>
      )}
      <p role="status" className={found > 0 ? styles.matchesCount : styles.noMatches}>
        {isPending
          ? 'Looking for this place in the index…'
          : found === 0
            ? 'Not in the index yet.'
            : `${found === 1 ? '1 location looks' : `${found} locations look`} like this one. If it is the same place, use that one.`}
      </p>
      {/* Keyed: another place's matches start with the likeliest again. */}
      {matches && found > 0 && (
        <MatchList key={matches.map((m) => m.locationId).join()} matches={matches} onUse={onUse} />
      )}
    </section>
  );
}

function MatchList({
  matches,
  showAll = false,
  onUse,
}: {
  matches: readonly LocationMatch[];
  showAll?: boolean;
  onUse?: OnUse;
}) {
  const [all, setAll] = useState(showAll);
  const list = useRef<HTMLUListElement>(null);
  return (
    <>
      <ul ref={list} className={styles.matchList}>
        {(all ? matches : matches.slice(0, shownFirst)).map((m) => (
          <MatchItem key={m.locationId} match={m} onUse={onUse} />
        ))}
      </ul>
      {!all && matches.length > shownFirst && (
        <Button
          variant="quiet"
          onPress={() => {
            setAll(true);
            // The button goes away: the first location it added takes the focus.
            requestAnimationFrame(() => (list.current?.children[shownFirst] as HTMLElement | undefined)?.focus());
          }}
        >
          Show all {matches.length}
        </Button>
      )}
    </>
  );
}

/** One location: where it is, what it is called, what speaks for and against, and Restore for one that was deleted. */
function MatchItem({ match, onUse }: { match: LocationMatch; onUse?: OnUse }) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const [restore, setRestore] = useState<'no' | 'sending' | 'done'>('no');
  const [error, setError] = useState<unknown>();
  const item = useRef<HTMLLIElement>(null);
  const isDeleted = match.isDeleted && restore !== 'done';
  const where = match.streetLine || match.placeNames[0] || `Location ${match.recordNumber}`;
  const text = [where, unitText({ unitType: null, aptSuite: match.unit })].filter(Boolean).join(', ');

  const bringBack = async () => {
    setRestore('sending');
    setError(undefined);
    try {
      await restoreLocation(match.locationId);
      setRestore('done');
      // An answer kept from before says that it is deleted. This list shows it as restored without asking again.
      await queryClient.invalidateQueries({ queryKey: locationKeys.allMatches, refetchType: 'none' });
      await queryClient.invalidateQueries({ queryKey: locationKeys.lists });
      // The button that was pressed is gone: the location's link takes its place.
      requestAnimationFrame(() => item.current?.querySelector('a')?.focus());
    } catch (e) {
      setRestore('no');
      setError(e);
    }
  };

  return (
    // Takes the focus from "Show all": a deleted location has no link to give it to.
    <li ref={item} tabIndex={-1}>
      <div className={styles.matchHead}>
        {isDeleted ? (
          <span className={styles.address}>{text}</span>
        ) : (
          // In a new tab, so that the form being filled in is not left.
          <a href={`/app/locations/${match.locationId}`} target="_blank" rel="noreferrer">
            {text}
            <ExternalLink aria-hidden="true" width="0.9em" height="0.9em" />
            <span className="sr-only"> (opens in a new tab)</span>
          </a>
        )}
        <span className={styles.matchMeta}>
          {[
            match.city,
            ...match.placeNames.filter((n) => n !== where),
            `#${match.recordNumber}`,
            `${strengths[match.strength] ?? ''} match`,
          ]
            .filter(Boolean)
            .join(' · ')}
        </span>
      </div>
      <ul className={styles.evidence} aria-label={`Why location #${match.recordNumber} is listed`}>
        {match.evidence.map((e) => (
          <li key={e.code}>
            {e.strength === 0 ? (
              <X aria-hidden="true" className={styles.against} />
            ) : (
              <Check aria-hidden="true" className={styles.for} />
            )}
            <span className="sr-only">{e.strength === 0 ? 'Against: ' : 'For: '}</span>
            {e.description}
          </li>
        ))}
      </ul>
      {onUse && !isDeleted && (
        <Button variant="secondary" onPress={() => onUse(match.locationId)} aria-label={`Use this one: ${text}`}>
          <Check aria-hidden="true" />
          Use this one
        </Button>
      )}
      {isDeleted && (
        <div className={styles.matchDeleted}>
          <span>
            Deleted from the index.{' '}
            {hasPermission(user, Permissions.locationDelete)
              ? 'Restoring it keeps its number and what is linked to it.'
              : 'Someone who may delete locations can restore it.'}
          </span>
          {hasPermission(user, Permissions.locationDelete) && (
            <Button variant="secondary" isDisabled={restore === 'sending'} onPress={() => void bringBack()}>
              <RotateCcw aria-hidden="true" />
              Restore location #{match.recordNumber}
            </Button>
          )}
        </div>
      )}
      {restore === 'done' && (
        <p role="status" className={styles.matchMeta}>
          {onUse ? 'Restored.' : 'Restored. Open it to use it in place of a new one.'}
        </p>
      )}
      {error !== undefined && <ProblemMessage error={error} action="Could not restore the location" />}
    </li>
  );
}

export interface LocationDuplicateReviewProps {
  matches: readonly LocationMatch[];
  /** "save" on the record, "create" on the new location: only the wording differs. */
  mode: 'save' | 'create';
  isSending: boolean;
  onConfirm: (confirmedDifferentFrom: string[]) => void;
  onUse?: OnUse;
}

/** What stopped the save. It takes focus when it appears, so a screen reader hears why nothing was saved. */
export function LocationDuplicateReview({ matches, mode, isSending, onConfirm, onUse }: LocationDuplicateReviewProps) {
  const titleId = useId();
  const heading = useRef<HTMLHeadingElement>(null);
  const section = useRef<HTMLElement>(null);
  const [checked, setChecked] = useState(false);
  const [missing, setMissing] = useState(false);
  useEffect(() => heading.current?.focus(), [matches]);
  // Other locations than the ones ticked for: the tick was not for these.
  const listed = matches
    .map((m) => m.locationId)
    .sort()
    .join();
  const [reviewed, setReviewed] = useState(listed);
  if (listed !== reviewed) {
    setReviewed(listed);
    setChecked(false);
    setMissing(false);
  }
  const verb = mode === 'save' ? 'Save' : 'Create';
  return (
    <section ref={section} className={styles.review} aria-labelledby={titleId}>
      <h2 id={titleId} ref={heading} tabIndex={-1} className={styles.matchesTitle}>
        Is it one of these?
      </h2>
      <p>
        Nothing was {mode === 'save' ? 'saved' : 'created'}. The index already has{' '}
        {matches.length === 1 ? 'a location' : `${matches.length} locations`} that may be this place.
      </p>
      {/* All of them: the tick says that each was looked at. */}
      <MatchList key={listed} matches={matches} showAll onUse={onUse} />
      <div className={styles.reviewConfirm}>
        <CheckboxField
          label={
            matches.length === 1
              ? 'I have checked: this is another place'
              : 'I have checked them: this is another place'
          }
          isSelected={checked}
          onChange={setChecked}
          error={missing && !checked ? 'Tick the box to confirm that you have checked.' : undefined}
        />
        <Button
          variant="primary"
          isDisabled={isSending}
          onPress={() => {
            if (checked) return onConfirm(matches.map((m) => m.locationId));
            setMissing(true);
            section.current?.querySelector<HTMLInputElement>('input[type="checkbox"]')?.focus();
          }}
        >
          {verb} anyway
        </Button>
      </div>
    </section>
  );
}

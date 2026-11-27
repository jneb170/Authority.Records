// Possible matches in the property index (D8, D9): the candidate card, the search before create while the user types
// (POST /property/matches), and the review of the duplicate check that stopped a create (409
// property.possible-duplicate). The candidates carry no serial or owner-applied number, only that they match; the
// values sent stay in this component (not the URL, not the query cache, not browser storage).
import { useEffect, useRef, useState } from 'react';
import { Link } from '@tanstack/react-router';
import { Check, ExternalLink, X } from 'lucide-react';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Button } from '../../components/Button';
import { CheckboxField, TextField } from '../../components/fields';
import { StatusMessage } from '../../components/StatusMessage';
import { findPropertyMatches, type FindPropertyMatchesRequest, type PropertyMatchCandidate } from './api';
import { propertyLimits, type DuplicateReview } from './propertyForm';
import styles from './property.module.css';

export const PropertyDuplicateCode = 'property.possible-duplicate';

export interface PropertyDuplicateProblem {
  matches: PropertyMatchCandidate[];
  reasonRequired: boolean;
  reasonMissing: boolean;
  detail?: string | undefined;
}

/** The duplicate check's answer (ApiProblems.PossibleDuplicate), if this error is one. */
export function propertyDuplicateProblem(error: unknown): PropertyDuplicateProblem | undefined {
  if (!(error instanceof ApiProblem) || error.status !== 409 || error.code !== PropertyDuplicateCode) return undefined;
  const body = error.problem as Record<string, unknown>;
  const matches = Array.isArray(body.matches) ? (body.matches as PropertyMatchCandidate[]) : [];
  return {
    matches: matches.filter((m) => m && typeof m === 'object' && typeof m.propertyItemId === 'string'),
    reasonRequired: body.reasonRequired === true,
    reasonMissing: body.reasonMissing === true,
    detail: error.problem.detail,
  };
}

/** MatchStrength (Modules.Records.Domain/Matching/MatchStrength.cs), as words: colour is never the only signal. */
const strengths = ['Conflict', 'Supporting', 'Moderate', 'Strong', 'Very strong', 'Definitive'];
export const strengthLabel = (s: number) => strengths[s] ?? `Strength ${s}`;

/** "07 Computer hardware/software · Dell Latitude 5440". */
export function candidateTitle(c: Pick<PropertyMatchCandidate, 'propertyDescriptionLabel' | 'make' | 'model'>) {
  const what = [c.make, c.model].filter(Boolean).join(' ');
  return what ? `${c.propertyDescriptionLabel} · ${what}` : c.propertyDescriptionLabel;
}

/** One candidate: number and what it is, strength and score, the evidence as text, and the stolen notice (D10). */
export function MatchCard({
  candidate,
  actions,
  newTab,
}: {
  candidate: PropertyMatchCandidate;
  actions?: React.ReactNode;
  /** Opens the item in a new tab, so a form being filled in is not left. */
  newTab?: boolean;
}) {
  const title = candidateTitle(candidate);
  return (
    <li className={styles.match}>
      <div className={styles.matchHead}>
        {newTab ? (
          // A new tab, so the form being filled in is not left.
          <a href={`/app/property/${candidate.propertyItemId}`} target="_blank" rel="noreferrer">
            <span className={styles.recordNumber}>No. {candidate.recordNumber}</span> {title}
            <ExternalLink aria-hidden="true" width="0.9em" height="0.9em" />
            <span className="sr-only"> (opens in a new tab)</span>
          </a>
        ) : (
          // In the app, so the screen's guard for unsaved changes asks before it is left.
          <Link to="/property/$propertyId" params={{ propertyId: candidate.propertyItemId }}>
            <span className={styles.recordNumber}>No. {candidate.recordNumber}</span> {title}
          </Link>
        )}
        <span className={styles.badge}>
          {strengthLabel(candidate.strength)} · {candidate.score}
        </span>
      </div>
      {candidate.reportedStolenBy && candidate.reportedStolenBy.length > 0 && (
        <p className={styles.stolen}>Reported stolen by {candidate.reportedStolenBy.join(', ')}</p>
      )}
      {candidate.evidence.length > 0 && (
        <ul className={styles.evidence} aria-label={`Evidence for No. ${candidate.recordNumber}`}>
          {candidate.evidence.map((e) => (
            <li key={e.code}>
              {e.strength === 0 ? (
                <>
                  <X aria-hidden="true" className={styles.against} />
                  <span className="sr-only">Against: </span>
                </>
              ) : (
                <>
                  <Check aria-hidden="true" className={styles.for} />
                  <span className="sr-only">For: </span>
                </>
              )}
              {e.description}
            </li>
          ))}
        </ul>
      )}
      {actions}
    </li>
  );
}

const delayMs = 400;

// Each result carries the values it answers, so matches for what was typed before are never shown for what is typed
// now while the new check waits.
type State =
  | { kind: 'idle' }
  | { kind: 'loaded'; signature: string; matches: PropertyMatchCandidate[] }
  | { kind: 'failed'; signature: string };

/**
 * Search before create, while the user types: runs 400 ms after they stop typing, only when what it reads changed,
 * never on a timer, and only once there is a serial or owner-applied number of four letters and digits.
 */
export function LiveMatches({ request }: { request: FindPropertyMatchesRequest | undefined }) {
  const signature = request ? JSON.stringify(request) : '';
  const [state, setState] = useState<State>({ kind: 'idle' });

  useEffect(() => {
    if (!signature) return;
    const controller = new AbortController();
    const timer = setTimeout(() => {
      findPropertyMatches(JSON.parse(signature) as FindPropertyMatchesRequest, controller.signal).then(
        (matches) => setState({ kind: 'loaded', signature, matches }),
        (e: unknown) => {
          if (controller.signal.aborted) return;
          // A 400 means the values are not checkable yet.
          const invalid = e instanceof ApiProblem && e.code === ProblemCodes.validation;
          setState(invalid ? { kind: 'idle' } : { kind: 'failed', signature });
        },
      );
    }, delayMs);
    return () => {
      clearTimeout(timer);
      controller.abort();
    };
  }, [signature]);

  const current: State = state.kind !== 'idle' && state.signature === signature ? state : { kind: 'idle' };
  const matches = signature && current.kind === 'loaded' ? current.matches : [];
  return (
    <section className={styles.card} aria-labelledby="property-live-matches">
      <h2 id="property-live-matches" className={styles.cardTitle}>
        Possible matches already in the index
      </h2>
      <p className={styles.muted} role="status">
        {!signature
          ? 'Enter a serial number or an owner-applied number (at least four letters and digits) to check the index.'
          : current.kind === 'loaded'
            ? matches.length === 0
              ? 'No possible matches.'
              : `${matches.length} possible ${matches.length === 1 ? 'match' : 'matches'}, best first.`
            : ''}
      </p>
      {signature && current.kind === 'failed' && (
        <StatusMessage kind="warning">Possible matches could not be loaded; you can still add the item.</StatusMessage>
      )}
      {matches.length > 0 && (
        <ul className={styles.matches}>
          {matches.map((m) => (
            <MatchCard key={m.propertyItemId} candidate={m} newTab />
          ))}
        </ul>
      )}
    </section>
  );
}

/** The review panel. It takes focus when it appears, so a screen reader hears why nothing was created. */
export function DuplicateReviewPanel({
  problem,
  isSending,
  onConfirm,
}: {
  problem: PropertyDuplicateProblem;
  isSending: boolean;
  onConfirm: (review: DuplicateReview) => void;
}) {
  const heading = useRef<HTMLHeadingElement>(null);
  const section = useRef<HTMLElement>(null);
  const [checked, setChecked] = useState(false);
  const [reason, setReason] = useState('');
  const [error, setError] = useState<'box' | 'reason'>();
  useEffect(() => heading.current?.focus(), [problem]);
  // A new review listing other items starts unconfirmed; the same items again (a reason was missing) keep what was
  // entered.
  const listed = problem.matches
    .map((m) => m.propertyItemId)
    .sort()
    .join(',');
  const [reviewed, setReviewed] = useState(listed);
  if (listed !== reviewed) {
    setReviewed(listed);
    setChecked(false);
    setReason('');
    setError(undefined);
  }
  // A role that may add property but not read the index gets no candidates: it cannot review them, so it cannot
  // create past them either (someone who may read the index adds the item).
  const withheld = problem.matches.length === 0;

  const confirm = () => {
    if (!checked) {
      setError('box');
      section.current?.querySelector<HTMLInputElement>('input[type="checkbox"]')?.focus();
      return;
    }
    if (problem.reasonRequired && reason.trim() === '') {
      setError('reason');
      section.current?.querySelector<HTMLTextAreaElement>('textarea')?.focus();
      return;
    }
    setError(undefined);
    onConfirm({
      reviewedMatchItemIds: problem.matches.map((m) => m.propertyItemId),
      notDuplicateReason: reason.trim() || null,
    });
  };

  return (
    <section ref={section} className={styles.review} aria-labelledby="property-duplicate-title">
      <h2 id="property-duplicate-title" ref={heading} tabIndex={-1} className={styles.cardTitle}>
        Possible duplicate: check before adding
      </h2>
      <p>
        {withheld
          ? (problem.detail ?? 'This item may already be in the property index.')
          : 'Nothing was added. These items in the index may be the item you are entering.'}
      </p>
      {!withheld && (
        <>
          <ul className={styles.matches}>
            {problem.matches.map((m) => (
              <MatchCard key={m.propertyItemId} candidate={m} newTab />
            ))}
          </ul>
          <div className={styles.reviewConfirm}>
            <CheckboxField
              label="I have checked these items and this is a different item"
              isSelected={checked}
              onChange={setChecked}
              isInvalid={error === 'box' && !checked}
            />
            <TextField
              label={problem.reasonRequired ? 'Why it is a different item' : 'Why it is a different item (optional)'}
              isRequired={problem.reasonRequired}
              multiline
              rows={2}
              maxLength={propertyLimits.notDuplicateReason}
              value={reason}
              onChange={setReason}
              error={
                (error === 'reason' || problem.reasonMissing) && reason.trim() === ''
                  ? 'Give the reason this is a different item.'
                  : undefined
              }
            />
            <p role="alert" className={styles.reviewError}>
              {error === 'box' && !checked ? 'Tick the box to confirm you have checked these items.' : ''}
            </p>
            <div>
              <Button variant="primary" isDisabled={isSending} onPress={confirm}>
                Add as a new item anyway
              </Button>
            </div>
          </div>
        </>
      )}
    </section>
  );
}

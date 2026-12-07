// Possible matches in the vehicle index (D10, D11): the candidate card, the search before create while the user types
// (POST /vehicles/matches), and the review of the duplicate check that stopped a create, a VIN change or a restore
// (409 vehicle.possible-duplicate). The candidates carry no VIN, plate or owner-applied number, only that they match;
// the values sent stay in this component (not the URL, not the query cache, not browser storage). When the agency
// blocks a second vehicle with a VIN (`blocked`), no reason overrides it: the panel offers the vehicle to use instead.
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { Link } from '@tanstack/react-router';
import { Check, ExternalLink, X } from 'lucide-react';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Button } from '../../components/Button';
import { CheckboxField, TextField } from '../../components/fields';
import { StatusMessage } from '../../components/StatusMessage';
import { findVehicleMatches, type FindVehicleMatchesRequest, type VehicleMatchCandidate } from './api';
import { colourText, noticesText, vehicleTitle } from './display';
import { vehicleLimits, type DuplicateReview } from './vehicleForm';
import styles from './vehicles.module.css';

export const VehicleDuplicateCode = 'vehicle.possible-duplicate';
export const VinWarningCode = 'vehicle.vin-warning';

export interface VehicleDuplicateProblem {
  matches: VehicleMatchCandidate[];
  /** The agency refuses a second vehicle with this VIN: use the existing one. */
  blocked: boolean;
  reasonRequired: boolean;
  reasonMissing: boolean;
  detail?: string | undefined;
}

/** The duplicate check's answer (ApiProblems.PossibleDuplicate), if this error is one. */
export function vehicleDuplicateProblem(error: unknown): VehicleDuplicateProblem | undefined {
  if (!(error instanceof ApiProblem) || error.status !== 409 || error.code !== VehicleDuplicateCode) return undefined;
  const body = error.problem as Record<string, unknown>;
  const matches = Array.isArray(body.matches) ? (body.matches as VehicleMatchCandidate[]) : [];
  return {
    matches: matches.filter((m) => m && typeof m === 'object' && typeof m.vehicleId === 'string'),
    blocked: body.blocked === true,
    reasonRequired: body.reasonRequired === true,
    reasonMissing: body.reasonMissing === true,
    detail: error.problem.detail,
  };
}

/** The VIN warnings the server raised (422 vehicle.vin-warning): codes only, never the VIN. */
export function vinWarningProblem(error: unknown): string[] | undefined {
  if (!(error instanceof ApiProblem) || error.code !== VinWarningCode) return undefined;
  const warnings = (error.problem as Record<string, unknown>).warnings;
  return Array.isArray(warnings) ? warnings.filter((w): w is string => typeof w === 'string') : [];
}

/** MatchStrength (Modules.Records.Domain/Matching/MatchStrength.cs), as words: colour is never the only signal. */
const strengths = ['Conflict', 'Supporting', 'Moderate', 'Strong', 'Very strong', 'Definitive'];
export const strengthLabel = (s: number) => strengths[s] ?? `Strength ${s}`;

/** "2019 Toyota Camry · Blue". */
export function candidateTitle(c: VehicleMatchCandidate) {
  const colour = colourText(c.primaryColorLabel || c.primaryColorCode);
  return [vehicleTitle(c), colour].filter(Boolean).join(' · ');
}

/** One candidate: number and what it is, strength and score, the evidence as text, and the status notices (D7). */
export function MatchCard({
  candidate,
  actions,
  newTab,
}: {
  candidate: VehicleMatchCandidate;
  actions?: ReactNode;
  /** Opens the vehicle in a new tab, so a form being filled in is not left. */
  newTab?: boolean;
}) {
  const title = candidateTitle(candidate);
  const notices = noticesText(candidate.statusNotices ?? []);
  return (
    <li className={styles.match}>
      <div className={styles.matchHead}>
        {newTab ? (
          <a href={`/app/vehicles/${candidate.vehicleId}`} target="_blank" rel="noreferrer">
            <span className={styles.recordNumber}>No. {candidate.recordNumber}</span> {title}
            <ExternalLink aria-hidden="true" width="0.9em" height="0.9em" />
            <span className="sr-only"> (opens in a new tab)</span>
          </a>
        ) : (
          // In the app, so the screen's guard for unsaved changes asks before it is left.
          <Link to="/vehicles/$vehicleId" params={{ vehicleId: candidate.vehicleId }}>
            <span className={styles.recordNumber}>No. {candidate.recordNumber}</span> {title}
          </Link>
        )}
        <span className={styles.badge}>
          {strengthLabel(candidate.strength)} · {candidate.score}
        </span>
      </div>
      {notices && <p className={styles.stolen}>Status: {notices}</p>}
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
  | { kind: 'loaded'; signature: string; matches: VehicleMatchCandidate[] }
  | { kind: 'failed'; signature: string };

/**
 * Search before create, while the user types: runs 400 ms after they stop typing, only when what it reads changed,
 * never on a timer, and only once there is a VIN of five letters and digits or a plate or owner-applied number of
 * three.
 */
export function LiveMatches({ request }: { request: FindVehicleMatchesRequest | undefined }) {
  const signature = request ? JSON.stringify(request) : '';
  const [state, setState] = useState<State>({ kind: 'idle' });

  useEffect(() => {
    if (!signature) return;
    const controller = new AbortController();
    const timer = setTimeout(() => {
      findVehicleMatches(JSON.parse(signature) as FindVehicleMatchesRequest, controller.signal).then(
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
    <section className={styles.card} aria-labelledby="vehicle-live-matches">
      <h2 id="vehicle-live-matches" className={styles.cardTitle}>
        Possible matches already in the index
      </h2>
      <p className={styles.muted} role="status">
        {!signature
          ? 'Enter a VIN, a plate or an owner-applied number to check the index.'
          : current.kind === 'loaded'
            ? matches.length === 0
              ? 'No possible matches.'
              : `${matches.length} possible ${matches.length === 1 ? 'match' : 'matches'}, best first.`
            : ''}
      </p>
      {signature && current.kind === 'failed' && (
        <StatusMessage kind="warning">
          Possible matches could not be loaded; you can still add the vehicle.
        </StatusMessage>
      )}
      {matches.length > 0 && (
        <ul className={styles.matches}>
          {matches.map((m) => (
            <MatchCard key={m.vehicleId} candidate={m} newTab />
          ))}
        </ul>
      )}
    </section>
  );
}

/**
 * The review panel. It takes focus when it appears, so a screen reader hears why nothing was saved. `verb` names what
 * the confirmation does ("Add as a new vehicle anyway", "Save anyway", "Restore anyway").
 */
export function DuplicateReviewPanel({
  problem,
  isSending,
  onConfirm,
  confirmLabel,
  what = 'adding',
}: {
  problem: VehicleDuplicateProblem;
  isSending: boolean;
  onConfirm: (review: DuplicateReview) => void;
  confirmLabel: string;
  /** "adding", "saving", "restoring": what was stopped. */
  what?: string;
}) {
  const heading = useRef<HTMLHeadingElement>(null);
  const section = useRef<HTMLElement>(null);
  const [checked, setChecked] = useState(false);
  const [reason, setReason] = useState('');
  const [error, setError] = useState<'box' | 'reason'>();
  useEffect(() => heading.current?.focus(), [problem]);
  // A new review listing other vehicles starts unconfirmed; the same vehicles again (a reason was missing) keep what
  // was entered.
  const listed = problem.matches
    .map((m) => m.vehicleId)
    .sort()
    .join(',');
  const [reviewed, setReviewed] = useState(listed);
  if (listed !== reviewed) {
    setReviewed(listed);
    setChecked(false);
    setReason('');
    setError(undefined);
  }
  // A role that may write vehicles but not read the index gets no candidates: it cannot review them, so it cannot
  // save past them either (someone who may read the index does).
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
      reviewedMatchVehicleIds: problem.matches.map((m) => m.vehicleId),
      notDuplicateReason: reason.trim() || null,
    });
  };

  return (
    <section ref={section} className={styles.review} aria-labelledby="vehicle-duplicate-title">
      <h2 id="vehicle-duplicate-title" ref={heading} tabIndex={-1} className={styles.cardTitle}>
        {problem.blocked ? 'This VIN is already in the index' : `Possible duplicate: check before ${what}`}
      </h2>
      <p>
        {withheld
          ? (problem.detail ?? 'This vehicle may already be in the vehicle index.')
          : problem.blocked
            ? 'Nothing was saved. Your agency does not keep a second vehicle with this VIN: use the vehicle below, or correct the VIN.'
            : 'Nothing was saved. These vehicles in the index may be the vehicle you are entering.'}
      </p>
      {!withheld && (
        <>
          <ul className={styles.matches}>
            {problem.matches.map((m) => (
              <MatchCard key={m.vehicleId} candidate={m} newTab />
            ))}
          </ul>
          {!problem.blocked && (
            <div className={styles.reviewConfirm}>
              <CheckboxField
                label="I have checked these vehicles and this is a different vehicle"
                isSelected={checked}
                onChange={setChecked}
                error={
                  error === 'box' && !checked ? 'Tick the box to confirm you have checked these vehicles.' : undefined
                }
              />
              <TextField
                label={
                  problem.reasonRequired ? 'Why it is a different vehicle' : 'Why it is a different vehicle (optional)'
                }
                isRequired={problem.reasonRequired}
                multiline
                rows={2}
                maxLength={vehicleLimits.reason}
                value={reason}
                onChange={setReason}
                description="Kept in the audit trail as written: leave VINs and plates out."
                error={
                  (error === 'reason' || problem.reasonMissing) && reason.trim() === ''
                    ? 'Give the reason this is a different vehicle.'
                    : undefined
                }
              />
              <div>
                <Button variant="primary" isDisabled={isSending} onPress={confirm}>
                  {confirmLabel}
                </Button>
              </div>
            </div>
          )}
        </>
      )}
    </section>
  );
}

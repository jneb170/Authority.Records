// Possible duplicate names, for every screen that enters a person or business (the Names screens, other record
// types' "New name" dialogs):
// - `MatchCard` and `MatchList`: candidates from the search before create (POST /api/v1/names/matches) or from the
//   duplicate check, with the evidence for and against as text.
// - `DuplicateReviewPanel` and `duplicateProblem`: the duplicate check that stopped a name save or create (issue
//   #128), the 409 `name.possible-duplicate` or `name.duplicate-blocked` from ApiProblems.PossibleDuplicate, with the
//   candidates and what the user may do. Nothing was saved. The user decides: open an existing record, or confirm
//   this is a different person or business (with a reason when the agency's rules ask for one) and send again, with
//   the `DuplicateReview` it answers in the request.
// The candidates carry no SSN or licence number.
import { useEffect, useId, useRef, useState, type ReactNode } from 'react';
import { Check, ExternalLink, X } from 'lucide-react';
import { ApiProblem } from '../api/problems';
import type { components } from '../api/schema.gen';
import { Button } from './Button';
import { CheckboxField, TextField } from './fields';
import styles from './DuplicateReview.module.css';

export type MatchCandidate = components['schemas']['NameMatchCandidateDto'];

/** CreateNameCommand.MaxNotDuplicateReasonLength (the same on a save). */
export const notDuplicateReasonMaxLength = 500;

/** What the user's review of possible duplicates adds to a name save or create (`reviewedMatchNameIds`, `notDuplicateReason`). */
export interface DuplicateReview {
  reviewedMatchNameIds: string[];
  notDuplicateReason: string | null;
}

export const DuplicateCodes = {
  possible: 'name.possible-duplicate',
  blocked: 'name.duplicate-blocked',
} as const;

export interface DuplicateProblem {
  matches: { candidate: MatchCandidate; action: number }[];
  blocked: boolean;
  reasonRequired: boolean;
  reasonMissing: boolean;
  detail?: string | undefined;
}

/** The duplicate check's answer, if this error is one. */
export function duplicateProblem(error: unknown): DuplicateProblem | undefined {
  if (!(error instanceof ApiProblem) || error.status !== 409) return undefined;
  if (error.code !== DuplicateCodes.possible && error.code !== DuplicateCodes.blocked) return undefined;
  const body = error.problem as Record<string, unknown>;
  const matches = Array.isArray(body.matches) ? (body.matches as DuplicateProblem['matches']) : [];
  return {
    matches: matches.filter((m) => m && typeof m === 'object' && m.candidate),
    blocked: error.code === DuplicateCodes.blocked || body.blocked === true,
    reasonRequired: body.reasonRequired === true,
    reasonMissing: body.reasonMissing === true,
    detail: error.problem.detail,
  };
}

/** MatchStrength (Modules.Records.Domain/Matching/MatchStrength.cs), as words: colour is never the only signal. */
const strengths = ['Conflict', 'Supporting', 'Moderate', 'Strong', 'Very strong', 'Definitive'];
export const strengthLabel = (s: number) => strengths[s] ?? `Strength ${s}`;

/** A stored date of birth ("1994-03-12T00:00:00") as MM/DD/YYYY: a calendar date, never moved by a time zone. */
function birthDate(value: string | null | undefined): string | undefined {
  const m = value ? /^(\d{4})-(\d{2})-(\d{2})/.exec(value) : null;
  return m ? `${m[2]}/${m[3]}/${m[1]}` : undefined;
}

/** The list the cards go in. */
export function MatchList({ children }: { children: ReactNode }) {
  return <ul className={styles.matches}>{children}</ul>;
}

/**
 * One candidate, as a list item (in a `MatchList`): number, name and date of birth, strength and score, and the
 * evidence for and against as text. The record opens in a new tab; `actions` go below (Use this record, Open).
 */
export function MatchCard({ candidate, actions }: { candidate: MatchCandidate; actions?: ReactNode }) {
  const name =
    candidate.nameType === 'Business'
      ? candidate.lastOrBusinessName
      : [candidate.lastOrBusinessName, [candidate.firstName, candidate.middleName].filter(Boolean).join(' ')]
          .filter(Boolean)
          .join(', ');
  const dob = birthDate(candidate.dateOfBirth);
  return (
    <li className={styles.match}>
      <div className={styles.matchHead}>
        <a href={`/app/names/${candidate.nameId}`} target="_blank" rel="noreferrer">
          <span className={styles.recordNumber}>No. {candidate.recordNumber}</span> {name}
          <ExternalLink aria-hidden="true" width="0.9em" height="0.9em" />
          <span className="sr-only"> (opens in a new tab)</span>
        </a>
        <span className={styles.strength}>
          {strengthLabel(candidate.strength)} · {candidate.score}
        </span>
      </div>
      <p className={styles.muted}>{dob ? `Born ${dob}` : 'No date of birth'}</p>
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

export interface DuplicateReviewProps {
  problem: DuplicateProblem;
  /** "save" on the profile, "create" on the new-name form: only the wording differs. */
  mode: 'save' | 'create';
  isSending: boolean;
  /** Opens a candidate; absent for a user who cannot read names, who gets no "Open this record". */
  onOpen?: ((nameId: string) => void) | undefined;
  onConfirm: (review: DuplicateReview) => void;
}

/** The review panel. It takes focus when it appears, so a screen reader hears why nothing was saved. */
export function DuplicateReviewPanel({ problem, mode, isSending, onOpen, onConfirm }: DuplicateReviewProps) {
  const heading = useRef<HTMLHeadingElement>(null);
  const titleId = useId();
  const [checked, setChecked] = useState(false);
  const [reason, setReason] = useState('');
  // What stops the override: the box not ticked, or the reason the agency requires not given.
  const [error, setError] = useState<'box' | 'reason'>();
  const section = useRef<HTMLElement>(null);
  useEffect(() => heading.current?.focus(), [problem]);
  // A new review listing other records starts unconfirmed: the tick and the reason were for the records listed before.
  // The same records again (a reason was missing) keep what was entered.
  const listed = problem.matches
    .map((m) => m.candidate.nameId)
    .sort()
    .join(',');
  const [reviewed, setReviewed] = useState(listed);
  if (listed !== reviewed) {
    setReviewed(listed);
    setChecked(false);
    setReason('');
    setError(undefined);
  }

  const confirm = () => {
    // Focus goes to the control to fix. The box has no message of its own, so its message is announced (role="alert");
    // the reason field's error is announced with the field.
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
      reviewedMatchNameIds: problem.matches.map((m) => m.candidate.nameId),
      notDuplicateReason: reason.trim() || null,
    });
  };

  return (
    <section ref={section} className={styles.review} aria-labelledby={titleId}>
      <h2 id={titleId} ref={heading} tabIndex={-1} className={styles.title}>
        {problem.blocked
          ? 'This one is already in the index'
          : mode === 'save'
            ? 'Possible duplicate: check before saving'
            : 'Possible duplicate: check before creating'}
      </h2>
      <p>
        {problem.blocked
          ? 'An identifier that belongs to one person or business matches an existing record, so a new one cannot be made. Open the existing record instead.'
          : `Nothing was ${mode === 'save' ? 'saved' : 'created'}. These records may be the same ${
              mode === 'save' ? 'person or business' : 'person or business you are entering'
            }.`}
      </p>
      <MatchList>
        {problem.matches.map((m) => (
          <MatchCard
            key={m.candidate.nameId}
            candidate={m.candidate}
            actions={
              // Not while the save or create is out: it would still land, a duplicate beside the record opened.
              onOpen && (
                <Button isDisabled={isSending} onPress={() => onOpen(m.candidate.nameId)}>
                  Open this record
                </Button>
              )
            }
          />
        ))}
      </MatchList>
      {!problem.blocked && (
        <div className={styles.reviewConfirm}>
          <CheckboxField
            label="I have checked these records and this is a different person or business"
            isSelected={checked}
            onChange={setChecked}
            isInvalid={error === 'box' && !checked}
          />
          <TextField
            label={problem.reasonRequired ? 'Why it is a different one' : 'Why it is a different one (optional)'}
            isRequired={problem.reasonRequired}
            multiline
            rows={2}
            maxLength={notDuplicateReasonMaxLength}
            value={reason}
            onChange={setReason}
            error={
              (error === 'reason' || problem.reasonMissing) && reason.trim() === ''
                ? 'Give the reason this is a different one.'
                : undefined
            }
          />
          <p role="alert" className={styles.reviewError}>
            {error === 'box' && !checked ? 'Tick the box to confirm you have checked these records.' : ''}
          </p>
          <div>
            <Button variant="primary" isDisabled={isSending} onPress={confirm}>
              {mode === 'save' ? 'Save anyway' : 'Create new record anyway'}
            </Button>
          </div>
        </div>
      )}
    </section>
  );
}

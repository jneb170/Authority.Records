// Search before create, while the user types (NameMatchPanel.razor): the names already in the index that may be the
// one being entered, best first, with the evidence. It only reads. It runs on the user's input, 400 ms after they stop
// typing in a field it reads, never on a timer, and only when those values changed. What it sends stays in this
// component: not the URL, not the query cache, not browser storage.
import { useEffect, useState } from 'react';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Button } from '../../components/Button';
import { StatusMessage } from '../../components/StatusMessage';
import { findMatches, type FindNameMatchesRequest } from './api';
import { MatchCard, MatchList, type MatchCandidate } from '../../components/DuplicateReview';
import { identifierErrors, identifiersOf, type NameFormValues } from './nameForm';
import styles from './names.module.css';

/** The Blazor panel's number of candidates. */
const maxResults = 10;
const delayMs = 400;

/**
 * What the check reads, as NameMatchPanel.razor sends it: person-only values as null for a business, the SSN only
 * once it has its nine digits, and nothing at all until the name has two letters. An organization's premises and its
 * complete identifiers go too (roadmap 1.13, D9: the same name or tax number at the same premises is a strong match).
 */
export function matchRequest(v: NameFormValues): FindNameMatchesRequest | undefined {
  const last = v.lastOrBusinessName.trim();
  if (last.replace(/[^\p{L}]/gu, '').length < 2) return undefined;
  const person = v.nameType === 'Person';
  const p = <T,>(value: T): T | null => (person ? value : null);
  const orNull = (s: string) => (s.trim() === '' ? null : s.trim());
  const ssnDigits = v.ssn.replace(/\D/g, '');
  return {
    nameType: v.nameType,
    lastOrBusinessName: last,
    firstName: p(orNull(v.firstName)),
    dateOfBirth: p(orNull(v.dateOfBirth)),
    sexId: p(orNull(v.sexId)),
    driversLicenseNumber: p(orNull(v.driversLicenseNumber)),
    driversLicenseStateId: p(orNull(v.driversLicenseStateId)),
    fbiNumber: p(orNull(v.fbiNumber)),
    socialSecurityNumber: p(ssnDigits.length === 9 ? v.ssn.trim() : null),
    phone: orNull(v.primaryPhone),
    isUnidentified: person && v.isUnidentified,
    locationId: person ? null : orNull(v.premisesLocationId),
    // Only once every entry is complete and checkable: a half-typed number would be refused (400) and hide the matches.
    identifiers:
      person || identifierErrors(v.identifiers).some((e) => Object.keys(e).length > 0) ? null : identifiersOf(v),
    maxResults,
  };
}

// Each result carries the values it answers, so matches for what was typed before are never shown (or used) for
// what is typed now while the new check waits.
type State =
  | { kind: 'idle' }
  | { kind: 'loaded'; signature: string; matches: MatchCandidate[] }
  | { kind: 'failed'; signature: string };

export function LiveMatches({ values, onUse }: { values: NameFormValues; onUse: (nameId: string) => void }) {
  const request = matchRequest(values);
  const signature = request ? JSON.stringify(request) : '';
  const [state, setState] = useState<State>({ kind: 'idle' });

  useEffect(() => {
    if (!signature) return;
    const controller = new AbortController();
    const timer = setTimeout(() => {
      findMatches(JSON.parse(signature) as FindNameMatchesRequest, controller.signal).then(
        (matches) => setState({ kind: 'loaded', signature, matches }),
        (e: unknown) => {
          if (controller.signal.aborted) return;
          // A 400 means the values are not checkable yet (the Blazor panel shows nothing then).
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
    <section className={styles.card} aria-labelledby="live-matches-title">
      <h2 id="live-matches-title" className={styles.cardTitle}>
        Possible matches already in the index
      </h2>
      <p className={styles.muted} role="status">
        {!signature
          ? 'Type at least two letters of the name to check the index.'
          : current.kind === 'loaded'
            ? matches.length === 0
              ? 'No possible matches.'
              : `${matches.length} possible ${matches.length === 1 ? 'match' : 'matches'}, best first.`
            : ''}
      </p>
      {signature && current.kind === 'failed' && (
        <StatusMessage kind="warning">
          Possible matches could not be loaded; you can still create the name.
        </StatusMessage>
      )}
      {matches.length > 0 && (
        <MatchList>
          {matches.map((m) => (
            <MatchCard
              key={m.nameId}
              candidate={m}
              actions={<Button onPress={() => onUse(m.nameId)}>Use this record</Button>}
            />
          ))}
        </MatchList>
      )}
    </section>
  );
}

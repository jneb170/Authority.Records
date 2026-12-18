// The match evidence of a possible duplicate pair or a merge preview, as the Blazor pages listed it: each item as text,
// with words for and against, so the icon and its colour are never the only signal. The evidence says what matched,
// never the values (no SSN, licence or other identifier numbers).
import { CircleCheck, CircleX, Info } from 'lucide-react';
import type { MatchEvidence } from './duplicatesApi';
import styles from './duplicates.module.css';

/** MatchStrength.Conflict: evidence against the match. */
const conflict = 0;

export function EvidenceList({ evidence, label }: { evidence: readonly MatchEvidence[]; label: string }) {
  if (evidence.length === 0) return null;
  return (
    <ul className={styles.evidence} aria-label={label}>
      {evidence.map((e) => (
        <li key={e.code} className={e.strength === conflict ? styles.against : undefined}>
          {e.strength === conflict ? (
            <>
              <CircleX aria-hidden="true" className={styles.against} />
              <span className="sr-only">Against: </span>
            </>
          ) : e.points === 0 ? (
            <>
              <Info aria-hidden="true" className={styles.note} />
              <span className="sr-only">Note: </span>
            </>
          ) : (
            <>
              <CircleCheck aria-hidden="true" className={styles.for} />
              <span className="sr-only">For: </span>
            </>
          )}
          <span>{e.description}</span>
        </li>
      ))}
    </ul>
  );
}

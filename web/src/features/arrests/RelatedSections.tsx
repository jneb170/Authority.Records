// The arrest's narratives, read here (its charges: ArrestCharges.tsx; its incidents: IncidentLinks.tsx). Rendered only
// for a user who may read them (ArrestScreen decides). The narratives' own edits come with PR 5
// (Documents/specs/web-arrests.md, Progress); until then the section says where to do it.
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { ProblemMessage } from '../../components/ProblemMessage';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { arrestNarrativesQuery, unlessDeleted, type Arrest } from './api';
import styles from './arrests.module.css';

interface Clock {
  zone: string;
  clock: string;
}

export function NarrativesSection({ arrest, classicHref, time }: { arrest: Arrest; classicHref: string; time: Clock }) {
  const queryClient = useQueryClient();
  const { data, error, isPending } = useQuery({
    ...arrestNarrativesQuery(arrest.id),
    enabled: unlessDeleted(queryClient, arrest.id),
  });
  return (
    <section className={styles.card} aria-labelledby="arrest-sec-narratives">
      <h2 id="arrest-sec-narratives" className={styles.cardTitle}>
        Narratives
      </h2>
      {error ? (
        <ProblemMessage error={error} action="Could not load the narratives" />
      ) : isPending ? (
        <p aria-busy="true">Loading the narratives…</p>
      ) : data.length === 0 ? (
        <p className={styles.muted}>No narratives yet.</p>
      ) : (
        <ul className={styles.rows} aria-label="Narratives on this arrest">
          {data.map((n) => (
            <li key={n.id}>
              <span className={styles.rowTitle}>{n.title || `Narrative ${n.recordNumber}`}</span>
              <span className={styles.rowMeta}>
                #{n.recordNumber} · updated {formatInstant(utcInstant(n.updatedAtUtc), time.zone, time.clock)}
              </span>
              <p className={styles.excerpt}>{excerpt(n.content)}</p>
            </li>
          ))}
        </ul>
      )}
      <p className={styles.asideNote}>
        To add or edit narratives for now, use <a href={classicHref}>the classic view</a>.
      </p>
    </section>
  );
}

/** The first 400 characters of a narrative, cut at a word. */
export function excerpt(text: string, length = 400): string {
  if (text.length <= length) return text;
  const cut = text.slice(0, length);
  const space = cut.lastIndexOf(' ');
  return `${(space > length * 0.6 ? cut.slice(0, space) : cut).trimEnd()}…`;
}

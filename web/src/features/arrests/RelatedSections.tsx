// What the arrest links to: its charges and its narratives, read here (its incidents: IncidentLinks.tsx). Each section is rendered only
// for a user who may read that record type (ArrestScreen decides); none says "none" for what it cannot see. Adding and removing charges and
// incidents (in the save) and the narratives' own edits come in later slices (Documents/specs/web-arrests.md,
// Progress); until then the section says where to do it.
import { useQuery } from '@tanstack/react-query';
import { ProblemMessage } from '../../components/ProblemMessage';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { arrestChargesQuery, arrestNarrativesQuery, type Arrest, type RecordCharge } from './api';
import styles from './arrests.module.css';

interface Clock {
  zone: string;
  clock: string;
}

/** "Felony 2 · PC 22.02 · DPS 13150008 · NIBRS 13A", from the server's own labels; a part the charge lacks is left out. */
export function chargeSummary(c: RecordCharge): string {
  return [
    c.levelLabel,
    c.statuteLabel,
    c.dpsOffenseCode ? `DPS ${c.dpsOffenseCode}` : undefined,
    c.nibrsLabel ? `NIBRS ${c.nibrsLabel}` : undefined,
  ]
    .filter(Boolean)
    .join(' · ');
}

export function ChargesSection({ arrest, classicHref, time }: { arrest: Arrest; classicHref: string; time: Clock }) {
  const { data, error, isPending } = useQuery(arrestChargesQuery(arrest.id));
  return (
    <section className={styles.card} aria-labelledby="arrest-sec-charges">
      <h2 id="arrest-sec-charges" className={styles.cardTitle}>
        Charges
      </h2>
      {error ? (
        <ProblemMessage error={error} action="Could not load the charges" />
      ) : isPending ? (
        <p aria-busy="true">Loading the charges…</p>
      ) : data.length === 0 ? (
        <p className={styles.muted}>No charges linked.</p>
      ) : (
        <ul className={styles.rows} aria-label="Charges on this arrest">
          {data.map((c) => (
            <li key={c.chargeId} className={c.isActive ? undefined : styles.inactive}>
              <span className={styles.rowTitle}>
                {c.offenseName}
                {!c.isActive && <span className={styles.tag}>Inactive</span>}
                {c.isCitationEligible && <span className={styles.tag}>Citation eligible</span>}
              </span>
              <span className={styles.rowMeta}>{chargeSummary(c) || '—'}</span>
              <span className={styles.rowMeta}>
                Linked {formatInstant(utcInstant(c.linkedAtUtc), time.zone, time.clock)}
              </span>
            </li>
          ))}
        </ul>
      )}
      <p className={styles.asideNote}>
        To add or remove charges for now, use <a href={classicHref}>the classic view</a>.
      </p>
    </section>
  );
}

export function NarrativesSection({ arrest, classicHref, time }: { arrest: Arrest; classicHref: string; time: Clock }) {
  const { data, error, isPending } = useQuery(arrestNarrativesQuery(arrest.id));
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

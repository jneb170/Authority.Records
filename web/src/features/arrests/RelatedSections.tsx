// What the arrest links to: its charges, its incidents and its narratives, read here. Adding and removing charges and
// incidents (in the save) and the narratives' own edits come in later slices (Documents/specs/web-arrests.md,
// Progress); until then the section says where to do it.
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { ProblemMessage } from '../../components/ProblemMessage';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { arrestChargesQuery, arrestIncidentsQuery, arrestNarrativesQuery, type Arrest, type RecordCharge } from './api';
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

export function ChargesSection({
  arrest,
  canRead,
  classicHref,
  time,
}: {
  arrest: Arrest;
  canRead: boolean;
  classicHref: string;
  time: Clock;
}) {
  const { data, error, isPending } = useQuery(arrestChargesQuery(arrest.id, canRead));
  return (
    <section className={styles.card} aria-labelledby="arrest-sec-charges">
      <h2 id="arrest-sec-charges" className={styles.cardTitle}>
        Charges
      </h2>
      {!canRead ? (
        <p className={styles.muted}>Your role cannot read charges, so they are not shown here.</p>
      ) : error ? (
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

export function IncidentsSection({
  arrest,
  canOpenIncidents,
  classicHref,
  time,
}: {
  arrest: Arrest;
  canOpenIncidents: boolean;
  classicHref: string;
  time: Clock;
}) {
  const { data, error, isPending } = useQuery(arrestIncidentsQuery(arrest.id));
  return (
    <section className={styles.card} aria-labelledby="arrest-sec-incidents">
      <h2 id="arrest-sec-incidents" className={styles.cardTitle}>
        Incidents
      </h2>
      {error ? (
        <ProblemMessage error={error} action="Could not load the incidents" />
      ) : isPending ? (
        <p aria-busy="true">Loading the incidents…</p>
      ) : data.length === 0 ? (
        <p className={styles.muted}>Not linked to an incident.</p>
      ) : (
        <ul className={styles.rows} aria-label="Incidents this arrest is linked to">
          {data.map((l) => (
            <li key={l.linkId}>
              <span className={styles.rowTitle}>
                {canOpenIncidents ? (
                  <Link to="/incidents/$incidentId" params={{ incidentId: l.incidentId }}>
                    {l.incidentNum || `Incident ${l.incidentRecordNumber}`}
                  </Link>
                ) : (
                  l.incidentNum || `Incident ${l.incidentRecordNumber}`
                )}
                {l.incidentId === arrest.primaryIncidentId && <span className={styles.tag}>Primary</span>}
              </span>
              <span className={styles.rowMeta}>
                ID {l.incidentRecordNumber} · linked {formatInstant(utcInstant(l.linkedAtUtc), time.zone, time.clock)}
              </span>
            </li>
          ))}
        </ul>
      )}
      <p className={styles.asideNote}>
        To link or unlink incidents for now, use <a href={classicHref}>the classic view</a>.
      </p>
    </section>
  );
}

export function NarrativesSection({
  arrest,
  canRead,
  classicHref,
  time,
}: {
  arrest: Arrest;
  canRead: boolean;
  classicHref: string;
  time: Clock;
}) {
  const { data, error, isPending } = useQuery(arrestNarrativesQuery(arrest.id, canRead));
  return (
    <section className={styles.card} aria-labelledby="arrest-sec-narratives">
      <h2 id="arrest-sec-narratives" className={styles.cardTitle}>
        Narratives
      </h2>
      {!canRead ? (
        <p className={styles.muted}>Your role cannot read narratives, so they are not shown here.</p>
      ) : error ? (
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

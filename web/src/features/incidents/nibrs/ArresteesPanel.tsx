// The incident's Arrestee Segments, read-only (classic IncidentArresteesPanel; arrestees.ts says why). Each row the
// reader may open names its records, linked to their NIBRS sections (a citation's on the React citation, an arrest's on
// its classic page until classic B11) where DE 43 and 45 to 52 are corrected (DE 41 and 42
// come from the record's own number and date, DE 44 from the links), and lists its own findings; a finding that names
// one of the row's records ("Enter the arrest offense (DE 45) on Arrest AR-2026-000002") links that name too. A row
// whose records the reader may not open shows its sequence number and DE 44 only, as the view gives it.
import { AlertTriangle, ExternalLink, XCircle } from 'lucide-react';
import type { IncidentNibrs } from './api';
import {
  arresteeFindings,
  arresteeLine,
  arrestRecordHref,
  arrestRecordIsClassic,
  arrestRecordLabel,
  messageParts,
} from './arrestees';
import styles from './nibrs.module.css';
import incidentStyles from '../incidents.module.css';

export function ArresteesPanel({ nibrs }: { nibrs: IncidentNibrs }) {
  const arrestees = nibrs.arrestees;
  if (arrestees.length === 0) return null;
  return (
    <section className={styles.block} aria-labelledby="nibrs-arrestees">
      <h3 id="nibrs-arrestees" tabIndex={-1} className={[styles.blockTitle, incidentStyles.anchorTarget].join(' ')}>
        Arrestees
      </h3>
      <ul className={styles.entries}>
        {arrestees.map((a) => {
          const findings = arresteeFindings(a, nibrs.findings);
          const records = a.records ?? [];
          return (
            <li key={a.sequenceNumber} className={styles.entry}>
              <div className={styles.entryHead}>
                <h4 className={styles.entryTitle}>Arrestee {a.sequenceLabel}</h4>
                {a.canOpen &&
                  records.map((r) => (
                    <a key={r.id} href={arrestRecordHref(r)}>
                      {arrestRecordLabel(r)}
                      {arrestRecordIsClassic(r) ? (
                        <>
                          <span className="sr-only">, classic view, opens its NIBRS section</span>
                          <ExternalLink aria-hidden="true" className={incidentStyles.inlineIcon} />
                        </>
                      ) : (
                        <span className="sr-only">, opens its NIBRS section</span>
                      )}
                    </a>
                  ))}
              </div>
              {a.canOpen ? (
                <>
                  <p>{arresteeLine(a)}</p>
                  {a.arrestOffenseLabel && <p>Arrest offense (DE 45): {a.arrestOffenseLabel}</p>}
                </>
              ) : (
                <p className={styles.muted}>
                  Reported from a record you cannot open.
                  {a.multipleArresteeMeaning ? ` DE 44: ${a.multipleArresteeMeaning}.` : ''}
                </p>
              )}
              {findings.length > 0 && (
                <ul className={styles.findings}>
                  {findings.map((f, i) => {
                    const error = f.severity === 'Error';
                    return (
                      <li key={`${f.errorNumber}-${i}`} className={styles.finding}>
                        {error ? <XCircle aria-hidden="true" /> : <AlertTriangle aria-hidden="true" />}
                        <div>
                          <p>
                            <span className={[styles.tag, error ? styles.tagDanger : styles.tagWarning].join(' ')}>
                              {error ? 'Error' : 'Warning'}
                            </span>{' '}
                            {messageParts(f.message, records).map((part, j) =>
                              part.record ? (
                                <a key={j} href={arrestRecordHref(part.record)}>
                                  {part.text}
                                </a>
                              ) : (
                                <span key={j}>{part.text}</span>
                              ),
                            )}
                          </p>
                          <p className={styles.source}>{f.sourceLabel ?? f.errorNumber}</p>
                        </div>
                      </li>
                    );
                  })}
                </ul>
              )}
            </li>
          );
        })}
      </ul>
      <p className={styles.muted}>
        {arrestees.some((a) => a.canOpen)
          ? "Arrestees come from the linked arrests and citations, listed under Arrests and Citations. Their arrestee fields are corrected in each record's NIBRS reporting section; each finding says what to change."
          : 'Arrestees come from the linked arrests and citations, and are corrected on those records.'}
      </p>
    </section>
  );
}

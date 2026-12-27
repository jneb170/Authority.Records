// "How this is counted" (D1, D32): each measure's note as the server words it for this run (its unit, which records,
// the date basis chosen, and that only records the reader may open are counted).
import type { ReportCountingNote } from './api';
import styles from './reports.module.css';
import { Dd } from '../../components/Value';

export function ReportNotes({
  notes,
  measures,
}: {
  notes: readonly ReportCountingNote[];
  /** The measures' titles, by key, to head each note; a note of a measure not listed is headed by its key. */
  measures: readonly { key: string; title: string }[];
}) {
  if (notes.length === 0) return null;
  return (
    <section className={styles.notes} aria-labelledby="report-how-counted">
      <h2 id="report-how-counted" className={styles.sectionTitle}>
        How this is counted
      </h2>
      <dl className={styles.noteList}>
        {notes.map((n) => (
          <div key={n.measure} className={styles.noteItem}>
            <dt>{measures.find((m) => m.key === n.measure)?.title ?? n.measure}</dt>
            <Dd standIn>{n.text}</Dd>
          </div>
        ))}
      </dl>
    </section>
  );
}

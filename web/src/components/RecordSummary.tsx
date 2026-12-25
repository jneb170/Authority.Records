// The cells of a record's header (roadmap 4.13, D1): who, what, when and where, less what its page does not know. Only
// drawn here: the record's own area composes the words from answers it already has (incidentSummary.ts, arrestSummary.ts and the like).
import { AlertTriangle } from 'lucide-react';
import styles from './RecordSummary.module.css';

/** A line that warns: what its mark and color say is in its words too ("Past the limit"), before the line. */
export interface SummaryWarning {
  flag: string;
  text: string;
  /** `due` is still in time, `past` is not. */
  tone: 'due' | 'past';
}

export type SummaryCell = { label: string } & (
  | { loading: true }
  | {
      loading?: false;
      /** What the cell says, in bold: one line for each person or thing. */
      lines: string[];
      /** The lines under it, in the muted colour, or as a warning. */
      notes?: (string | SummaryWarning)[];
      /** A small picture beside the lines: an arrested person's mugshot. */
      image?: { src: string; alt: string } | undefined;
      /** What it says is not a fact of the record ("No location yet", "Could not be read"): not in bold. */
      muted?: boolean;
    }
);

export function RecordSummary({ cells }: { cells: readonly SummaryCell[] }) {
  return (
    <dl className={styles.cells} data-record-summary="" data-cells={cells.length}>
      {cells.map((cell) => (
        <div key={cell.label} className={styles.cell}>
          <dt>{cell.label}</dt>
          {!cell.loading && cell.image && (
            <dd className={styles.image}>
              <img src={cell.image.src} alt={cell.image.alt} />
            </dd>
          )}
          {cell.loading ? (
            <dd aria-busy="true" className={styles.muted}>
              Loading…
            </dd>
          ) : (
            <>
              {cell.lines.map((line, i) => (
                <dd key={i} className={cell.muted ? styles.muted : styles.line}>
                  {line}
                </dd>
              ))}
              {cell.notes?.map((note, i) =>
                typeof note === 'string' ? (
                  <dd key={i} className={styles.note}>
                    {note}
                  </dd>
                ) : (
                  <dd key={i} className={`${styles.warning} ${styles[note.tone] ?? ''}`}>
                    <AlertTriangle aria-hidden="true" />
                    <span>
                      <strong>{note.flag}:</strong> {note.text}
                    </span>
                  </dd>
                ),
              )}
            </>
          )}
        </div>
      ))}
    </dl>
  );
}

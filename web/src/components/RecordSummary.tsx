// The four cells of a record's header (roadmap 4.13, D1): who, what, when and where, the same on every record. Only
// drawn here: the record's own area composes the words from answers it already has (the incident's incidentSummary.ts).
import styles from './RecordSummary.module.css';

export type SummaryCell = { label: string } & (
  | { loading: true }
  | {
      loading?: false;
      /** What the cell says, in bold: one line for each person or thing. */
      lines: string[];
      /** The lines under it, in the muted colour. */
      notes?: string[];
      /** What it says is not a fact of the record ("No location yet", "Could not be read"): not in bold. */
      muted?: boolean;
    }
);

export function RecordSummary({ cells }: { cells: readonly SummaryCell[] }) {
  return (
    <dl className={styles.cells} data-record-summary="">
      {cells.map((cell) => (
        <div key={cell.label} className={styles.cell}>
          <dt>{cell.label}</dt>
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
              {cell.notes?.map((note, i) => (
                <dd key={i} className={styles.note}>
                  {note}
                </dd>
              ))}
            </>
          )}
        </div>
      ))}
    </dl>
  );
}

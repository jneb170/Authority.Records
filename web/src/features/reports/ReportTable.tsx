// A report's figures as tables (spec "UI (React)": a data table for each chart, and a cell is a link to its
// drill-down, D19). A result with columns (periods, areas, statuses) is one table per measure, as the PDF prints it
// (Review "PR 5", item 5); one without columns is one table with a column per measure (the clearance report). Each figure
// shows its comparisons beneath it where it has one (D4), and "n/a" where there is none, never 0 (D11).
import type { ReactNode } from 'react';
import type { MeasureKind, ReportCell, ReportResult, ReportRow } from './api';
import { drillsDown, formatComparison, formatFigure } from './format';
import styles from './reports.module.css';

export interface CellTarget {
  measure: string;
  /** The row's key, or null for the total row. */
  row: string | null;
  /** The column's key, or null where the result has no columns. */
  column: string | null;
}

export interface ReportTableProps {
  result: ReportResult;
  kinds: Map<string, MeasureKind>;
  /** Renders a figure as a link to the rows it counted. */
  cellLink: (target: CellTarget, children: ReactNode) => ReactNode;
  /** The table's name, before the measure ("Offenses by period and area"). */
  title: string;
  /** What the rows are ("FBI category"), the heading of the row column. */
  rowsLabel: string;
}

export function ReportTables({ result, kinds, cellLink, title, rowsLabel }: ReportTableProps) {
  const measures = result.measures ?? [];
  const columns = result.columns ?? [];
  const rows = [...(result.rows ?? []), ...(result.total ? [result.total] : [])];

  const figure = (row: ReportRow, cell: ReportCell | undefined, isTotal: boolean) => {
    if (!cell) return <span className={styles.none}>—</span>;
    const kind = kinds.get(cell.measure);
    const text = cell.suppressed ? 'Withheld' : formatFigure(cell.value, kind);
    const target: CellTarget = { measure: cell.measure, row: isTotal ? null : row.key, column: cell.column ?? null };
    const value =
      !cell.suppressed && drillsDown(kind) && (cell.value ?? 0) > 0 ? (
        cellLink(
          target,
          <>
            {text}
            <span className="sr-only">, list the records counted</span>
          </>,
        )
      ) : (
        <span>{text}</span>
      );
    return (
      <span className={styles.figure}>
        {value}
        {cell.priorPeriod && (
          <span className={styles.comparison}>{formatComparison('Prior', cell.priorPeriod, kind)}</span>
        )}
        {cell.samePeriodLastYear && (
          <span className={styles.comparison}>{formatComparison('Last year', cell.samePeriodLastYear, kind)}</span>
        )}
      </span>
    );
  };

  const table = (caption: string, heads: { key: string | null; label: string; measure: string }[]) => (
    // A wide table scrolls inside its own region, which takes the focus so a keyboard can scroll it.
    // eslint-disable-next-line jsx-a11y/no-noninteractive-tabindex -- a scrollable region must be focusable (WCAG 2.1.1)
    <div className={styles.tableScroll} role="region" aria-label={caption} tabIndex={0} key={caption}>
      <table className={styles.table}>
        <caption className={styles.tableCaption}>{caption}</caption>
        <thead>
          <tr>
            <th scope="col">{rowsLabel}</th>
            {heads.map((h) => (
              <th scope="col" key={`${h.measure}:${h.key ?? ''}`} className={styles.numeric}>
                {h.label}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {rows.map((row) => {
            const isTotal = row === result.total;
            return (
              <tr key={isTotal ? '\u0000total' : row.key} className={isTotal ? styles.totalRow : undefined}>
                <th scope="row">{row.label}</th>
                {heads.map((h) => (
                  <td key={`${h.measure}:${h.key ?? ''}`} className={styles.numeric}>
                    {figure(
                      row,
                      row.cells.find((c) => c.measure === h.measure && (c.column ?? null) === h.key),
                      isTotal,
                    )}
                  </td>
                ))}
              </tr>
            );
          })}
        </tbody>
      </table>
    </div>
  );

  if (rows.length === 0) return <p className={styles.note}>Nothing to show for this period.</p>;
  if (columns.length === 0)
    return table(
      title,
      measures.map((m) => ({ key: null, label: m.title, measure: m.key })),
    );
  return (
    <>
      {measures.map((m) =>
        table(
          measures.length > 1 ? `${title}: ${m.title}` : title,
          columns.map((c) => ({ key: c.key, label: c.label, measure: m.key })),
        ),
      )}
    </>
  );
}

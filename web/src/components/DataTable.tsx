// A sortable list of records. React Aria's table gives the grid semantics, keyboard row navigation, aria-sort on
// sortable headers and row links; this adds the tokens, an empty state, and a card layout in which every value keeps
// a visible label (Documents/specs/frontend-shell.md, "Shared components").
//
// Roadmap 1.23 D16: the list fits its own width. The columns declare their widths; with room for them all the list is
// a table whose columns cannot grow (a long value is cut with an ellipsis, a header wraps), and without it every row is
// a card. The choice follows the wrapper's own width and the columns, never the rows, so paging never flips it.
import { useLayoutEffect, useRef, useState, type ReactNode } from 'react';
import { Cell, Column, Row, Table, TableBody, TableHeader, type SortDescriptor } from 'react-aria-components';
import { SelectField } from './fields';
import styles from './DataTable.module.css';

export interface DataColumn<T> {
  id: string;
  header: string;
  cell: (row: T) => ReactNode;
  /** The server's sort key for this column. Columns without one are not sortable. */
  sortKey?: string;
  /** The column that names the row for screen readers (one per table). */
  isRowHeader?: boolean;
  align?: 'start' | 'end';
  /**
   * How the cell shows in the phone card: `title` heads the card, `badge` sits beside it, `detail` (default) is a
   * labelled line, `hidden` is left out (only for values repeated elsewhere in the card).
   */
  phone?: 'title' | 'badge' | 'detail' | 'hidden';
  /** Text for the cell's visible label in the phone card, when the header is too long. */
  phoneLabel?: string;
  /**
   * The room the column needs in the table, in rem (D16). Defaults: the card's title 12, a badge or a number 6,
   * anything else 8. The table shows only when the list has room for nearly every column's width (`TABLE_SLACK_REM`).
   */
  width?: number;
  /**
   * The cell holds controls or several lines (buttons, a name over an e-mail address): in the table it wraps inside its
   * column instead of being cut to one line, so a control is never cut. Give the column the width its widest control
   * needs (1.23 PR 5).
   */
  wraps?: boolean;
}

/** A column's declared width in rem (D16). */
export function columnWidth<T>(column: DataColumn<T>): number {
  if (column.width !== undefined) return column.width;
  if (column.phone === 'title') return 12;
  if (column.phone === 'badge' || column.align === 'end') return 6;
  return 8;
}

/** `auto` (the default) measures; `table` and `cards` force a layout (tests). */
export type DataTableLayout = 'auto' | 'table' | 'cards';

/**
 * How much less room than its columns ask for a table still takes, in rem: each column gives a little. A list of 60 rem keeps
 * its table in a 1280 px window with a scroll bar, a touch screen and the Recent panel's tab, which a finger needs 44 px of.
 */
const TABLE_SLACK_REM = 1.5;

/** From this width of its own (in rem) a card sets its detail lines in two columns (D16). */
const TWO_COLUMN_CARD_REM = 30;

/** The room the wrapper gives its rows, in rem, or null before it is laid out (jsdom, a hidden tab). */
function roomInRem(el: HTMLElement, contentWidth?: number): number | null {
  const width = contentWidth ?? el.clientWidth;
  if (!width) return null;
  const rootPx = Number.parseFloat(getComputedStyle(document.documentElement).fontSize) || 16;
  return width / rootPx;
}

/**
 * The layout the list takes: the table while its wrapper has room for every column's width (nearly), the cards otherwise,
 * measured before paint (so a narrow first render never shows a table that then collapses) and again whenever the
 * wrapper's width changes.
 */
function useMeasuredLayout(needRem: number, forced: DataTableLayout) {
  const ref = useRef<HTMLDivElement>(null);
  const [room, setRoom] = useState<number | null>(null);
  useLayoutEffect(() => {
    const el = ref.current;
    if (!el || forced !== 'auto') return;
    setRoom(roomInRem(el));
    if (typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver((entries) => {
      const entry = entries[entries.length - 1];
      if (entry) setRoom(roomInRem(el, entry.contentRect.width));
    });
    observer.observe(el);
    return () => observer.disconnect();
  }, [forced]);
  // Before the wrapper is laid out there is nothing to measure: the table, as a desktop shows it.
  const layout: 'table' | 'cards' =
    forced !== 'auto' ? forced : room === null || room >= needRem - TABLE_SLACK_REM ? 'table' : 'cards';
  const twoColumnCards = layout === 'cards' && room !== null && room >= TWO_COLUMN_CARD_REM;
  return { ref, layout, twoColumnCards };
}

export interface TableSort {
  key: string;
  descending: boolean;
}

export interface DataTableProps<T> {
  /** Names the table for assistive technology (its caption). */
  label: string;
  columns: DataColumn<T>[];
  /** Ids of columns the user left out (roadmap 3.11 PR 9b). "Sort by" still offers them, and shows over the table too. */
  hidden?: ReadonlySet<string>;
  rows: T[];
  rowKey: (row: T) => string;
  /** Rows set apart by a grey hatch, which a print without colour keeps (what was held back). Say it in words in a cell too. */
  isHatched?: (row: T) => boolean;
  /** Makes each row a link (Enter or click opens it). */
  rowHref?: (row: T) => string;
  sort?: TableSort;
  onSortChange?: (sort: TableSort) => void;
  empty?: ReactNode;
  isLoading?: boolean;
  /** For tests: force the table or the cards instead of measuring (D16). */
  layout?: DataTableLayout;
}

export function DataTable<T>({
  label,
  columns: all,
  hidden,
  rows,
  rowKey,
  isHatched,
  rowHref,
  sort,
  onSortChange,
  empty,
  isLoading,
  layout: forcedLayout = 'auto',
}: DataTableProps<T>) {
  const columns = hidden?.size ? all.filter((c) => !hidden.has(c.id)) : all;
  const sortColumn = sort && columns.find((c) => c.sortKey === sort.key);
  const descriptor: SortDescriptor | undefined = sortColumn
    ? { column: sortColumn.id, direction: sort.descending ? 'descending' : 'ascending' }
    : undefined;
  const sortable = all.filter((c) => c.sortKey);
  // The list may be sorted by a column that is left out, and its headers can neither say so nor go back to it.
  const sortsByHidden = hidden !== undefined && sortable.some((c) => hidden.has(c.id));
  const widths = columns.map(columnWidth);
  const needRem = widths.reduce((sum, w) => sum + w, 0);
  const { ref, layout, twoColumnCards } = useMeasuredLayout(needRem, forcedLayout);
  // Without a badge the title has the card's whole first line (in two columns a detail would take its second half).
  const hasBadge = columns.some((c) => c.phone === 'badge');

  return (
    <div
      ref={ref}
      className={styles.wrapper}
      data-layout={layout}
      data-sort-control={sortsByHidden || undefined}
      data-card-columns={twoColumnCards ? 2 : undefined}
      aria-busy={isLoading || undefined}
    >
      {onSortChange && sortable.length > 0 && (
        // The cards hide the headers, so sorting gets its own control there; so does a table that lacks a header to sort by.
        <div className={styles.phoneSort}>
          <SelectField
            label="Sort by"
            options={sortable.flatMap((c) => [
              { id: `${c.sortKey}:asc`, label: `${c.header}, ascending` },
              { id: `${c.sortKey}:desc`, label: `${c.header}, descending` },
            ])}
            selectedKey={sort ? `${sort.key}:${sort.descending ? 'desc' : 'asc'}` : undefined}
            onSelectionChange={(key) => {
              const [k, d] = key.split(':');
              if (k) onSortChange({ key: k, descending: d === 'desc' });
            }}
          />
        </div>
      )}
      <Table
        aria-label={label}
        className={styles.table}
        sortDescriptor={descriptor}
        onSortChange={(d) => {
          const column = columns.find((c) => c.id === d.column);
          if (column?.sortKey && onSortChange)
            onSortChange({ key: column.sortKey, descending: d.direction === 'descending' });
        }}
      >
        <TableHeader className={styles.thead}>
          {columns.map((c, index) => (
            <Column
              key={c.id}
              id={c.id}
              isRowHeader={c.isRowHeader}
              allowsSorting={Boolean(c.sortKey && onSortChange)}
              className={[styles.th, c.align === 'end' ? styles.end : ''].join(' ')}
              // Shares of the table rather than lengths: with room each column gets at least its width, and a share
              // adds nothing to the width the list asks of the box around it.
              style={{ width: `${(100 * (widths[index] ?? 0)) / needRem}%` }}
            >
              {({ allowsSorting, sortDirection }) => (
                <span className={styles.thInner}>
                  {c.header}
                  {allowsSorting && (
                    <span aria-hidden="true" className={styles.sortMark}>
                      {sortDirection === 'ascending' ? '▲' : sortDirection === 'descending' ? '▼' : '↕'}
                    </span>
                  )}
                </span>
              )}
            </Column>
          ))}
        </TableHeader>
        <TableBody
          items={rows.map((row) => ({ id: rowKey(row), row }))}
          renderEmptyState={() => (
            <div className={styles.empty}>{isLoading ? 'Loading…' : (empty ?? 'Nothing to show.')}</div>
          )}
        >
          {(item) => (
            <Row
              id={item.id}
              className={isHatched?.(item.row) ? `${styles.tr} ${styles.hatched}` : styles.tr}
              href={rowHref?.(item.row)}
            >
              {columns.map((c) => (
                <Cell
                  key={c.id}
                  className={[
                    styles.td,
                    styles[`phone-${c.phone ?? 'detail'}`],
                    c.phone === 'title' && !hasBadge ? styles.titleWide : '',
                    c.wraps ? styles.wraps : '',
                    c.align === 'end' ? styles.end : '',
                  ].join(' ')}
                >
                  {(c.phone ?? 'detail') === 'detail' && (
                    <span className={styles.cellLabel} aria-hidden="true">
                      {c.phoneLabel ?? c.header}
                    </span>
                  )}
                  <span className={styles.cellValue}>{c.cell(item.row)}</span>
                </Cell>
              ))}
            </Row>
          )}
        </TableBody>
      </Table>
    </div>
  );
}

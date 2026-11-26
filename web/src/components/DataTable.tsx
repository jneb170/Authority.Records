// A sortable list of records. React Aria's table gives the grid semantics, keyboard row navigation, aria-sort on
// sortable headers and row links; this adds the tokens, an empty state, and a card layout on phone width in which
// every value keeps a visible label (Documents/specs/frontend-shell.md, "Shared components").
import type { ReactNode } from 'react';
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
}

export interface TableSort {
  key: string;
  descending: boolean;
}

export interface DataTableProps<T> {
  /** Names the table for assistive technology (its caption). */
  label: string;
  columns: DataColumn<T>[];
  rows: T[];
  rowKey: (row: T) => string;
  /** Makes each row a link (Enter or click opens it). */
  rowHref?: (row: T) => string;
  sort?: TableSort;
  onSortChange?: (sort: TableSort) => void;
  empty?: ReactNode;
  isLoading?: boolean;
}

export function DataTable<T>({
  label,
  columns,
  rows,
  rowKey,
  rowHref,
  sort,
  onSortChange,
  empty,
  isLoading,
}: DataTableProps<T>) {
  const sortColumn = sort && columns.find((c) => c.sortKey === sort.key);
  const descriptor: SortDescriptor | undefined = sortColumn
    ? { column: sortColumn.id, direction: sort.descending ? 'descending' : 'ascending' }
    : undefined;
  const sortable = columns.filter((c) => c.sortKey);

  return (
    <div className={styles.wrapper} aria-busy={isLoading || undefined}>
      {onSortChange && sortable.length > 0 && (
        // Headers are hidden on phone width, so sorting gets its own control there.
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
          {columns.map((c) => (
            <Column
              key={c.id}
              id={c.id}
              isRowHeader={c.isRowHeader}
              allowsSorting={Boolean(c.sortKey && onSortChange)}
              className={[styles.th, c.align === 'end' ? styles.end : ''].join(' ')}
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
            <Row id={item.id} className={styles.tr} href={rowHref?.(item.row)}>
              {columns.map((c) => (
                <Cell
                  key={c.id}
                  className={[
                    styles.td,
                    styles[`phone-${c.phone ?? 'detail'}`],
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

import { useState } from 'react';
import { Cell, Column, Row, Table, TableBody, TableHeader, type SortDescriptor } from 'react-aria-components';
import { ChevronLeft, ChevronRight, Filter, Plus } from 'lucide-react';
import { Button } from '../components/Button';
import { LockBadge } from '../components/LockBadge';
import { StatusBadge } from '../components/StatusBadge';
import { SelectField, TextField } from '../components/fields';
import { incidents, statusOptions } from './fixtures';
import styles from './prototypes.module.css';

const columns = [
  { id: 'recordNumber', name: 'ID', sortable: true },
  { id: 'incidentNum', name: 'Incident #', sortable: true, rowHeader: true },
  { id: 'description', name: 'Description', sortable: true },
  { id: 'status', name: 'Status', sortable: true },
  { id: 'occurred', name: 'Occurred', sortable: true },
  { id: 'arrests', name: 'Arrests', sortable: true },
  { id: 'lock', name: 'Lock', sortable: false },
] as const;

export function IncidentListPrototype() {
  const [sort, setSort] = useState<SortDescriptor>({ column: 'recordNumber', direction: 'descending' });

  return (
    <>
      <div className={styles.pageHeader}>
        <div>
          <p className={styles.eyebrow}>Records</p>
          <h1>Incidents</h1>
          <p className={styles.meta}>1,284 reports · 3 locked for editing</p>
        </div>
        <div className={styles.headerActions}>
          <Button variant="primary">
            <Plus aria-hidden="true" />
            New incident
            <kbd className={styles.kbdOnAccent} aria-hidden="true">
              Alt N
            </kbd>
          </Button>
        </div>
      </div>

      <section aria-label="Filters" className={styles.filters}>
        <TextField
          label="Incident # or text"
          type="search"
          placeholder="e.g. 2026-0045"
          className={styles.filterWide}
        />
        <SelectField label="Status" options={statusOptions} defaultSelectedKey="all" />
        <TextField label="Created from" type="date" defaultValue="2026-11-01" />
        <TextField label="Created to" type="date" />
        <div className={styles.filterActions}>
          <Button variant="quiet">
            <Filter aria-hidden="true" />
            Clear
          </Button>
        </div>
      </section>

      <div className={styles.tableCard}>
        <Table aria-label="Incidents" className={styles.table} sortDescriptor={sort} onSortChange={setSort}>
          <TableHeader>
            {columns.map((c) => (
              <Column
                key={c.id}
                id={c.id}
                isRowHeader={'rowHeader' in c}
                allowsSorting={c.sortable}
                className={styles.th}
              >
                {({ allowsSorting, sortDirection }) => (
                  <span className={styles.thInner}>
                    {c.name}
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
          <TableBody items={incidents}>
            {(i) => (
              <Row id={i.recordNumber} className={styles.tr} href="#">
                <Cell className={`${styles.td} ${styles.recordNumber}`}>
                  <span className={styles.cellLabel} aria-hidden="true">
                    ID
                  </span>
                  {i.recordNumber}
                </Cell>
                <Cell className={`${styles.td} ${styles.incidentNum}`}>
                  <span className={styles.cellLabel} aria-hidden="true">
                    Incident #
                  </span>
                  {i.incidentNum}
                </Cell>
                <Cell className={`${styles.td} ${styles.description}`}>{i.description}</Cell>
                <Cell className={styles.td}>
                  <span className={styles.cellLabel} aria-hidden="true">
                    Status
                  </span>
                  <StatusBadge status={i.status} />
                </Cell>
                <Cell className={`${styles.td} ${styles.when}`}>
                  <span className={styles.cellLabel} aria-hidden="true">
                    Occurred
                  </span>
                  {i.occurred}
                </Cell>
                <Cell className={`${styles.td} ${styles.num}`}>
                  <span className={styles.cellLabel} aria-hidden="true">
                    Arrests
                  </span>
                  {i.arrests}
                </Cell>
                <Cell className={styles.td}>
                  {i.lockedBy ? (
                    <LockBadge holder={i.lockedBy} isYou={i.lockedBy === 'you'} />
                  ) : (
                    <span className="sr-only">Not locked</span>
                  )}
                </Cell>
              </Row>
            )}
          </TableBody>
        </Table>
        <nav aria-label="Incident pages" className={styles.pager}>
          <p aria-live="polite" className={styles.range}>
            1–12 of 1,284
          </p>
          <SelectField
            label="Rows per page"
            options={[
              { id: '25', label: '25' },
              { id: '50', label: '50' },
              { id: '100', label: '100' },
            ]}
            defaultSelectedKey="25"
            className={styles.pageSize}
          />
          <div className={styles.pagerButtons}>
            <Button variant="secondary" isDisabled aria-label="Previous page">
              <ChevronLeft aria-hidden="true" />
            </Button>
            <Button variant="secondary" aria-label="Next page">
              <ChevronRight aria-hidden="true" />
            </Button>
          </div>
        </nav>
      </div>
    </>
  );
}

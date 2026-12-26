// A contact's line on the lists: the one person the server chose for it (D9), and never that there are others. The list, the search,
// the review queue and the retention queue show the same columns, or some of them.
import type { DataColumn } from '../../components/DataTable';
import { StatusBadge } from '../../components/StatusBadge';
import type { FieldContactListItem, FieldContactOptions } from './api';
import { kindLabel, roleLabel, standing } from './labels';
import styles from './field-contacts.module.css';

/** The one person a row names, by what they were to the contact. */
export function RowPerson({
  person,
  options,
}: {
  person: FieldContactListItem['person'];
  options: FieldContactOptions | undefined;
}) {
  if (!person) return <span className={styles.muted}>Vehicle only</span>;
  return (
    <>
      {person.name ?? 'Unidentified'} <span className={styles.muted}>{roleLabel(options, person.role)}</span>
    </>
  );
}

export function contactColumns(
  options: FieldContactOptions | undefined,
  when: (at: string) => string,
): DataColumn<FieldContactListItem>[] {
  return [
    {
      id: 'recordNumber',
      header: 'Record #',
      width: 6,
      isRowHeader: true,
      phone: 'title',
      cell: (c) => <span className={styles.mono}>{c.recordNumber}</span>,
    },
    { id: 'when', header: 'When', width: 11.5, cell: (c) => when(c.contactedAt) },
    { id: 'kind', header: 'Kind', width: 9, cell: (c) => kindLabel(c.kind) },
    {
      id: 'reason',
      header: 'Reason',
      width: 9,
      cell: (c) => c.reason ?? <span className={styles.muted}>Not given</span>,
    },
    { id: 'person', header: 'Person', width: 11, cell: (c) => <RowPerson person={c.person} options={options} /> },
    {
      id: 'place',
      header: 'Place',
      width: 10,
      cell: (c) => c.place ?? <span className={styles.muted}>Not shown</span>,
    },
    {
      id: 'officer',
      header: 'Officer',
      width: 8,
      cell: (c) => c.officer ?? <span className={styles.muted}>Not named</span>,
    },
    {
      id: 'status',
      header: 'Status',
      width: 8,
      phone: 'badge',
      cell: (c) => <StatusBadge status={standing(c)} />,
    },
  ];
}

type ColumnId = 'recordNumber' | 'when' | 'kind' | 'reason' | 'person' | 'place' | 'officer' | 'status';

/** Some of them, in the order given. */
export const pickColumns = (columns: DataColumn<FieldContactListItem>[], ...ids: ColumnId[]) =>
  ids.flatMap((id) => columns.find((c) => c.id === id) ?? []);

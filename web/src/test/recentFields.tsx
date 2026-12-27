// A form with the Recent panel's registry of fields around it (features/recent/recordFields.tsx) and no panel: a test gives a
// field a record as the panel's "Use" and a drop do, and asks which fields the form offers.
import type { ReactNode } from 'react';
import { act } from '@testing-library/react';
import type { RecentRecord } from '../features/recent/api';
import {
  RecordFieldsContext,
  UsedRecordLine,
  createRecordFields,
  type RecordKind,
} from '../features/recent/recordFields';

export const recentRecord = (recordType: string, recordId: string, identifier: string, more?: Partial<RecentRecord>) =>
  ({
    recordType,
    recordId,
    identifier,
    recordNumber: 10001,
    detail: null,
    nameType: recordType === 'Name' ? 'Person' : null,
    fullName: null,
    dateOfBirth: null,
    status: null,
    pinned: false,
    lastAtUtc: null,
    ...more,
  }) satisfies RecentRecord;

/**
 * A record from the panel, and Undo, take the focus to the field a few frames later: a test that types waits for that first, or
 * the rest of what it types goes elsewhere. More frames than it takes, one after another, so it holds on a slow machine too, and
 * for an earlier one that is still on its way.
 */
export async function focusHasCome() {
  for (let left = 5; left > 0; left--)
    await act(() => new Promise((next) => requestAnimationFrame(() => next(undefined))));
}

export function recentForm() {
  const fields = createRecordFields();
  return {
    around: (form: ReactNode) => (
      <RecordFieldsContext value={fields}>
        {form}
        <UsedRecordLine />
      </RecordFieldsContext>
    ),
    /** The names of the fields that take a record of the kind, as the "Use" menu lists them. */
    offers: (kind: RecordKind) => fields.fieldsFor(kind).map(({ label }) => label),
    /** Puts the record in the field of that name. */
    use: (record: RecentRecord, label: string) => {
      const field = fields.get().fields.find((f) => f.label === label);
      if (!field) throw new Error(`No field takes a record as "${label}".`);
      act(() => fields.put(field.id, record));
    },
    /** Undo as the phone's line at the bottom of the screen offers it, also where the field has an Undo of its own; false if gone. */
    undo: () => {
      const offered = fields.get().taken?.undo !== undefined;
      act(fields.undo);
      return offered;
    },
    /** What a phone's line says now. */
    line: () => fields.get().taken?.text,
  };
}

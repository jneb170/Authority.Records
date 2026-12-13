/**
 * One short line near the actions of a card whose actions add or change linked records (property, arrests,
 * citations) and so need no Modify. Arrests and citations change nothing on the report itself; the property card's
 * entries are the report's own, so it says only that no Modify is needed. Cards whose actions change the report say
 * "press Modify" instead.
 */
export const linkedRecordsNoteText =
  'These actions add or change linked records. They do not change the report itself.';
export const linkedRecordsNeedNoModifyText = 'These actions add or change linked records. They do not need Modify.';

export function LinkedRecordsNote({ className, needsNoModify }: { className?: string; needsNoModify?: boolean }) {
  return <p className={className}>{needsNoModify ? linkedRecordsNeedNoModifyText : linkedRecordsNoteText}</p>;
}

/**
 * One short line near the actions of a card whose actions add or change linked records (property, arrests,
 * citations) and so need no Modify: the report itself, approved or not, is not changed by them. Cards whose actions
 * change the report say "press Modify" instead.
 */
export const linkedRecordsNoteText =
  'These actions add or change linked records. They do not change the report itself.';

export function LinkedRecordsNote({ className }: { className?: string }) {
  return <p className={className}>{linkedRecordsNoteText}</p>;
}

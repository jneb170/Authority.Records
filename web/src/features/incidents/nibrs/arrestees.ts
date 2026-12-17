// The incident's Arrestee Segments (NIBRS DE 40 to 52, roadmap 1.2 PR 7b), as the classic IncidentArresteesPanel showed
// them: read-only here, since they come from the arrests and citations linked to the incident and reported as its
// arrestees, and are corrected on those records. What a reader who may not open a row's records sees is the server's
// (the view gives such a row its sequence number and DE 44 only).
import { classicHref } from '../../nibrs/labels';
import { formatCalendarDate } from '../people';
import type { IncidentNibrs, NibrsArrestee, NibrsArrestRecord, NibrsFinding } from './api';

/** How a finding names a record: "Arrest AR-2026-000002", as NibrsArrestRecord.Label writes it. */
export const arrestRecordLabel = (record: Pick<NibrsArrestRecord, 'kind' | 'number'>) =>
  `${record.kind === 'Citation' ? 'Citation' : 'Arrest'} ${record.number}`;

/**
 * Where a record's arrestee fields are corrected: its NIBRS section, on the React citation (classic retirement B6) or the
 * arrest's classic page until the React arrest has one (B11).
 */
export const arrestRecordHref = (record: Pick<NibrsArrestRecord, 'kind' | 'id' | 'recordNumber'>) =>
  record.kind === 'Citation'
    ? `/app/citations/${record.id}#sec-nibrs`
    : classicHref({ sourceKind: 'Arrest', sourceRecordNumber: record.recordNumber });

/** Whether a record's NIBRS section is on its classic page: an arrest's, until B11. */
export const arrestRecordIsClassic = (record: Pick<NibrsArrestRecord, 'kind'>) => record.kind !== 'Citation';

/** A row's own findings: the Arrestee ones about its record, for a row the reader may open. */
export const arresteeFindings = (arrestee: NibrsArrestee, findings: readonly NibrsFinding[]) =>
  arrestee.canOpen && arrestee.recordId
    ? findings.filter((f) => f.segment === 'Arrestee' && f.itemId === arrestee.recordId)
    : [];

/** The findings the NIBRS check lists: all but those shown under an arrestee row. */
export const checkFindings = (nibrs: IncidentNibrs) =>
  nibrs.findings.filter(
    (f) => !(f.segment === 'Arrestee' && f.itemId && nibrs.arrestees.some((a) => a.canOpen && a.recordId === f.itemId)),
  );

/** DE 41 to 44 in a line: the transaction number, the date, the type of arrest and DE 44. */
export function arresteeLine(arrestee: NibrsArrestee): string {
  const parts: string[] = [];
  if (arrestee.transactionNumber) parts.push(`transaction ${arrestee.transactionNumber}`);
  const date = formatCalendarDate(arrestee.arrestDate);
  if (date) parts.push(`arrested ${date}`);
  if (arrestee.typeOfArrestMeaning) parts.push(arrestee.typeOfArrestMeaning.toLowerCase());
  if (arrestee.multipleArresteeMeaning) parts.push(`DE 44: ${arrestee.multipleArresteeMeaning}`);
  return parts.join(' · ');
}

/** A character a record number goes on with: a letter, a digit or a hyphen. */
const isNamePart = (c: string | undefined) => c !== undefined && /[\p{L}\p{N}-]/u.test(c);

/**
 * `message` in parts, each name of one of `records` in it a part of its own with that record, the text between with
 * none. A name counts only as a whole word, so "Arrest A-12" is not found in "Arrest A-123", and the longest name is
 * tried first where two start alike.
 */
export function messageParts(
  message: string,
  records: readonly NibrsArrestRecord[],
): { text: string; record?: NibrsArrestRecord }[] {
  const names = records
    .filter((r) => r.number.trim())
    .map((r) => ({ label: arrestRecordLabel(r), record: r }))
    .sort((a, b) => b.label.length - a.label.length);
  const parts: { text: string; record?: NibrsArrestRecord }[] = [];
  let plainFrom = 0;
  let i = 0;
  while (i < message.length) {
    const found = names.find(
      (n) => message.startsWith(n.label, i) && !isNamePart(message[i - 1]) && !isNamePart(message[i + n.label.length]),
    );
    if (!found) {
      i++;
      continue;
    }
    if (i > plainFrom) parts.push({ text: message.slice(plainFrom, i) });
    parts.push({ text: found.label, record: found.record });
    i += found.label.length;
    plainFrom = i;
  }
  if (plainFrom < message.length) parts.push({ text: message.slice(plainFrom) });
  return parts;
}

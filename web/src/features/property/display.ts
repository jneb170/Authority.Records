// How the property screens name an item and its serial. Pure, so the list, the item page and the incident's section
// say the same thing.
import { SerialStates } from './api';

type Named = { propertyDescriptionLabel: string; make?: string | null; model?: string | null };

/** "Dell Latitude 5440 (Computer hardware/software)", or the description alone when there is no make or model. */
export function itemTitle(item: Named): string {
  const what = [item.make, item.model].filter(Boolean).join(' ');
  return what ? `${what} (${item.propertyDescriptionLabel})` : item.propertyDescriptionLabel;
}

/** The serial as marked, or what its state says when there is none to show. */
export function serialText(item: { serialNumberState: string; serialNumber?: string | null }): string {
  if (item.serialNumberState === SerialStates.known) return item.serialNumber || '—';
  return item.serialNumberState === SerialStates.none ? 'None' : 'Unknown';
}

/** An entry's owner record on a report, as the item's reports list says it: "Incident 26-004583", "Arrest 1042". */
export function reportLabel(r: { ownerType: string; ownerNumber?: string | null; ownerRecordNumber?: number | null }) {
  const number = r.ownerNumber || (r.ownerRecordNumber != null ? String(r.ownerRecordNumber) : '');
  return number ? `${r.ownerType} ${number}` : r.ownerType;
}

/** A citation's classic page (citations have no screen in this app yet); the other report types open in the app. */
export function citationHref(r: { ownerRecordNumber?: number | null }) {
  return r.ownerRecordNumber != null ? `/citations/${r.ownerRecordNumber}` : undefined;
}

const reportTypePlurals: Record<string, string> = { Incident: 'incidents', Arrest: 'arrests', Citation: 'citations' };

/**
 * The report types the server withheld from an item's reports, as a sentence: "Arrests and citations are withheld: your
 * roles cannot read them." Undefined when nothing is withheld.
 */
export function withheldReportsText(types: readonly string[]): string | undefined {
  if (types.length === 0) return undefined;
  const names = types.map((t) => reportTypePlurals[t] ?? t.toLowerCase());
  const last = names.pop() ?? '';
  const list = names.length === 0 ? last : `${names.join(', ')} and ${last}`;
  return `${list.charAt(0).toUpperCase()}${list.slice(1)} are withheld: your roles cannot read them.`;
}

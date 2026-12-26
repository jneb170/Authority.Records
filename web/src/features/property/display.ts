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

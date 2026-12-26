// The fixed words of a contact (Modules.Records.Domain/FieldContacts/FieldContactValues.cs): its kinds and where it
// stands. The agency's own words (reasons, roles, actions) and the state's (a stop's data) come from the options.
import type {
  FieldContact,
  FieldContactKind,
  FieldContactListItem,
  FieldContactOptions,
  FieldContactRole,
} from './api';

export const kinds: { id: FieldContactKind; label: string; help: string }[] = [
  { id: 'Consensual', label: 'Consensual encounter', help: 'The person was free to leave throughout.' },
  { id: 'Detention', label: 'Detention', help: 'The person was not free to leave, on foot or in a parked car.' },
  { id: 'MotorVehicleStop', label: 'Motor vehicle stop', help: 'A vehicle was stopped, whatever came of it.' },
  { id: 'Observation', label: 'Observation', help: 'Seen and written down, with nobody spoken to.' },
];

export const kindLabel = (kind: FieldContactKind) => kinds.find((k) => k.id === kind)?.label ?? kind;

/**
 * Why a vehicle comes without its record, plate and VIN: it leads back to someone the user is not shown. Not that they are a victim with a
 * pseudonym, which only a user who can open the incident may be told (1.27).
 */
export const vehicleNotShown =
  'This vehicle leads back to someone who is not shown to you, so its record, plate and VIN are withheld from you.';

/** A text from which the words that name somebody were taken out for this reader. */
export const shownInPart = 'Shown in part: it names someone who is not shown to you.';

/** Why the contact was made: a stop's reason in the state's words, else the agency's. */
export const reasonText = (c: Pick<FieldContact, 'stopData' | 'reason'>, options: FieldContactOptions) =>
  options.stopData?.reasons.find((r) => r.code === c.stopData?.answers.reason)?.label ?? c.reason ?? undefined;

/** Where the contact stands, in one word or two: a draft, submitted, waiting for a review, reviewed. */
export function standing(
  c: Pick<FieldContactListItem, 'status' | 'isReviewed' | 'awaitsReview' | 'isDeleted'>,
): string {
  if (c.isDeleted) return 'Deleted';
  if (c.status === 'Draft') return 'Draft';
  if (c.isReviewed) return 'Reviewed';
  return c.awaitsReview ? 'Awaiting review' : 'Submitted';
}

/** A role in the agency's words. */
export const roleLabel = (options: FieldContactOptions | undefined, role: FieldContactRole) =>
  options?.personRoles.find((r) => r.value === role)?.label ?? role;

type Person = FieldContact['persons'][number];

/** Who a line names: the pseudonym where the name is withheld, the copy's name, or that nobody was identified. */
export function personText(p: Person): string {
  if (p.nameWithheld) return p.pseudonym ?? 'Name withheld';
  if (p.snapshot) return p.snapshot.displayName;
  return p.nameHidden ? 'A person whose name record you may not see' : 'Unidentified';
}

export const contactsText = (count: number) =>
  `${count.toLocaleString()} field ${count === 1 ? 'contact' : 'contacts'}`;

/** Their numbers in a sentence: the first ten, and how many more. */
export function numbersText(contacts: readonly { recordNumber: number }[]): string {
  const shown = contacts.slice(0, 10).map((c) => `#${c.recordNumber}`);
  const left = contacts.length - shown.length;
  return `${shown.join(', ')}${left > 0 ? ` and ${left} more` : ''}`;
}
